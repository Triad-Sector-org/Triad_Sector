using Robust.Shared.Serialization;

namespace Content.Shared._Funkystation.Footprints;

/// <summary>
/// Funky - tells clients to redraw a footprint entity.
/// </summary>
[Serializable, NetSerializable]
public sealed class FootprintStateEvent : EntityEventArgs
{
    public NetEntity NetEntity;
    public FootprintStateEvent(NetEntity netEntity)
    {
        NetEntity = netEntity;
    }
}

/// <summary>
/// Funky - raised when a footprint is mopped. Turns it back into a puddle.
/// </summary>
public sealed class FootprintCleanEvent : EntityEventArgs
{
}
