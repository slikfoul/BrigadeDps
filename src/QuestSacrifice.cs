using HarmonyLib;

namespace BrigadeDps;

internal static partial class QuestBridge
{
    private readonly record struct SacrificeHit(nint Enemy, nint ObjectiveInstance, float HealthBeforeHit);

    [ThreadStatic] private static SacrificeHit sacrificeHit;

    // A fatal hit removes the enemy from the point's trigger set before the game reports its damage.
    [HarmonyPatch(typeof(EnemyHealthContainer), nameof(EnemyHealthContainer.RemoveHealthOnOwner)), HarmonyPrefix]
    private static void BeforeSacrificeHit(EnemyHealthContainer __instance, out SacrificeHit __state)
    {
        __state = sacrificeHit;
        sacrificeHit = default;
        if (!IsActive(Objective.Sacrifice)) return;

        try
        {
            var manager = active.TryCast<SacrificeObjectiveManager>();
            if (manager == null || manager.hasEnded) return;
            var point = manager.activeSacrificePoint;
            if (point == null || point.isDespawning || point.IsSpawning()) return;
            if (point.TargetsInZone?.ContainsKey(__instance) == true)
                sacrificeHit = new SacrificeHit(__instance.Pointer, active.Pointer, __instance.CurrentHealth);
        }
        catch (Exception ex) { GameBridge.Error("Sacrifice target", ex); }
    }

    internal static void RecordSacrificeDamage(EnemyHealthContainer enemy, ulong attacker, float effective)
    {
        var hit = sacrificeHit;
        if (hit.Enemy == 0 || hit.Enemy != enemy.Pointer) return;
        // The native damage event still carries the full attack amount on an overkill.
        float amount = Math.Min(effective, hit.HealthBeforeHit);
        if (IsActive(Objective.Sacrifice) && hit.ObjectiveInstance == active.Pointer)
            Add(Objective.Sacrifice, attacker, amount);
        // The last kill can close the objective before the damage event returns.
        else if (finished?.Kind == QuestKind.Sacrifice && hit.ObjectiveInstance == finishedObjective)
            RecordScore(finished.Players, attacker, amount);
    }

    [HarmonyPatch(typeof(EnemyHealthContainer), nameof(EnemyHealthContainer.RemoveHealthOnOwner)), HarmonyFinalizer]
    private static void AfterSacrificeHit(SacrificeHit __state) => sacrificeHit = __state;
}
