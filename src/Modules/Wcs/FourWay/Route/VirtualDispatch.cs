using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Wes.Wcs.FourWay.Routing.Persistence;

public enum FeedbackKind { Accepted, Position, Timeout, QueryPosition }

public sealed record VirtualFeedback(Guid TokenId, Guid CommandId, RouteOwnerIdentity Owner,
    string MapHash, string Source, int Version, long Sequence, FeedbackKind Kind, string Node);

public sealed record DispatchState(Guid CommandId, Guid TokenId, int Version, long Sequence,
    string Status, int Occurrence, string Node, RouteOwnerIdentity Owner, string MapHash, string Source);

public sealed partial class RouteReservationOwner
{
    private const string IssueAction = "VirtualIssue";
    private const string QuarantineAction = "VirtualQuarantine";
    private const string ReportAction = "VirtualReport";
    private sealed record DispatchEntry(Guid Token, long Epoch, string Writer, VirtualReservationConfiguration Policy,
        RouteOwnerIdentity Owner, FleetMove? Move, VirtualFeedback? Report);

    private static bool BlocksInTransit(RoutePlan plan, IEnumerable<RouteGrantEntity> grants)
    {
        var ids = plan.Resources.SelectMany(r => r.PhysicalConflictIds).ToHashSet(StringComparer.Ordinal);
        foreach (var grant in grants.Where(g => g.Status == "InTransit"))
        {
            var held = JsonSerializer.Deserialize<RoutePlan>(grant.PlanJson, JsonOptions);
            if (held == null || grant.VehicleId == plan.Input.Vehicle.VehicleId ||
                held.Resources.Any(r => r.PhysicalConflictIds.Any(ids.Contains))) return true;
        }
        return false;
    }

    public Task<RouteReservationResult> DispatchAsync(Guid operationId, long epoch, Guid tokenId,
        RouteOwnerIdentity owner, VirtualFleet fleet, FleetMove expected, CancellationToken cancellationToken = default)
    {
        if (fleet == null || expected == null) return Task.FromResult(Rejected("InvalidProposal"));
        return AppendDispatchAsync(operationId, new(tokenId, epoch, WriterId, _configuration!, owner, expected, null),
            fleet, cancellationToken);
    }

    public Task<RouteReservationResult> RecordFeedbackAsync(Guid operationId, long epoch, VirtualFeedback report,
        CancellationToken cancellationToken = default)
    {
        if (report == null || !ValidIdentifier(report.Node) || !ValidIdentifier(report.Source) ||
            !ValidIdentifier(report.MapHash) || !Enum.IsDefined(report.Kind)) return Task.FromResult(Rejected("InvalidFeedback"));
        return AppendDispatchAsync(operationId, new(report.TokenId, epoch, WriterId, _configuration!, report.Owner, null, report),
            null, cancellationToken);
    }

