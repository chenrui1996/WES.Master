using Wes.Wcs.FourWay.Routing;
using Wes.Wcs.FourWay.Routing.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class RouteReservationTests
{
    [Fact]
    public async Task HoistRestartPreservesUnknownPortAndFencesOldWriter()
    {
        var harness = Harness.Create("FourWay");
        await using var scope = await TestScope.OpenAsync(harness);
        var writer = WriterId;
        var epoch = (await AcquireAsync(scope, harness)).Epoch!.Value;
        var trip = new HoistTrip("T", "leg", "car", "container", "lift", "L1", "L2", "A", "AP", "EP", "D", "sim", 1);
        async Task<RouteReservationResult> Apply(HoistEvent input)
        {
            await using var db = scope.Open();
            var owner = (RouteReservationOwner)harness.OpenOwner(db, scope.Config, ActorId, writer, scope.Clock);
            return await owner.ApplyHoistAsync(epoch, input);
        }
        var enqueue = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Enqueue, 0);
        Assert.Equal("Queued", (await Apply(enqueue)).Status);
        Assert.Equal(RouteReservationDecision.Replayed, (await Apply(enqueue)).Decision);
        Assert.Equal(RouteReservationDecision.Conflict, (await Apply(enqueue with { Trip = trip with { Vehicle = "other" } })).Decision);
        var issue = new HoistEvent(Guid.NewGuid(), trip, HoistAction.Issue, 1);
        Assert.Equal("InFlight", (await Apply(issue)).Status);

        scope.Clock.Advance(TimeSpan.FromSeconds(31));
        var query = new HoistEvent(Guid.NewGuid(), trip, HoistAction.QueryConfirmed, 3, issue.Id, trip.Ap);
        Assert.Equal("StaleWriter", (await Apply(query)).Failure);
        writer = "takeover";
        var lease = await AcquireAsync(scope, harness, writer);
        epoch = lease.Epoch!.Value;
        Assert.Equal("RecoveryRequired", lease.Decision);
        Assert.Equal("RecoveryRequired", (await Apply(new(Guid.NewGuid(), trip, HoistAction.Confirm, 2, issue.Id, trip.Ap))).Failure);
        Assert.Equal("Unknown", (await Apply(new(Guid.NewGuid(), trip, HoistAction.Lost, 2, issue.Id))).Status);
        Assert.Equal("Ready", (await Apply(query)).Status);
        await using var reopened = scope.Open();
        var reader = (RouteReservationOwner)harness.OpenOwner(reopened, scope.Config, ActorId, writer, scope.Clock);
        var view = Assert.Single(await reader.ReadHoistsAsync());
        Assert.Equal(HoistStage.HoistLift, view.Stage);
        Assert.Equal(4, view.Version);
        Assert.Equal("RecoveryRequired", (await Apply(new(Guid.NewGuid(), trip, HoistAction.Issue, 4))).Failure);
    }
}
