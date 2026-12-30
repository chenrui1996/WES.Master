using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Wes.Wcs.FourWay.Routing.Persistence;

public sealed partial class RouteReservationOwner
{
    private const string HoistLog = "VirtualHoist";
    private sealed record HoistEntry(HoistEvent Input, long Epoch, string Writer, VirtualReservationConfiguration Policy);

    private async Task<(HoistQueue Queue, int Count)> LoadHoistsAsync(CancellationToken ct)
    {
        var receipts = await _database.OperationReceipts.AsNoTracking().Where(r => r.Action == HoistLog)
            .OrderBy(r => r.TargetId).ToListAsync(ct);
        var audits = await _database.Audits.AsNoTracking().Where(a => a.Action == HoistLog)
            .ToDictionaryAsync(a => a.OperationId, ct);
        var queue = new HoistQueue();
        if (receipts.Count != audits.Count) throw new InvalidDataException("Incomplete hoist history.");
        for (var i = 0; i < receipts.Count; i++)
        {
            var row = receipts[i];
            var entry = JsonSerializer.Deserialize<HoistEntry>(row.BodyJson, JsonOptions);
            if (row.TargetId != i.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) ||
                entry == null || entry.Input.Id != row.OperationId || entry.Policy != _configuration ||
                !audits.TryGetValue(row.OperationId, out var audit) || audit.BodyJson != row.BodyJson ||
                audit.ActorId != row.ActorId || audit.TargetId != row.TargetId || audit.CreatedAtUtcTicks != row.CreatedAtUtcTicks ||
                queue.Apply(entry.Input, new DateTimeOffset(row.CreatedAtUtcTicks, TimeSpan.Zero)) != null)
                throw new InvalidDataException("Invalid hoist journal.");
        }
        return (queue, receipts.Count);
    }

    private async Task<ImmutableArray<HoistView>> HoistsAsync(CancellationToken ct) =>
        (await LoadHoistsAsync(ct)).Queue.Inspect(_clock.GetUtcNow());

    public async Task<ImmutableArray<HoistView>> ReadHoistsAsync(CancellationToken ct = default)
    {
        if (!ValidConfiguration()) throw new InvalidOperationException("Disabled virtual fixture.");
        EnsureIndependentUnitOfWork();
        await using var tx = await _database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var views = await HoistsAsync(ct);
        await tx.CommitAsync(ct);
        return views;
    }

    private static bool SharesApproach(HoistTrip trip, RoutePlan plan) =>
        trip.Vehicle == plan.Input.Vehicle.VehicleId ||
        (trip.SourceLayer == plan.Input.Vehicle.LayerId && plan.NodeIds.Contains(trip.Ap)) ||
        (trip.DestinationLayer == plan.Input.Vehicle.LayerId && plan.NodeIds.Contains(trip.Ep));

    private async Task<bool> HoistOccupiedAsync(RoutePlan plan, CancellationToken ct) =>
        (await HoistsAsync(ct)).Any(v => v.Occupied && SharesApproach(v.Trip, plan));

    private async Task<bool> RouteOccupiedAsync(HoistTrip trip, CancellationToken ct)
    {
        var routes = await _database.Grants.AsNoTracking().Where(g => g.Status == "InTransit").ToListAsync(ct);
        foreach (var route in routes)
        {
            if (route.TokenId == trip.ApproachToken) continue;
            var plan = JsonSerializer.Deserialize<RoutePlan>(route.PlanJson, JsonOptions);
            if (plan == null || SharesApproach(trip, plan)) return true;
        }
        return false;
    }

    private async Task<RouteGrantEntity?> ArrivalAsync(HoistTrip trip, CancellationToken ct)
    {
        var grant = await _database.Grants.SingleOrDefaultAsync(g => g.TokenId == trip.ApproachToken, ct);
        if (grant == null || grant.Status != "InTransit" || grant.LegId != trip.LegId ||
            grant.VehicleId != trip.Vehicle || grant.ResolvedAtUtcTicks != null || grant.ResolutionEvidenceId != null)
            return null;
        var rows = await _database.Occurrences.AsNoTracking().Where(o => o.TokenId == grant.TokenId).ToListAsync(ct);
        var maps = await LoadProtectedMapsAsync([grant], rows, ct);
        if (maps == null) return null;
        var map = maps[grant.MapVersionId].Definition;
        if (map.LayerId != trip.SourceLayer || !map.Nodes.Any(n => n.Id == trip.Ap && n.IsDevicePoint)) return null;
        var plan = JsonSerializer.Deserialize<RoutePlan>(grant.PlanJson, JsonOptions)!;
        var state = await RebuildAsync(grant, plan, ct);
        return state.Status == "ArrivedHeld" && state.Node == trip.Ap && state.Source == trip.Source &&
            plan.Input.Start == trip.Origin ? grant : null;
    }

    public async Task<RouteReservationResult> ApplyHoistAsync(long epoch, HoistEvent input, CancellationToken ct = default)
    {
        if (!ValidConfiguration() || epoch <= 0 || input?.Trip == null || input.Id == Guid.Empty) return Rejected("InvalidHoistEvent");
        EnsureIndependentUnitOfWork();
        var body = Serialize(new HoistEntry(input, epoch, WriterId, _configuration!));
        if (body.Length > MaximumJsonCharacters) return Rejected("InvalidHoistEvent");
        await using var tx = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var authority = await LockAndReloadAuthorityAsync(ct);
        if (authority == null) return Rejected("InvalidAuthorityHistory");
        var existing = await _database.OperationReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.OperationId == input.Id, ct);
        if (existing != null)
            return (await FindReceiptAsync(input.Id, HoistLog, existing.TargetId, body, ct))!;
        var now = CurrentUtcTicks();
        if (!CurrentWriter(authority, epoch, now)) return Rejected("StaleWriter");
        if ((input.Action is HoistAction.Issue or HoistAction.Enqueue or HoistAction.Attach or HoistAction.Confirm)
            && (!authority.Ready || authority.RecoveryRequired))
            return Rejected("RecoveryRequired");
        if (input.Action is HoistAction.Issue or HoistAction.Attach && await RouteOccupiedAsync(input.Trip, ct))
            return Rejected("RouteOccupied");
        var (queue, count) = await LoadHoistsAsync(ct);
        var instant = new DateTimeOffset(now, TimeSpan.Zero);
        var before = queue.Inspect(instant).SingleOrDefault(v => v.Trip.TaskId == input.Trip.TaskId);
        var failure = queue.Apply(input, instant);
        if (failure != null) return Rejected(failure);
        var current = queue.Inspect(instant).Single(v => v.Trip.TaskId == input.Trip.TaskId);
        if (input.Trip.ApproachToken.HasValue && input.Action != HoistAction.Cancel &&
            before?.Stage != HoistStage.FromDesEp)
        {
            var arrival = await ArrivalAsync(input.Trip, ct);
            if (arrival == null) return Rejected("ApproachMismatch");
            if (before?.Stage == HoistStage.HoistLift && current.Stage == HoistStage.FromDesEp)
            {
                arrival.Status = "Released";
                arrival.ResolutionEvidenceId = input.Id.ToString("D");
                arrival.ResolvedAtUtcTicks = now;
            }
        }
        var result = new RouteReservationResult(RouteReservationDecision.HoistRecorded, Epoch: epoch, Status: current.Status);
        AddReceipt(input.Id, HoistLog, count.ToString("D10", System.Globalization.CultureInfo.InvariantCulture), body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
