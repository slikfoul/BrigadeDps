using HarmonyLib;
using UnityEngine;

namespace BrigadeDps;

internal static partial class QuestBridge
{
    private static readonly Dictionary<int, (ParticleSystem Emitter, Color Original)> tintedCleaners = new();

    [HarmonyPatch(typeof(Explosion), nameof(Explosion.Explode)), HarmonyPrefix]
    private static void ColorSludgeExplosion(Explosion __instance, DamageInfo __0)
    {
        if (!IsActive(Objective.Clean)) return;

        try
        {
            var emitter = __instance.cleanerParticle?.emitter;
            if (emitter == null) return;
            int id = emitter.GetInstanceID();
            var main = emitter.main;
            var spell = __0?.TryCast<PlayerSpellDamageInfo>();
            var player = spell == null ? null : active.TryCast<CleanObjectiveManager>()
                ?.gameplayPlayerManager?.GetClientIdentity(spell.OwnerClientId);

            if (player == null)
            {
                if (tintedCleaners.TryGetValue(id, out var previous) && previous.Emitter == emitter)
                    main.startColor = previous.Original;
                tintedCleaners.Remove(id);
                return;
            }

            if (!tintedCleaners.TryGetValue(id, out var tint) || tint.Emitter != emitter)
            {
                var gradient = main.startColor;
                if (gradient.mode != ParticleSystemGradientMode.Color) return;
                tint = (emitter, gradient.color);
                tintedCleaners[id] = tint;
            }

            // This emitter paints the same cleaning mask as the player's trail.
            // Leave the color in place for the burst to emit, then restore it on reuse or quest end.
            var color = player.PlayerColor;
            color.a = tint.Original.a;
            main.startColor = color;
        }
        catch (Exception ex) { GameBridge.Error("Sludge explosion attribution", ex); }
    }

    private static void RestoreSludgeExplosionColors()
    {
        foreach (var (emitter, original) in tintedCleaners.Values)
        {
            if (emitter == null) continue;
            try
            {
                var main = emitter.main;
                main.startColor = original;
            }
            catch (Exception ex) { GameBridge.Error("Restore sludge cleaner color", ex); }
        }
        tintedCleaners.Clear();
    }
}
