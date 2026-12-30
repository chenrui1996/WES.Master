using System.Collections.Immutable;
using Wes.Wcs.FourWay.Routing;
using Xunit;

namespace Wes.Route.Tests;

public sealed partial class FleetTests
{
    private static readonly ImmutableDictionary<string, TrackPoint> Points =
        new Dictionary<string, TrackPoint>
        {
            ["A"] = new(-2, 0, 0),
            ["B"] = new(2, 0, 0),
            ["C"] = new(0, -2, 0),
            ["D"] = new(0, 2, 0)
        }.ToImmutableDictionary();

    private static Topology Map(bool parallel = false, bool lift = false)
    {
        var draft = RouteFixtures.G1();
        string[] ids = ["A", "B", "C", "D", "X", "Y"];
        return Topology.Create(draft with
        {
            Nodes = draft.Nodes.Select(n => n with { ResourceIds = [n.Id] }).ToImmutableArray(),
            Edges = [RouteFixtures.Edge("AB", "A", "B") with { ResourceIds = ["X"], Direction = lift ? TravelDirection.Lift : TravelDirection.Forward },
                RouteFixtures.Edge("BA", "B", "A") with { ResourceIds = ["X"] },
                RouteFixtures.Edge("CD", "C", "D") with { ResourceIds = [parallel ? "Y" : "X"] }],
            Resources = ids.Select(id => new RouteResource(id, id is "X" or "Y" ? ResourceKind.Corridor : ResourceKind.Node, 1, ["p" + id])).ToImmutableArray(),
            PhysicalDomains = ids.Select(id => new PhysicalDomain("p" + id, 1, false, "g", "fixture")).ToImmutableArray()
        });
    }

    private static FleetGoal Goal(string car, string from, string to, int priority = 0)
    {
        var r = DijkstraTests.Request(from, to);
        return new(r with { TaskId = car + to, Vehicle = r.Vehicle with { VehicleId = car } }, priority);
    }

    private static VirtualFleet Create(bool parallel = false, bool lift = false, int budget = 100, string second = "C")
    {
        var map = Map(parallel, lift);
        var points = parallel ? Points.SetItem("C", new(-2, 2, 0)).SetItem("D", new(2, 2, 0)) : Points;
        return new(map, map.Hash, points, new Dictionary<string, string> { ["u"] = "A", ["v"] = second }, budget);
    }

    [Fact]
    public void CrossingRetainsProtectionUntilMatchingPositionAndSurvivesRestart()
    {
        var fleet = Create();
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B"), Goal("v", "C", "D", 5)]));
        var move = Assert.IsType<FleetMove>(fleet.Next());
        Assert.Equal("v", move.Vehicle);
        Assert.Null(fleet.Next());
        Assert.Equal("v", Assert.Single(fleet.Inspect().Single(c => c.Vehicle == "u").BlockingVehicles));
        Assert.False(fleet.Observe(move, "C", 11));
        Assert.True(fleet.MarkUnknown(move));
        var restored = Create();
        restored.Replay(fleet.History);
        Assert.Equal(move, restored.Pending("v"));
        Assert.Null(restored.Next());
        Assert.False(restored.Observe(move with { Vehicle = "u" }, "D", 12));
        Assert.True(restored.Observe(move, "D", 12));
        Assert.False(restored.Observe(move, "D", 13));
        Assert.Equal("u", restored.Next()!.Vehicle);
    }

    [Fact]
    public void ConcurrentMovesAndPinnedPrefix()
    {
        var fleet = Create(parallel: true);
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B"), Goal("v", "C", "D")]));
        var first = fleet.Next()!;
        Assert.False(fleet.Cancel(first.Vehicle));
        Assert.Equal("Pending", fleet.Submit([Goal("u", "A", "B")]));
        Assert.Equal("v", fleet.Next()!.Vehicle);
        Assert.Null(fleet.Next());
    }

    [Fact]
    public void AtomicBatchRejectsSwapAndSearchExhaustion()
    {
        var fleet = Create(second: "B");
        Assert.Equal("NoSequence", fleet.Submit([Goal("u", "A", "B"), Goal("v", "B", "A")]));
        Assert.Null(fleet.Next());
        Assert.Equal("Budget", Create(budget: 1).Submit([Goal("u", "A", "B")]));
    }

    [Fact]
    public void ServiceAndPositionAreIndependent()
    {
        var fleet = Create(lift: true);
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B")]));
        var move = fleet.Next()!;
        Assert.True(move.Service);
        Assert.False(fleet.Observe(move, "B", 11));
        Assert.False(fleet.CompleteService(move with { Id = 99 }));
        Assert.True(fleet.CompleteService(move));
        Assert.NotNull(fleet.Pending("u"));
        Assert.True(fleet.Observe(move, "B", 12));
        Assert.Equal("B", fleet.Position("u"));
    }

