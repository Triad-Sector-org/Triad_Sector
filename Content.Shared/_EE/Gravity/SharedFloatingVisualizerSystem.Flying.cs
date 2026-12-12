namespace Content.Shared.Gravity;

public abstract partial class SharedFloatingVisualizerSystem
{
    public void RefreshFloat(EntityUid uid)
    {
        if (TryComp<FloatingVisualsComponent>(uid, out var floating) && CanFloat(uid, floating))
            FloatAnimation(uid, floating.Offset, floating.AnimationKey, floating.AnimationTime);
    }
}
