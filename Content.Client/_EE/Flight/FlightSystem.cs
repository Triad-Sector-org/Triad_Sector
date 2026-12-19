using Robust.Client.GameObjects;
using Content.Shared._EE.Flight;
using Content.Shared.Gravity;
using Content.Client._EE.Flight.Components;

namespace Content.Client._EE.Flight;

public sealed class FlightSystem : SharedFlightSystem
{
    [Dependency] private SharedFloatingVisualizerSystem _floating = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FlightComponent, AfterAutoHandleStateEvent>(OnAfterState);
    }

    private void OnAfterState(Entity<FlightComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _floating.RefreshFloat(ent);

        if (!ent.Comp.IsCurrentlyFlying || !ent.Comp.IsAnimated || ent.Comp.AnimationKey == "default")
        {
            RemComp<FlightVisualsComponent>(ent);
            return;
        }

        if (HasComp<FlightVisualsComponent>(ent) || !TryComp<SpriteComponent>(ent, out var sprite))
            return;

        int? targetLayer = null;
        if (ent.Comp.IsLayerAnimated && ent.Comp.Layer is not null)
        {
            targetLayer = GetAnimatedLayer(ent, ent.Comp.Layer, sprite);
            if (targetLayer == null)
                return;
        }

        AddComp(ent, new FlightVisualsComponent
        {
            AnimateLayer = ent.Comp.IsLayerAnimated,
            AnimationKey = ent.Comp.AnimationKey,
            Multiplier = ent.Comp.ShaderMultiplier,
            Offset = ent.Comp.ShaderOffset,
            Speed = ent.Comp.ShaderSpeed,
            TargetLayer = targetLayer,
        });
    }

    public int? GetAnimatedLayer(EntityUid uid, string targetLayer, SpriteComponent? sprite = null)
    {
        if (!Resolve(uid, ref sprite))
            return null;

        var index = 0;
        foreach (var layer in sprite.AllLayers)
        {
            if (layer.Rsi?.Path.ToString() == targetLayer)
                return index;
            index++;
        }
        return null;
    }
}
