using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;

namespace Content.Shared._Starfall.Particles.Effects;

/// <summary>
/// An entity effect that spawns a particle effect on the target entity.
/// This only activates on the client.
/// </summary>
/// <remarks>
/// Add this to any <c>EntityEffect[]</c> list (melee weapon effects, trigger effects,
/// chemical reaction effects, etc.) instead of adding a dedicated
/// <c>ParticleOn*Component</c> for every single event type.
/// Triad - ported to the older EntityEffect API: raises <see cref="SpawnParticleEffectEvent"/> which the client handles.
/// </remarks>
public sealed partial class SpawnParticleEffect : EntityEffect
{
    /// <summary>
    /// The particle effect prototype to spawn
    /// </summary>
    [DataField("effect", required: true)]
    public ProtoId<ParticleEffectPrototype> ParticleEffect;

    /// <summary>
    /// Optional color override.
    /// </summary>
    [DataField]
    public Color? ColorOverride;

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
        => null; // this doesnt need a guidebook entry

    public override void Effect(EntityEffectBaseArgs args)
    {
        var ev = new SpawnParticleEffectEvent(ParticleEffect, ColorOverride);
        args.EntityManager.EventBus.RaiseLocalEvent(args.TargetEntity, ref ev);
    }
}

/// <summary>
/// Raised on an entity when a <see cref="SpawnParticleEffect"/> runs on it.
/// </summary>
[ByRefEvent]
public record struct SpawnParticleEffectEvent(ProtoId<ParticleEffectPrototype> Effect, Color? ColorOverride);
