// SPDX-FileCopyrightText: 2026 Triad Sector contributors
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Fluids.EntitySystems;
using Content.Shared._Funkystation.WallStains.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Triad.WallStains;

/// <summary>
/// Splashing liquid next to a wall must move part of it onto the wall, not leave a full puddle and a copy on the
/// wall on top of it.
/// </summary>
public sealed class WallStainTest : InteractionTest
{
    private const string Wall = "WallSolid";

    private FixedPoint2 StainVolume(EntityUid wall)
    {
        var sol = SEntMan.System<SharedSolutionContainerSystem>();
        var total = FixedPoint2.Zero;
        var children = SEntMan.GetComponent<TransformComponent>(wall).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (SEntMan.TryGetComponent<WallStainComponent>(child, out var stain)
                && sol.TryGetSolution(child, stain.SolutionName, out _, out var solution))
                total += solution.Volume;
        }
        return total;
    }

    private FixedPoint2 PuddleVolume()
    {
        var sol = SEntMan.System<SharedSolutionContainerSystem>();
        var total = FixedPoint2.Zero;
        var query = SEntMan.EntityQueryEnumerator<PuddleComponent>();
        while (query.MoveNext(out var uid, out var puddle))
        {
            if (sol.TryGetSolution(uid, puddle.SolutionName, out _, out var solution))
                total += solution.Volume;
        }
        return total;
    }

    [Test]
    public async Task SplashConservesVolume()
    {
        await SpawnTarget(Wall);

        var spilled = FixedPoint2.New(20);
        await Server.WaitPost(() =>
        {
            // Grid-relative, as in game: the stain code finds walls through the grid the coordinates are on.
            var coords = Transform.WithEntityId(SEntMan.GetCoordinates(PlayerCoords), MapData.Grid.Owner);
            SEntMan.System<PuddleSystem>().TrySplashSpillAt(SPlayer, coords,
                new Solution("Blood", spilled), out _, sound: false);
        });
        await RunTicks(1);

        var onWall = StainVolume(STarget!.Value);
        var onFloor = PuddleVolume();
        Assert.That(onWall, Is.GreaterThan(FixedPoint2.Zero), "The wall next to the splash should get stained");
        Assert.That(onWall + onFloor, Is.EqualTo(spilled),
            $"Splashing {spilled}u put {onWall}u on the wall and {onFloor}u on the floor");
    }
}
