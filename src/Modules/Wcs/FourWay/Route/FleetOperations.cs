using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Wes.Wcs.FourWay.Routing;

public sealed record FleetReservationPreview(FleetMove Move, ImmutableArray<ResourceOccurrence> Resources);

public sealed record FleetReceipt(Guid Session, int Count, int StateBudget, string Digest);

public sealed partial class VirtualFleet
{
    public FleetMove? Preview()
    {
        var previous = LastDecision;
        try { return Select(null, preview: true); }
        finally { LastDecision = previous; }
    }

    public FleetReservationPreview? PreviewReservation()
    {
        var move = Preview();
        if (move == null || move.Occurrence != 0) return null;
        return new(move, _cars[Find(move.Vehicle)].Plan!.Resources);
    }

    internal (Topology Map, RoutePlan Plan)? FirstLeg(FleetMove expected)
    {
        if (expected == null || expected.Occurrence != 0 || Preview() != expected) return null;
        return (_map, _cars[Find(expected.Vehicle)].Plan!);
    }

    public ImmutableArray<FleetMove> Prefix(string vehicle) => _cars.Single(c => c.Id == vehicle).Prefix;

    public bool Reprioritize(string vehicle, string task, int priority)
    {
        int i = Find(vehicle);
        if (i < 0 || priority is < 0 or > 100) return false;
        var car = _cars[i];
        if (car.Plan?.Input.TaskId != task || car.Frontier >= car.End || car.Priority == priority) return false;
        _cars[i] = car with { Priority = priority };
        _events.Add(new("Priority", vehicle, task, Sequence: priority));
        return true;
    }

    public string? Park(FleetGoal goal, ImmutableArray<string> candidates)
    {
        if (candidates.IsDefaultOrEmpty || goal?.Request?.Vehicle is not { } vehicle) return null;
        var i = Find(vehicle.VehicleId);
        if (i < 0 || _cars[i].Index != _cars[i].End) return null;
        var parking = _map.Definition.Resources.Where(r => r.Kind == ResourceKind.Parking)
            .Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var allowed = candidates.ToHashSet(StringComparer.Ordinal);
        FleetGoal? best = null;
        var cost = double.PositiveInfinity;
        foreach (var node in _map.Definition.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            if (!allowed.Contains(node.Id) || !node.ResourceIds.Any(parking.Contains)) continue;
            var option = goal with { Request = goal.Request with { Goal = node.Id } };
            if (Prepare([option], out var draft) != "Accepted") continue;
            var total = draft[i].Plan!.Cost.Total;
            if (total >= cost) continue;
            best = option;
            cost = total;
        }
        return best != null && Submit([best]) == "Accepted" ? best.Request.Goal : null;
    }

    /// <summary>For trusted, single-writer simulation files. Keep the latest receipt independently.</summary>
    public FleetReceipt SaveCheckpoint(string path)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(History);
        var receipt = new FleetReceipt(_session, _events.Count, _budget, Convert.ToHexString(SHA256.HashData(bytes)));
        var target = Path.GetFullPath(path);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, target, overwrite: true);
            return receipt;
        }
        finally { File.Delete(temporary); }
    }

    public void RestoreCheckpoint(string path, FleetReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var bytes = File.ReadAllBytes(path);
        if (_budget != receipt.StateBudget || Convert.ToHexString(SHA256.HashData(bytes)) != receipt.Digest)
            throw new InvalidDataException("Checkpoint digest or state budget mismatch.");
        var history = JsonSerializer.Deserialize<FleetHistory>(bytes);
        if (history == null || history.Session != receipt.Session || history.Events.Length != receipt.Count)
            throw new InvalidDataException("Checkpoint session or event count mismatch.");
        Replay(history);
    }
}
