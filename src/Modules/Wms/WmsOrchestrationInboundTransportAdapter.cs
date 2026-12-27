using Wes.Orchestration.Contracts;
using Wes.Wms.Features.Inbound;

namespace Wes.Wms;

/// <summary>Maps the complete WMS intent to the trusted Orchestration owner and verifies its durable final result.</summary>
public sealed class WmsOrchestrationInboundTransportAdapter : IInboundTransportAdapter
{
    private const string TrustedProducer = "Orchestration";
    private readonly IOrchestrationWmsTransport _orchestration;
    private readonly WmsTransportPlanningConfiguration? _planningConfiguration;
    private readonly Guid _trustedTenantId;
    private readonly Guid _serviceActorId;

    /// <summary>Requires fixed WMS identity, the public Orchestration boundary, and explicit planning capabilities.</summary>
    public WmsOrchestrationInboundTransportAdapter(
        IOrchestrationWmsTransport orchestration,
        Guid trustedTenantId,
        Guid serviceActorId,
        WmsTransportPlanningConfiguration? planningConfiguration)
    {
        _orchestration = orchestration ?? throw new ArgumentNullException(nameof(orchestration));
        if (trustedTenantId == Guid.Empty) throw new ArgumentException("A trusted WMS tenant is required.", nameof(trustedTenantId));
        if (serviceActorId == Guid.Empty) throw new ArgumentException("A trusted WMS service actor is required.", nameof(serviceActorId));
        _trustedTenantId = trustedTenantId;
        _serviceActorId = serviceActorId;
        _planningConfiguration = planningConfiguration;
    }

    /// <inheritdoc />
    public async Task<InboundTransportAcceptance> AcceptAsync(
        InboundTransportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsTrusted(request))
            return Acceptance(InboundTransportVerification.Rejected, request, Guid.Empty);

