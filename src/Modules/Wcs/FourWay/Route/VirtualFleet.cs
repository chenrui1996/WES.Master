using System.Collections.Immutable;

namespace Wes.Wcs.FourWay.Routing;

public sealed record FleetGoal(PlanRequest Request, int Priority = 0);
public sealed record FleetMove(long Id, string Vehicle, string Task, string Edge, int Occurrence,
    string From, string To, bool Service, string PlanHash, Guid Session);
public sealed record FleetView(string Vehicle, string Position, string? NextEdge, FleetMove? Pending,
    bool Unknown, bool ServiceCompleted, long Wait, ImmutableArray<string> BlockingVehicles,
    ImmutableArray<string> HeldDomains);
public sealed record FleetEvent(string Kind, string Key = "", string Value = "", FleetMove? Move = null,
    long Sequence = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<FleetGoal> Goals = default);
public sealed record FleetHistory(Guid Session, string MapHash, ImmutableDictionary<string, TrackPoint> Points,
    ImmutableDictionary<string, string> Initial, ImmutableArray<FleetEvent> Events);

/// <summary>Single-threaded virtual scenario. Output is never a durable grant or device command.</summary>
public sealed partial class VirtualFleet
{
    private sealed record Car(string Id, string At, RoutePlan? Plan = null, int Index = 0, int Priority = 0,
        long Wait = 0, ImmutableArray<FleetMove> Queue = default, bool Unknown = false, bool Served = false, long Sequence = -1)
    {
        public ImmutableArray<FleetMove> Prefix => Queue.IsDefault ? [] : Queue;
        public FleetMove? Pending => Prefix.IsEmpty ? null : Prefix[0];
        public int Frontier => Index + Prefix.Length;
        public int End => Plan?.Edges.Length ?? 0;
        public string Node(int index) => Plan is null ? At : Plan.NodeIds[index];
        public string Edge(int index) => Plan!.Edges[index].EdgeId;
    }

    private readonly Topology _map;
    private readonly int _budget;
    private readonly Dictionary<string, HashSet<string>> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _sweeps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _services = new(StringComparer.Ordinal);
    private readonly ImmutableDictionary<string, TrackPoint> _points;
    private readonly ImmutableDictionary<string, string> _initial;
    private Dictionary<string, string> _holds = new(StringComparer.Ordinal);
    private List<FleetEvent> _events = [];
    private Car[] _cars;
    private Guid _session = Guid.NewGuid();
    public string LastDecision { get; private set; } = "Idle";
    public FleetHistory History => new(_session, _map.Hash, _points, _initial, [.. _events]);
    public FleetMove? Pending(string vehicle) => _cars.Single(c => c.Id == vehicle).Pending;
    public string Position(string vehicle) => _cars.Single(c => c.Id == vehicle).At;

    public ImmutableArray<FleetView> Inspect()
    {
        var result = ImmutableArray.CreateBuilder<FleetView>();
        foreach (var car in _cars)
        {
            var edge = car.Index < car.End ? car.Edge(car.Index) : null;
            HashSet<string> swept = edge == null ? [] : _sweeps[edge];
            var blocking = _cars.Where(other => other.Id != car.Id &&
                Occupied(other).Any(swept.Contains));
            result.Add(new(car.Id, car.At, edge, car.Pending, car.Unknown, car.Served, car.Wait,
                [.. blocking.Select(c => c.Id)], [.. _holds.Keys.Where(swept.Contains).Order(StringComparer.Ordinal)]));
        }
        return result.ToImmutable();
    }

