using System.Collections.Immutable;
using Wes.Wcs.FourWay.Routing;
using Wes.Wcs.FourWay.Routing.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class RouteReservationTests
{
    [Fact]
    public async Task FleetProposalUsesLockedAuthorityWithoutAdvancingVirtualMotion()
    {
        var harness = Harness.Create("FourWay");
        await using var scope = await TestScope.OpenAsync(harness);
        var lease = await AcquireAsync(scope, harness);
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var draft = ((Topology)candidate.Topology).Definition;
        var map = Topology.Create(draft with { Edges = draft.Edges.Where(e => e.Id is "AB" or "BA").ToImmutableArray() });
        var points = new Dictionary<string, TrackPoint>
        {
            ["A"] = new(0, 0, 0),
            ["B"] = new(1, 0, 0),
            ["C"] = new(0, 1, 0),
            ["D"] = new(1, 1, 0)
        };
        var input = ((RoutePlan)candidate.Plan).Input;
        var fleet = new VirtualFleet(map, map.Hash, points.ToImmutableDictionary(),
            new Dictionary<string, string> { [candidate.VehicleId] = "A" }, 100);
        Assert.Equal("Accepted", fleet.Submit([new(input)]));
        var preview = Assert.IsType<FleetMove>(fleet.Preview());
        var windows = fleet.PreviewReservation()!.Resources.Select(r =>
            new ReservationWindow(r.Index, FixtureNow.AddSeconds(10), FixtureNow.AddSeconds(20))).ToImmutableArray();
        async Task<RouteReservationResult> Reserve(FleetMove proposal, long epoch, Guid request)
        {
            await using var database = scope.Open();
            var owner = (RouteReservationOwner)harness.OpenOwner(database, scope.Config, ActorId, WriterId, scope.Clock);
            return await owner.ReserveNextAsync(fleet, proposal, Guid.NewGuid(), request, epoch, candidate.LegId, windows);
        }

        var epoch = lease.Epoch!.Value;
        var request = Guid.NewGuid();
        Assert.Equal("ProposalChanged", (await Reserve(preview with { Id = 42 }, epoch, request)).Failure);
        Assert.Equal("StaleWriter", (await Reserve(preview, epoch + 1, request)).Failure);
        var grant = await Reserve(preview, epoch, request);
        Assert.Equal(RouteReservationDecision.Granted, grant.Decision);
        var replay = await Reserve(preview, epoch, request);
        Assert.Equal(RouteReservationDecision.Replayed, replay.Decision);
        Assert.Equal(grant.TokenId, replay.TokenId);
        Assert.Equal("ResourceConflict", (await Reserve(preview, epoch, Guid.NewGuid())).Failure);
        Assert.Single((await ReadState(scope, harness)).Statuses);
        Assert.Empty(fleet.Prefix(candidate.VehicleId));
        Assert.Equal(preview, fleet.Next());
        Assert.Equal("ProposalChanged", (await Reserve(preview, epoch, Guid.NewGuid())).Failure);
    }
}