        var admission = await _orchestration.AdmitAsync(ToContract(request), _planningConfiguration, cancellationToken);
        var verification = admission.Decision switch
        {
            WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed
                when admission.TenantId == request.TenantId
                    && admission.IntentId == request.IntentId
                    && admission.ExecutionId == request.ExecutionId
                    && admission.SchemaVersion == request.SchemaVersion
                    && admission.TransportId != Guid.Empty
                => InboundTransportVerification.Verified,
            WmsTransportIntegrationDecision.Unavailable => InboundTransportVerification.Unavailable,
            _ => InboundTransportVerification.Rejected,
        };
        return Acceptance(verification, request,
            verification == InboundTransportVerification.Verified ? admission.TransportId : Guid.Empty);
    }

    /// <inheritdoc />
    public async Task<InboundTransportVerification> VerifyCompletionAsync(
        InboundTransportRequest request,
        InboundTransportCompletion completion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(completion);
        if (!IsTrusted(request) || completion.Producer != TrustedProducer
            || completion.TenantId != _trustedTenantId || completion.SchemaVersion != request.SchemaVersion)
            return InboundTransportVerification.Rejected;

        var lookup = await _orchestration.FindFinalCompletionAsync(request.ExecutionId, cancellationToken);
        if (lookup.Decision == WmsTransportIntegrationDecision.Unavailable)
            return InboundTransportVerification.Unavailable;
        if (lookup.Decision is not (WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed)
            || lookup.OriginalIntent != ToContract(request)
            || lookup.Completion is null
            || !Matches(completion, lookup.Completion))
            return InboundTransportVerification.Rejected;

        var verified = await _orchestration.VerifyFinalCompletionAsync(
            lookup.OriginalIntent, lookup.Completion, cancellationToken);
        return verified.Decision is WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed
            && verified.OriginalIntent == lookup.OriginalIntent
            && verified.Completion is not null
            && Matches(lookup.Completion, verified.Completion)
                ? InboundTransportVerification.Verified
                : verified.Decision == WmsTransportIntegrationDecision.Unavailable
                    ? InboundTransportVerification.Unavailable
                    : InboundTransportVerification.Rejected;
    }

    /// <summary>Returns only an actual final completion reconstructed from the durable owner.</summary>
    public async Task<InboundTransportCompletion?> GetFinalCompletionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        var lookup = await _orchestration.FindFinalCompletionAsync(executionId, cancellationToken);
        if (lookup.Decision is not (WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed)
            || lookup.OriginalIntent is null
            || lookup.Completion is null
            || lookup.OriginalIntent.TenantId != _trustedTenantId)
            return null;
        return ToWmsCompletion(lookup.Completion);
    }

    /// <summary>Acknowledges the original completion identity using its persisted stable owner operation.</summary>
    public async Task<WmsTransportIntegrationDecision> AcknowledgeCompletionAsync(
        InboundTransportCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completion);
        var lookup = await _orchestration.FindFinalCompletionAsync(completion.ExecutionId, cancellationToken);
        if (lookup.Decision is not (WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed)
            || lookup.OriginalIntent is null
            || lookup.Completion is null
            || !Matches(completion, lookup.Completion))
            return lookup.Decision == WmsTransportIntegrationDecision.Unavailable
                ? WmsTransportIntegrationDecision.Unavailable
                : WmsTransportIntegrationDecision.Rejected;
        return await _orchestration.AcknowledgeCompletionAsync(
            lookup.OriginalIntent, lookup.Completion, cancellationToken);
    }

    private bool IsTrusted(InboundTransportRequest request) =>
        request.TenantId == _trustedTenantId
        && request.ActorId != Guid.Empty
        && request.ActorId != _serviceActorId;

    private static InboundTransportAcceptance Acceptance(
        InboundTransportVerification verification,
        InboundTransportRequest request,
        Guid transportId) =>
        new(verification, request.TenantId, request.IntentId, request.ExecutionId, transportId,
            request.SchemaVersion, verification == InboundTransportVerification.Verified ? TrustedProducer : "");

    private static WmsInboundTransportIntent ToContract(InboundTransportRequest request) => new(
        request.EventId, request.SchemaVersion, request.TenantId, request.IntentId, request.DocumentId,
        request.LineId, request.ExecutionId, request.WarehouseId, request.ContainerId, request.ItemId,
        request.Batch, request.SourceLocationId, request.TargetLocationId, request.Quantity, request.UnitId,
        request.Precision, request.PolicyVersion, request.ActorId, request.CorrelationId, request.CausationId,
        request.OccurredAt);

    private static InboundTransportCompletion ToWmsCompletion(WmsTransportCompletion completion) => new(
        completion.EventId,
        completion.CompletionId,
        1,
        TrustedProducer,
        completion.TenantId,
        completion.IntentId,
        completion.ExecutionId,
        completion.TransportId,
        completion.ContainerId,
        completion.SourceLocationId,
        completion.FinalLocationId,
        completion.EvidenceRefs,
        completion.CompletedAt);

    private static bool Matches(InboundTransportCompletion actual, WmsTransportCompletion expected) =>
        actual.SchemaVersion == 1
        && actual.Producer == TrustedProducer
        && actual.EventId == expected.EventId
        && actual.CompletionId == expected.CompletionId
        && actual.TenantId == expected.TenantId
        && actual.IntentId == expected.IntentId
        && actual.ExecutionId == expected.ExecutionId
        && actual.TransportId == expected.TransportId
        && actual.ContainerId == expected.ContainerId
        && actual.SourceLocationId == expected.SourceLocationId
        && actual.FinalLocationId == expected.FinalLocationId
        && actual.CompletedAt == expected.CompletedAt
        && actual.EvidenceRefs.SequenceEqual(expected.EvidenceRefs, StringComparer.Ordinal);

    private static bool Matches(WmsTransportCompletion left, WmsTransportCompletion right) =>
        left.EventId == right.EventId
        && left.CompletionId == right.CompletionId
        && left.TenantId == right.TenantId
        && left.IntentId == right.IntentId
        && left.ExecutionId == right.ExecutionId
        && left.TransportId == right.TransportId
        && left.ContainerId == right.ContainerId
        && left.SourceLocationId == right.SourceLocationId
        && left.FinalLocationId == right.FinalLocationId
        && left.CompletedAt == right.CompletedAt
        && left.ExpectedVersion == right.ExpectedVersion
        && left.AcknowledgementOperationId == right.AcknowledgementOperationId
        && left.EvidenceRefs.SequenceEqual(right.EvidenceRefs, StringComparer.Ordinal);
}
