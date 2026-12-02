using HarmonyLib;

namespace BrigadeDps;

[HarmonyPatch]
internal static partial class QuestBridge
{
    private static IAmObjective active;
    private static Objective? activeKind;
    private static readonly Dictionary<ulong, QuestPlayerScore> scores = new();

    internal static void Reset()
    {
        active = null;
        activeKind = null;
        scores.Clear();
        ResetCore();
        ResetCoop();
    }

    static partial void ResetCore();
    static partial void ResetCoop();

    [HarmonyPatch(typeof(ObjectiveDirector), nameof(ObjectiveDirector.NotifyObjectiveStarted)), HarmonyPostfix]
    private static void Started(IAmObjective objective)
    {
        if (!GameBridge.IsHost) return;
        try
        {
            if (objective == null || objective.WasCollected) return;
            if (active != null && !active.WasCollected && active.Pointer == objective.Pointer) return;
            Reset();
            var configuration = objective.GetConfiguration();
            if (configuration == null || !QuestProgress.Supports((QuestKind)configuration.Objective)) return;
            active = objective;
            activeKind = configuration.Objective;
        }
        catch (Exception ex) { GameBridge.Error("Quest start", ex); }
    }

    [HarmonyPatch(typeof(ObjectiveDirector), nameof(ObjectiveDirector.NotifyObjectiveEnded)), HarmonyPrefix]
    private static void Ended(IAmObjective objective)
    {
        if (active != null && !active.WasCollected && objective != null &&
            !objective.WasCollected && active.Pointer == objective.Pointer)
            Reset();
    }

    private static bool IsActive(Objective kind) =>
        activeKind == kind && active != null && !active.WasCollected;

    private static void Add(Objective kind, ulong player, double amount, bool error = false)
    {
        if (!IsActive(kind) || (!error && (!double.IsFinite(amount) || amount <= 0))) return;
        scores.TryGetValue(player, out var score);
        if (error) score.Errors++;
        else score.Value += amount;
        scores[player] = score;
    }

    private static void SetSample(QuestProgress state, ulong clientId, double amount)
    {
        if (!double.IsFinite(amount) || amount < 0) return;
        state.Players.TryGetValue(clientId, out var score);
        score.Value = amount;
        state.Players[clientId] = score;
    }

    internal static QuestProgress Snapshot()
    {
        if (activeKind is not Objective kind || !IsActive(kind)) return null;
        var state = new QuestProgress
        {
            Kind = (QuestKind)kind,
            Players = new Dictionary<ulong, QuestPlayerScore>(scores)
        };
        try { SampleCore(active, state); }
        catch (Exception ex) { GameBridge.Error("Live quest sample", ex); }
        return state;
    }
}
