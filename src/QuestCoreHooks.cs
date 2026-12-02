using HarmonyLib;
using UnityEngine;

namespace BrigadeDps;

internal static partial class QuestBridge
{
    private static readonly Dictionary<ulong, int> pushSample = new();
    private static readonly Dictionary<ulong, double> cleanSample = new();
    private static float nextCleanSample;

    static partial void ResetCore()
    {
        pushSample.Clear();
        cleanSample.Clear();
        nextCleanSample = 0;
    }

    // The native callback increments the quest counter inline, which can close the quest synchronously.
    [HarmonyPatch(typeof(CollectObjectiveManager.__c__DisplayClass32_0),
        nameof(CollectObjectiveManager.__c__DisplayClass32_0.Method_Internal_Void_Collectable_UInt64_PDM_0)), HarmonyPrefix]
    private static void CollectItem(CollectObjectiveManager.__c__DisplayClass32_0 __instance, ulong __1)
    {
        if (!IsActive(Objective.Collect)) return;
        try
        {
            var manager = __instance.__4__this;
            if (IsCurrentCoreManager(manager) && !manager.isDespawning)
                Add(Objective.Collect, __1, 1);
        }
        catch (Exception ex) { GameBridge.Error("Collect objective", ex); }
    }

    // The registered health-depleted delegate has the killing damage and the manager of the statue.
    [HarmonyPatch(typeof(PetrifiedEnemiesObjectiveManager.__c__DisplayClass43_0),
        nameof(PetrifiedEnemiesObjectiveManager.__c__DisplayClass43_0.Method_Internal_Void_Boolean_DamageInfo_PDM_0)), HarmonyPrefix]
    private static void StatueKilled(PetrifiedEnemiesObjectiveManager.__c__DisplayClass43_0 __instance, DamageInfo __1)
    {
        if (!IsActive(Objective.PetrifiedEnemies)) return;
        try
        {
            var manager = __instance.__4__this;
            if (IsCurrentCoreManager(manager) && !manager.isDespawning && GameBridge.TryGetDamageOwner(__1, out ulong player, out _))
                Add(Objective.PetrifiedEnemies, player, 1);
        }
        catch (Exception ex) { GameBridge.Error("Petrified objective", ex); }
    }

    [HarmonyPatch(typeof(CapturePoint), nameof(CapturePoint.RecordObjectiveContribution)), HarmonyPrefix]
    private static void CaptureProgress(CapturePoint __instance, Il2CppSystem.Collections.Generic.List<ITargetablePlayer> __0, float __1)
    {
        if (!IsActive(Objective.Capture) || __0 == null || !float.IsFinite(__1) || __1 <= 0) return;
        try
        {
            if (!__instance.IsServer || active.TryCast<CaptureObjectiveManager>()?.spawnedCapturePoints?.Contains(__instance) != true) return;
            foreach (var player in __0)
            {
                if (player != null) Add(Objective.Capture, player.OwnerClientId, __1);
            }
        }
        catch (Exception ex) { GameBridge.Error("Capture objective", ex); }
    }

    [HarmonyPatch(typeof(HuntTargetObjective), nameof(HuntTargetObjective.RecordObjectiveContribution)), HarmonyPrefix]
    private static void HuntDamage(HuntTargetObjective __instance, float __0, DamageInfo __1)
    {
        if (!IsActive(Objective.Hunt)) return;
        try
        {
            if (IsCurrentCoreManager(__instance) && !__instance.isDespawning &&
                GameBridge.TryGetDamageOwner(__1, out ulong player, out _))
                Add(Objective.Hunt, player, __0);
        }
        catch (Exception ex) { GameBridge.Error("Hunt objective", ex); }
    }

    private static bool IsCurrentCoreManager(ObjectiveManagerBase manager) =>
        manager != null && manager.IsServer && active.Pointer == manager.Pointer;

    private static void SampleCore(IAmObjective objective, QuestProgress state)
    {
        switch (state.Kind)
        {
            case QuestKind.Push:
                SamplePush(objective.TryCast<PushObjectiveManager>(), state);
                break;
            case QuestKind.Clean:
                SampleClean(objective.TryCast<CleanObjectiveManager>(), state);
                break;
        }
    }

    private static void SamplePush(PushObjectiveManager manager, QuestProgress state)
    {
        if (manager == null || manager.pushablesInZone == null) return;
        // The current zone list can shrink if a sphere rolls out. Each sphere credits the game's LastPusherId.
        pushSample.Clear();
        foreach (var sphere in manager.pushablesInZone)
        {
            if (sphere == null || sphere.lastPusherId == null) continue;
            ulong player = sphere.LastPusherId;
            pushSample.TryGetValue(player, out int count);
            pushSample[player] = count + 1;
        }
        foreach (var (player, count) in pushSample)
            SetSample(state, player, count);
    }

    private static void SampleClean(CleanObjectiveManager manager, QuestProgress state)
    {
        if (manager == null || manager.cleanZone == null) return;
        float now = Time.unscaledTime;
        if (now >= nextCleanSample)
        {
            nextCleanSample = now + 1f;
            cleanSample.Clear();
            var zone = manager.cleanZone;
            var identities = manager.gameplayPlayerManager?.Identities;
            float targetProgress = manager.GetCompletionTracker()?.TargetProgress ?? 0f;
            if (identities != null && float.IsFinite(targetProgress) && targetProgress > 0f)
            {
                // Reuse the game's latest CPU pixel buffer and color rule at a lower rate than the HUD.
                foreach (var identity in identities)
                {
                    if (identity == null) continue;
                    // The quest bar uses the completion target, which can be below the full area.
                    double percent = 100d * zone.CalculateFactorPixelsByColor(identity.PlayerColor) / targetProgress;
                    if (double.IsFinite(percent)) cleanSample[identity.OwnerClientId] = Math.Clamp(percent, 0, 100);
                }
            }
        }
        foreach (var (player, percent) in cleanSample)
            SetSample(state, player, percent);
    }
}