    public VirtualFleet(Topology map, string hash, ImmutableDictionary<string, TrackPoint> points,
        IReadOnlyDictionary<string, string> initial, int stateBudget)
    {
        var issues = TrackCoverage.Review(map, hash, points);
        if (!issues.IsEmpty) throw new TopologyValidationException(issues);
        if (stateBudget < 1) throw new ArgumentOutOfRangeException(nameof(stateBudget));
        _budget = stateBudget;
        _map = map;
        _points = points;
        _initial = initial.ToImmutableDictionary(StringComparer.Ordinal);
        var resources = map.Definition.Resources.ToDictionary(r => r.Id, StringComparer.Ordinal);
        HashSet<string> Domains(ImmutableArray<string> ids) =>
            ids.SelectMany(id => resources[id].PhysicalConflictIds).ToHashSet(StringComparer.Ordinal);
        foreach (var node in map.Definition.Nodes)
            _nodes.Add(node.Id, Domains(node.ResourceIds));
        // Co-located aliases have the same stationary footprint.
        foreach (var group in points.GroupBy(p => p.Value))
        {
            var footprint = group.SelectMany(p => _nodes[p.Key]).ToHashSet(StringComparer.Ordinal);
            foreach (var point in group) _nodes[point.Key] = footprint;
        }
        foreach (var edge in map.Definition.Edges)
        {
            var swept = Domains(edge.ResourceIds);
            var a = points[edge.From];
            var b = points[edge.To];
            foreach (var (id, p) in points)
                if (Inside(a.X, p.X, b.X) && Inside(a.Y, p.Y, b.Y) && Inside(a.Z, p.Z, b.Z))
                    swept.UnionWith(_nodes[id]);
            _sweeps.Add(edge.Id, swept);
            if (edge.Direction == TravelDirection.Lift ||
                edge.ResourceIds.Any(id => resources[id].Kind is ResourceKind.Hoist or ResourceKind.HoistPort))
                _services.Add(edge.Id);
        }
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, node) in _initial)
        {
            if (string.IsNullOrWhiteSpace(id) || !_nodes.TryGetValue(node, out var body) || occupied.Overlaps(body))
                throw new ArgumentException("Invalid or conflicting initial occupancy.", nameof(initial));
            occupied.UnionWith(body);
        }
        _cars = _initial.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new Car(p.Key, p.Value)).ToArray();
    }

    private static bool Inside(int a, int p, int b) => p >= Math.Min(a, b) && p <= Math.Max(a, b);
    private int Find(string vehicle) => Array.FindIndex(_cars, c => c.Id == vehicle);

    public string Submit(ImmutableArray<FleetGoal> goals)
    {
        var outcome = Prepare(goals, out var draft);
        if (outcome != "Accepted") return outcome;
        _cars = draft;
        _events.Add(new("Goals", Goals: goals));
        return LastDecision = outcome;
    }

    private string Prepare(ImmutableArray<FleetGoal> goals, out Car[] draft)
    {
        draft = _cars.ToArray();
        if (goals.IsDefaultOrEmpty) return "InvalidPlan";
        if (_cars.Any(c => c.Unknown)) return "Unknown";
        var changed = new HashSet<int>();
        foreach (var goal in goals)
        {
            if (goal?.Request?.Vehicle is not { } snapshot || goal.Priority is < 0 or > 100) return "InvalidPlan";
            int i = Find(snapshot.VehicleId);
            if (i < 0 || !changed.Add(i)) return "InvalidPlan";
            var car = draft[i];
            if (car.Pending != null) return "Pending";
            if (goal.Request.Start != car.At || snapshot.Sequence < car.Sequence) return "InvalidPlan";
            var plan = DijkstraPlanner.Plan(_map, goal.Request);
            if (plan.Status != PlanStatus.Planned || plan.Edges.IsEmpty) return "InvalidPlan";
            draft[i] = car with { Plan = plan, Index = 0, Priority = goal.Priority, Sequence = snapshot.Sequence };
        }
        var outcome = Search(draft);
        if (outcome == "NoSequence")
        {
            var unavailable = _holds.Keys.ToHashSet(StringComparer.Ordinal);
            foreach (var stationary in draft.Where(c => c.Index == c.End))
                unavailable.UnionWith(_nodes[stationary.At]);
            var closed = _sweeps.Where(x => x.Value.Overlaps(unavailable)).Select(x => x.Key)
                .Order(StringComparer.Ordinal).ToArray();
            if (closed.Length == 0) return outcome;
            foreach (int i in changed)
            {
                var input = draft[i].Plan!.Input;
                var alternate = DijkstraPlanner.Plan(_map, input with
                {
                    ClosedEdgeIds = [.. input.ClosedEdgeIds.Union(closed, StringComparer.Ordinal)]
                });
                if (alternate.Status != PlanStatus.Planned) return outcome;
                draft[i] = draft[i] with { Plan = alternate };
            }
            outcome = Search(draft);
        }
        return outcome;
    }

    private IEnumerable<string> Occupied(Car car) => car.Pending == null
        ? _nodes[car.At] : car.Prefix.SelectMany(m => _sweeps[m.Edge]);

    private bool Free(Car[] cars, int[] state, int i, bool actual)
    {
        var swept = _sweeps[cars[i].Edge(state[i])];
        if (swept.Overlaps(_holds.Keys)) return false;
        for (var j = 0; j < cars.Length; j++)
        {
            if (j == i) continue;
            var footprint = actual ? Occupied(cars[j]) : _nodes[cars[j].Node(state[j])];
            if (swept.Overlaps(footprint)) return false;
        }
        return true;
    }

    // Search after all already pinned actions finish. Actual starts separately check their entire swept sets.
    private string Search(Car[] cars)
    {
        var start = cars.Select(c => c.Frontier).ToArray();
        var stack = new Stack<int[]>();
        stack.Push(start);
        var seen = new HashSet<string>(StringComparer.Ordinal) { string.Join(',', start) };
        var limited = false;
        while (stack.TryPop(out var state))
        {
            var finished = true;
            for (int i = 0; i < cars.Length; i++)
            {
                if (state[i] == cars[i].End) continue;
                finished = false;
                if (!Free(cars, state, i, false)) continue;
                var next = state.ToArray();
                next[i]++;
                var key = string.Join(',', next);
                if (seen.Contains(key)) continue;
                if (seen.Count >= _budget) { limited = true; continue; }
                seen.Add(key);
                stack.Push(next);
            }
            if (finished) return "Accepted";
        }
        return limited ? "Budget" : "NoSequence";
    }

    public FleetMove? Next() => Select(null);

    public FleetMove? Extend(FleetMove tail)
    {
        ArgumentNullException.ThrowIfNull(tail);
        return Select(tail);
    }

    private FleetMove? Select(FleetMove? tail, bool preview = false)
    {
        if (_cars.Any(c => c.Unknown)) { LastDecision = "Unknown"; return null; }
        var target = tail == null ? -1 : Find(tail.Vehicle);
        if (tail != null && (target < 0 || tail.Service || _cars[target].Prefix.LastOrDefault() != tail)) return null;
        var state = _cars.Select(c => c.Frontier).ToArray();
        var ready = Enumerable.Range(0, _cars.Length).Where(i => (i == target || _cars[i].Pending == null) && state[i] < _cars[i].End)
            .OrderByDescending(i => _cars[i].Wait + _cars[i].Priority).ThenBy(i => _cars[i].Id, StringComparer.Ordinal).ToArray();
        LastDecision = ready.Length == 0 && _cars.All(c => c.Pending == null) ? "Idle" : "Waiting";
        foreach (int i in ready)
        {
            var car = _cars[i];
            if (!Free(_cars, state, i, true)) continue;
            var edge = car.Edge(car.Frontier);
            if (i == target && _services.Contains(edge)) return null;
            var move = new FleetMove(_events.Count + 1L, car.Id, car.Plan!.Input.TaskId, edge, car.Frontier,
                car.Node(car.Frontier), car.Node(car.Frontier + 1), _services.Contains(edge), car.Plan.InputHash, _session);
            var draft = _cars.ToArray();
            draft[i] = car with { Queue = car.Prefix.Add(move), Wait = 0 };
            var result = Search(draft);
            if (result != "Accepted") { LastDecision = result; continue; }
            if (tail != null && i != target) return null;
            if (preview) return move;
            foreach (int j in ready)
                if (i != j) draft[j] = draft[j] with { Wait = draft[j].Wait + 1 };
            _cars = draft;
            _events.Add(new(tail == null ? "Move" : "Extend", Move: move));
            LastDecision = "Pending";
            return move;
        }
        return null;
    }

    public bool MarkUnknown(FleetMove move) => Feedback(new("Unknown", Move: move));
    public bool CompleteService(FleetMove move) => Feedback(new("Service", Move: move));
    public bool Observe(FleetMove move, string node, long sequence) => Feedback(new("Position", Value: node, Move: move, Sequence: sequence));

    private bool Feedback(FleetEvent e)
    {
        if (e.Move is not { } move) return false;
        int i = Find(move.Vehicle);
        if (i < 0 || _cars[i].Pending != move) return false;
        var car = _cars[i];
        switch (e.Kind)
        {
            case "Unknown" when !car.Unknown:
                _cars[i] = car with { Unknown = true };
                break;
            case "Service" when move.Service && !car.Served:
                _cars[i] = car with { Served = true };
                break;
            case "Position" when e.Sequence > car.Sequence && e.Value == move.To && (!move.Service || car.Served):
                _cars[i] = car with
                {
                    At = move.To,
                    Index = car.Index + 1,
                    Sequence = e.Sequence,
                    Queue = car.Prefix.RemoveAt(0),
                    Unknown = false,
                    Served = false
                };
                break;
            default: return false;
        }
        _events.Add(e);
        return true;
    }

    public bool Cancel(string vehicle)
    {
        int i = Find(vehicle);
        if (i < 0 || _cars[i].Pending != null || _cars[i].Index == _cars[i].End) return false;
        var draft = _cars.ToArray();
        draft[i] = new(vehicle, draft[i].At, Sequence: draft[i].Sequence);
        if (Search(draft) != "Accepted") return false;
        _cars = draft;
        _events.Add(new("Cancel", vehicle));
        return true;
    }

    public bool Hold(string domain, string token)
    {
        if (_cars.Any(c => c.Unknown) || string.IsNullOrWhiteSpace(token) ||
            _events.Any(e => e.Kind == "Hold" && e.Value == token) ||
            !_map.Definition.PhysicalDomains.Any(d => d.Id == domain) ||
            _cars.Any(c => Occupied(c).Contains(domain)) ||
            !_holds.TryAdd(domain, token)) return false;
        if (Search(_cars) != "Accepted")
        {
            _holds.Remove(domain);
            return false;
        }
        _events.Add(new("Hold", domain, token));
        return true;
    }

    public bool Release(string domain, string token)
    {
        if (!_holds.TryGetValue(domain, out var owner) || owner != token) return false;
        _holds.Remove(domain);
        _events.Add(new("Release", domain, token));
        return true;
    }

    public void Replay(FleetHistory history)
    {
        if (_events.Count != 0 || history.Session == Guid.Empty || history.MapHash != _map.Hash ||
            history.Events.IsDefault || !_points.ToHashSet().SetEquals(history.Points) ||
            !_initial.ToHashSet().SetEquals(history.Initial)) throw new InvalidOperationException("Invalid replay context.");
        var draft = new VirtualFleet(_map, _map.Hash, _points, _initial, _budget) { _session = history.Session };
        foreach (var e in history.Events)
        {
            bool valid = e.Kind switch
            {
                "Goals" => draft.Submit(e.Goals) == "Accepted",
                "Move" => e.Move != null && draft.Next() == e.Move,
                "Extend" => e.Move != null && draft.Find(e.Move.Vehicle) is >= 0 &&
                    draft.Prefix(e.Move.Vehicle).LastOrDefault() is { } tail && draft.Extend(tail) == e.Move,
                "Priority" => e.Sequence is >= 0 and <= 100 && draft.Reprioritize(e.Key, e.Value, (int)e.Sequence),
                "Cancel" => draft.Cancel(e.Key),
                "Hold" => draft.Hold(e.Key, e.Value),
                "Release" => draft.Release(e.Key, e.Value),
                _ => draft.Feedback(e)
            };
            if (!valid) throw new InvalidOperationException("Invalid replay event.");
        }
        (_cars, _events, _holds, _session, LastDecision) = (draft._cars, draft._events, draft._holds, draft._session, draft.LastDecision);
    }
}
