namespace Wes.Orchestration.Contracts;

public sealed record WmsInboundTransportIntent(
    Guid EventId,
    int SchemaVersion,
    Guid TenantId,
    Guid IntentId,
    Guid DocumentId,
    Guid LineId,
    Guid ExecutionId,
    Guid WarehouseId,
    Guid ContainerId,
    Guid ItemId,
    string Batch,
    Guid SourceLocationId,
    Guid TargetLocationId,
    string Quantity,
    Guid UnitId,
    int Precision,
    string PolicyVersion,
    Guid ActorId,
    Guid CorrelationId,
    Guid CausationId,
    DateTimeOffset OccurredAt);

public sealed class WmsPackCoverage
{
    public WmsPackCoverage(string packId, long version, IEnumerable<string> locations, int priority = 0)
    {
        ArgumentNullException.ThrowIfNull(locations);
        PackId = packId;
        Version = version;
        Locations = Array.AsReadOnly(locations.ToArray());
        Priority = priority;
    }

    public string PackId { get; }
    public long Version { get; }
    public IReadOnlyList<string> Locations { get; }
    public int Priority { get; }
}

public sealed record WmsHandoverCapability(
    string LinkId,
    long Version,
    string FromPackId,
    string FromLocation,
    string ToPackId,
    string ToLocation,
    int Priority);

public sealed class WmsTransportPlanningConfiguration
{
    public WmsTransportPlanningConfiguration(
        IEnumerable<WmsPackCoverage> packs,
        IEnumerable<WmsHandoverCapability> handovers)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(handovers);
        Packs = Array.AsReadOnly(packs.ToArray());
        Handovers = Array.AsReadOnly(handovers.ToArray());
    }

    public IReadOnlyList<WmsPackCoverage> Packs { get; }
    public IReadOnlyList<WmsHandoverCapability> Handovers { get; }
}

public enum WmsTransportIntegrationDecision
{
    Accepted,
    Replayed,
    Rejected,
    Conflict,
    Unavailable,
    NotFound,
    Incomplete,
}

public sealed record WmsTransportAdmission(
    WmsTransportIntegrationDecision Decision,
    Guid TenantId,
    Guid IntentId,
    Guid ExecutionId,
    Guid TransportId,
    int SchemaVersion);

public sealed class WmsTransportCompletion
{
    public WmsTransportCompletion(
        Guid eventId,
        Guid completionId,
        Guid tenantId,
        Guid intentId,
        Guid executionId,
        Guid transportId,
        Guid containerId,
        Guid sourceLocationId,
        Guid finalLocationId,
        IEnumerable<string> evidenceRefs,
        DateTimeOffset completedAt,
        long expectedVersion,
        Guid acknowledgementOperationId)
    {
        ArgumentNullException.ThrowIfNull(evidenceRefs);
        EventId = eventId;
        CompletionId = completionId;
        TenantId = tenantId;
        IntentId = intentId;
        ExecutionId = executionId;
        TransportId = transportId;
        ContainerId = containerId;
        SourceLocationId = sourceLocationId;
        FinalLocationId = finalLocationId;
        EvidenceRefs = Array.AsReadOnly(evidenceRefs.ToArray());
        CompletedAt = completedAt;
        ExpectedVersion = expectedVersion;
        AcknowledgementOperationId = acknowledgementOperationId;
    }

    public Guid EventId { get; }
    public Guid CompletionId { get; }
    public Guid TenantId { get; }
    public Guid IntentId { get; }
    public Guid ExecutionId { get; }
    public Guid TransportId { get; }
    public Guid ContainerId { get; }
    public Guid SourceLocationId { get; }
    public Guid FinalLocationId { get; }
    public IReadOnlyList<string> EvidenceRefs { get; }
    public DateTimeOffset CompletedAt { get; }
    public long ExpectedVersion { get; }
    public Guid AcknowledgementOperationId { get; }
}

public sealed record WmsTransportCompletionLookup(
    WmsTransportIntegrationDecision Decision,
    WmsInboundTransportIntent? OriginalIntent = null,
    WmsTransportCompletion? Completion = null);

public interface IOrchestrationWmsTransport
{
    Task<WmsTransportAdmission> AdmitAsync(
        WmsInboundTransportIntent intent,
        WmsTransportPlanningConfiguration? planningConfiguration,
        CancellationToken cancellationToken);

    Task<WmsTransportCompletionLookup> FindFinalCompletionAsync(
        Guid executionId,
        CancellationToken cancellationToken);

    Task<WmsTransportCompletionLookup> VerifyFinalCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken);

    Task<WmsTransportIntegrationDecision> AcknowledgeCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken);
}
