using Robust.Shared.Serialization;
using Content.Shared.DoAfter;

namespace Content.Shared._EE.Flight.Events;

[Serializable, NetSerializable]
public sealed partial class FlightDoAfterEvent : SimpleDoAfterEvent;
