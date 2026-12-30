using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Wes.Wcs.FourWay.Routing.Persistence;

public sealed record RouteOwnerIdentity(string TaskId, string LegId, string VehicleId);

public sealed partial class RouteReservationOwner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaximumJsonCharacters = 1_000_000;
    private static readonly TimeSpan MaximumFixtureDuration = TimeSpan.FromDays(1);
    private readonly RouteReservationDbContext _database;
    private readonly VirtualReservationConfiguration? _configuration;
    private readonly TimeProvider _clock;

    public RouteReservationOwner(
        RouteReservationDbContext database,
        VirtualReservationConfiguration? configuration,
        Guid actorId,
        string writerId,
        TimeProvider? clock = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (actorId == Guid.Empty) throw new ArgumentException("FourWay Route requires a fixed trusted actor.", nameof(actorId));
        ValidateIdentifier(writerId, nameof(writerId));
        ActorId = actorId;
        WriterId = writerId;
        _configuration = configuration;
        _clock = clock ?? TimeProvider.System;
    }

    public Guid TenantId => _database.TenantId;
    public string PackId => _database.PackId;
    public Guid ActorId { get; }
    public string WriterId { get; }

    public async Task<RouteReservationResult> AcquireWriterAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty || !ValidConfiguration()) return Rejected("InvalidConfigurationOrOperation");
        if (!TryLeaseExpiry(CurrentUtcTicks(), out _)) return Rejected("UnrepresentableLease");
        EnsureIndependentUnitOfWork();
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var authority = await LockAndReloadAuthorityAsync(cancellationToken);
        if (authority is null) return Rejected("InvalidAuthorityHistory");
        var now = CurrentUtcTicks();
        var body = Serialize(new { WriterId, Policy = _configuration });
        var replay = await FindReceiptAsync(operationId, "AcquireWriter", PackId, body, cancellationToken);
        if (replay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return replay;
        }

        if (!TryLeaseExpiry(now, out var expires)) return Rejected("UnrepresentableLease");
        RouteReservationResult result;
        if (authority.WriterId is not null && authority.LeaseExpiresUtcTicks > now)
        {
            if (!string.Equals(authority.WriterId, WriterId, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return Rejected("LiveWriter");
            }

            authority.LeaseExpiresUtcTicks = expires;
            result = new(authority.RecoveryRequired ? RouteReservationDecision.RecoveryRequired : RouteReservationDecision.Renewed,
                Epoch: authority.Epoch, Status: authority.RecoveryRequired ? "RecoveryRequired" : "Ready");
        }
        else
        {
            if (authority.Epoch == long.MaxValue) return Rejected("EpochExhausted");
            authority.Epoch = checked(authority.Epoch + 1);
            authority.WriterId = WriterId;
            authority.LeaseExpiresUtcTicks = expires;
            authority.RecoveryRequired = await HasUnresolvedProtectionAsync(cancellationToken);
            authority.Ready = !authority.RecoveryRequired;
            result = new(authority.RecoveryRequired ? RouteReservationDecision.RecoveryRequired : RouteReservationDecision.Acquired,
                Epoch: authority.Epoch, Status: authority.RecoveryRequired ? "RecoveryRequired" : "Ready");
        }

        AddReceipt(operationId, "AcquireWriter", PackId, body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public Task<RouteReservationResult> ReserveNextAsync(VirtualFleet fleet, FleetMove expected,
        Guid operationId, Guid requestId, long expectedEpoch, string legId,
        ImmutableArray<ReservationWindow> windows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        cancellationToken.ThrowIfCancellationRequested();
        if (fleet.FirstLeg(expected) is not { } proposal)
            return Task.FromResult(Rejected("ProposalChanged"));
        return GrantAsync(operationId, requestId, expectedEpoch, legId, proposal.Map, proposal.Plan,
            windows, cancellationToken: cancellationToken);
    }

    public async Task<RouteReservationResult> GrantAsync(
        Guid operationId,
        Guid requestId,
        long expectedEpoch,
        string legId,
        Topology topology,
        RoutePlan plan,
        ImmutableArray<ReservationWindow> windows,
        ImmutableArray<ResourceLineage> lineage = default,
        bool compatibleContinue = false,
        CancellationToken cancellationToken = default)
    {
        if (!ValidConfiguration() || operationId == Guid.Empty || requestId == Guid.Empty || expectedEpoch <= 0
            || topology is null || plan is null || !ValidIdentifier(legId)
            || !ValidateCandidateSafely(requestId, expectedEpoch, topology, plan, legId, windows, lineage, compatibleContinue,
                out var buffered, out var body))
            return Rejected("InvalidCandidateOrConfiguration");

        EnsureIndependentUnitOfWork();
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var authority = await LockAndReloadAuthorityAsync(cancellationToken);
        if (authority is null) return Rejected("InvalidAuthorityHistory");
        var now = CurrentUtcTicks();
        var receiptReplay = await FindReceiptAsync(operationId, "Grant", requestId.ToString("D"), body!, cancellationToken);
        if (receiptReplay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return receiptReplay;
        }

        var existingRequest = await _database.Grants.AsNoTracking().SingleOrDefaultAsync(
            row => row.RequestId == requestId, cancellationToken);
        if (existingRequest is not null)
        {
            if (existingRequest.ActorId != ActorId || !string.Equals(existingRequest.RequestBodyJson, body, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return new(RouteReservationDecision.Conflict, Failure: "RequestIdentityMismatch");
            }
            var alias = new RouteReservationResult(RouteReservationDecision.Replayed, existingRequest.TokenId, existingRequest.Epoch, "Historical");
            AddReceipt(operationId, "Grant", requestId.ToString("D"), body!, alias, now);
            using (_database.BeginOwnerMutation())
                await _database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return alias;
        }

        if (!CurrentWriter(authority, expectedEpoch, now) || authority.RecoveryRequired || !authority.Ready)
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected(authority.RecoveryRequired ? "RecoveryRequired" : "StaleWriter");
        }
        if (!CurrentSnapshotFresh(plan, now))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("StaleSnapshot");
        }

        if (await HoistOccupiedAsync(plan, cancellationToken)) return Rejected("HoistOccupied");
        var mapBody = Serialize(topology.Definition);
        var existingMap = await _database.Maps.AsNoTracking().SingleOrDefaultAsync(
            row => row.VersionId == topology.Definition.VersionId, cancellationToken);
        if (existingMap is not null
            && (!string.Equals(existingMap.Hash, topology.Hash, StringComparison.Ordinal)
                || !string.Equals(existingMap.BodyJson, mapBody, StringComparison.Ordinal)))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("MapVersionRebound");
        }

        var activeGrants = await UnresolvedGrants().ToListAsync(cancellationToken);
        if (activeGrants.Any(row => row.Status is not ("Reserved" or "Unknown" or "InTransit") || row.ResolvedAtUtcTicks.HasValue))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("ProtectedHistoryCorrupt");
        }

        if (!await ReviewMapContinuityAsync(activeGrants, topology, lineage, compatibleContinue, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("DrainAffectedOrIncompatibleLineage");
        }

        var activeOccurrences = await _database.Occurrences.IgnoreQueryFilters().AsNoTracking()
            .Join(UnresolvedGrants(),
                occurrence => new { occurrence.TenantId, occurrence.TokenId },
                grant => new { grant.TenantId, grant.TokenId },
                (occurrence, _) => occurrence)
            .ToListAsync(cancellationToken);
        var newToken = Guid.NewGuid();
        var protectedMaps = await LoadProtectedMapsAsync(activeGrants, activeOccurrences, cancellationToken);
        if (protectedMaps is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("ProtectedHistoryCorrupt");
        }
        protectedMaps[topology.Definition.VersionId] = topology;
        if (BlocksInTransit(plan, activeGrants) || !CheckCapacityAndDirection(topology, protectedMaps, activeGrants, activeOccurrences, newToken, plan, buffered))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("ResourceConflict");
        }

        var createdAt = now;
        var planJson = Serialize(plan);
        if (existingMap is null)
            _database.Maps.Add(new RouteMapEntity
            {
                TenantId = TenantId,
                PackId = PackId,
                VersionId = topology.Definition.VersionId,
                Hash = topology.Hash,
                BodyJson = mapBody,
                CreatedAtUtcTicks = createdAt
            });

        _database.Grants.Add(new RouteGrantEntity
        {
            TenantId = TenantId,
            TokenId = newToken,
            RequestId = requestId,
            ActorId = ActorId,
            PackId = PackId,
            TaskId = plan.Input.TaskId,
            LegId = legId,
            VehicleId = plan.Input.Vehicle.VehicleId,
            MapVersionId = topology.Definition.VersionId,
            MapHash = topology.Hash,
            PlanJson = planJson,
            RequestBodyJson = body!,
            Epoch = expectedEpoch,
            Status = "Reserved",
            CreatedAtUtcTicks = createdAt
        });
        var resourceById = topology.Definition.Resources.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var directionByEdge = topology.Definition.Edges.ToDictionary(row => row.Id, row => row.Direction, StringComparer.Ordinal);
        for (var index = 0; index < plan.Resources.Length; index++)
        {
            var occurrence = plan.Resources[index];
            var window = buffered[index];
            _database.Occurrences.Add(new RouteOccurrenceEntity
            {
                TenantId = TenantId,
                PackId = PackId,
                TokenId = newToken,
                Index = index,
                ResourceId = occurrence.ResourceId,
                AtNodeId = occurrence.AtNodeId,
                EdgeId = occurrence.EdgeId,
                Kind = occurrence.Kind.ToString(),
                Capacity = resourceById[occurrence.ResourceId].Capacity,
                PhysicalConflictIdsJson = Serialize(occurrence.PhysicalConflictIds.Order(StringComparer.Ordinal).ToArray()),
                Direction = occurrence.EdgeId is null ? null : directionByEdge[occurrence.EdgeId].ToString(),
                StartUtcTicks = window.StartTicks,
                EndUtcTicks = window.EndTicks
            });
        }

        var result = new RouteReservationResult(RouteReservationDecision.Granted, newToken, expectedEpoch, "Reserved");
        AddReceipt(operationId, "Grant", requestId.ToString("D"), body!, result, createdAt);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<RouteReservationResult> ReleaseAsync(
        Guid operationId, long expectedEpoch, Guid tokenId, RouteOwnerIdentity owner, CancellationToken cancellationToken = default)
    {
        if (!ValidConfiguration() || operationId == Guid.Empty || expectedEpoch <= 0 || tokenId == Guid.Empty || !ValidOwner(owner))
            return Rejected("InvalidRelease");
        var body = Serialize(new { tokenId, owner, expectedEpoch, WriterId, Policy = _configuration });
        EnsureIndependentUnitOfWork();
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var authority = await LockAndReloadAuthorityAsync(cancellationToken);
        if (authority is null) return Rejected("InvalidAuthorityHistory");
        var now = CurrentUtcTicks();
        var replay = await FindReceiptAsync(operationId, "Release", tokenId.ToString("D"), body, cancellationToken);
        if (replay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return replay;
        }
        if (!CurrentWriter(authority, expectedEpoch, now))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("StaleWriter");
        }

        var grant = await _database.Grants.SingleOrDefaultAsync(row => row.TokenId == tokenId, cancellationToken);
        if (grant is null || !Owns(grant, owner))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("OwnerMismatch");
        }
        if (grant.Status == "Released")
        {
            var alias = new RouteReservationResult(RouteReservationDecision.Replayed, tokenId, grant.Epoch, "Historical");
            AddReceipt(operationId, "Release", tokenId.ToString("D"), body, alias, now);
            using (_database.BeginOwnerMutation())
                await _database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return alias;
        }
        if (grant.Status != "Reserved")
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("OnlyNeverDispatchedReservedGrantCanBeReleased");
        }

        grant.Status = "Released";
        grant.ResolvedAtUtcTicks = now;
        var result = new RouteReservationResult(RouteReservationDecision.Released, tokenId, expectedEpoch, "Released");
        AddReceipt(operationId, "Release", tokenId.ToString("D"), body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<RouteReservationResult> ProtectUnknownAsync(
        Guid operationId, long expectedEpoch, Guid tokenId, RouteOwnerIdentity owner, string evidenceId,
        CancellationToken cancellationToken = default)
    {
        if (!ValidConfiguration() || operationId == Guid.Empty || expectedEpoch <= 0 || tokenId == Guid.Empty
            || !ValidOwner(owner) || !ValidIdentifier(evidenceId))
            return Rejected("InvalidProtection");
        var body = Serialize(new { tokenId, owner, evidenceId, expectedEpoch, WriterId, Policy = _configuration });
        EnsureIndependentUnitOfWork();
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var authority = await LockAndReloadAuthorityAsync(cancellationToken);
        if (authority is null) return Rejected("InvalidAuthorityHistory");
        var now = CurrentUtcTicks();
        var replay = await FindReceiptAsync(operationId, "ProtectUnknown", tokenId.ToString("D"), body, cancellationToken);
        if (replay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return replay;
        }
        if (!CurrentWriter(authority, expectedEpoch, now))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("StaleWriter");
        }
        var grant = await _database.Grants.SingleOrDefaultAsync(row => row.TokenId == tokenId, cancellationToken);
        if (grant is null || !Owns(grant, owner) || grant.Status != "Reserved")
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("ProtectionRequiresOwnedReservedGrant");
        }

        grant.Status = "Unknown";
        authority.RecoveryRequired = true;
        authority.Ready = false;
        _database.Protections.Add(new RouteProtectionEntity
        {
            TenantId = TenantId,
            PackId = PackId,
            EventId = Guid.NewGuid(),
            TokenId = tokenId,
            OperationId = operationId,
            Kind = "Unknown",
            EvidenceId = evidenceId,
            CreatedAtUtcTicks = now
        });
        var result = new RouteReservationResult(RouteReservationDecision.Protected, tokenId, expectedEpoch, "Unknown");
        AddReceipt(operationId, "ProtectUnknown", tokenId.ToString("D"), body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<RouteReservationResult> CompleteRecoveryAsync(
        Guid operationId, long expectedEpoch, CancellationToken cancellationToken = default)
    {
        if (!ValidConfiguration() || operationId == Guid.Empty || expectedEpoch <= 0)
            return Rejected("InvalidRecoveryRequest");
        var body = Serialize(new { expectedEpoch, WriterId, Policy = _configuration });
        EnsureIndependentUnitOfWork();
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var authority = await LockAndReloadAuthorityAsync(cancellationToken);
        if (authority is null) return Rejected("InvalidAuthorityHistory");
        var now = CurrentUtcTicks();
        var replay = await FindReceiptAsync(operationId, "CompleteRecovery", PackId, body, cancellationToken);
        if (replay is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return replay;
        }
        if (!CurrentWriter(authority, expectedEpoch, now))
        {
            await transaction.CommitAsync(cancellationToken);
            return Rejected("StaleWriter");
        }
        if (await HasUnresolvedProtectionAsync(cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return new(RouteReservationDecision.RecoveryRequired, Epoch: authority.Epoch, Status: "RecoveryRequired");
        }

        authority.RecoveryRequired = false;
        authority.Ready = true;
        var result = new RouteReservationResult(RouteReservationDecision.Ready, Epoch: expectedEpoch, Status: "Ready");
        AddReceipt(operationId, "CompleteRecovery", PackId, body, result, now);
        using (_database.BeginOwnerMutation())
            await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<RouteAuthorityEntity?> LockAndReloadAuthorityAsync(CancellationToken cancellationToken)
    {
        var tenantBytes = TenantId.ToByteArray();
        await _database.Database.ExecuteSqlRawAsync(
            "INSERT INTO fw_route_authorities (TenantId, PackId, Epoch, RecoveryRequired, Ready) " +
            "VALUES ({0}, {1}, 0, 0, 0) ON DUPLICATE KEY UPDATE PackId = VALUES(PackId)",
            [tenantBytes, PackId], cancellationToken);
        await _database.Authorities.FromSqlRaw(
                "SELECT * FROM fw_route_authorities WHERE TenantId = {0} AND PackId = {1} FOR UPDATE",
                tenantBytes, PackId)
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(cancellationToken);
        _database.ChangeTracker.Clear();
        var authority = await _database.Authorities.IgnoreQueryFilters().AsTracking()
            .SingleAsync(row => row.TenantId == TenantId && row.PackId == PackId, cancellationToken);

        // Epoch zero is a bootstrap placeholder. Never restart fencing while scoped history survives.
        if (authority.Epoch > 0)
        {
            // A broken lease is not an expired lease. Do not repair it by granting a takeover.
            if (!ValidIdentifier(authority.WriterId)
                || authority.LeaseExpiresUtcTicks is not long expiry || expiry <= 0 || expiry > DateTime.MaxValue.Ticks
                || authority.Ready == authority.RecoveryRequired)
                return null;

            return authority;
        }

        if (authority.Epoch < 0 || authority.WriterId is not null || authority.LeaseExpiresUtcTicks is not null
            || authority.Ready || authority.RecoveryRequired
            || await _database.OperationReceipts.AnyAsync(cancellationToken)
            || await _database.Audits.AnyAsync(cancellationToken)
            || await _database.Grants.AnyAsync(cancellationToken)
            || await _database.Occurrences.AnyAsync(cancellationToken)
            || await _database.Protections.AnyAsync(cancellationToken)
            || await _database.Maps.AnyAsync(cancellationToken))
            return null;

        return authority;
    }

    private async Task<RouteReservationResult?> FindReceiptAsync(
        Guid operationId, string action, string target, string body, CancellationToken cancellationToken)
    {
        var existing = await _database.OperationReceipts.AsNoTracking()
            .SingleOrDefaultAsync(row => row.OperationId == operationId, cancellationToken);
        if (existing is null) return null;
        if (existing.ActorId != ActorId || existing.Action != action || existing.TargetId != target
            || !string.Equals(existing.BodyJson, body, StringComparison.Ordinal))
            return new(RouteReservationDecision.Conflict, Failure: "OperationIdentityMismatch");
        var original = JsonSerializer.Deserialize<RouteReservationResult>(existing.ResultJson, JsonOptions)
            ?? throw new InvalidDataException("FourWay Route receipt result is missing.");
        return original with { Decision = RouteReservationDecision.Replayed, Status = "Historical" };
    }

    private void AddReceipt(Guid operationId, string action, string target, string body, RouteReservationResult result, long now)
    {
        var resultJson = Serialize(result);
        _database.OperationReceipts.Add(new RouteOperationReceiptEntity
        {
            TenantId = TenantId,
            PackId = PackId,
            OperationId = operationId,
            ActorId = ActorId,
            Action = action,
            TargetId = target,
            BodyJson = body,
            ResultJson = resultJson,
            CreatedAtUtcTicks = now
        });
        _database.Audits.Add(new RouteAuditEntity
        {
            TenantId = TenantId,
            PackId = PackId,
            AuditId = Guid.NewGuid(),
            OperationId = operationId,
            ActorId = ActorId,
            Action = action,
            TargetId = target,
            BodyJson = body,
            CreatedAtUtcTicks = now
        });
    }

    private bool ValidateCandidateSafely(
        Guid requestId, long expectedEpoch, Topology topology, RoutePlan plan, string legId,
        ImmutableArray<ReservationWindow> windows, ImmutableArray<ResourceLineage> lineage, bool compatibleContinue,
        out ImmutableArray<BufferedWindow> buffered, out string? body)
    {
        buffered = [];
        body = null;
        try { return ValidateCandidate(requestId, expectedEpoch, topology, plan, legId, windows, lineage, compatibleContinue, out buffered, out body); }
        catch (ArgumentException) { return false; }
        catch (JsonException) { return false; }
    }

    private bool ValidateCandidate(
        Guid requestId, long expectedEpoch, Topology topology, RoutePlan plan, string legId, ImmutableArray<ReservationWindow> windows,
        ImmutableArray<ResourceLineage> lineage, bool compatibleContinue,
        out ImmutableArray<BufferedWindow> buffered, out string? body)
    {
        buffered = [];
        body = null;
        if (!ValidIdentifier(legId) || topology.Definition.PackId != PackId
            || !WellFormed(plan) || plan.Status != PlanStatus.Planned || plan.CandidateCount != 1
            || plan.MapVersionId != topology.Definition.VersionId || plan.MapHash != topology.Hash
            || plan.Input.Vehicle.PackId != PackId
            || !PersistableTopology(topology) || !PersistablePlan(plan, legId)
            || plan.Resources.IsDefaultOrEmpty || windows.IsDefault || windows.Length != plan.Resources.Length)
            return false;
        RoutePlan recomputed;
        try { recomputed = DijkstraPlanner.Plan(topology, plan.Input); }
        catch (ArgumentException) { return false; }
        if (!string.Equals(Serialize(recomputed), Serialize(plan), StringComparison.Ordinal)) return false;
        var builder = ImmutableArray.CreateBuilder<BufferedWindow>(windows.Length);
        for (var index = 0; index < windows.Length; index++)
        {
            var window = windows[index];
            if (window is null || window.OccurrenceIndex != index || !UtcPrecision(window.StartUtc) || !UtcPrecision(window.EndUtc)
                || window.StartUtc >= window.EndUtc)
                return false;
            long start;
            long end;
            try
            {
                start = checked(window.StartUtc.UtcTicks - _configuration!.Buffer.Ticks);
                end = checked(window.EndUtc.UtcTicks + _configuration.Buffer.Ticks);
            }
            catch (OverflowException) { return false; }
            if (start < DateTime.MinValue.Ticks || end > DateTime.MaxValue.Ticks || start >= end) return false;
            builder.Add(new(start, end));
        }

        var planJson = Serialize(plan);
        body = Serialize(new GrantBody(requestId, planJson, topology.Hash, legId, windows,
            lineage.IsDefault ? [] : lineage, compatibleContinue, expectedEpoch, WriterId, _configuration!));
        if (planJson.Length > MaximumJsonCharacters || body.Length > MaximumJsonCharacters) return false;
        buffered = builder.ToImmutable();
        return true;
    }

    private bool CurrentSnapshotFresh(RoutePlan plan, long nowTicks)
    {
        var observed = plan.Input.Vehicle.ObservedAt;
        if (!UtcPrecision(observed) || plan.Input.Now.Offset != TimeSpan.Zero || plan.Input.Now.UtcTicks > nowTicks
            || plan.Input.FreshnessLimit <= TimeSpan.Zero || observed.UtcTicks > nowTicks)
            return false;
        return nowTicks - observed.UtcTicks < plan.Input.FreshnessLimit.Ticks;
    }

    private bool TryLeaseExpiry(long now, out long expiry)
    {
        expiry = 0;
        if (_configuration!.LeaseDuration.Ticks > DateTime.MaxValue.Ticks - now) return false;
        expiry = now + _configuration.LeaseDuration.Ticks;
        return true;
    }

    private static bool WellFormed(RoutePlan plan) =>
        plan.Input is { Vehicle: not null } input
        && !input.ClosedEdgeIds.IsDefault && !input.BlockedResourceIds.IsDefault
        && !input.Vehicle.Capabilities.IsDefault && !input.Vehicle.AllowedDirections.IsDefault
        && !plan.NodeIds.IsDefault && !plan.Edges.IsDefault && !plan.Resources.IsDefault
        && !plan.Segments.IsDefault && !plan.Rejections.IsDefault && plan.Cost is not null
        && plan.Resources.Length <= 10000 && plan.Edges.Length <= 10000 && plan.NodeIds.Length <= 10000
        && plan.Segments.Length <= 10000
        && input.Vehicle.Capabilities.All(ValidIdentifier) && input.ClosedEdgeIds.All(ValidIdentifier)
        && input.BlockedResourceIds.All(ValidIdentifier)
        && plan.Edges.All(edge => edge is { Cost: not null })
        && plan.Resources.All(row => row is not null && !row.PhysicalConflictIds.IsDefault)
        && plan.Segments.All(row => row is not null && !row.EdgeIds.IsDefault && !row.ResourceOccurrenceIndices.IsDefault)
        && plan.Rejections.All(row => row is not null);

    private async Task<Dictionary<string, Topology>?> LoadProtectedMapsAsync(
        IReadOnlyCollection<RouteGrantEntity> grants, IReadOnlyCollection<RouteOccurrenceEntity> occurrences,
        CancellationToken cancellationToken)
    {
        var maps = new Dictionary<string, Topology>(StringComparer.Ordinal);
        foreach (var grant in grants)
        {
            try
            {
                if (!maps.TryGetValue(grant.MapVersionId, out var map))
                {
                    var stored = await _database.Maps.AsNoTracking().SingleOrDefaultAsync(
                        row => row.VersionId == grant.MapVersionId, cancellationToken);
                    if (stored is null) return null;
                    var definition = JsonSerializer.Deserialize<TopologyDefinition>(stored.BodyJson, JsonOptions);
                    if (definition is null) return null;
                    map = Topology.Create(definition);
                    if (map.Hash != stored.Hash) return null;
                    maps.Add(grant.MapVersionId, map);
                }
                var body = JsonSerializer.Deserialize<GrantBody>(grant.RequestBodyJson, JsonOptions);
                var plan = JsonSerializer.Deserialize<RoutePlan>(grant.PlanJson, JsonOptions);
                if (body?.Policy is null || plan is null || !WellFormed(plan)
                    || body.Policy.Buffer < TimeSpan.Zero || body.Policy.Buffer > MaximumFixtureDuration
                    || !ValidIdentifier(body.Policy.FixtureId) || !ValidIdentifier(body.Policy.FixtureVersion)
                    || body.PlanJson != grant.PlanJson || body.ExpectedEpoch != grant.Epoch || body.RequestId != grant.RequestId
                    || body.MapHash != map.Hash || grant.MapHash != map.Hash || plan.MapHash != map.Hash
                    || plan.MapVersionId != grant.MapVersionId || body.LegId != grant.LegId
                    || plan.Input.TaskId != grant.TaskId || plan.Input.Vehicle.VehicleId != grant.VehicleId
                    || Serialize(DijkstraPlanner.Plan(map, plan.Input)) != Serialize(plan)
                    || body.Windows.IsDefault || body.Windows.Length != plan.Resources.Length) return null;
                var rows = occurrences.Where(row => row.TokenId == grant.TokenId).OrderBy(row => row.Index).ToArray();
                if (rows.Length != plan.Resources.Length) return null;
                for (var index = 0; index < rows.Length; index++)
                {
                    var row = rows[index];
                    var resource = plan.Resources[index];
                    var window = body.Windows[index];
                    var direction = resource.EdgeId is null ? null : map.Definition.Edges.Single(edge => edge.Id == resource.EdgeId).Direction.ToString();
                    if (window is null || window.OccurrenceIndex != index || row.Index != index || row.PackId != PackId
                        || row.ResourceId != resource.ResourceId || row.AtNodeId != resource.AtNodeId || row.EdgeId != resource.EdgeId
                        || row.Kind != resource.Kind.ToString() || row.Capacity != resource.Capacity || row.Direction != direction
                        || row.StartUtcTicks != checked(window.StartUtc.UtcTicks - body.Policy.Buffer.Ticks)
                        || row.EndUtcTicks != checked(window.EndUtc.UtcTicks + body.Policy.Buffer.Ticks)
                        || row.PhysicalConflictIdsJson != Serialize(resource.PhysicalConflictIds.Order(StringComparer.Ordinal).ToArray())) return null;
                }
            }
            catch (JsonException) { return null; }
            catch (ArgumentException) { return null; }
            catch (OverflowException) { return null; }
        }
        return maps;
    }

    private static bool PersistableTopology(Topology topology)
    {
        var map = topology.Definition;
        return ValidIdentifier(map.PackId) && ValidIdentifier(map.VersionId) && ValidIdentifier(map.LayerId)
            && ValidIdentifier(map.CoordinateSystem) && ValidIdentifier(map.CostUnit)
            && map.Capabilities.All(ValidIdentifier)
            && map.Nodes.All(node => ValidIdentifier(node.Id) && ValidIdentifier(node.PackId) && ValidIdentifier(node.LayerId)
                && node.ResourceIds.All(ValidIdentifier))
            && map.Edges.All(edge => ValidIdentifier(edge.Id) && ValidIdentifier(edge.From) && ValidIdentifier(edge.To)
                && ValidIdentifier(edge.ExecutionSegmentId) && ValidIdentifier(edge.CommandMapping)
                && edge.RequiredCapabilities.All(ValidIdentifier) && edge.ResourceIds.All(ValidIdentifier))
            && map.Resources.All(resource => ValidIdentifier(resource.Id) && resource.PhysicalConflictIds.All(ValidIdentifier))
            && map.PhysicalDomains.All(domain => ValidIdentifier(domain.Id) && ValidIdentifier(domain.GeometryRevision)
                && ValidIdentifier(domain.DeviceBinding));
    }

    private static bool PersistablePlan(RoutePlan plan, string legId) =>
        ValidIdentifier(plan.Input.DecisionId) && ValidIdentifier(plan.Input.TaskId) && ValidIdentifier(legId)
        && ValidIdentifier(plan.Input.GoalId) && ValidIdentifier(plan.Input.Start) && ValidIdentifier(plan.Input.Goal)
        && ValidIdentifier(plan.Input.ExpectedSource) && ValidIdentifier(plan.Input.Vehicle.VehicleId)
        && ValidIdentifier(plan.Input.Vehicle.PackId) && ValidIdentifier(plan.Input.Vehicle.LayerId)
        && ValidIdentifier(plan.Input.Vehicle.MapVersionId) && ValidIdentifier(plan.Input.Vehicle.StateVersion)
        && ValidIdentifier(plan.Input.Vehicle.PositionNodeId) && ValidIdentifier(plan.PlannerVersion)
        && plan.NodeIds.All(ValidIdentifier)
        && plan.Edges.All(edge => ValidIdentifier(edge.EdgeId) && ValidIdentifier(edge.From) && ValidIdentifier(edge.To)
            && ValidIdentifier(edge.SegmentId) && ValidIdentifier(edge.CommandMapping))
        && plan.Resources.All(resource => ValidIdentifier(resource.AtNodeId) && ValidIdentifier(resource.ResourceId)
            && (resource.EdgeId is null || ValidIdentifier(resource.EdgeId))
            && resource.PhysicalConflictIds.All(ValidIdentifier))
        && plan.Segments.All(segment => ValidIdentifier(segment.SegmentId) && ValidIdentifier(segment.CommandMapping)
            && segment.EdgeIds.All(ValidIdentifier));

    private async Task<bool> ReviewMapContinuityAsync(
        IReadOnlyCollection<RouteGrantEntity> activeGrants, Topology topology, ImmutableArray<ResourceLineage> lineage,
        bool compatibleContinue, CancellationToken cancellationToken)
    {
        var priorVersions = activeGrants.Select(row => row.MapVersionId)
            .Where(version => version != topology.Definition.VersionId).Distinct(StringComparer.Ordinal).ToArray();
        if (priorVersions.Length == 0) return true;
        if (!compatibleContinue || !_configuration!.AllowCompatibleContinue || lineage.IsDefaultOrEmpty) return false;
        foreach (var version in priorVersions.Order(StringComparer.Ordinal))
        {
            var map = await _database.Maps.AsNoTracking().SingleOrDefaultAsync(row => row.VersionId == version, cancellationToken);
            if (map is null || map.Hash.Length != 64) return false;
            var definition = JsonSerializer.Deserialize<TopologyDefinition>(map.BodyJson, JsonOptions);
            if (definition is null) return false;
            var oldMap = Topology.Create(definition);
            if (oldMap.Hash != map.Hash || PhysicalConflictMap.Review(oldMap, topology, lineage) is not
                { CoverageValid: true, SemanticallyCompatible: true })
                return false;
        }
        return true;
    }

    private bool CheckCapacityAndDirection(
        Topology topology, IReadOnlyDictionary<string, Topology> maps, IReadOnlyCollection<RouteGrantEntity> activeGrants,
        IReadOnlyCollection<RouteOccurrenceEntity> activeOccurrences, Guid newToken, RoutePlan plan,
        ImmutableArray<BufferedWindow> newWindows)
    {
        var activeTokens = activeGrants.Select(row => row.TokenId).ToHashSet();
        var domainById = topology.Definition.PhysicalDomains.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var all = new List<OccurrenceView>();
        foreach (var row in activeOccurrences)
        {
            if (!activeTokens.Contains(row.TokenId)) continue;
            var domains = JsonSerializer.Deserialize<string[]>(row.PhysicalConflictIdsJson, JsonOptions)
                ?? throw new InvalidDataException("FourWay Route occurrence has no physical domains.");
            var grant = activeGrants.Single(item => item.TokenId == row.TokenId);
            var edgeCapacity = row.EdgeId is null ? int.MaxValue : maps[grant.MapVersionId].Definition.Edges.Single(edge => edge.Id == row.EdgeId).Capacity;
            all.Add(new(row.TokenId, grant.MapVersionId, grant.VehicleId, row.ResourceId, row.EdgeId, edgeCapacity, domains,
                row.Direction is null ? null : Enum.Parse<TravelDirection>(row.Direction, false),
                row.StartUtcTicks, row.EndUtcTicks, row.Capacity));
        }
        var resourceById = topology.Definition.Resources.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var directionByEdge = topology.Definition.Edges.ToDictionary(row => row.Id, row => row.Direction, StringComparer.Ordinal);
        for (var index = 0; index < plan.Resources.Length; index++)
        {
            var occurrence = plan.Resources[index];
            if (!resourceById.TryGetValue(occurrence.ResourceId, out var resource)
                || occurrence.Capacity != resource.Capacity
                || !occurrence.PhysicalConflictIds.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(resource.PhysicalConflictIds))
                return false;
            TravelDirection? direction = occurrence.EdgeId is null ? null : directionByEdge[occurrence.EdgeId];
            var window = newWindows[index];
            var edgeCapacity = occurrence.EdgeId is null ? int.MaxValue : topology.Definition.Edges.Single(edge => edge.Id == occurrence.EdgeId).Capacity;
            all.Add(new(newToken, topology.Definition.VersionId, plan.Input.Vehicle.VehicleId, occurrence.ResourceId, occurrence.EdgeId, edgeCapacity,
                occurrence.PhysicalConflictIds.ToArray(), direction, window.StartTicks, window.EndTicks, resource.Capacity));
        }

        foreach (var group in all.GroupBy(item => (item.MapVersionId, item.ResourceId)))
        {
            var capacities = group.Select(item => item.Capacity).Distinct().ToArray();
            if (capacities.Length != 1) return false;
            var capacity = capacities[0];
            if (PeakOccupancy(group, capacity, perLogicalResource: true)) return false;
        }
        foreach (var group in all.Where(row => row.EdgeId is not null).GroupBy(row => (row.MapVersionId, row.EdgeId)))
            if (PeakOccupancy(group, group.Min(row => row.EdgeCapacity), perLogicalResource: false)) return false;

        var allDomains = all.SelectMany(item => item.PhysicalIds.Select(id => (Occurrence: item, Id: id))).ToArray();
        foreach (var group in allDomains.GroupBy(item => item.Id, StringComparer.Ordinal))
        {
            if (!domainById.TryGetValue(group.Key, out var domain)) return false;
            var occurrences = group.Select(item => item.Occurrence).ToArray();
            if (PeakOccupancy(occurrences, domain.Capacity, perLogicalResource: false)) return false;
            if (domain.OpposingSharing) continue;
            for (var left = 0; left < occurrences.Length; left++)
                for (var right = left + 1; right < occurrences.Length; right++)
                {
                    var a = occurrences[left];
                    var b = occurrences[right];
                    if (a.TokenId == b.TokenId && a.VehicleId == b.VehicleId) continue;
                    if (!Overlap(a.StartTicks, a.EndTicks, b.StartTicks, b.EndTicks)) continue;
                    if (a.Direction is null || b.Direction is null) return false;
                    if (Opposite(a.Direction.Value, b.Direction.Value)) return false;
                }
        }
        return true;
    }

    private static bool PeakOccupancy(IEnumerable<OccurrenceView> rows, int capacity, bool perLogicalResource)
    {
        var occupants = rows.GroupBy(row => (
            row.TokenId,
            row.VehicleId,
            ResourceId: perLogicalResource ? row.ResourceId : ""));
        var events = new List<(long Ticks, int Delta)>();
        foreach (var occupant in occupants)
        {
            var ordered = occupant.OrderBy(row => row.StartTicks).ThenBy(row => row.EndTicks).ToArray();
            if (ordered.Length == 0) continue;
            var start = ordered[0].StartTicks;
            var end = ordered[0].EndTicks;
            foreach (var row in ordered.Skip(1))
            {
                if (row.StartTicks <= end) end = Math.Max(end, row.EndTicks);
                else
                {
                    events.Add((start, 1));
                    events.Add((end, -1));
                    start = row.StartTicks;
                    end = row.EndTicks;
                }
            }
            events.Add((start, 1));
            events.Add((end, -1));
        }
        var occupied = 0;
        foreach (var item in events.OrderBy(value => value.Ticks).ThenBy(value => value.Delta))
        {
            occupied += item.Delta;
            if (occupied > capacity) return true;
        }
        return false;
    }

    // MySQL binary collations can still ignore trailing spaces in equality comparisons.
    private IQueryable<RouteGrantEntity> UnresolvedGrants() =>
        _database.Grants.AsNoTracking().Where(row =>
            row.Status != "Released" || row.Status.Length != "Released".Length
            || !row.ResolvedAtUtcTicks.HasValue || row.ResolvedAtUtcTicks < row.CreatedAtUtcTicks
            || row.ResolvedAtUtcTicks < DateTime.MinValue.Ticks || row.ResolvedAtUtcTicks > DateTime.MaxValue.Ticks);

    private async Task<bool> HasUnresolvedProtectionAsync(CancellationToken cancellationToken) =>
        await UnresolvedGrants().AnyAsync(cancellationToken) ||
        (await HoistsAsync(cancellationToken)).Any(v => v.Command != null);

    private bool CurrentWriter(RouteAuthorityEntity authority, long expectedEpoch, long nowTicks) =>
        authority.WriterId == WriterId && authority.Epoch == expectedEpoch && authority.LeaseExpiresUtcTicks > nowTicks;

    private bool ValidConfiguration() => _configuration is not null
        && _configuration.Enabled && _configuration.IsVirtual
        && ValidIdentifier(_configuration.FixtureId) && ValidIdentifier(_configuration.FixtureVersion)
        && _configuration.LeaseDuration > TimeSpan.Zero
        && _configuration.LeaseDuration <= MaximumFixtureDuration
        && _configuration.Buffer >= TimeSpan.Zero
        && _configuration.Buffer <= MaximumFixtureDuration;

    private long CurrentUtcTicks()
    {
        var now = _clock.GetUtcNow();
        return now.UtcTicks;
    }

    private bool ValidOwner(RouteOwnerIdentity owner) => owner is not null
        && ValidIdentifier(owner.TaskId) && ValidIdentifier(owner.LegId) && ValidIdentifier(owner.VehicleId);

    private static bool Owns(RouteGrantEntity grant, RouteOwnerIdentity owner) =>
        grant.TaskId == owner.TaskId && grant.LegId == owner.LegId && grant.VehicleId == owner.VehicleId;

    private static bool UtcPrecision(DateTimeOffset value) =>
        value.Offset == TimeSpan.Zero && value.UtcTicks % 10 == 0;

    private static bool ValidIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value == value.Trim() && value.Length <= 128
        && !value.Any(character => char.IsControl(character) || char.IsSurrogate(character));

    private static void ValidateIdentifier(string value, string name)
    {
        if (!ValidIdentifier(value)) throw new ArgumentException("FourWay Route identity must be nonempty, exact and bounded.", name);
    }

    private static bool Opposite(TravelDirection left, TravelDirection right) =>
        left == TravelDirection.Forward && right == TravelDirection.Reverse
        || left == TravelDirection.Reverse && right == TravelDirection.Forward;

    private static bool Overlap(long leftStart, long leftEnd, long rightStart, long rightEnd) =>
        leftStart < rightEnd && rightStart < leftEnd;

    private static string Serialize<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        if (json.Length > MaximumJsonCharacters)
            throw new ArgumentException("FourWay Route JSON exceeds the bounded persistence size.");
        return json;
    }

    private void EnsureIndependentUnitOfWork()
    {
        if (_database.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("FourWay Route owner rejects caller-managed and ambient transactions.");
        if (_database.ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("FourWay Route owner requires a clean independent DbContext.");
    }

    private static RouteReservationResult Rejected(string failure) =>
        new(RouteReservationDecision.Rejected, Failure: failure);

    private sealed record GrantBody(Guid RequestId, string PlanJson, string MapHash, string LegId,
        ImmutableArray<ReservationWindow> Windows, ImmutableArray<ResourceLineage> Lineage, bool CompatibleContinue,
        long ExpectedEpoch, string WriterId, VirtualReservationConfiguration Policy);
    private sealed record BufferedWindow(long StartTicks, long EndTicks);
    private sealed record OccurrenceView(
        Guid TokenId, string MapVersionId, string VehicleId, string ResourceId, string? EdgeId, int EdgeCapacity,
        string[] PhysicalIds, TravelDirection? Direction,
        long StartTicks, long EndTicks, int Capacity);
}
