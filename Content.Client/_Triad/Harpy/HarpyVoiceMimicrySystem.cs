using Content.Shared._Triad.Harpy;

namespace Content.Client._Triad.Harpy;

public sealed class HarpyVoiceMimicrySystem : SharedHarpyVoiceMimicrySystem
{
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HarpyVoiceMimicryComponent, AfterAutoHandleStateEvent>(OnHandleState);
    }

    private void OnHandleState(Entity<HarpyVoiceMimicryComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateAllowedEmotes(ent);
    }
}
