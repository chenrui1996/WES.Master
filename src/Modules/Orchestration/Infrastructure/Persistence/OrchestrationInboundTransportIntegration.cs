using Wes.Orchestration.Contracts;

namespace Wes.Orchestration.Infrastructure.Persistence;

public sealed class OrchestrationInboundTransportIntegration(TransportOwner owner) : IOrchestrationWmsTransport
{
    private readonly TransportOwner _owner = owner ?? throw new ArgumentNullException(nameof(owner));

    public Task<WmsTransportAdmission> AdmitAsync(
        WmsInboundTransportIntent intent,
        WmsTransportPlanningConfiguration? planningConfiguration,
        CancellationToken cancellationToken) =>
        _owner.AdmitInboundAsync(intent, planningConfiguration, cancellationToken);

    public Task<WmsTransportCompletionLookup> FindFinalCompletionAsync(
        Guid executionId,
        CancellationToken cancellationToken) =>
        _owner.FindInboundCompletionAsync(executionId, cancellationToken);

    public Task<WmsTransportCompletionLookup> VerifyFinalCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken) =>
        _owner.VerifyInboundCompletionAsync(intent, completion, cancellationToken);

    public Task<WmsTransportIntegrationDecision> AcknowledgeCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken) =>
        _owner.AcknowledgeInboundCompletionAsync(intent, completion, cancellationToken);
}
