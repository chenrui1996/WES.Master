using Wes.Wms.Features.Inbound;

namespace Wes.Wms;

/// <summary>Explicitly drives WMS admission, final inventory synchronization, and Orchestration acknowledgement.</summary>
public sealed class WmsInboundTransportCoordinator(
    WmsInboundTransportWorker worker,
    WmsOrchestrationInboundTransportAdapter adapter)
{
    private readonly WmsInboundTransportWorker _worker = worker ?? throw new ArgumentNullException(nameof(worker));
    private readonly WmsOrchestrationInboundTransportAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));

    /// <summary>Synchronizes one execution; no worker loop or equipment dispatch is started.</summary>
    public async Task<InboundTransportResult> SynchronizeAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        var dispatched = await _worker.DispatchAsync(executionId, cancellationToken);
        if (dispatched.Decision is not (InboundTransportDecision.Accepted or InboundTransportDecision.Replayed)
            || dispatched.TransportId is null)
            return dispatched;

        var completion = await _adapter.GetFinalCompletionAsync(executionId, cancellationToken);
        if (completion is null)
            return new(InboundTransportDecision.Unavailable, dispatched.TransportId);
        var synchronized = await _worker.ApplyCompletionAsync(completion, cancellationToken);
        if (synchronized.Decision is not (InboundTransportDecision.Applied or InboundTransportDecision.Replayed))
            return synchronized;

        var acknowledgement = await _adapter.AcknowledgeCompletionAsync(completion, cancellationToken);
        return acknowledgement switch
        {
            Wes.Orchestration.Contracts.WmsTransportIntegrationDecision.Accepted
                or Wes.Orchestration.Contracts.WmsTransportIntegrationDecision.Replayed => synchronized,
            Wes.Orchestration.Contracts.WmsTransportIntegrationDecision.Unavailable
                => new(InboundTransportDecision.PendingSync, synchronized.TransportId, synchronized.PostingId),
            Wes.Orchestration.Contracts.WmsTransportIntegrationDecision.Conflict
                => new(InboundTransportDecision.Conflict, synchronized.TransportId, synchronized.PostingId),
            _ => new(InboundTransportDecision.Rejected, synchronized.TransportId, synchronized.PostingId),
        };
    }
}
