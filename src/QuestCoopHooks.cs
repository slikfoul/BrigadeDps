using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace BrigadeDps;

internal static partial class QuestBridge
{
    private sealed class HerdTrip
    {
        internal readonly Dictionary<ulong, float> Pressure = new();
        internal readonly Dictionary<ulong, double> Progress = new();
        internal float Distance, NextSample;
        internal bool Sampled, Delivered;
    }

    private static readonly Dictionary<ulong, HerdTrip> herdTrips = new();
    [ThreadStatic] private static ulong? orderSender;

    static partial void ResetCoop()
    {
        herdTrips.Clear();
        orderSender = null;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(HerdingTarget), nameof(HerdingTarget.Update))]
    private static void SampleHerding(HerdingTarget __instance)
    {
        if (!IsActive(Objective.Herding) || !__instance.IsServer || !__instance.IsSpawned ||
            __instance.IsInZone || __instance.isDespawning || __instance.playerManager == null) return;
        try { UpdateHerdTrip(__instance); }
        catch (Exception ex) { GameBridge.Error("Herding movement", ex); }
    }

    private static void UpdateHerdTrip(HerdingTarget target)
    {
        ulong id = target.NetworkObjectId;
        if (!herdTrips.TryGetValue(id, out var trip)) herdTrips.Add(id, trip = new HerdTrip());
        float now = Time.time;
        if (trip.Delivered || now < trip.NextSample) return;
        trip.NextSample = now + .1f;
        Vector3 position = target.transform.position;
        Vector3 inward = Horizontal(target.zonePosition - position);
        float distance = inward.magnitude;
        RecordHerdTravel(trip, distance);
        trip.Pressure.Clear();
        if (distance < .001f || target.currentState == null) return;
        inward /= distance;

        var state = target.currentState;
        var following = state.TryCast<HerdingTargetFollowState>();
        var leader = following != null && !following.CannotFollowTarget() ? following.followTarget : null;
        bool fleeing = state.TryCast<HerdingTargetRunningState>() != null;
        // The native physical push is enabled for the variant that follows herders.
        bool canPush = target.WillFollowHerders && target.agent != null &&
            target.agent.isActiveAndEnabled && target.agent.isOnNavMesh;
        var players = target.playerManager.AlivePlayers;
        if (players == null) return;
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (player == null) continue;
            var body = player.transform;
            var towardPlayer = Horizontal(body.position - position).normalized;
            float pressure = canPush ? Vector3.Dot(target.GetPushVectorFromPlayer(player), inward) : 0f;
            if (leader != null && leader == body)
                pressure = Mathf.Max(pressure, Vector3.Dot(towardPlayer, inward));
            else if (fleeing && target._AreHerdersWithinRange_b__66_0(player))
                pressure = Mathf.Max(pressure, Vector3.Dot(-towardPlayer, inward));
            if (pressure > 0) trip.Pressure[player.OwnerClientId] = pressure;
        }
    }

    private static Vector3 Horizontal(Vector3 value) => new(value.x, 0, value.z);

    private static void RecordHerdTravel(HerdTrip trip, float distance)
    {
        float gain = trip.Distance - distance;
        if (trip.Sampled && gain > 0 && trip.Pressure.Count > 0)
        {
            float total = 0;
            foreach (float weight in trip.Pressure.Values) total += weight;
            foreach (var (player, weight) in trip.Pressure)
                trip.Progress[player] = trip.Progress.GetValueOrDefault(player) + gain * weight / total;
        }
        trip.Sampled = true;
        trip.Distance = distance;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(HerdingTarget), nameof(HerdingTarget.SetInZoneRpc))]
    private static void HerdEnteredPen(HerdingTarget __instance)
    {
        if (!IsActive(Objective.Herding) || !__instance.IsServer || !__instance.IsSpawned ||
            !herdTrips.TryGetValue(__instance.NetworkObjectId, out var trip) || trip.Delivered) return;
        try
        {
            var pen = active.TryCast<HerdingObjectiveManager>();
            // The game records the first qualifying collider before sending this RPC.
            if (pen?.currentHerdingTargetsInZone?.ContainsKey(__instance) != true) return;
            trip.Delivered = true;
            RecordHerdTravel(trip, Horizontal(__instance.zonePosition - __instance.transform.position).magnitude);
            ulong bestPlayer = ulong.MaxValue;
            double bestScore = 0;
            foreach (var (player, score) in trip.Progress)
            {
                if (score > bestScore || (score == bestScore && player < bestPlayer))
                    (bestPlayer, bestScore) = (player, score);
            }
            if (bestScore > 0) Add(Objective.Herding, bestPlayer, 1);
        }
        catch (Exception ex) { GameBridge.Error("Herding delivery", ex); }
    }

    // This is the generated receiver of OrderObjectiveInteractable.SendEventRpc.
    // Its event runs StartCoroutine, whose first MoveNext checks the pillar before yielding.
    [HarmonyPrefix, HarmonyPatch(typeof(OrderObjectiveInteractable), nameof(OrderObjectiveInteractable.__rpc_handler_3590276047))]
    private static void EnterOrderRpc(NetworkBehaviour target, __RpcParams rpcParams, out ulong? __state)
    {
        __state = orderSender;
        orderSender = target.IsServer && IsActive(Objective.Order) ? rpcParams.Ext.Receive.SenderClientId : null;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(OrderObjectiveInteractable), nameof(OrderObjectiveInteractable.__rpc_handler_3590276047))]
    private static void LeaveOrderRpc(ulong? __state) => orderSender = __state;

    [HarmonyPostfix, HarmonyPatch(typeof(RandomOrderDeterminer), nameof(RandomOrderDeterminer.TryOrderCheck))]
    private static void RandomOrderChecked(RandomOrderDeterminer __instance, OrderResult __result) =>
        RecordOrderResult(__instance.Pointer, __result);

    [HarmonyPostfix, HarmonyPatch(typeof(SimonSaysOrderDeterminer), nameof(SimonSaysOrderDeterminer.TryOrderCheck))]
    private static void SimonOrderChecked(SimonSaysOrderDeterminer __instance, OrderResult __result) =>
        RecordOrderResult(__instance.Pointer, __result);

    private static void RecordOrderResult(IntPtr determiner, OrderResult result)
    {
        if (!orderSender.HasValue || result == OrderResult.Duplicate || !IsActive(Objective.Order)) return;
        try
        {
            var quest = active.TryCast<OrderObjective>();
            if (quest?.currentOrderDeterminer?.Pointer == determiner)
                Add(Objective.Order, orderSender.Value, 1, result == OrderResult.Unsuccessful);
        }
        catch (Exception ex) { GameBridge.Error("Brazier activation", ex); }
    }
}
