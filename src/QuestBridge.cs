using HarmonyLib;
using UnityEngine;

namespace BrigadeDps;

[HarmonyPatch]
internal static partial class QuestBridge
{
    private static IAmObjective active;
    private static Objective? activeKind;
    private static readonly Dictionary<ulong, QuestPlayerScore> scores = new();
    private static QuestProgress finished;
    private static double finishedUntil;
    private static nint finishedObjective;

    internal static void Reset()
    {
        finished = null;
        finishedObjective = 0;
        finishedUntil = 0;
        ClearActive();
    }

    private static void ClearActive()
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
            var configuration = objective.GetConfiguration();
            if (configuration == null || !QuestProgress.Supports((QuestKind)configuration.Objective)) return;
            Reset();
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
            FinishActive();
    }

    internal static void FinishActive()
    {
        if (activeKind is not Objective kind || !IsActive(kind)) return;
        double now = Time.unscaledTimeAsDouble;
        finishedUntil = now + QuestProgress.HoldSeconds;
        finishedObjective = active.Pointer;
        finished = Capture(kind, finalSample: true);
        finished.Completed = true;
        finished.EndedAt = now;
        ClearActive();
    }

    private static bool IsActive(Objective kind) =>
        activeKind == kind && active != null && !active.WasCollected;

    private static void Add(Objective kind, ulong player, double amount, bool error = false)
    {
        if (IsActive(kind)) RecordScore(scores, player, amount, error);
    }

    private static void RecordScore(Dictionary<ulong, QuestPlayerScore> target, ulong player, double amount, bool error = false)
    {
        if (!error && (!double.IsFinite(amount) || amount <= 0)) return;
        target.TryGetValue(player, out var score);
        if (error) score.Errors++;
        else score.Value += amount;
        target[player] = score;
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
        if (activeKind is Objective kind && IsActive(kind)) return Capture(kind, finalSample: false);
        if (finished == null) return null;
        double now = Time.unscaledTimeAsDouble;
        if (now >= finishedUntil)
        {
            finished = null;
            finishedObjective = 0;
            return null;
        }
        finished.RemainingSeconds = Math.Min(QuestProgress.HoldSeconds, finishedUntil - now);
        finished.SetLocalDeadline(now);
        return finished;
    }

    private static QuestProgress Capture(Objective kind, bool finalSample)
    {
        var state = new QuestProgress
        {
            Kind = (QuestKind)kind,
            Players = new Dictionary<ulong, QuestPlayerScore>(scores)
        };
        try { SampleCore(active, state, finalSample); }
        catch (Exception ex) { GameBridge.Error("Live quest sample", ex); }
        return state;
    }
}
