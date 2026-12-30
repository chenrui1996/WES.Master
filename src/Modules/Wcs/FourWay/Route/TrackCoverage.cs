using System.Collections.Immutable;

namespace Wes.Wcs.FourWay.Routing;

/// <summary>Integer coordinates in the topology's named coordinate system.</summary>
public readonly record struct TrackPoint(int X, int Y, int Z);

/// <summary>Offline review of axis-aligned centerlines. Does not issue movement authority.</summary>
public static class TrackCoverage
{
    public static ImmutableArray<ValidationIssue> Review(Topology map, string topologyHash,
        ImmutableDictionary<string, TrackPoint> coordinates)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(coordinates);
        if (!string.Equals(map.Hash, topologyHash, StringComparison.Ordinal))
            return [new("TopologyMismatch", map.Definition.VersionId)];

        var graph = map.Definition;
        var ids = graph.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        if (coordinates.Count != ids.Count || !ids.SetEquals(coordinates.Keys))
            return [new("NodeSetMismatch", graph.VersionId)];

        var resources = graph.Resources.ToDictionary(resource => resource.Id, StringComparer.Ordinal);
        var tracks = new List<Track>();
        var issues = ImmutableArray.CreateBuilder<ValidationIssue>();
        foreach (var edge in graph.Edges)
        {
            var a = coordinates[edge.From];
            var b = coordinates[edge.To];
            var axes = (a.X == b.X ? 0 : 1) + (a.Y == b.Y ? 0 : 1) + (a.Z == b.Z ? 0 : 1);
            if (axes != 1)
            {
                issues.Add(new("InvalidTrack", edge.Id));
                continue;
            }
            var domains = edge.ResourceIds.SelectMany(id => resources[id].PhysicalConflictIds)
                .ToHashSet(StringComparer.Ordinal);
            tracks.Add(new(edge.Id, a, b, domains));
        }
        if (issues.Count > 0)
            return issues.ToImmutable();

        for (var i = 0; i < tracks.Count; i++)
        {
            var left = tracks[i];
            for (var j = i + 1; j < tracks.Count; j++)
            {
                var right = tracks[j];
                if (left.Intersects(right) && !left.Domains.Overlaps(right.Domains))
                    issues.Add(new("MissingTrackCoverage", $"{left.Id}/{right.Id}"));
            }
        }
        return issues.ToImmutable();
    }

    private sealed record Track(string Id, TrackPoint A, TrackPoint B, HashSet<string> Domains)
    {
        // Axis alignment makes the closed bounding box exact, even at integer limits.
        internal bool Intersects(Track other) =>
            Overlap(A.X, B.X, other.A.X, other.B.X)
            && Overlap(A.Y, B.Y, other.A.Y, other.B.Y)
            && Overlap(A.Z, B.Z, other.A.Z, other.B.Z);

        private static bool Overlap(int a, int b, int c, int d) =>
            Math.Min(a, b) <= Math.Max(c, d) && Math.Min(c, d) <= Math.Max(a, b);
    }
}
