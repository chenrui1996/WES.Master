namespace Wes.Orchestration.Domain.Transport;

public sealed class PackCoverage
{
    public PackCoverage(string packId, long version, IEnumerable<string> locations, int priority = 0)
    {
        TransportDomainException.RequireIdentifier(packId, nameof(packId));
        if (version <= 0)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Pack version must be positive.");
        }

        if (priority < 0)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Pack priority must be nonnegative.");
        }

        ArgumentNullException.ThrowIfNull(locations);
        var snapshot = locations.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(string.IsNullOrWhiteSpace)
            || snapshot.Distinct(StringComparer.Ordinal).Count() != snapshot.Length)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Pack coverage must contain unique nonempty locations.");
        }

        PackId = packId;
        Version = version;
        Priority = priority;
        Locations = Array.AsReadOnly(snapshot);
    }

    public string PackId { get; }
    public long Version { get; }
    public int Priority { get; }
    public IReadOnlyList<string> Locations { get; }

    internal bool Covers(string location) => Locations.Contains(location, StringComparer.Ordinal);
}

public sealed record HandoverLink
{
    public HandoverLink(string linkId, long version, string fromPackId, string fromLocation, string toPackId, string toLocation, int priority)
    {
        TransportDomainException.RequireIdentifier(linkId, nameof(linkId));
        TransportDomainException.RequireIdentifier(fromPackId, nameof(fromPackId));
        TransportDomainException.RequireIdentifier(fromLocation, nameof(fromLocation));
        TransportDomainException.RequireIdentifier(toPackId, nameof(toPackId));
        TransportDomainException.RequireIdentifier(toLocation, nameof(toLocation));
        if (version <= 0 || priority < 0 || fromPackId.Equals(toPackId, StringComparison.Ordinal))
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Handover link version, direction, or priority is invalid.");
        }

        LinkId = linkId;
        Version = version;
        FromPackId = fromPackId;
        FromLocation = fromLocation;
        ToPackId = toPackId;
        ToLocation = toLocation;
        Priority = priority;
    }

    public string LinkId { get; }
    public long Version { get; }
    public string FromPackId { get; }
    public string FromLocation { get; }
    public string ToPackId { get; }
    public string ToLocation { get; }
    public int Priority { get; }
}

public sealed record PlannedLeg(int Sequence, string PackId, long PackVersion, string Source, string Destination);

public sealed record PlannedHandover(string LinkId, long LinkVersion, int FromLegSequence, int ToLegSequence, string FromPackId, string FromLocation, string ToPackId, string ToLocation);

public sealed class TransportPlan
{
    internal TransportPlan(string source, string destination, long selectionPriority, IEnumerable<PlannedLeg> legs, IEnumerable<PlannedHandover> handovers)
    {
        Source = source;
        Destination = destination;
        SelectionPriority = selectionPriority;
        Legs = Array.AsReadOnly(legs.ToArray());
        Handovers = Array.AsReadOnly(handovers.ToArray());
    }

    public string Source { get; }
    public string Destination { get; }
    public long SelectionPriority { get; }
    public IReadOnlyList<PlannedLeg> Legs { get; }
    public IReadOnlyList<PlannedHandover> Handovers { get; }
    public bool IsNoTransport => Legs.Count == 0;
}

public static class TransportPlanner
{
    public static TransportPlan Plan(string source, string destination, IEnumerable<PackCoverage> packs, IEnumerable<HandoverLink> handovers)
    {
        TransportDomainException.RequireIdentifier(source, nameof(source));
        TransportDomainException.RequireIdentifier(destination, nameof(destination));
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(handovers);

        var packSnapshot = packs.ToArray();
        var handoverSnapshot = handovers.ToArray();
        if (packSnapshot.Any(pack => pack is null) || handoverSnapshot.Any(link => link is null))
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Pack and handover collections cannot contain null entries.");
        }

