using Content.Shared._Starfall.Particles;
using Content.Shared.Body.Components;
using Content.Shared.Body.Events; // Triad
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Gibbing;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Starfall.Particles;

/// <summary>
/// Reads the blood color of a gibbed entity and forwards it to nearby clients via
/// <see cref="GibMistParticleEvent"/> so they can tint the particle effect correctly.
/// This is the only server-side particle code that cannot be eliminated and it bothers me deeply.
/// <see cref="GibbingSystem.Gib"/> is server-side only and raises <see cref="BeingGibbedEvent"/>
/// at the exact moment of gibbing, so this is the only way to get the blood color.
/// <see cref="BeingGibbedEvent"/> will never fire on the client. We need the blood color at the exact
/// moment of gibbing, the entity is about to be deleted. From my knowledge, there is no clean way
/// to move this client-side without accepting red blood for everything.
/// If gibbing ever becomes predicted/shared, DELETE THIS IMMEDIATELY and move it to the client.
/// </summary>
/// TODO: KILL WHEN GIBBING IS PREDICTED/SHARED I BEG
public sealed class GibMistParticleSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        // Triad - BloodstreamComponent already subscribes to BeingGibbedEvent in SharedBloodstreamSystem, so use BodyComponent
        SubscribeLocalEvent<BodyComponent, BeingGibbedEvent>(OnBeingGibbed);
    }

    private void OnBeingGibbed(Entity<BodyComponent> ent, ref BeingGibbedEvent args)
    {
        if (!TryComp<BloodstreamComponent>(ent, out var bloodstream))
            return;

        var color = Color.Red;
        // Triad - no BloodReferenceSolution here; use the blood reagent prototype
        if (_proto.TryIndex(bloodstream.BloodReagent, out ReagentPrototype? reagentProto))
            color = reagentProto.SubstanceColor;

        RaiseNetworkEvent(new GibMistParticleEvent(_transform.GetMapCoordinates(ent), color), Filter.Pvs(ent.Owner));
    }
}