    private async Task<RouteReservationResult> AppendDispatchAsync(Guid operation, DispatchEntry entry,
        VirtualFleet? fleet, CancellationToken ct)
    {
        if (!ValidConfiguration() || !ValidOwner(entry.Owner) || operation == Guid.Empty ||
            entry.Token == Guid.Empty || entry.Epoch <= 0) return Rejected("InvalidDispatch");
        EnsureIndependentUnitOfWork();
        var action = fleet == null ? ReportAction : IssueAction;
        var target = entry.Token.ToString("D");
        var body = Serialize(entry);
        if (body.Length > MaximumJsonCharacters) return Rejected("InvalidDispatch");
        await using var tx = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var authority = await LockAndReloadAuthorityAsync(ct);
        if (authority == null) return Rejected("InvalidAuthorityHistory");
        if (entry.Report != null && await _database.OperationReceipts.AsNoTracking()
            .AnyAsync(r => r.OperationId == operation && r.Action == QuarantineAction, ct))
            action = QuarantineAction;
        var replay = await FindReceiptAsync(operation, action, target, body, ct);
        if (replay != null) return replay;
        var now = CurrentUtcTicks();
        if (!CurrentWriter(authority, entry.Epoch, now)) return Rejected("StaleWriter");
        var grant = await _database.Grants.SingleOrDefaultAsync(g => g.TokenId == entry.Token, ct);
        if (grant == null || !Owns(grant, entry.Owner)) return Rejected("OwnerMismatch");
        var occurrences = await _database.Occurrences.AsNoTracking().Where(o => o.TokenId == entry.Token).ToListAsync(ct);
        var maps = await LoadProtectedMapsAsync([grant], occurrences, ct);
        if (maps == null || grant.ResolvedAtUtcTicks != null) return Rejected("ProtectedHistoryCorrupt");
        var plan = JsonSerializer.Deserialize<RoutePlan>(grant.PlanJson, JsonOptions)!;
        var original = JsonSerializer.Deserialize<GrantBody>(grant.RequestBodyJson, JsonOptions)!;
        if (original.Policy != entry.Policy) return Rejected("PolicyMismatch");
        string status;
        if (fleet != null)
        {
            if (!authority.Ready || authority.RecoveryRequired || grant.Epoch != entry.Epoch ||
                original.WriterId != WriterId || grant.ActorId != ActorId) return Rejected("DispatchFenced");
            if (grant.Status != "Reserved" || await _database.OperationReceipts.AnyAsync(
                r => r.Action == IssueAction && r.TargetId == target, ct)) return Rejected("AlreadyDispatched");
            if (fleet.FirstLeg(entry.Move!) is not { } proposal || Serialize(proposal.Plan) != grant.PlanJson ||
                proposal.Map.Hash != grant.MapHash) return Rejected("ProposalChanged");
            if (!CurrentSnapshotFresh(plan, now)) return Rejected("StaleSnapshot");
            if (original.Windows.Any(w => now < w.StartUtc.UtcTicks || now >= w.EndUtc.UtcTicks))
                return Rejected("OutsideDispatchWindow");
            if (entry.Move!.Service || plan.Edges.Any(e => proposal.Map.Definition.Edges.Any(
                edge => edge.Id == e.EdgeId && edge.Direction == TravelDirection.Lift)) ||
                plan.Resources.Any(r => r.Kind is ResourceKind.Hoist or ResourceKind.HoistPort))
                return Rejected("ServiceRequired");
            if (await HoistOccupiedAsync(plan, ct)) return Rejected("HoistOccupied");
            var active = await UnresolvedGrants().AsNoTracking().ToListAsync(ct);
            if (active.Any(g => g.Status is not ("Reserved" or "InTransit")) || BlocksInTransit(plan, active))
                return Rejected("ResourceConflict");
            grant.Status = "InTransit";
            status = "Issued";
        }
        else
        {
            if (grant.Status != "InTransit") return Rejected("NotDispatched");
            var current = await RebuildAsync(grant, plan, ct);
            var next = Advance(current, plan, entry.Report!);
            if (next == null || (grant.Epoch != entry.Epoch &&
                entry.Report!.Kind is not (FeedbackKind.Timeout or FeedbackKind.QueryPosition)))
            {
                var denied = Rejected(next == null ? "FeedbackMismatch" : "RecoveryRequired");
                AddReceipt(operation, QuarantineAction, target, body, denied, now);
                using (_database.BeginOwnerMutation())
                    await _database.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return denied;
            }
            status = next.Status;
        }

        var result = new RouteReservationResult(fleet == null ? RouteReservationDecision.FeedbackRecorded :
            RouteReservationDecision.Dispatched, entry.Token, entry.Epoch, status);
        AddReceipt(operation, action, target, body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static DispatchState? Advance(DispatchState state, RoutePlan plan, VirtualFeedback report)
    {
        if (report.Version != state.Version || report.Sequence <= state.Sequence || report.Owner != state.Owner ||
            report.TokenId != state.TokenId || report.CommandId != state.CommandId || report.Source != state.Source ||
            report.MapHash != state.MapHash || state.Status == "ArrivedHeld") return null;
        var index = state.Occurrence;
        var status = report.Kind switch
        {
            FeedbackKind.Accepted when state.Status == "Issued" && report.Node == state.Node => "Accepted",
            FeedbackKind.Timeout when state.Status != "Unknown" && report.Node == state.Node => "Unknown",
            FeedbackKind.QueryPosition when state.Status == "Unknown" && report.Node == state.Node => "Located",
            FeedbackKind.QueryPosition when state.Status == "Unknown" => "Moving",
            FeedbackKind.Position when state.Status != "Unknown" => "Moving",
            _ => null
        };
        if (status == null) return null;
        if (status == "Moving")
        {
            if (++index >= plan.NodeIds.Length || plan.NodeIds[index] != report.Node) return null;
            if (index == plan.Edges.Length) status = "ArrivedHeld";
        }
        return state with
        {
            Status = status,
            Version = checked(state.Version + 1),
            Sequence = report.Sequence,
            Node = report.Node,
            Occurrence = index
        };
    }

    public async Task<DispatchState?> ReadDispatchAsync(Guid tokenId, CancellationToken ct = default)
    {
        if (!ValidConfiguration() || tokenId == Guid.Empty) return null;
        EnsureIndependentUnitOfWork();
        await using var tx = await _database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await _database.Grants.AsNoTracking().SingleOrDefaultAsync(g => g.TokenId == tokenId, ct);
        if (grant == null) return null;
        var transferred = grant.Status == "Released" && grant.ResolutionEvidenceId != null;
        if (!transferred && grant.Status != "InTransit") return null;
        var occurrences = await _database.Occurrences.AsNoTracking().Where(o => o.TokenId == tokenId).ToListAsync(ct);
        if (await LoadProtectedMapsAsync([grant], occurrences, ct) == null)
            throw new InvalidDataException("Invalid protected route.");
        var plan = JsonSerializer.Deserialize<RoutePlan>(grant.PlanJson, JsonOptions)
            ?? throw new InvalidDataException("Missing plan.");
        var result = await RebuildAsync(grant, plan, ct);
        if (transferred)
        {
            if (!Guid.TryParseExact(grant.ResolutionEvidenceId, "D", out var evidence) ||
                !await _database.OperationReceipts.AnyAsync(r => r.OperationId == evidence && r.Action == HoistLog, ct) ||
                !(await HoistsAsync(ct)).Any(v => v.Trip.ApproachToken == tokenId &&
                    v.Stage is HoistStage.FromDesEp or HoistStage.Completed))
                throw new InvalidDataException("Missing transfer evidence.");
            result = result with { Status = "Transferred" };
        }
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<DispatchState> RebuildAsync(RouteGrantEntity grant, RoutePlan plan, CancellationToken ct)
    {
        var target = grant.TokenId.ToString("D");
        var receipts = await _database.OperationReceipts.AsNoTracking()
            .Where(r => r.TargetId == target && (r.Action == IssueAction || r.Action == ReportAction)).ToListAsync(ct);
        var audits = await _database.Audits.AsNoTracking()
            .Where(r => r.TargetId == target && (r.Action == IssueAction || r.Action == ReportAction))
            .ToDictionaryAsync(r => r.OperationId, ct);
        if (receipts.Count != audits.Count) throw new InvalidDataException("Incomplete dispatch history.");
        var entries = receipts.Select(r => (Receipt: r, Entry: JsonSerializer.Deserialize<DispatchEntry>(r.BodyJson, JsonOptions)
            ?? throw new InvalidDataException("Missing dispatch evidence."))).OrderBy(x => x.Entry.Report?.Version ?? 0);
        DispatchState? state = null;
        foreach (var (receipt, entry) in entries)
        {
            if (!audits.TryGetValue(receipt.OperationId, out var audit) || audit.BodyJson != receipt.BodyJson ||
                audit.ActorId != receipt.ActorId || audit.Action != receipt.Action || entry.Token != grant.TokenId ||
                audit.CreatedAtUtcTicks != receipt.CreatedAtUtcTicks || entry.Policy != _configuration ||
                !Owns(grant, entry.Owner)) throw new InvalidDataException("Dispatch audit mismatch.");
            if (state == null && receipt.Action == IssueAction && entry.Move?.PlanHash == plan.InputHash &&
                entry.Epoch == grant.Epoch && entry.Report == null)
            {
                state = new(receipt.OperationId, grant.TokenId, 1, plan.Input.Vehicle.Sequence, "Issued", 0,
                    plan.NodeIds[0], entry.Owner, grant.MapHash, plan.Input.Vehicle.Source);
            }
            else if (state != null && receipt.Action == ReportAction && entry.Report != null)
            {
                state = Advance(state, plan, entry.Report) ?? throw new InvalidDataException("Invalid feedback history.");
            }
            else throw new InvalidDataException("Invalid dispatch history.");
        }
        return state ?? throw new InvalidDataException("Missing dispatch history.");
    }
}
