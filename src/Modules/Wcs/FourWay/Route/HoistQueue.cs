using System.Collections.Immutable;

namespace Wes.Wcs.FourWay.Routing;

public enum HoistStage { ToSrcAp, HoistLift, FromDesEp, Completed, Cancelled }
public enum HoistAction { Enqueue, Issue, Confirm, Lost, QueryConfirmed, Cancel, Attach }

public sealed record HoistTrip(string TaskId, string LegId, string Vehicle, string Container, string Hoist,
    string SourceLayer, string DestinationLayer, string Origin, string Ap, string Ep, string Destination,
    string Source, int Priority, Guid? ApproachToken = null);

public sealed record HoistEvent(Guid Id, HoistTrip Trip, HoistAction Action, int Version,
    Guid? Command = null, string? Node = null);

public sealed record HoistView(HoistTrip Trip, HoistStage Stage, int Version, string Status, Guid? Command,
    DateTimeOffset Enqueued, int EffectivePriority, bool Alarm)
{
    public bool Occupied => Status is "InFlight" or "Unknown" or "Ready";
    public string? ExpectedNode => Stage switch
    {
        HoistStage.ToSrcAp => Trip.Ap,
        HoistStage.HoistLift => Trip.Ep,
        HoistStage.FromDesEp => Trip.Destination,
        _ => null
    };
}

/// <summary>Serial virtual hoist events. Returns a rejection code or null on application.</summary>
public sealed class HoistQueue
{
    private readonly Dictionary<string, HoistView> _trips = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _operations = [];
    private DateTimeOffset _last;

    public ImmutableArray<HoistView> Inspect(DateTimeOffset now) =>
        _trips.Values.Select(view => Age(view, now)).OrderByDescending(v => v.EffectivePriority)
            .ThenBy(v => v.Enqueued).ThenBy(v => v.Trip.TaskId, StringComparer.Ordinal).ToImmutableArray();

    private static HoistView Age(HoistView view, DateTimeOffset now)
    {
        if (view.Status != "Queued") return view;
        var ticks = Math.Max(0, (now - view.Enqueued).Ticks);
        return view with
        {
            EffectivePriority = (int)Math.Min(9, view.Trip.Priority + ticks / TimeSpan.TicksPerMinute),
            Alarm = ticks >= 900 * TimeSpan.TicksPerSecond
        };
    }

    private static bool Conflicts(HoistTrip a, HoistTrip b) =>
        a.Hoist == b.Hoist || a.Vehicle == b.Vehicle || a.Container == b.Container ||
        a.Ap == b.Ap || a.Ep == b.Ep || a.Ap == b.Ep || a.Ep == b.Ap;

    private static bool Valid(HoistTrip t) => t != null && t.Priority is >= 0 and <= 9 &&
        t.SourceLayer != t.DestinationLayer && t.Ap != t.Ep &&
        new[] { t.TaskId, t.LegId, t.Vehicle, t.Container, t.Hoist, t.SourceLayer, t.DestinationLayer,
            t.Origin, t.Ap, t.Ep, t.Destination, t.Source }.All(v => !string.IsNullOrWhiteSpace(v) &&
                v.Length <= 128 && v == v.Trim() && !v.Any(c => char.IsControl(c) || char.IsSurrogate(c)));

    public string? Apply(HoistEvent e, DateTimeOffset now)
    {
        if (e == null || !Valid(e.Trip) || e.Id == Guid.Empty || _operations.Contains(e.Id) ||
            now < _last || now.Offset != TimeSpan.Zero) return "InvalidHoistEvent";
        var trip = e.Trip;
        _trips.TryGetValue(trip.TaskId, out var current);
        HoistView next;
        if (e.Action == HoistAction.Enqueue)
        {
            if (current != null || e.Version != 0 || e.Node != null || e.Command != null ||
                _trips.Values.Any(t => t.Trip.LegId == trip.LegId)) return "DuplicateOrInvalidTrip";
            next = new(trip, HoistStage.ToSrcAp, 1, "Queued", null, now, trip.Priority, false);
        }
        else
        {
            if (current == null || current.Trip != trip || current.Version != e.Version ||
                current.Status is "Completed" or "Cancelled") return "TripVersionMismatch";
            next = current with { Version = checked(current.Version + 1) };
            switch (e.Action)
            {
                case HoistAction.Cancel when current.Status == "Queued" && e.Command == null && e.Node == null:
                    next = next with { Status = "Cancelled", Stage = HoistStage.Cancelled };
                    break;
                case HoistAction.Attach when current.Status == "Queued" && trip.ApproachToken.HasValue && e.Command == null && e.Node == null:
                case HoistAction.Issue when (current.Status == "Ready" || current.Status == "Queued" && !trip.ApproachToken.HasValue)
                    && e.Command == null && e.Node == null:
                    if (current.Status == "Queued")
                    {
                        var active = _trips.Values.Where(v => v.Occupied).ToArray();
                        var first = Inspect(now).FirstOrDefault(v => v.Status == "Queued" && Conflicts(v.Trip, trip) &&
                            !active.Any(a => Conflicts(a.Trip, v.Trip)));
                        if (first?.Trip != trip) return "Queued";
                    }
                    next = e.Action == HoistAction.Attach
                        ? next with { Stage = HoistStage.HoistLift, Status = "Ready" }
                        : next with { Status = "InFlight", Command = e.Id };
                    break;
                case HoistAction.Lost when current.Status == "InFlight" && current.Command == e.Command && e.Node == null:
                    next = next with { Status = "Unknown" };
                    break;
                case HoistAction.QueryConfirmed when current.Status == "Unknown":
                case HoistAction.Confirm when current.Status == "InFlight":
                    if (current.Command != e.Command || e.Node != current.ExpectedNode) return "HoistEvidenceMismatch";
                    var stage = current.Stage switch
                    {
                        HoistStage.ToSrcAp => HoistStage.HoistLift,
                        HoistStage.HoistLift => HoistStage.FromDesEp,
                        _ => HoistStage.Completed
                    };
                    next = next with { Stage = stage, Command = null, Status = stage == HoistStage.Completed ? "Completed" : "Ready" };
                    break;
                default: return "InvalidHoistTransition";
            }
        }
        _trips[trip.TaskId] = next;
        _operations.Add(e.Id);
        _last = now;
        return null;
    }
}
