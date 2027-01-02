using Content.Shared._Funkystation.WallStains.Components;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;

namespace Content.Shared._Funkystation.WallStains;

// Triad - ported to the older EntityEffect API
/// <summary>
/// Funky - reagent effect that cleans the wall stains it touches.
/// </summary>
public sealed partial class CleanWallStainReaction : EntityEffect
{
    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
        => null;

    public override void Effect(EntityEffectBaseArgs args)
    {
        var entMan = args.EntityManager;
        var target = args.TargetEntity;

        if (!entMan.HasComponent<StainedWallComponent>(target))
            return;

        entMan.EventBus.RaiseLocalEvent(target, new CleanWallStainsEvent(transformToWater: true));
    }
}