        if (packSnapshot.Select(pack => pack.PackId).Distinct(StringComparer.Ordinal).Count() != packSnapshot.Length)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Pack identifiers must be unique.");
        }

        var packById = packSnapshot.ToDictionary(pack => pack.PackId, StringComparer.Ordinal);
        if (handoverSnapshot.Select(link => link.LinkId).Distinct(StringComparer.Ordinal).Count() != handoverSnapshot.Length)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Handover identifiers must be unique.");
        }

        foreach (var link in handoverSnapshot)
        {
            if (!packById.TryGetValue(link.FromPackId, out var fromPack)
                || !packById.TryGetValue(link.ToPackId, out var toPack)
                || !fromPack.Covers(link.FromLocation)
                || !toPack.Covers(link.ToLocation))
            {
                throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Handover endpoints must be covered by their declared Packs.");
            }
        }

        if (source.Equals(destination, StringComparison.Ordinal))
        {
            return new TransportPlan(source, destination, 0, [], []);
        }

        var candidates = new List<Candidate>();
        foreach (var pack in packSnapshot)
        {
            if (pack.Covers(source) && pack.Covers(destination))
            {
                candidates.Add(new Candidate(pack.Priority, [pack], []));
            }
        }

        foreach (var start in packSnapshot.Where(pack => pack.Covers(source)))
        {
            Explore(start, [start], [], start.Priority, destination, packById, handoverSnapshot, candidates);
        }

        candidates.Sort(CompareCandidates);
        var selected = candidates.FirstOrDefault();
        if (selected is null)
        {
            throw new TransportDomainException(TransportFailure.NoRouteFound, "No directed Pack path covers the requested transport.");
        }

        var legs = new List<PlannedLeg>(selected.Packs.Count);
        for (var index = 0; index < selected.Packs.Count; index++)
        {
            var legSource = index == 0 ? source : selected.Handovers[index - 1].ToLocation;
            var legDestination = index == selected.Packs.Count - 1 ? destination : selected.Handovers[index].FromLocation;
            var pack = selected.Packs[index];
            legs.Add(new PlannedLeg(index, pack.PackId, pack.Version, legSource, legDestination));
        }

        var plannedHandovers = selected.Handovers.Select((link, index) =>
            new PlannedHandover(link.LinkId, link.Version, index, index + 1, link.FromPackId, link.FromLocation, link.ToPackId, link.ToLocation));
        return new TransportPlan(source, destination, selected.Priority, legs, plannedHandovers);
    }

    private static void Explore(
        PackCoverage current,
        IReadOnlyList<PackCoverage> path,
        IReadOnlyList<HandoverLink> links,
        long priority,
        string destination,
        IReadOnlyDictionary<string, PackCoverage> packs,
        IReadOnlyList<HandoverLink> allLinks,
        ICollection<Candidate> candidates)
    {
        if (links.Count > 0 && current.Covers(destination))
        {
            candidates.Add(new Candidate(priority, path, links));
        }

        foreach (var link in allLinks.Where(link => link.FromPackId.Equals(current.PackId, StringComparison.Ordinal))
            .OrderBy(link => link.LinkId, StringComparer.Ordinal))
        {
            if (!current.Covers(link.FromLocation) || path.Any(pack => pack.PackId.Equals(link.ToPackId, StringComparison.Ordinal)))
            {
                continue;
            }

            var next = packs[link.ToPackId];
            var nextPath = path.Append(next).ToArray();
            var nextLinks = links.Append(link).ToArray();
            var nextPriority = priority + link.Priority + next.Priority;
            Explore(next, nextPath, nextLinks, nextPriority, destination, packs, allLinks, candidates);
        }
    }

    private static int CompareCandidates(Candidate left, Candidate right)
    {
        var comparison = left.Priority.CompareTo(right.Priority);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = CompareOrdinal(left.Packs.Select(pack => pack.PackId), right.Packs.Select(pack => pack.PackId));
        return comparison != 0
            ? comparison
            : CompareOrdinal(left.Handovers.Select(link => link.LinkId), right.Handovers.Select(link => link.LinkId));
    }

    private static int CompareOrdinal(IEnumerable<string> left, IEnumerable<string> right)
    {
        using var leftItems = left.GetEnumerator();
        using var rightItems = right.GetEnumerator();
        while (true)
        {
            var leftHasItem = leftItems.MoveNext();
            var rightHasItem = rightItems.MoveNext();
            if (!leftHasItem || !rightHasItem)
            {
                return leftHasItem.CompareTo(rightHasItem);
            }

            var comparison = StringComparer.Ordinal.Compare(leftItems.Current, rightItems.Current);
            if (comparison != 0)
            {
                return comparison;
            }
        }
    }

    private sealed record Candidate(long Priority, IReadOnlyList<PackCoverage> Packs, IReadOnlyList<HandoverLink> Handovers);
}

public enum TransportFailure
{
    InvalidConfiguration,
    NoRouteFound,
    VersionConflict,
    InvalidState,
    IdentityMismatch,
}

public sealed class TransportDomainException(TransportFailure failure, string message) : InvalidOperationException(message)
{
    public TransportFailure Failure { get; } = failure;

    internal static void RequireIdentifier(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, $"{parameterName} must be nonempty.");
        }
    }
}
