using System.Collections.Immutable;
using Wes.Wcs.FourWay.Routing;
using Xunit;

namespace Wes.Route.Tests;

public sealed class TrackCoverageTests
{
    private static Topology Map(bool shared = false)
    {
        var draft = RouteFixtures.G1();
        return Topology.Create(draft with
        {
            Edges = [RouteFixtures.Edge("AB", "A", "B"), RouteFixtures.Edge("CD", "C", "D") with { ResourceIds = ["R2"] }],
            Resources = draft.Resources.Add(new("R2", ResourceKind.Corridor, 1, [shared ? "P1" : "P2"])),
            PhysicalDomains = shared ? draft.PhysicalDomains : draft.PhysicalDomains.Add(new("P2", 1, false, "geometry-1", "device-1"))
        });
    }

    private static ImmutableDictionary<string, TrackPoint> Points(TrackPoint c, TrackPoint d) =>
        ImmutableDictionary<string, TrackPoint>.Empty.Add("A", new(-5, 0, 0)).Add("B", new(5, 0, 0)).Add("C", c).Add("D", d);

    [Theory]
    [InlineData(0, -2, 0, 0, 2, 0, true)]
    [InlineData(0, -2, 1, 0, 2, 1, false)]
    [InlineData(0, 0, int.MaxValue, 0, 0, int.MinValue, true)]
    [InlineData(8, 0, 0, 5, 0, 0, true)]
    [InlineData(8, 0, 0, 6, 0, 0, false)]
    [InlineData(3, 0, 0, -1, 0, 0, true)]
    public void ClosedTracksRequireSharedPhysicalCoverage(int x, int y, int z, int u, int v, int w, bool overlaps)
    {
        var map = Map();
        var points = Points(new(x, y, z), new(u, v, w));
        var issues = TrackCoverage.Review(map, map.Hash, points);
        if (overlaps)
            Assert.Equal(new ValidationIssue("MissingTrackCoverage", "AB/CD"), Assert.Single(issues));
        else
            Assert.Empty(issues);
        var shared = Map(true);
        Assert.Empty(TrackCoverage.Review(shared, shared.Hash, points));
    }

    [Fact]
    public void SmallGridMatchesIndependentUnitStepWalk()
    {
        var map = Map();
        var occupied = Enumerable.Range(-5, 11).Select(x => new TrackPoint(x, 0, 0)).ToHashSet();
        TrackPoint[] steps = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        foreach (var x in new[] { -6, -5, 0, 5, 6 })
            foreach (var y in new[] { -1, 0, 1 })
                foreach (var z in new[] { -1, 0, 1 })
                    foreach (var step in steps)
                    {
                        var start = new TrackPoint(x, y, z);
                        var cursor = start;
                        var hit = occupied.Contains(start);
                        for (var i = 0; i < 2; i++)
                        {
                            cursor = new(cursor.X + step.X, cursor.Y + step.Y, cursor.Z + step.Z);
                            hit |= occupied.Contains(cursor);
                        }
                        var issues = TrackCoverage.Review(map, map.Hash, Points(cursor, start));
                        Assert.Equal(hit, issues.Any(issue => issue.Code == "MissingTrackCoverage"));
                    }
    }

    [Fact]
    public void RejectsStaleIncompleteAndUnsupportedGeometry()
    {
        var map = Map();
        var points = Points(new(0, -1, 0), new(0, 1, 0));
        Assert.Equal("TopologyMismatch", Assert.Single(TrackCoverage.Review(map, "old", points)).Code);
        Assert.Equal("NodeSetMismatch", Assert.Single(TrackCoverage.Review(map, map.Hash, points.Remove("B"))).Code);
        Assert.Equal("NodeSetMismatch", Assert.Single(TrackCoverage.Review(map, map.Hash, points.Add("E", default))).Code);
        foreach (var d in new[] { points["C"], new TrackPoint(1, 1, 0) })
            Assert.Equal("InvalidTrack", Assert.Single(TrackCoverage.Review(map, map.Hash, points.SetItem("D", d))).Code);
    }
}
