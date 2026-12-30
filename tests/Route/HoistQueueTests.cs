using Wes.Wcs.FourWay.Routing;
using Xunit;

namespace Wes.Route.Tests;

public sealed class HoistQueueTests
{
    private static HoistTrip Trip(string id, string hoist = "H") => new(id, "leg" + id, "V" + id, "box" + id,
        hoist, "L1", "L2", "start" + id, "AP" + hoist, "EP" + hoist, "end" + id, "sim", 0);

    private static HoistEvent Event(HoistTrip trip, HoistAction action, int version, Guid? command = null, string? node = null) =>
        new(Guid.NewGuid(), trip, action, version, command, node);

    [Fact]
    public void ThreeStagesHoldPortsUntilExitAndRequireQueryAfterFailure()
    {
        var queue = new HoistQueue();
        var trip = Trip("1");
        var waiting = Trip("2", "B") with { Ap = trip.Ap };
        var independent = Trip("3", "C");
        var now = DateTimeOffset.UnixEpoch;
        foreach (var item in new[] { trip, waiting, independent })
            Assert.Null(queue.Apply(Event(item, HoistAction.Enqueue, 0), now));
        Assert.Equal("Queued", queue.Apply(Event(waiting, HoistAction.Issue, 1), now));
        var first = Event(trip, HoistAction.Issue, 1);
        Assert.Null(queue.Apply(first, now));
        Assert.Null(queue.Apply(Event(independent, HoistAction.Issue, 1), now));
        Assert.NotNull(queue.Apply(Event(trip, HoistAction.Cancel, 2), now));
        Assert.NotNull(queue.Apply(Event(trip with { Container = "wrong" }, HoistAction.Confirm, 2, first.Id, trip.Ap), now));
        Assert.NotNull(queue.Apply(Event(trip, HoistAction.Confirm, 2, first.Id, trip.Ep), now));
        var atAp = Event(trip, HoistAction.Confirm, 2, first.Id, trip.Ap);
        Assert.Null(queue.Apply(atAp, now));
        Assert.NotNull(queue.Apply(atAp, now));
        var lift = Event(trip, HoistAction.Issue, 3);
        Assert.Null(queue.Apply(lift, now));
        Assert.Null(queue.Apply(Event(trip, HoistAction.Lost, 4, lift.Id), now));
        Assert.NotNull(queue.Apply(Event(trip, HoistAction.Confirm, 5, lift.Id, trip.Ep), now));
        Assert.Equal("Queued", queue.Apply(Event(waiting, HoistAction.Issue, 1), now));
        Assert.Null(queue.Apply(Event(trip, HoistAction.QueryConfirmed, 5, lift.Id, trip.Ep), now));
        Assert.Equal("Queued", queue.Apply(Event(waiting, HoistAction.Issue, 1), now));
        var exit = Event(trip, HoistAction.Issue, 6);
        Assert.Null(queue.Apply(exit, now));
        Assert.Null(queue.Apply(Event(trip, HoistAction.Confirm, 7, exit.Id, trip.Destination), now));
        Assert.Equal(HoistStage.Completed, queue.Inspect(now).Single(t => t.Trip == trip).Stage);
        Assert.Null(queue.Apply(Event(waiting, HoistAction.Issue, 1), now));
    }

    [Fact]
    public void AgingUsesWholeMinutesAndAlarmStartsAtNineHundredSeconds()
    {
        var queue = new HoistQueue();
        var a = Trip("1");
        var b = Trip("2") with { Priority = 9 };
        var now = DateTimeOffset.UnixEpoch;
        Assert.NotNull(queue.Apply(Event(a with { DestinationLayer = a.SourceLayer }, HoistAction.Enqueue, 0), now));
        Assert.Null(queue.Apply(Event(a, HoistAction.Enqueue, 0), now));
        Assert.Null(queue.Apply(Event(b, HoistAction.Enqueue, 0), now.AddSeconds(10)));
        Assert.Equal(0, queue.Inspect(now.AddSeconds(59)).Single(x => x.Trip == a).EffectivePriority);
        Assert.Equal(1, queue.Inspect(now.AddSeconds(60)).Single(x => x.Trip == a).EffectivePriority);
        Assert.False(queue.Inspect(now.AddSeconds(899)).Single(x => x.Trip == a).Alarm);
        Assert.True(queue.Inspect(now.AddSeconds(900)).Single(x => x.Trip == a).Alarm);
        Assert.Equal("Queued", queue.Apply(Event(b, HoistAction.Issue, 1), now.AddSeconds(900)));
        Assert.Null(queue.Apply(Event(a, HoistAction.Issue, 1), now.AddSeconds(900)));
        Assert.Null(queue.Apply(Event(b, HoistAction.Cancel, 1), now.AddSeconds(900)));
    }
}
