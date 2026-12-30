namespace Wes.Wcs.FourWay.Routing.Persistence;

internal sealed class RouteAuthorityEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public long Epoch { get; set; }
    public string? WriterId { get; set; }
    public long? LeaseExpiresUtcTicks { get; set; }
    public bool RecoveryRequired { get; set; }
    public bool Ready { get; set; }
}

internal sealed class RouteMapEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string Hash { get; set; } = "";
    public string BodyJson { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed class RouteGrantEntity
{
    public Guid TenantId { get; set; }
    public Guid TokenId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ActorId { get; set; }
    public string PackId { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string LegId { get; set; } = "";
    public string VehicleId { get; set; } = "";
    public string MapVersionId { get; set; } = "";
    public string MapHash { get; set; } = "";
    public string PlanJson { get; set; } = "";
    public string RequestBodyJson { get; set; } = "";
    public long Epoch { get; set; }
    public string Status { get; set; } = "Reserved";
    public long CreatedAtUtcTicks { get; set; }
    public long? ResolvedAtUtcTicks { get; set; }
    public string? ResolutionEvidenceId { get; set; }
}

internal sealed class RouteOccurrenceEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public Guid TokenId { get; set; }
    public int Index { get; set; }
    public string ResourceId { get; set; } = "";
    public string AtNodeId { get; set; } = "";
    public string? EdgeId { get; set; }
    public string Kind { get; set; } = "";
    public int Capacity { get; set; }
    public string PhysicalConflictIdsJson { get; set; } = "";
    public string? Direction { get; set; }
    public long StartUtcTicks { get; set; }
    public long EndUtcTicks { get; set; }
}

internal sealed class RouteOperationReceiptEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string BodyJson { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed class RouteAuditEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public Guid AuditId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string BodyJson { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed class RouteProtectionEntity
{
    public Guid TenantId { get; set; }
    public string PackId { get; set; } = "";
    public Guid EventId { get; set; }
    public Guid TokenId { get; set; }
    public Guid OperationId { get; set; }
    public string Kind { get; set; } = "";
    public string EvidenceId { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

public sealed record VirtualReservationConfiguration(
    bool Enabled,
    bool IsVirtual,
    TimeSpan LeaseDuration,
    TimeSpan Buffer,
    string FixtureId,
    string FixtureVersion,
    bool AllowCompatibleContinue = false);

public sealed record ReservationWindow(int OccurrenceIndex, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public enum RouteReservationDecision
{
    Acquired,
    Renewed,
    Granted,
    Released,
    Protected,
    Ready,
    Replayed,
    Conflict,
    Rejected,
    RecoveryRequired,
    Dispatched,
    FeedbackRecorded,
    HoistRecorded
}

public sealed record RouteReservationResult(
    RouteReservationDecision Decision,
    Guid? TokenId = null,
    long? Epoch = null,
    string? Status = null,
    string? Failure = null);
