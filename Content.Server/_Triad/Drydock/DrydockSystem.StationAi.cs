using System.Threading.Tasks;
using Content.Shared.Silicons.StationAi;

namespace Content.Server._Triad.Drydock;

public sealed partial class DrydockSystem
{
    private async Task PurgeStationAiEntitiesSliced(DrydockStoreContext ctx, IDrydockSlice slice)
    {
        var minds = new List<EntityUid>();

        foreach (var uid in _fidelity.GridTreeList(ctx.GridUid))
        {
            if (!HasComp<StationAiHeldComponent>(uid))
                continue;

            minds.Add(uid);
        }

        await StoreSweep(ctx, slice, DrydockPhase.Gate, minds, uid =>
        {
            if (TerminatingOrDeleted(uid))
                return;

            Del(uid);
        });
    }
}
