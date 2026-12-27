using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wes.Orchestration.Contracts;
using Wes.Orchestration.Domain.Transport;
using Wes.Orchestration.Infrastructure.Persistence;
using Wes.Wms;
using Wes.Wms.Domain;
using Wes.Wms.Features.Inbound;
using Wes.Wms.Features.Ledger;
using Wes.Wms.Features.MasterData;
using Wes.Wms.Infrastructure.Persistence;
using Xunit;
using WmsCompletion = Wes.Wms.Features.Inbound.InboundTransportCompletion;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed class InboundOrchestrationIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _userActor = Guid.NewGuid();
    private readonly Guid _wmsServiceActor = Guid.NewGuid();
    private readonly Guid _orchestrationServiceActor = Guid.NewGuid();
    private readonly IntegrationClock _clock = new();
    private string _connection = "";
    private bool _ready;

    public async Task InitializeAsync()
    {
        _connection = MySqlTestConnection.LoadAuthorizedTestConnection();
        await using (var wms = OpenWms(_tenant)) await wms.Database.MigrateAsync();
        await using (var orchestration = OpenOrchestration(_tenant)) await orchestration.Database.MigrateAsync();
        _ready = true;
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-01")]
    [Trait("CaseId", "TC-T15-INT-02")]
    public async Task AdmissionBindsWholeOriginalEnvelopeAndRecoversWithoutPlanningConfiguration()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var contract = ToContract(fixture.Request);
        var configuration = DirectConfiguration(fixture.Request);
        WmsTransportAdmission accepted;
        await using (var orchestration = OpenOrchestration(_tenant))
        {
            var service = Integration(orchestration);
            accepted = await service.AdmitAsync(contract, configuration, default);
            Assert.Equal(WmsTransportIntegrationDecision.Accepted, accepted.Decision);
            Assert.NotEqual(Guid.Empty, accepted.TransportId);
            Assert.Equal((contract.TenantId, contract.IntentId, contract.ExecutionId, contract.SchemaVersion),
                (accepted.TenantId, accepted.IntentId, accepted.ExecutionId, accepted.SchemaVersion));

            var row = await orchestration.Orders.SingleAsync();
            Assert.Equal(accepted.TransportId.ToString("D"), row.TransportId);
            Assert.Equal(contract.EventId, row.WmsEventId);
            Assert.Equal(contract.IntentId, row.WmsIntentId);
            Assert.Equal(JsonSerializer.Serialize(contract, JsonOptions), row.WmsEnvelopeJson);
            Assert.NotNull(row.WmsCompletionEventId);
            Assert.NotEqual(Guid.Empty, row.WmsCompletionEventId);
            Assert.NotNull(row.WmsSynchronizationOperationId);
            Assert.NotEqual(Guid.Empty, row.WmsSynchronizationOperationId);
            Assert.NotNull(row.WmsAdmissionOperationId);
            Assert.NotEqual(Guid.Empty, row.WmsAdmissionOperationId);
            Assert.Single(await orchestration.ContainerClaims.ToListAsync());
            var admissionReceipt = Assert.Single(await orchestration.OperationReceipts.ToListAsync());
            Assert.Equal(row.WmsAdmissionOperationId, admissionReceipt.OperationId);
            Assert.Equal("AdmitWmsInbound", admissionReceipt.Action);
            Assert.Equal(_orchestrationServiceActor, admissionReceipt.ActorId);
            var admissionAudit = Assert.Single(await orchestration.Audits.ToListAsync());
            Assert.Equal(admissionReceipt.OperationId, admissionAudit.OperationId);
            Assert.Equal(admissionReceipt.ActorId, admissionAudit.ActorId);
            Assert.Empty(await orchestration.Journal.ToListAsync());
            Assert.Empty(await orchestration.Outbox.ToListAsync());

            foreach (var changed in MutatedEnvelopes(contract))
            {
                var result = await service.AdmitAsync(changed, null, default);
                Assert.Equal(changed.TenantId == _tenant
                    ? WmsTransportIntegrationDecision.Conflict
                    : WmsTransportIntegrationDecision.Rejected, result.Decision);
            }

            var replay = await service.AdmitAsync(contract, null, default);
            Assert.Equal(WmsTransportIntegrationDecision.Replayed, replay.Decision);
            Assert.Equal(accepted with { Decision = WmsTransportIntegrationDecision.Replayed }, replay);
            var replayedOrder = await orchestration.Orders.AsNoTracking().SingleAsync();
            Assert.Equal(row.WmsEventId, replayedOrder.WmsEventId);
            Assert.Equal(row.WmsIntentId, replayedOrder.WmsIntentId);
            Assert.Equal(row.WmsEnvelopeJson, replayedOrder.WmsEnvelopeJson);
            Assert.Equal(row.WmsCompletionEventId, replayedOrder.WmsCompletionEventId);
            Assert.Equal(row.WmsSynchronizationOperationId, replayedOrder.WmsSynchronizationOperationId);
            Assert.Equal(row.WmsAdmissionOperationId, replayedOrder.WmsAdmissionOperationId);
        }

        await using (var unassociated = OpenWms(_tenant))
            Assert.Null((await unassociated.InboundTransportIntents.AsNoTracking().SingleAsync()).TransportId);

        await using var wms = OpenWms(_tenant);
        await using var recoveredOwner = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(recoveredOwner), planningConfiguration: null);
        var recovered = await Worker(wms, adapter).DispatchAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Accepted, recovered.Decision);
        Assert.Equal(accepted.TransportId, recovered.TransportId);
        var linked = await wms.InboundTransportIntents.AsNoTracking().SingleAsync();
        Assert.Equal(accepted.TransportId, linked.TransportId);
        Assert.Equal(1, await recoveredOwner.Orders.CountAsync());
        Assert.Equal(1, await recoveredOwner.ContainerClaims.CountAsync());
        Assert.Equal(1, await recoveredOwner.OperationReceipts.CountAsync());
        Assert.Equal(1, await recoveredOwner.Audits.CountAsync());
    }

    [Fact]
    public async Task AdmissionReturnsConflictWhenOriginalIdentitiesMatchDifferentOrders()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var first = ToContract(fixture.Request);
        var second = first with
        {
            EventId = Guid.NewGuid(),
            IntentId = Guid.NewGuid(),
            ExecutionId = Guid.NewGuid(),
            DocumentId = Guid.NewGuid(),
            LineId = Guid.NewGuid(),
            ContainerId = Guid.NewGuid(),
            ActorId = Guid.NewGuid(),
            CorrelationId = Guid.NewGuid(),
            CausationId = Guid.NewGuid(),
        };
        await using var orchestration = OpenOrchestration(_tenant);
        var service = Integration(orchestration);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted,
            (await service.AdmitAsync(first, DirectConfiguration(fixture.Request), default)).Decision);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted,
            (await service.AdmitAsync(second, DirectConfiguration(fixture.Request), default)).Decision);

        var ambiguous = first with { EventId = second.EventId };
        var result = await service.AdmitAsync(ambiguous, DirectConfiguration(fixture.Request), default);

        Assert.Equal(WmsTransportIntegrationDecision.Conflict, result.Decision);
        Assert.Equal(2, await orchestration.Orders.CountAsync());
        Assert.Equal(2, await orchestration.ContainerClaims.CountAsync());
        Assert.Equal(2, await orchestration.OperationReceipts.CountAsync());
        Assert.Equal(2, await orchestration.Audits.CountAsync());
        Assert.Empty(await orchestration.Journal.ToListAsync());
        Assert.Empty(await orchestration.Outbox.ToListAsync());
    }

    [Fact]
    public async Task AdmissionReplayWithChangedTrustedActorReturnsConflictWithoutEffects()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var contract = ToContract(fixture.Request);
        await using var orchestration = OpenOrchestration(_tenant);
        var admitted = await Integration(orchestration).AdmitAsync(
            contract, DirectConfiguration(fixture.Request), default);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted, admitted.Decision);

        var changedActor = new OrchestrationInboundTransportIntegration(
            new TransportOwner(orchestration, Guid.NewGuid(), _clock));
        var replay = await changedActor.AdmitAsync(contract, null, default);

        Assert.Equal(WmsTransportIntegrationDecision.Conflict, replay.Decision);
        Assert.Single(await orchestration.Orders.ToListAsync());
        Assert.Single(await orchestration.ContainerClaims.ToListAsync());
        Assert.Single(await orchestration.OperationReceipts.ToListAsync());
        Assert.Single(await orchestration.Audits.ToListAsync());
        Assert.Empty(await orchestration.Journal.ToListAsync());
        Assert.Empty(await orchestration.Outbox.ToListAsync());
    }

    [Theory]
    [InlineData("trailing-space")]
    [InlineData("overlong")]
    public async Task AdmissionRejectsOwnerInvalidPlanningIdentifierBeforeCreatingOrder(string invalidKind)
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var contract = ToContract(fixture.Request);
        var invalidPackId = invalidKind == "trailing-space" ? "pack " : new string('p', 129);
        var source = fixture.Request.SourceLocationId.ToString("D");
        var target = fixture.Request.TargetLocationId.ToString("D");
        var invalidConfiguration = new WmsTransportPlanningConfiguration(
            [new(invalidPackId, 1, [source, target])], []);
        await using var orchestration = OpenOrchestration(_tenant);
        var service = Integration(orchestration);

        var rejected = await service.AdmitAsync(contract, invalidConfiguration, default);

        Assert.Equal(WmsTransportIntegrationDecision.Rejected, rejected.Decision);
        Assert.Empty(await orchestration.Orders.ToListAsync());
        Assert.Empty(await orchestration.ContainerClaims.ToListAsync());
        Assert.Empty(await orchestration.OperationReceipts.ToListAsync());
        Assert.Empty(await orchestration.Audits.ToListAsync());
        Assert.Empty(await orchestration.Journal.ToListAsync());
        Assert.Empty(await orchestration.Outbox.ToListAsync());

        var retry = await service.AdmitAsync(contract, DirectConfiguration(fixture.Request), default);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted, retry.Decision);
        Assert.Single(await orchestration.Orders.ToListAsync());
        Assert.Single(await orchestration.ContainerClaims.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-03")]
    public async Task CompletionTrustRequiresTheActualOwnerFinalResultAndRejectsCrossTenantAndMutations()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
        var worker = Worker(wms, adapter);
        var accepted = await worker.DispatchAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Accepted, accepted.Decision);
        await CompleteSingleLegAsync(new TransportOwner(orchestration, _orchestrationServiceActor, _clock),
            accepted.TransportId!.Value, fixture.Request);

        var completion = Assert.IsType<WmsCompletion>(
            await adapter.GetFinalCompletionAsync(fixture.Request.ExecutionId));
        Assert.Equal(accepted.TransportId, completion.TransportId);
        Assert.Equal(fixture.Request.ContainerId, completion.ContainerId);
        Assert.Equal(fixture.Request.SourceLocationId, completion.SourceLocationId);
        Assert.Equal(fixture.Request.TargetLocationId, completion.FinalLocationId);
        Assert.Equal(new[] { "fixture-final-completion" }, completion.EvidenceRefs);
        Assert.Equal(_clock.GetUtcNow(), completion.CompletedAt);
        foreach (var changed in MutatedWmsCompletions(completion))
        {
            var result = await worker.ApplyCompletionAsync(changed);
            Assert.Equal(InboundTransportDecision.Rejected, result.Decision);
        }

        var wrongTenant = fixture.Request with { TenantId = _otherTenant };
        Assert.Equal(InboundTransportVerification.Rejected,
            await adapter.VerifyCompletionAsync(wrongTenant, completion, default));
        var genuine = await adapter.VerifyCompletionAsync(fixture.Request, completion, default);
        Assert.Equal(InboundTransportVerification.Verified, genuine);
        Assert.Empty(await wms.InboundTransportInbox.AsNoTracking().ToListAsync());
        Assert.Equal(1, await wms.Postings.CountAsync(row => row.Kind == StockPostingKind.Receipt));
        Assert.Empty(await wms.Postings.Where(row => row.Kind == StockPostingKind.Transfer).ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WmsFinalCompletionRejectsMissingOrWrongLocationAndAllowsCorrectRetry(bool wrongLocation)
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
        var worker = Worker(wms, adapter);
        var accepted = await worker.DispatchAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Accepted, accepted.Decision);
        var owner = new TransportOwner(orchestration, _orchestrationServiceActor, _clock);
        var transport = accepted.TransportId!.Value.ToString("D");
        var beforeDispatch = await owner.ReadAsync(transport);
        var dispatch = await owner.DispatchAsync(Guid.NewGuid(), transport, 0, beforeDispatch!.Version, "location-check-command");
        var started = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(dispatch.Value!, LegFactKind.Accepted, "location-check-accepted"), dispatch.Value!.LegVersion);
        Assert.Equal(TransportCommandDecision.Applied, started.Decision);

        var wrongOrMissingLocation = wrongLocation ? Guid.NewGuid().ToString("D") : null;
        var rejected = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(dispatch.Value!, LegFactKind.Completed, "location-check-final",
                ObservedLocation: wrongOrMissingLocation), started.Value!.Version);

        Assert.Equal(TransportCommandDecision.Invalid, rejected.Decision);
        Assert.Equal(started.Value.Version, (await owner.ReadAsync(transport))!.Version);
        Assert.Equal(2, await orchestration.Journal.CountAsync());
        Assert.Empty(await orchestration.Outbox.Where(row => row.MessageKind == "WmsCompletion").ToListAsync());
        Assert.Equal(1, await orchestration.ContainerClaims.CountAsync());

        var corrected = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(dispatch.Value!, LegFactKind.Completed, "location-check-final-corrected",
                ObservedLocation: fixture.Request.TargetLocationId.ToString("D")), started.Value.Version);
        Assert.Equal(TransportCommandDecision.Applied, corrected.Decision);
        Assert.Single(await orchestration.Outbox.Where(row => row.MessageKind == "WmsCompletion").ToListAsync());
        var final = await Integration(orchestration).FindFinalCompletionAsync(fixture.Request.ExecutionId, default);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted, final.Decision);
        Assert.NotNull(final.Completion);
        Assert.Equal(fixture.Request.TargetLocationId, final.Completion.FinalLocationId);
    }

    [Fact]
    public async Task PublicAcknowledgementRejectsChangedProducerAndSchemaWithoutReleasingClaim()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
        var accepted = await Worker(wms, adapter).DispatchAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Accepted, accepted.Decision);
        await CompleteSingleLegAsync(new TransportOwner(orchestration, _orchestrationServiceActor, _clock),
            accepted.TransportId!.Value, fixture.Request);
        var completion = Assert.IsType<WmsCompletion>(
            await adapter.GetFinalCompletionAsync(fixture.Request.ExecutionId));

        foreach (var changed in new[]
        {
            completion with { Producer = "Operator" },
            completion with { SchemaVersion = completion.SchemaVersion + 1 },
        })
        {
            var acknowledgement = await adapter.AcknowledgeCompletionAsync(changed);
            Assert.Equal(WmsTransportIntegrationDecision.Rejected, acknowledgement);
            Assert.Equal(1, await orchestration.ContainerClaims.CountAsync());
            Assert.Equal(0, await orchestration.OperationReceipts.CountAsync(
                row => row.Action == "AcknowledgeSynchronization"));
            Assert.Equal(WmsSynchronizationStatus.Pending,
                (await new TransportOwner(orchestration, _orchestrationServiceActor, _clock)
                    .ReadAsync(accepted.TransportId.Value.ToString("D")))!.WmsSynchronization);
        }

        var coordinated = await new WmsInboundTransportCoordinator(Worker(wms, adapter), adapter)
            .SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Applied, coordinated.Decision);
        Assert.Empty(await orchestration.ContainerClaims.ToListAsync());
        Assert.Single(await orchestration.OperationReceipts.Where(
            row => row.Action == "AcknowledgeSynchronization").ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-04")]
    public async Task TwoLegTransportHasNoIntermediateWmsMovementAndFinalTransferIsAppliedOnce()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var config = TwoLegConfiguration(fixture.Request);
        var adapter = Adapter(Integration(orchestration), config);
        var worker = Worker(wms, adapter);
        var coordinator = new WmsInboundTransportCoordinator(worker, adapter);
        var first = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Unavailable, first.Decision);
        Assert.NotNull(first.TransportId);

        var owner = new TransportOwner(orchestration, _orchestrationServiceActor, _clock);
        var initial = await owner.ReadAsync(first.TransportId!.Value.ToString("D"));
        Assert.Equal(2, initial!.Legs.Count);
        Assert.Empty(await orchestration.Outbox.Where(row => row.MessageKind == "PackDispatch").ToListAsync());
        Assert.Empty(await orchestration.Outbox.Where(row => row.MessageKind == "WmsCompletion").ToListAsync());
        await AssertNoTransferAsync(wms, fixture);

        var handoverLocation = initial.Handovers.Single().FromLocation;
        await CompleteTwoLegsAsync(owner, first.TransportId.Value, fixture.Request, handoverLocation);
        Assert.Equal(1, await orchestration.Outbox.CountAsync(row => row.MessageKind == "WmsCompletion"));
        var finalOutbox = await orchestration.Outbox.AsNoTracking().SingleAsync(row => row.MessageKind == "WmsCompletion");
        var finalMessage = JsonSerializer.Deserialize<WmsCompletionMessage>(finalOutbox.PayloadJson, JsonOptions)!;
        var storedOrder = await orchestration.Orders.AsNoTracking().SingleAsync();
        Assert.Equal(storedOrder.WmsCompletionEventId, finalMessage.EventId);
        Assert.Equal(storedOrder.CompletionId, finalMessage.CompletionId);

        var applied = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Applied, applied.Decision);
        Assert.NotNull(applied.PostingId);
        await AssertSingleTransferAsync(wms, fixture, applied.PostingId.Value);
        var synchronized = await owner.ReadAsync(first.TransportId.Value.ToString("D"));
        Assert.Equal(WmsSynchronizationStatus.Synchronized, synchronized!.WmsSynchronization);
        Assert.Empty(await orchestration.ContainerClaims.ToListAsync());
        Assert.Equal(2, await orchestration.Outbox.CountAsync(row => row.MessageKind == "PackDispatch"));
        Assert.Single(await orchestration.Outbox.Where(row => row.MessageKind == "WmsCompletion").ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-05")]
    public async Task PendingWmsSynchronizationRepairsAfterTargetRegistrationWithoutAnotherTransport()
    {
        var fixture = await PrepareInboundAsync(registerTarget: false);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
        var worker = Worker(wms, adapter);
        var coordinator = new WmsInboundTransportCoordinator(worker, adapter);
        var admitted = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Unavailable, admitted.Decision);

        var owner = new TransportOwner(orchestration, _orchestrationServiceActor, _clock);
        await CompleteSingleLegAsync(owner, admitted.TransportId!.Value, fixture.Request);
        var pending = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.PendingSync, pending.Decision);
        Assert.Equal(1, await orchestration.ContainerClaims.CountAsync());
        Assert.Equal(WmsSynchronizationStatus.Pending,
            (await owner.ReadAsync(admitted.TransportId.Value.ToString("D")))!.WmsSynchronization);
        Assert.False((await wms.InboundTransportInbox.AsNoTracking().SingleAsync()).Applied);
        Assert.Equal(5m, (await wms.Reservations.AsNoTracking().SingleAsync()).RemainingQuantity);
        Assert.Empty(await wms.Postings.Where(row => row.Kind == StockPostingKind.Transfer).ToListAsync());

        await RegisterTargetDimensionAsync(fixture);
        var repaired = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Applied, repaired.Decision);
        await AssertSingleTransferAsync(wms, fixture, repaired.PostingId!.Value);
        Assert.Equal(1, await orchestration.Journal.CountAsync(row => row.Kind == "Dispatch"));
        Assert.Equal(1, await orchestration.Outbox.CountAsync(row => row.MessageKind == "WmsCompletion"));
        Assert.Empty(await orchestration.ContainerClaims.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-06")]
    public async Task WmsCommitBeforeOrchestrationAcknowledgementRecoversWithoutDuplicateTransfer()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        Guid transportId;
        await using (var wms = OpenWms(_tenant))
        await using (var orchestration = OpenOrchestration(_tenant))
        {
            var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
            var worker = Worker(wms, adapter);
            var accepted = await worker.DispatchAsync(fixture.Request.ExecutionId);
            transportId = accepted.TransportId!.Value;
            await CompleteSingleLegAsync(new TransportOwner(orchestration, _orchestrationServiceActor, _clock),
                transportId, fixture.Request);
            var originalCompletion = Assert.IsType<WmsCompletion>(
                await adapter.GetFinalCompletionAsync(fixture.Request.ExecutionId));
            var applied = await worker.ApplyCompletionAsync(originalCompletion);
            Assert.Equal(InboundTransportDecision.Applied, applied.Decision);
            Assert.True((await wms.InboundTransportInbox.AsNoTracking().SingleAsync()).Applied);
            Assert.Equal(WmsSynchronizationStatus.Pending,
                (await new TransportOwner(orchestration, _orchestrationServiceActor, _clock)
                    .ReadAsync(transportId.ToString("D")))!.WmsSynchronization);
        }

        await using var retryWms = OpenWms(_tenant);
        await using var retryOrchestration = OpenOrchestration(_tenant);
        var retryAdapter = Adapter(Integration(retryOrchestration), planningConfiguration: null);
        var recovered = await new WmsInboundTransportCoordinator(Worker(retryWms, retryAdapter), retryAdapter)
            .SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Replayed, recovered.Decision);
        Assert.NotNull(recovered.PostingId);
        await AssertSingleTransferAsync(retryWms, fixture, recovered.PostingId!.Value);
        var owner = new TransportOwner(retryOrchestration, _orchestrationServiceActor, _clock);
        Assert.Equal(WmsSynchronizationStatus.Synchronized,
            (await owner.ReadAsync(transportId.ToString("D")))!.WmsSynchronization);
        Assert.Empty(await retryOrchestration.ContainerClaims.ToListAsync());
        var order = await retryOrchestration.Orders.AsNoTracking().SingleAsync();
        Assert.Equal(1, await retryOrchestration.OperationReceipts.CountAsync(row =>
            row.OperationId == order.WmsSynchronizationOperationId));
        Assert.Equal(1, await retryOrchestration.Audits.CountAsync(row =>
            row.OperationId == order.WmsSynchronizationOperationId));
        Assert.Single(await retryWms.InboundTransportInbox.ToListAsync());
    }

    [Fact]
    public async Task FullCoordinatorReplayAfterAcknowledgementReusesOriginalTransferAndReceipt()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        await using var wms = OpenWms(_tenant);
        await using var orchestration = OpenOrchestration(_tenant);
        var adapter = Adapter(Integration(orchestration), DirectConfiguration(fixture.Request));
        var worker = Worker(wms, adapter);
        var coordinator = new WmsInboundTransportCoordinator(worker, adapter);

        var awaitingCompletion = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Unavailable, awaitingCompletion.Decision);
        Assert.NotNull(awaitingCompletion.TransportId);
        var owner = new TransportOwner(orchestration, _orchestrationServiceActor, _clock);
        await CompleteSingleLegAsync(owner, awaitingCompletion.TransportId!.Value, fixture.Request);
        var applied = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);
        Assert.Equal(InboundTransportDecision.Applied, applied.Decision);
        Assert.NotNull(applied.PostingId);

        var originalOrder = await orchestration.Orders.AsNoTracking().SingleAsync();
        var originalInbox = await wms.InboundTransportInbox.AsNoTracking().SingleAsync();
        var originalAcknowledgement = await orchestration.OperationReceipts.AsNoTracking()
            .SingleAsync(row => row.OperationId == originalOrder.WmsSynchronizationOperationId);
        var replayed = await coordinator.SynchronizeAsync(fixture.Request.ExecutionId);

        Assert.Equal(InboundTransportDecision.Replayed, replayed.Decision);
        Assert.Equal(applied.TransportId, replayed.TransportId);
        Assert.Equal(applied.PostingId, replayed.PostingId);
        var replayedOrder = await orchestration.Orders.AsNoTracking().SingleAsync();
        var replayedInbox = await wms.InboundTransportInbox.AsNoTracking().SingleAsync();
        var replayedAcknowledgement = await orchestration.OperationReceipts.AsNoTracking()
            .SingleAsync(row => row.OperationId == replayedOrder.WmsSynchronizationOperationId);
        Assert.Equal(originalOrder.WmsAdmissionOperationId, replayedOrder.WmsAdmissionOperationId);
        Assert.Equal(originalOrder.WmsSynchronizationOperationId, replayedOrder.WmsSynchronizationOperationId);
        Assert.Equal(originalOrder.WmsEventId, replayedOrder.WmsEventId);
        Assert.Equal(originalOrder.WmsIntentId, replayedOrder.WmsIntentId);
        Assert.Equal(originalInbox.EventId, replayedInbox.EventId);
        Assert.Equal(originalInbox.IntentId, replayedInbox.IntentId);
        Assert.Equal(originalInbox.CompletionId, replayedInbox.CompletionId);
        Assert.Equal(originalInbox.ExecutionId, replayedInbox.ExecutionId);
        Assert.Equal(originalAcknowledgement.OperationId, replayedAcknowledgement.OperationId);
        Assert.Equal(originalAcknowledgement.BodyJson, replayedAcknowledgement.BodyJson);
        await AssertSingleTransferAsync(wms, fixture, applied.PostingId.Value);
        Assert.Empty(await orchestration.ContainerClaims.ToListAsync());
        Assert.Equal(1, await orchestration.Audits.CountAsync(
            row => row.OperationId == replayedOrder.WmsSynchronizationOperationId));
        Assert.Equal(1, await orchestration.OperationReceipts.CountAsync(
            row => row.OperationId == replayedOrder.WmsSynchronizationOperationId));
    }

    [Fact]
    public async Task GenericTransportCompletionKeepsObservedLocationOptional()
    {
        await using var orchestration = OpenOrchestration(_tenant);
        var owner = new TransportOwner(orchestration, _orchestrationServiceActor, _clock);
        var plan = TransportPlanner.Plan("generic-source", "generic-target",
            [new PackCoverage("generic-pack", 1, ["generic-source", "generic-target"])], []);
        var transportId = Guid.NewGuid().ToString("D");
        var created = await owner.CreateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), transportId,
            Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), plan);
        Assert.Equal(TransportCommandDecision.Created, created.Decision);
        var dispatched = await owner.DispatchAsync(Guid.NewGuid(), transportId, 0,
            created.Value!.Version, "generic-command");
        var accepted = await owner.ApplyFactAsync(Guid.NewGuid(), transportId,
            new(dispatched.Value!, LegFactKind.Accepted, "generic-accepted"), dispatched.Value!.LegVersion);

        var completed = await owner.ApplyFactAsync(Guid.NewGuid(), transportId,
            new(dispatched.Value!, LegFactKind.Completed, "generic-completed"), accepted.Value!.Version);

        Assert.Equal(TransportCommandDecision.Applied, completed.Decision);
        Assert.Equal(TransportStatus.Completed, (await owner.ReadAsync(transportId))!.State);
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-07")]
    public async Task AdmissionSaveFailureRollsBackOriginalAssociationAndRetryUsesOneOwnerIdentity()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var contract = ToContract(fixture.Request);
        var configuration = DirectConfiguration(fixture.Request);
        foreach (var cancelAfterSave in new[] { false, true })
        {
            using var cancellation = new CancellationTokenSource();
            await using (var failing = OpenOrchestration(_tenant,
                new AfterSaveFault(cancelAfterSave ? cancellation.Cancel : null)))
            {
                var service = Integration(failing);
                if (cancelAfterSave)
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        service.AdmitAsync(contract, configuration, cancellation.Token));
                }
                else
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        service.AdmitAsync(contract, configuration, default));
                }
            }

            await using (var verify = OpenOrchestration(_tenant))
            {
                Assert.Empty(await verify.Orders.ToListAsync());
                Assert.Empty(await verify.ContainerClaims.ToListAsync());
                Assert.Empty(await verify.OperationReceipts.ToListAsync());
                Assert.Empty(await verify.Audits.ToListAsync());
                Assert.Empty(await verify.Journal.ToListAsync());
                Assert.Empty(await verify.Outbox.ToListAsync());
            }
        }

        await using var retry = OpenOrchestration(_tenant);
        var accepted = await Integration(retry).AdmitAsync(contract, configuration, default);
        Assert.Equal(WmsTransportIntegrationDecision.Accepted, accepted.Decision);
        Assert.Single(await retry.Orders.ToListAsync());
        Assert.Single(await retry.ContainerClaims.ToListAsync());
        Assert.Single(await retry.OperationReceipts.ToListAsync());
        Assert.Single(await retry.Audits.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "TC-T15-INT-01")]
    public async Task OverlappingAdmissionsSerializeToOneOriginalTransportAndOneSetOfEffects()
    {
        var fixture = await PrepareInboundAsync(registerTarget: true);
        var contract = ToContract(fixture.Request);
        var barrier = new OwnerLockBarrier(2);
        await using var first = OpenOrchestration(_tenant, barrier);
        await using var second = OpenOrchestration(_tenant, barrier);
        var firstService = Integration(first);
        var secondService = Integration(second);

        var results = await Task.WhenAll(
            firstService.AdmitAsync(contract, DirectConfiguration(fixture.Request), default),
            secondService.AdmitAsync(contract, DirectConfiguration(fixture.Request), default));

        Assert.Single(results, result => result.Decision == WmsTransportIntegrationDecision.Accepted);
        Assert.Single(results, result => result.Decision == WmsTransportIntegrationDecision.Replayed);
        Assert.Single(results.Select(result => result.TransportId).Distinct());
        Assert.Equal(1, await first.Orders.CountAsync());
        Assert.Equal(1, await first.ContainerClaims.CountAsync());
        Assert.Equal(1, await first.OperationReceipts.CountAsync());
        Assert.Equal(1, await first.Audits.CountAsync());
        Assert.Empty(await first.Journal.ToListAsync());
        Assert.Empty(await first.Outbox.ToListAsync());
    }

    private async Task DisposeTenantAsync(Guid tenant)
    {
        await using (var owner = OpenOrchestration(tenant))
        {
            var key = tenant.ToByteArray();
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_journal WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_outbox WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_audits WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_container_claims WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_operation_receipts WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_transport_orders WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM bus_owner_locks WHERE TenantId = {0}", [key]);
        }

        await using (var owner = OpenWms(tenant))
        {
            var key = tenant.ToString("D");
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_outbox_messages WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_inbound_transport_inbox WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_inbound_transport_intents WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_reservation_changes WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_inbound_execution_operations WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_inbound_facts WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_entries WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_postings WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_reservations WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_dimension_registrations WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_balances WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_inbound_documents WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_containers WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_items WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_stock_units WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_location_state_changes WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_warehouse_state_changes WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_master_data_changes WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_locations WHERE TenantId = {0}", [key]);
            await owner.Database.ExecuteSqlRawAsync("DELETE FROM wms_warehouses WHERE TenantId = {0}", [key]);
        }
    }

    public async Task DisposeAsync()
    {
        if (!_ready) return;
        await DisposeTenantAsync(_tenant);
        await DisposeTenantAsync(_otherTenant);
    }

    private async Task<InboundFixture> PrepareInboundAsync(bool registerTarget)
    {
        var warehouse = await ExecuteMasterDataAsync(new(Guid.NewGuid(), _userActor, Guid.NewGuid(), "integration-wh", "Integration warehouse"));
        Assert.Equal(WarehouseStateDecision.Changed,
            (await ChangeWarehouseStateAsync(warehouse.Id!.Value, warehouse.Version!, true)).Decision);

        var source = await ExecuteMasterDataAsync(new(Guid.NewGuid(), _userActor, Guid.NewGuid(), "integration-source", "Source")
        {
            WarehouseId = warehouse.Id,
            PackId = Guid.NewGuid(),
            SchemaVersion = "integration-v1",
        });
        var target = await ExecuteMasterDataAsync(new(Guid.NewGuid(), _userActor, Guid.NewGuid(), "integration-target", "Target")
        {
            WarehouseId = warehouse.Id,
            PackId = Guid.NewGuid(),
            SchemaVersion = "integration-v1",
        });
        Assert.Equal(MasterDataDecision.Created, source.Decision);
        Assert.Equal(MasterDataDecision.Created, target.Decision);
        Assert.Equal(LocationStateDecision.Changed,
            (await ChangeLocationStateAsync(source.Id!.Value, source.Version!, true)).Decision);
        Assert.Equal(LocationStateDecision.Changed,
            (await ChangeLocationStateAsync(target.Id!.Value, target.Version!, true)).Decision);

        var unit = await RegisterResourceAsync(access => access.UnitAsync(Subject,
            new(Guid.NewGuid(), Guid.NewGuid(), "INTEGRATION-EA", "Each", false, 3)));
        var item = await RegisterResourceAsync(access => access.ItemAsync(Subject,
            new(Guid.NewGuid(), Guid.NewGuid(), "INTEGRATION-ITEM", "Integration item", unit.Id!.Value, false)));
        var container = await RegisterResourceAsync(access => access.ContainerAsync(Subject,
            new(Guid.NewGuid(), Guid.NewGuid(), "INTEGRATION-CONTAINER", "Integration container", warehouse.Id!.Value)));
        var sourceBalance = await RegisterResourceAsync(access => access.DimensionAsync(Subject,
            new(Guid.NewGuid(), Guid.NewGuid(), warehouse.Id!.Value, source.Id!.Value, item.Id!.Value, "", container.Id!.Value)));
        if (registerTarget)
            await RegisterTargetDimensionAsync(warehouse.Id!.Value, target.Id!.Value, item.Id!.Value, container.Id!.Value);

        var line = Guid.NewGuid();
        Guid documentId;
        string documentVersion;
        await using (var creation = OpenWms(_tenant))
        {
            var document = await new InboundWriter(creation, _clock).CreateAsync(Guid.NewGuid(), _userActor,
                warehouse.Id!.Value, "INTEGRATION-INBOUND",
                [new(line, item.Id!.Value, unit.Id!.Value, "", 3, 5m)]);
            documentId = document.Id!.Value;
            documentVersion = document.Version!;
        }

        string approvedVersion;
        await using (var approvalOwner = OpenWms(_tenant))
        {
            var execution = new InboundExecutionAccess(approvalOwner, new IntegrationAuthorization(),
                new IntegrationSchema(), _clock, NullLogger<InboundExecutionAccess>.Instance);
            var approved = await execution.ApproveAsync(Reader, documentId,
                new(Guid.NewGuid(), Guid.NewGuid(), documentVersion));
            Assert.Equal(InboundExecutionDecision.Committed, approved.Decision);
            approvedVersion = approved.Version!;
        }

        await using (var receiptOwner = OpenWms(_tenant))
        {
            var execution = new InboundExecutionAccess(receiptOwner, new IntegrationAuthorization(),
                new IntegrationSchema(), _clock, NullLogger<InboundExecutionAccess>.Instance);
            var receipt = await execution.ReceiveAsync(Reader, documentId,
                new(Guid.NewGuid(), Guid.NewGuid(), approvedVersion, sourceBalance.Version!, line, Guid.NewGuid(),
                    "5.000", container.Id!.Value, source.Id!.Value, target.Id!.Value, sourceBalance.Id!.Value));
            Assert.Equal(InboundExecutionDecision.Committed, receipt.Decision);
        }

        await using var verify = OpenWms(_tenant);
        var intent = await verify.InboundTransportIntents.AsNoTracking().SingleAsync();
        var request = intent.Request();
        return new(warehouse.Id.Value, source.Id.Value, target.Id.Value, item.Id.Value, unit.Id.Value,
            container.Id.Value, sourceBalance.Id.Value, line, request);
    }

    private async Task<MasterDataResult> ExecuteMasterDataAsync(CreateMasterDataCommand command)
    {
        await using var owner = OpenWms(_tenant);
        return await new CreateMasterData(owner, _clock, new IntegrationSchema()).ExecuteAsync(command);
    }

    private async Task<WarehouseStateResult> ChangeWarehouseStateAsync(Guid id, string version, bool enabled)
    {
        await using var owner = OpenWms(_tenant);
        return await new WarehouseStateAccess(owner, new IntegrationAuthorization(), _clock,
            NullLogger<WarehouseStateAccess>.Instance).ChangeAsync(Reader, id,
            new(Guid.NewGuid(), version, enabled, "Integration"));
    }

    private async Task<LocationStateResult> ChangeLocationStateAsync(Guid id, string version, bool enabled)
    {
        return await new WmsLocationStateWriter(_connection, _tenant, new IntegrationAuthorization(),
            new IntegrationSchema(), _clock, NullLoggerFactory.Instance).ChangeAsync(Reader, id,
            new(Guid.NewGuid(), version, enabled, "Integration"));
    }

    private async Task<StockResourceResult> RegisterResourceAsync(
        Func<StockResourceAccess, Task<StockResourceResult>> action)
    {
        await using var owner = OpenWms(_tenant);
        return await action(new StockResourceAccess(owner, new IntegrationAuthorization(),
            new IntegrationSchema(), _clock, NullLogger<StockResourceAccess>.Instance));
    }

    private async Task RegisterTargetDimensionAsync(InboundFixture fixture)
    {
        await RegisterTargetDimensionAsync(fixture.WarehouseId, fixture.TargetLocationId, fixture.ItemId, fixture.ContainerId);
    }

    private async Task RegisterTargetDimensionAsync(Guid warehouseId, Guid locationId, Guid itemId, Guid containerId)
    {
        var result = await RegisterResourceAsync(access => access.DimensionAsync(Subject,
            new(Guid.NewGuid(), Guid.NewGuid(), warehouseId, locationId, itemId, "", containerId)));
        Assert.Equal(StockResourceDecision.Created, result.Decision);
    }

    private MasterDataSubject Reader => new(_tenant, _userActor, Guid.NewGuid());
    private MasterDataSubject Subject => new(_tenant, _userActor, Guid.NewGuid());

    private WmsDbContext OpenWms(Guid tenant, IInterceptor? interceptor = null)
    {
        MySqlTestConnection.ValidateTarget(_connection);
        var options = new DbContextOptionsBuilder<WmsDbContext>()
            .UseMySQL(_connection, mysql => mysql.MigrationsHistoryTable("__WesWmsMigrations"));
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new WmsDbContext(options.Options, tenant);
    }

    private TransportOwnerDbContext OpenOrchestration(Guid tenant, IInterceptor? interceptor = null)
    {
        MySqlTestConnection.ValidateTarget(_connection);
        var options = new DbContextOptionsBuilder<TransportOwnerDbContext>()
            .UseMySQL(_connection, mysql => mysql.MigrationsHistoryTable("__WesOrchestrationMigrations"));
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new TransportOwnerDbContext(options.Options, tenant);
    }

    private OrchestrationInboundTransportIntegration Integration(TransportOwnerDbContext database) =>
        new(new TransportOwner(database, _orchestrationServiceActor, _clock));

    private WmsOrchestrationInboundTransportAdapter Adapter(
        IOrchestrationWmsTransport orchestration,
        WmsTransportPlanningConfiguration? planningConfiguration) =>
        new(orchestration, _tenant, _wmsServiceActor, planningConfiguration);

    private WmsInboundTransportWorker Worker(WmsDbContext database, WmsOrchestrationInboundTransportAdapter adapter) =>
        new(database, adapter, _wmsServiceActor, _clock, NullLogger<WmsInboundTransportWorker>.Instance);

    private static WmsInboundTransportIntent ToContract(InboundTransportRequest request) => new(
        request.EventId, request.SchemaVersion, request.TenantId, request.IntentId, request.DocumentId,
        request.LineId, request.ExecutionId, request.WarehouseId, request.ContainerId, request.ItemId,
        request.Batch, request.SourceLocationId, request.TargetLocationId, request.Quantity, request.UnitId,
        request.Precision, request.PolicyVersion, request.ActorId, request.CorrelationId, request.CausationId,
        request.OccurredAt);

    private static WmsTransportPlanningConfiguration DirectConfiguration(InboundTransportRequest request)
    {
        var source = request.SourceLocationId.ToString("D");
        var target = request.TargetLocationId.ToString("D");
        return new([new("integration-pack", 1, [source, target])], []);
    }

    private static WmsTransportPlanningConfiguration TwoLegConfiguration(InboundTransportRequest request)
    {
        var source = request.SourceLocationId.ToString("D");
        var target = request.TargetLocationId.ToString("D");
        var fromGate = Guid.NewGuid().ToString("D");
        var toGate = Guid.NewGuid().ToString("D");
        return new(
            [
                new("integration-pack-a", 1, [source, fromGate]),
                new("integration-pack-b", 1, [toGate, target]),
            ],
            [new("integration-handover", 1, "integration-pack-a", fromGate, "integration-pack-b", toGate, 0)]);
    }

    private IEnumerable<WmsInboundTransportIntent> MutatedEnvelopes(WmsInboundTransportIntent original)
    {
        yield return original with { EventId = Guid.NewGuid() };
        yield return original with { SchemaVersion = 2 };
        yield return original with { TenantId = _otherTenant };
        yield return original with { IntentId = Guid.NewGuid() };
        yield return original with { DocumentId = Guid.NewGuid() };
        yield return original with { LineId = Guid.NewGuid() };
        yield return original with { ExecutionId = Guid.NewGuid() };
        yield return original with { WarehouseId = Guid.NewGuid() };
        yield return original with { ContainerId = Guid.NewGuid() };
        yield return original with { ItemId = Guid.NewGuid() };
        yield return original with { Batch = "OTHER-BATCH" };
        yield return original with { SourceLocationId = Guid.NewGuid() };
        yield return original with { TargetLocationId = Guid.NewGuid() };
        yield return original with { Quantity = "4.000" };
        yield return original with { UnitId = Guid.NewGuid() };
        yield return original with { Precision = original.Precision + 1 };
        yield return original with { PolicyVersion = "another-policy" };
        yield return original with { ActorId = Guid.NewGuid() };
        yield return original with { CorrelationId = Guid.NewGuid() };
        yield return original with { CausationId = Guid.NewGuid() };
        yield return original with { OccurredAt = original.OccurredAt.AddTicks(1) };
    }

    private static IEnumerable<WmsCompletion> MutatedWmsCompletions(WmsCompletion original)
    {
        yield return original with { EventId = Guid.NewGuid() };
        yield return original with { CompletionId = Guid.NewGuid() };
        yield return original with { SchemaVersion = original.SchemaVersion + 1 };
        yield return original with { Producer = "Operator" };
        yield return original with { TenantId = Guid.NewGuid() };
        yield return original with { IntentId = Guid.NewGuid() };
        yield return original with { ExecutionId = Guid.NewGuid() };
        yield return original with { TransportId = Guid.NewGuid() };
        yield return original with { ContainerId = Guid.NewGuid() };
        yield return original with { SourceLocationId = Guid.NewGuid() };
        yield return original with { FinalLocationId = Guid.NewGuid() };
        yield return original with { EvidenceRefs = ["operator-assertion"] };
        yield return original with { CompletedAt = original.CompletedAt.AddTicks(1) };
    }

    // These deterministic Leg facts exercise durable state transitions only; they are not physical evidence.
    private async Task CompleteSingleLegAsync(TransportOwner owner, Guid transportId, InboundTransportRequest request)
    {
        var transport = transportId.ToString("D");
        var beforeDispatch = await owner.ReadAsync(transport)
            ?? throw new InvalidOperationException("The transport is missing after admission.");
        var dispatch = await owner.DispatchAsync(Guid.NewGuid(), transport, 0, beforeDispatch.Version, "integration-command");
        Assert.Equal(TransportCommandDecision.Applied, dispatch.Decision);
        var accepted = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(dispatch.Value!, LegFactKind.Accepted, "fixture-accepted"), dispatch.Value!.LegVersion);
        Assert.Equal(TransportCommandDecision.Applied, accepted.Decision);
        var completed = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(dispatch.Value, LegFactKind.Completed, "fixture-final-completion", ObservedLocation: request.TargetLocationId.ToString("D")),
            accepted.Value!.Version);
        Assert.Equal(TransportCommandDecision.Applied, completed.Decision);
    }

    private async Task CompleteTwoLegsAsync(
        TransportOwner owner,
        Guid transportId,
        InboundTransportRequest request,
        string handoverLocation)
    {
        var transport = transportId.ToString("D");
        var beforeSource = await owner.ReadAsync(transport)
            ?? throw new InvalidOperationException("The transport is missing after admission.");
        var sourceDispatch = await owner.DispatchAsync(Guid.NewGuid(), transport, 0, beforeSource.Version, "integration-source-command");
        var sourceAccepted = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(sourceDispatch.Value!, LegFactKind.Accepted, "fixture-source-accepted"), sourceDispatch.Value!.LegVersion);
        var sourceCompleted = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(sourceDispatch.Value!, LegFactKind.Completed, "fixture-source-completed",
                ObservedLocation: handoverLocation), sourceAccepted.Value!.Version);
        Assert.Equal(TransportCommandDecision.Applied, sourceCompleted.Decision);

        var afterSource = await owner.ReadAsync(transport)
            ?? throw new InvalidOperationException("The transport is missing after source completion.");
        var handover = Assert.Single(afterSource.Handovers);
        var ready = await owner.ReadyAsync(Guid.NewGuid(), transport, handover.Identity, afterSource.Version);
        Assert.Equal(TransportCommandDecision.Applied, ready.Decision);
        var acceptedHandover = await owner.AcceptHandoverAsync(Guid.NewGuid(), transport, handover.Identity,
            request.ContainerId.ToString("D"), "fixture-handover-received", ready.Value!.Version);
        Assert.Equal(TransportCommandDecision.Applied, acceptedHandover.Decision);

        var beforeDestination = await owner.ReadAsync(transport)
            ?? throw new InvalidOperationException("The transport is missing after handover.");
        var destinationDispatch = await owner.DispatchAsync(Guid.NewGuid(), transport, 1, beforeDestination.Version,
            "integration-destination-command");
        var destinationAccepted = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(destinationDispatch.Value!, LegFactKind.Accepted, "fixture-destination-accepted"),
            destinationDispatch.Value!.LegVersion);
        var destinationCompleted = await owner.ApplyFactAsync(Guid.NewGuid(), transport,
            new(destinationDispatch.Value!, LegFactKind.Completed, "fixture-final-completion",
                ObservedLocation: request.TargetLocationId.ToString("D")), destinationAccepted.Value!.Version);
        Assert.Equal(TransportCommandDecision.Applied, destinationCompleted.Decision);
    }

    private static async Task AssertNoTransferAsync(WmsDbContext database, InboundFixture fixture)
    {
        Assert.Equal(5m, (await database.Balances.AsNoTracking().SingleAsync(row => row.Id == fixture.SourceBalanceId)).Quantity);
        Assert.Single(await database.Postings.AsNoTracking().Where(row => row.Kind == StockPostingKind.Receipt).ToListAsync());
        Assert.Empty(await database.Postings.AsNoTracking().Where(row => row.Kind == StockPostingKind.Transfer).ToListAsync());
    }

    private static async Task AssertSingleTransferAsync(WmsDbContext database, InboundFixture fixture, Guid postingId)
    {
        var transfer = await database.Postings.AsNoTracking().SingleAsync(row => row.Id == postingId);
        Assert.Equal(StockPostingKind.Transfer, transfer.Kind);
        Assert.Single(await database.Postings.AsNoTracking().Where(row => row.Kind == StockPostingKind.Transfer).ToListAsync());
        Assert.Equal(2, await database.Postings.CountAsync());
        Assert.Equal(0m, (await database.Balances.AsNoTracking().SingleAsync(row => row.Id == fixture.SourceBalanceId)).Quantity);
        Assert.Equal(5m, (await database.Balances.AsNoTracking().SingleAsync(row =>
            row.ContainerId == fixture.ContainerId && row.LocationId == fixture.TargetLocationId)).Quantity);
        Assert.Equal(0m, (await database.Reservations.AsNoTracking().SingleAsync()).RemainingQuantity);
        Assert.True((await database.InboundTransportInbox.AsNoTracking().SingleAsync()).Applied);
    }

    private sealed record InboundFixture(
        Guid WarehouseId,
        Guid SourceLocationId,
        Guid TargetLocationId,
        Guid ItemId,
        Guid UnitId,
        Guid ContainerId,
        Guid SourceBalanceId,
        Guid LineId,
        InboundTransportRequest Request);

    private sealed class IntegrationClock : TimeProvider
    {
        private readonly DateTimeOffset _now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class IntegrationSchema : IWarehouseLocationSchema
    {
        public Task<LocationSchemaDecision> ValidateAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid packId,
            string schemaVersion,
            string code,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(LocationSchemaDecision.Valid);
        }
    }

    private sealed class IntegrationAuthorization : IMasterDataAuthorization
    {
        private static readonly string[] Fields =
        [
            "Id", "Code", "Name", "Version", "CreatedAt", "Countable", "Precision", "BaseUnitId", "BatchRequired",
            "WarehouseId", "LocationId", "ItemId", "Batch", "ContainerId", "Enabled", "PackId", "SchemaVersion",
            "State", "Lines", "Receipts", "LineId", "ExecutionId", "Quantity", "ReceiptLocationId", "TargetLocationId",
            "BalanceId"
        ];

        public Task<IReadOnlySet<string>> ReadFieldsAsync(
            MasterDataSubject subject,
            string permission,
            Guid creator,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlySet<string>>(Fields.ToHashSet(StringComparer.Ordinal));
        }

        public Task<MasterDataCreatorAccess> ReadCreatorsAsync(
            MasterDataSubject subject,
            string permission,
            IReadOnlyCollection<string> requiredFields,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Integration fixtures use owner facts, not a creator catalog.");
    }

    private sealed class AfterSaveFault(Action? afterSave) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            afterSave?.Invoke();
            if (afterSave is null) throw new InvalidOperationException("Injected post-save owner failure.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class OwnerLockBarrier(int participants) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _allParticipants = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO bus_owner_locks", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _arrivals) == participants)
                    _allParticipants.TrySetResult();
                await _allParticipants.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }

            return result;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
