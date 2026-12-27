namespace Wes.Orchestration.Infrastructure.Persistence;

internal sealed class TransportOwnerLockEntity
{
    public Guid TenantId { get; set; }
}

internal sealed class TransportOrderEntity
{
    public Guid TenantId { get; set; }
    public string TransportId { get; set; } = "";
    public Guid IntentId { get; set; }
    public Guid ExecutionId { get; set; }
    public string ContainerId { get; set; } = "";
    public string CompletionId { get; set; } = "";
    public string InitialJson { get; set; } = "";
    public long Version { get; set; }
    public Guid? WmsEventId { get; set; }
    public Guid? WmsIntentId { get; set; }
    public string? WmsEnvelopeJson { get; set; }
    public Guid? WmsCompletionEventId { get; set; }
    public Guid? WmsSynchronizationOperationId { get; set; }
    public Guid? WmsAdmissionOperationId { get; set; }
}

internal sealed class TransportContainerClaimEntity
{
    public Guid TenantId { get; set; }
    public string ContainerId { get; set; } = "";
    public string TransportId { get; set; } = "";
}

internal sealed class TransportJournalEntity
{
    public Guid TenantId { get; set; }
    public string TransportId { get; set; } = "";
    public int Sequence { get; set; }
    public string Kind { get; set; } = "";
    public long ExpectedVersion { get; set; }
    public long ResultVersion { get; set; }
    public Guid OperationId { get; set; }
    public string PayloadJson { get; set; } = "";
}

internal sealed class TransportOperationReceiptEntity
{
    public Guid TenantId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public long? ExpectedVersion { get; set; }
    public string BodyJson { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed class TransportAuditEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string BodyJson { get; set; } = "";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed class TransportOutboxEntity
{
    public Guid TenantId { get; set; }
    public Guid? OperationId { get; set; }
    public string MessageKind { get; set; } = "";
    public int MessageSequence { get; set; }
    public string MessageId { get; set; } = "";
    public string TransportId { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public string State { get; set; } = "Pending";
    public long CreatedAtUtcTicks { get; set; }
}

internal sealed record StoredLeg(int Sequence, string PackId, long PackVersion, string Source, string Destination);

internal sealed record StoredHandover(
    string LinkId,
    long LinkVersion,
    int FromLegSequence,
    int ToLegSequence,
    string FromPackId,
    string FromLocation,
    string ToPackId,
    string ToLocation,
    Guid TokenId);

internal sealed record StoredTransportPlan(
    string Source,
    string Destination,
    long SelectionPriority,
    IReadOnlyList<StoredLeg> Legs,
    IReadOnlyList<StoredHandover> Handovers);

internal sealed record StoredJournalPayload(
    int Sequence,
    long ExpectedVersion,
    long ResultVersion,
    Guid OperationId,
    string Kind,
    string PayloadJson);