    [Fact]
    public void ExternalOwnershipCancellationAndInvalidReplan()
    {
        var fleet = Create();
        Assert.True(fleet.Hold("pX", "lift1"));
        Assert.Equal("NoSequence", fleet.Submit([Goal("u", "A", "B")]));
        Assert.False(fleet.Release("pX", "other"));
        Assert.True(fleet.Release("pX", "lift1"));
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B")]));
        Assert.Equal("InvalidPlan", fleet.Submit([Goal("u", "B", "A")]));
        Assert.True(fleet.Cancel("u"));
        Assert.Null(fleet.Next());
    }

    [Fact]
    public void HistoryRoundTripsAndRejectsTamperedMoveAtomically()
    {
        var fleet = Create();
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B")]));
        var move = fleet.Next()!;
        var json = System.Text.Json.JsonSerializer.Serialize(fleet.History);
        var history = System.Text.Json.JsonSerializer.Deserialize<FleetHistory>(json)!;
        var restored = Create();
        var corrupt = history.Events.SetItem(1, history.Events[1] with { Move = move with { Edge = "CD" } });
        Assert.Throws<InvalidOperationException>(() => restored.Replay(history with { Events = corrupt }));
        Assert.Empty(restored.History.Events);
        restored.Replay(history);
        Assert.Equal(move, restored.Pending("u"));
        Assert.False(restored.Observe(move, "B", 10));
        Assert.True(restored.Observe(move, "B", 11));
        Assert.False(restored.Hold("pB", "terminal"));
    }

    [Fact]
    public void ServiceTokensCannotBeReusedAfterRelease()
    {
        var fleet = Create();
        Assert.True(fleet.Hold("pX", "old"));
        Assert.True(fleet.Release("pX", "old"));
        Assert.False(fleet.Hold("pX", "old"));
        Assert.True(fleet.Hold("pX", "new"));
        Assert.False(fleet.Release("pX", "old"));
    }

    [Fact]
    public void VacatingVehicleMovesBeforeBlockedHighPriorityAndTerminalStaysOccupied()
    {
        var draft = Map().Definition;
        var map = Topology.Create(draft with
        {
            Edges = draft.Edges.Add(RouteFixtures.Edge("BC", "B", "C") with { ResourceIds = ["X"] })
        });
        var points = Points.SetItem("C", new(4, 0, 0)).SetItem("D", new(6, 0, 0));
        var fleet = new VirtualFleet(map, map.Hash, points, new Dictionary<string, string> { ["u"] = "A", ["v"] = "B" }, 100);
        Assert.Equal("NoSequence", fleet.Submit([Goal("u", "A", "B")]));
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B", 100), Goal("v", "B", "D")]));
        Assert.False(fleet.Cancel("v"));
        var first = fleet.Next()!;
        Assert.Equal("BC", first.Edge);
        Assert.Null(fleet.Next());
        Assert.True(fleet.Observe(first, "C", 11));
        var second = fleet.Next()!;
        Assert.Equal("AB", second.Edge);
        Assert.True(fleet.Observe(second, "B", 11));
        var last = fleet.Next()!;
        Assert.Equal(1, last.Occurrence);
        Assert.True(fleet.Observe(last, "D", 12));
        Assert.Equal("NoSequence", fleet.Submit([Goal("u", "B", "D") with
        {
            Request = Goal("u", "B", "D").Request with { Vehicle = Goal("u", "B", "D").Request.Vehicle with { Sequence = 12 } }
        }]));
    }

    [Fact]
    public void ExternalHoldCannotStrandAnAcceptedGoal()
    {
        var fleet = Create();
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B")]));
        Assert.False(fleet.Hold("pX", "external"));
        Assert.NotNull(fleet.Next());
    }

    [Fact]
    public void DetourAvoidsExternallyHeldDirectTrack()
    {
        var draft = Map(parallel: true).Definition;
        var map = Topology.Create(draft with
        {
            Resources = draft.Resources.Select(r => r.Id == "X" ? r with { PhysicalConflictIds = ["pX", "pY"] } : r).ToImmutableArray(),
            Edges = draft.Edges.Add(RouteFixtures.Edge("AC", "A", "C") with { ResourceIds = ["Y"] })
                .Add(RouteFixtures.Edge("DB", "D", "B") with { ResourceIds = ["Y"] })
        });
        var points = Points.SetItem("C", new(-2, 2, 0)).SetItem("D", new(2, 2, 0));
        var fleet = new VirtualFleet(map, map.Hash, points, new Dictionary<string, string> { ["u"] = "A" }, 100);
        Assert.True(fleet.Hold("pX", "maintenance"));
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B")]));
        Assert.Equal("AC", fleet.Next()!.Edge);
    }

    [Fact]
    public void WaitingVehicleOutranksRepeatedPriorityArrivals()
    {
        var fleet = Create();
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "B", 1), Goal("v", "C", "D")]));
        for (var n = 0; n < 2; n++)
        {
            var move = fleet.Next()!;
            Assert.Equal("u", move.Vehicle);
            Assert.True(fleet.Observe(move, move.To, 11 + n));
            var next = Goal("u", move.To, move.From, 1);
            Assert.Equal("Accepted", fleet.Submit([next with
            {
                Request = next.Request with { Vehicle = next.Request.Vehicle with { Sequence = 11 + n } }
            }]));
        }
        Assert.Equal("v", fleet.Next()!.Vehicle);
    }
}
