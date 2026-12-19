using Content.Server.Atmos.EntitySystems;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Shared.NodeContainer;

namespace Content.Server._Triad.Drydock;

/// <summary>
/// Merges pipe-gas sidecars back into their nets as node groups rebuild, then removes the sidecar
/// once every recorded share has been restored.
///
/// <para>The sidecar's presence is the whole apply condition, which avoids assuming anything about
/// when rebuilds fire relative to load. Restored shares are removed individually so a later rebuild
/// cannot merge the same gas again.</para>
/// </summary>
public sealed partial class DrydockPipeGasRestoreSystem : EntitySystem
{
    [Dependency] private AtmosphereSystem _atmosphere = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DrydockPipeGasComponent, NodeGroupsRebuilt>(OnNodeGroupsRebuilt);
    }

    private void OnNodeGroupsRebuilt(Entity<DrydockPipeGasComponent> ent, ref NodeGroupsRebuilt args)
    {
        if (!TryComp<NodeContainerComponent>(ent, out var nodeContainer))
            return;

        var restored = new List<string>();
        foreach (var (name, share) in ent.Comp.Shares)
        {
            if (!nodeContainer.Nodes.TryGetValue(name, out var node)
                || node is not PipeNode { NodeGroup: not null } pipe)
            {
                continue;
            }

            _atmosphere.Merge(pipe.Air, share);
            restored.Add(name);
        }

        foreach (var name in restored)
            ent.Comp.Shares.Remove(name);

        if (ent.Comp.Shares.Count == 0)
            RemComp<DrydockPipeGasComponent>(ent);
    }
}
