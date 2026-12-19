using Content.Shared.Atmos;

namespace Content.Server._Triad.Drydock;

/// <summary>
/// A copying sidecar carrying each of an entity's pipe nodes' share of its net's gas across a store
/// and retrieve. A pipe net's air lives on the node-group object graph rather than on any entity,
/// so the serializer never sees it and a stored ship would come back with empty pipes.
///
/// <para>One network mixture is stored per node name and removed after that node is restored.
/// The component remains if a rebuild has not restored every recorded node yet.</para>
///
/// <para>Keyed by NODE name, not by entity: a pump, mixer or crystallizer has two or three nodes in
/// as many nets, and one mixture per entity leaks gas between them.</para>
/// </summary>
[RegisterComponent]
public sealed partial class DrydockPipeGasComponent : Component
{
    [DataField]
    public Dictionary<string, GasMixture> Shares = new();
}
