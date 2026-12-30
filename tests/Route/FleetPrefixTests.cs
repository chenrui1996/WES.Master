using System.Collections.Immutable;
using Wes.Wcs.FourWay.Routing;
using Xunit;

namespace Wes.Route.Tests;

public sealed partial class FleetTests
{
    private static VirtualFleet Line(bool lift = false, int budget = 100)
    {
        var draft = Map(lift: lift).Definition;
        var map = Topology.Create(draft with
        {
            Edges = draft.Edges.Add(RouteFixtures.Edge("BC", "B", "C") with { ResourceIds = ["X"] }),
            Resources = draft.Resources.Select(r => r.Id is "B" or "D" ? r with { Kind = ResourceKind.Parking } : r).ToImmutableArray()
        });
        var points = Points.SetItem("C", new(4, 0, 0)).SetItem("D", new(6, 0, 0));
        return new(map, map.Hash, points, new Dictionary<string, string> { ["u"] = "A" }, budget);
    }

    [Fact]
    public void PrefixRetainsAllSweepsAndRequiresOrderedAcknowledgement()
    {
        var fleet = Line();
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "D")]));
        var a = fleet.Next()!;
        var b = fleet.Extend(a)!;
        Assert.Null(fleet.Extend(a));
        var c = fleet.Extend(b)!;
        Assert.Equal(3, fleet.Prefix("u").Length);
        Assert.Null(fleet.Extend(c));
        Assert.False(fleet.Hold("pD", "dock"));
        Assert.False(fleet.Observe(c, "D", 99));
        Assert.False(fleet.Cancel("u"));
        Assert.True(fleet.Observe(a, "B", 11));
        Assert.True(fleet.Hold("pA", "clear"));
        Assert.True(fleet.MarkUnknown(b));
        var restored = Line();
        restored.Replay(fleet.History);
        Assert.Equal(b, restored.Pending("u"));
        Assert.False(restored.Observe(a, "B", 12));
        Assert.True(restored.Observe(b, "C", 12));
        Assert.True(restored.Observe(c, "D", 13));
        Assert.Empty(restored.Prefix("u"));
    }

    [Fact]
    public void LiftCannotBeChainedAndUnknownBlocksExtension()
    {
        var fleet = Line(true);
        fleet.Submit([Goal("u", "A", "D")]);
        var lift = fleet.Next()!;
        Assert.Null(fleet.Extend(lift));
        Assert.True(fleet.CompleteService(lift));
        Assert.Null(fleet.Extend(lift));
        Assert.True(fleet.Observe(lift, "B", 11));
        var b = fleet.Next()!;
        Assert.True(fleet.MarkUnknown(b));
        Assert.Null(fleet.Extend(b));
    }

    [Fact]
    public void PrioritySurvivesReplayAndCannotChangeAnotherTask()
    {
        var fleet = Create();
        fleet.Submit([Goal("u", "A", "B"), Goal("v", "C", "D")]);
        Assert.False(fleet.Reprioritize("v", "old", 99));
        Assert.False(fleet.Reprioritize("v", "vD", 101));
        Assert.True(fleet.Reprioritize("v", "vD", 9));
        var restored = Create();
        restored.Replay(fleet.History);
        Assert.Equal("v", restored.Next()!.Vehicle);
    }

    [Fact]
    public void ParkingUsesCheapestReachableDesignatedNode()
    {
        var fleet = Line();
        Assert.Null(fleet.Park(Goal("u", "A", "D"), ["C"]));
        Assert.Equal("B", fleet.Park(Goal("u", "A", "D"), ["D", "C", "B"]));
        Assert.Null(fleet.Park(Goal("u", "A", "D"), ["D"]));
        Assert.Equal("B", fleet.Next()!.To);
    }

    [Fact]
    public void CheckpointRejectsStaleOrDamagedFileAndRestoresExactPrefix()
    {
        var path = Path.GetTempFileName();
        try
        {
            var fleet = Line();
            fleet.Submit([Goal("u", "A", "D")]);
            var first = fleet.Next()!;
            var old = fleet.SaveCheckpoint(path);
            var second = fleet.Extend(first)!;
            var current = fleet.SaveCheckpoint(path);
            var restored = Line();
            Assert.Throws<InvalidDataException>(() => restored.RestoreCheckpoint(path, old));
            Assert.Throws<InvalidDataException>(() => Line(budget: 50).RestoreCheckpoint(path, current));
            restored.RestoreCheckpoint(path, current);
            Assert.Equal(new[] { first, second }, restored.Prefix("u").ToArray());
            File.AppendAllText(path, "!");
            Assert.Throws<InvalidDataException>(() => Line().RestoreCheckpoint(path, current));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ThirtyTwoContendersDrainOnceAcrossMidRunRestart()
    {
        var ids = Enumerable.Range(0, 32).Select(i => i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var nodes = ids.SelectMany(i => new[] { "A" + i, "B" + i }).ToArray();
        var map = Topology.Create(RouteFixtures.G1() with
        {
            Nodes = nodes.Select(n => new RouteNode(n, "FW1", "L1", false, [n])).ToImmutableArray(),
            Edges = ids.Select(i => RouteFixtures.Edge("E" + i, "A" + i, "B" + i)).ToImmutableArray(),
            Resources = nodes.Select(n => new RouteResource(n, ResourceKind.Node, 1, ["p" + n]))
                .Append(new("R1", ResourceKind.Intersection, 1, ["pR1"])).ToImmutableArray(),
            PhysicalDomains = nodes.Append("R1").Select(n => new PhysicalDomain("p" + n, 1, false, "g", "v")).ToImmutableArray()
        });
        var points = nodes.Select((n, i) => (n, p: new TrackPoint(i % 2, i / 2, 0)))
            .ToImmutableDictionary(pair => pair.n, pair => pair.p);
        VirtualFleet Open() => new(map, map.Hash, points, ids.ToDictionary(i => i, i => "A" + i), 1000);
        var fleet = Open();
        Assert.Equal("Accepted", fleet.Submit(ids.Select(i => Goal(i, "A" + i, "B" + i)).ToImmutableArray()));
        foreach (var id in ids)
        {
            var move = fleet.Next()!;
            Assert.Equal(id, move.Vehicle);
            if (id == "15")
            {
                var newFleet = Open();
                newFleet.Replay(fleet.History);
                fleet = newFleet;
                Assert.Equal(move, fleet.Pending(id));
            }
            Assert.Null(fleet.Next());
            Assert.True(fleet.Observe(move, "B" + id, 11));
            Assert.False(fleet.Observe(move, "B" + id, 12));
        }
        Assert.Null(fleet.Next());
        Assert.All(ids, id => Assert.Equal("B" + id, fleet.Position(id)));
    }

    [Fact]
    public void AppendedSweepBlocksCompetingVehicleUntilItsOwnConfirmation()
    {
        var draft = Map().Definition;
        var map = Topology.Create(draft with
        {
            Nodes = draft.Nodes.Add(new("E", "FW1", "L1", false, ["E"])),
            Resources = draft.Resources.Add(new("E", ResourceKind.Node, 1, ["pE"])),
            PhysicalDomains = draft.PhysicalDomains.Add(new("pE", 1, false, "g", "fixture")),
            Edges = [RouteFixtures.Edge("AB", "A", "B") with { ResourceIds = ["Y"] },
                RouteFixtures.Edge("BE", "B", "E") with { ResourceIds = ["X", "Y"] },
                RouteFixtures.Edge("CD", "C", "D") with { ResourceIds = ["X"] }]
        });
        var points = Points.SetItem("B", new(-1, 0, 0)).Add("E", new(2, 0, 0));
        var fleet = new VirtualFleet(map, map.Hash, points, new Dictionary<string, string> { ["u"] = "A", ["v"] = "C" }, 100);
        Assert.Equal("Accepted", fleet.Submit([Goal("u", "A", "E", 5), Goal("v", "C", "D")]));
        var head = fleet.Next()!;
        Assert.True(fleet.Reprioritize("v", "vD", 10));
        Assert.Null(fleet.Extend(head));
        Assert.Equal("v", fleet.Preview()!.Vehicle);
        Assert.True(fleet.Reprioritize("u", "uE", 20));
        var tail = fleet.Extend(head)!;
        Assert.Null(fleet.Next());
        Assert.True(fleet.Observe(head, "B", 11));
        Assert.Null(fleet.Next());
        Assert.Equal("u", Assert.Single(fleet.Inspect().Single(c => c.Vehicle == "v").BlockingVehicles));
        Assert.True(fleet.Observe(tail, "E", 12));
        Assert.Equal("v", fleet.Next()!.Vehicle);
    }
}
