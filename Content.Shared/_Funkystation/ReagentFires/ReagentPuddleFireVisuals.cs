using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Funkystation.ReagentFires
{
    /// <summary>
    /// Funky - appearance keys for burning puddle visuals.
    /// </summary>
    [Serializable, NetSerializable]
    public enum ReagentPuddleFireVisuals : byte
    {
        OnFire,
        FireState,
        FireColor
    }

    [RegisterComponent, NetworkedComponent]
    public sealed partial class ReagentPuddleFireEffectComponent : Component
    {
    }
}
