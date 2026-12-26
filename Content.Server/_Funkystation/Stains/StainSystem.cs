using Content.Shared._Funkystation.Stains.Components;
using Content.Shared._Funkystation.Stains.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Tag;

namespace Content.Server._Funkystation.Stains;

/// <summary>
/// Funky - tags stained clothing so DNA scanners can read the stain.
/// </summary>
public sealed class StainSystem : SharedStainSystem
{
    [Dependency] private TagSystem _tag = null!;

    protected override void OnStained(Entity<StainableComponent> ent, Entity<SolutionComponent> solution)
    {
        base.OnStained(ent, solution);

        _tag.AddTag(ent.Owner, "DNASolutionScannable");
    }
}
