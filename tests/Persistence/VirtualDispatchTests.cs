using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Wes.Wcs.FourWay.Routing;
using Wes.Wcs.FourWay.Routing.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class RouteReservationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DurableVirtualDispatchFencesRetriesAndRequiresPositionAfterTimeout(bool takeover)
    {
        var harness = Harness.Create("FourWay");
        await using var scope = await TestScope.OpenAsync(harness);
        var epoch = (await AcquireAsync(scope, harness)).Epoch!.Value;
        var candidate = harness.BuildCandidate("MV1", FixtureNow);
        var definition = ((Topology)candidate.Topology).Definition;
        var map = Topology.Create(definition with
        {
            Edges = definition.Edges.Where(e => e.Id == "AB").ToImmutableArray(),
            Nodes = definition.Nodes.Select(n => n.Id == "B" ? n with { IsDevicePoint = true } : n).ToImmutableArray()
        });
        var points = new Dictionary<string, TrackPoint>
        {
            ["A"] = new(0, 0, 0),
            ["B"] = new(1, 0, 0),
            ["C"] = new(0, 1, 0),
            ["D"] = new(1, 1, 0)
        };
        var plan = DijkstraPlanner.Plan(map, ((RoutePlan)candidate.Plan).Input);
        var fleet = new VirtualFleet(map, map.Hash, points.ToImmutableDictionary(),
            new Dictionary<string, string> { [candidate.VehicleId] = "A" }, 100);
        Assert.Equal("Accepted", fleet.Submit([new(plan.Input)]));
        var move = fleet.Preview()!;
        var identity = new RouteOwnerIdentity(candidate.TaskId, candidate.LegId, candidate.VehicleId);
        RouteReservationOwner Open(DbContext db, string writer = "virtual-writer-1") =>
            (RouteReservationOwner)harness.OpenOwner(db, scope.Config, ActorId, writer, scope.Clock);
        async Task<RouteReservationResult> Reserve(int start)
        {
            await using var db = scope.Open();
            var windows = plan.Resources.Select(r => new ReservationWindow(r.Index,
                FixtureNow.AddSeconds(start), FixtureNow.AddSeconds(start + 10))).ToImmutableArray();
            return await Open(db).ReserveNextAsync(fleet, move, Guid.NewGuid(), Guid.NewGuid(), epoch, identity.LegId, windows);
        }

        var token = (await Reserve(5)).TokenId!.Value;
        var command = Guid.NewGuid();
        await using (var db = scope.Open())
            Assert.Equal("OutsideDispatchWindow", (await Open(db).DispatchAsync(command, epoch, token, identity, fleet, move)).Failure);
        scope.Clock.Advance(TimeSpan.FromSeconds(5));
        await using (var db = scope.Open(new ThrowAfterSaveInterceptor()))
            await Assert.ThrowsAsync<InjectedAfterSaveException>(() => Open(db).DispatchAsync(command, epoch, token, identity, fleet, move));
        await using (var db = scope.Open())
        {
            var owner = Open(db);
            Assert.Null(await owner.ReadDispatchAsync(token));
            Assert.Equal("StaleWriter", (await owner.DispatchAsync(command, epoch + 1, token, identity, fleet, move)).Failure);
            Assert.Equal("ProposalChanged", (await owner.DispatchAsync(command, epoch, token, identity, fleet, move with { From = "D" })).Failure);
            Assert.Equal("Issued", (await owner.DispatchAsync(command, epoch, token, identity, fleet, move)).Status);
            Assert.Equal(RouteReservationDecision.Replayed, (await owner.DispatchAsync(command, epoch, token, identity, fleet, move)).Decision);
            Assert.Equal("AlreadyDispatched", (await owner.DispatchAsync(Guid.NewGuid(), epoch, token, identity, fleet, move)).Failure);
            Assert.Equal(RouteReservationDecision.Rejected, (await owner.ReleaseAsync(Guid.NewGuid(), epoch, token, identity)).Decision);
        }
        Assert.Equal("ResourceConflict", (await Reserve(20)).Failure);
        var writer = WriterId;
        async Task<RouteReservationResult> Feedback(Guid id, VirtualFeedback feedback)
        {
            await using var db = scope.Open();
            return await Open(db, writer).RecordFeedbackAsync(id, epoch, feedback);
        }

        var ack = new VirtualFeedback(token, command, identity, map.Hash, "fixture-source", 1, 2, FeedbackKind.Accepted, "A");
        await using (var otherDb = scope.Open())
        {
            var other = new HoistTrip("cross", "other-leg", "other-car", "other-box", "lift2", definition.LayerId,
                "upper", "A", "B", "upper-port", "dest", "fixture-source", 0);
            var otherOwner = Open(otherDb);
            Assert.Equal("Queued", (await otherOwner.ApplyHoistAsync(epoch,
                new(Guid.NewGuid(), other, HoistAction.Enqueue, 0))).Status);
            Assert.Equal("RouteOccupied", (await otherOwner.ApplyHoistAsync(epoch,
                new(Guid.NewGuid(), other, HoistAction.Issue, 1))).Failure);
            Assert.Equal("Cancelled", (await otherOwner.ApplyHoistAsync(epoch,
                new(Guid.NewGuid(), other, HoistAction.Cancel, 1))).Status);
        }
        var operation = Guid.NewGuid();
        Assert.Equal("Accepted", (await Feedback(operation, ack)).Status);
        Assert.Equal(RouteReservationDecision.Replayed, (await Feedback(operation, ack)).Decision);
        Assert.Equal(RouteReservationDecision.Conflict, (await Feedback(operation, ack with { Node = "B" })).Decision);
        Assert.Equal(RouteReservationDecision.Rejected, (await Feedback(Guid.NewGuid(), ack)).Decision);
        var timeout = ack with { Version = 2, Sequence = 3, Kind = FeedbackKind.Timeout };
        Assert.Equal("Unknown", (await Feedback(Guid.NewGuid(), timeout)).Status);
        var position = ack with { Version = 3, Sequence = 4, Kind = FeedbackKind.Position, Node = "B" };
        var rejectedId = Guid.NewGuid();
        Assert.Equal(RouteReservationDecision.Rejected, (await Feedback(rejectedId, position)).Decision);
        Assert.Equal(RouteReservationDecision.Replayed, (await Feedback(rejectedId, position)).Decision);
        await using (var quarantine = (RouteReservationDbContext)scope.Open())
        {
            Assert.True(await quarantine.Audits.AnyAsync(a => a.Action == "VirtualQuarantine" && a.OperationId == rejectedId));
            Assert.Equal(3, (await Open(quarantine).ReadDispatchAsync(token))!.Version);
        }
        var query = position with { Kind = FeedbackKind.QueryPosition };
        foreach (var wrong in new[] { query with { Node = "D" }, query with { Source = "other" },
            query with { CommandId = Guid.NewGuid() }, query with { MapHash = "other" }, query with { Sequence = 2 },
            query with { Owner = identity with { LegId = "wrong" } } })
            Assert.Equal(RouteReservationDecision.Rejected, (await Feedback(Guid.NewGuid(), wrong)).Decision);

        if (takeover)
        {
            scope.Clock.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal("StaleWriter", (await Feedback(Guid.NewGuid(), query)).Failure);
            writer = "writer-next";
            var next = await AcquireAsync(scope, harness, writer);
            Assert.Equal("RecoveryRequired", next.Decision);
            epoch = next.Epoch!.Value;
        }
        Assert.Equal("ArrivedHeld", (await Feedback(Guid.NewGuid(), query)).Status);
        await using var reopened = scope.Open();
        var recovered = await Open(reopened, writer).ReadDispatchAsync(token);
        Assert.Equal(4, recovered!.Version);
        Assert.Equal("B", recovered.Node);
        Assert.Equal(command, recovered.CommandId);
        Assert.Equal("InTransit", Assert.Single((await ReadState(scope, harness)).Statuses));
        if (takeover) return;

        var trip = new HoistTrip("hoist1", identity.LegId, identity.VehicleId, "box", "lift", definition.LayerId,
            "other-layer", "A", "B", "EP", "destination", "fixture-source", 3, token);
        var bridge = Open(reopened);
        var add = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Enqueue, 0);
        Assert.Equal("ApproachMismatch", (await bridge.ApplyHoistAsync(epoch,
            add with { Trip = trip with { LegId = "wrong" } })).Failure);
        Assert.Equal("Queued", (await bridge.ApplyHoistAsync(epoch, add)).Status);
        Assert.Equal("Ready", (await bridge.ApplyHoistAsync(epoch, new(Guid.NewGuid(), trip, HoistAction.Attach, 1))).Status);
        var lift = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Issue, 2);
        Assert.Equal("InFlight", (await bridge.ApplyHoistAsync(epoch, lift)).Status);
        var arrived = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Confirm, 3, lift.Id, trip.Ep);
        Assert.Equal("HoistEvidenceMismatch", (await bridge.ApplyHoistAsync(epoch, arrived with { Node = "wrong" })).Failure);
        await using (var failing = scope.Open(new ThrowAfterSaveInterceptor()))
            await Assert.ThrowsAsync<InjectedAfterSaveException>(() => Open(failing).ApplyHoistAsync(epoch, arrived));
        Assert.Equal("InTransit", Assert.Single((await ReadState(scope, harness)).Statuses));
        Assert.Equal("Ready", (await bridge.ApplyHoistAsync(epoch, arrived)).Status);
        Assert.Equal("Released", Assert.Single((await ReadState(scope, harness)).Statuses));
        Assert.Equal(RouteReservationDecision.Replayed, (await bridge.ApplyHoistAsync(epoch, arrived)).Decision);
        Assert.Equal("Transferred", (await bridge.ReadDispatchAsync(token))!.Status);
        Assert.Equal("HoistOccupied", (await Reserve(20)).Failure);
        var exit = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Issue, 4);
        Assert.Equal("InFlight", (await bridge.ApplyHoistAsync(epoch, exit)).Status);
        Assert.Equal("Completed", (await bridge.ApplyHoistAsync(epoch,
            new(Guid.NewGuid(), trip, HoistAction.Confirm, 5, exit.Id, trip.Destination))).Status);
    }
}
