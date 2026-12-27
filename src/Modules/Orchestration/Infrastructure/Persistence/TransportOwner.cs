using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wes.Orchestration.Contracts;
using Wes.Orchestration.Domain.Transport;

namespace Wes.Orchestration.Infrastructure.Persistence;

public enum TransportCommandDecision
{
    Created,
    Applied,
    Replayed,
    Conflict,
    NotFound,
    Invalid,
}

public enum TransportOwnerFailure
{
    OperationIdentityMismatch,
    IntentAlreadyExists,
    ExecutionAlreadyExists,
    ContainerProtected,
    VersionConflict,
    DomainRejected,
    CompletionAlreadyExists,
    TransportAlreadyExists,
}

public sealed record TransportCommandResult<T>(
    TransportCommandDecision Decision,
    T? Value = default,
    TransportOwnerFailure? Failure = null);

public sealed record TransportCreateReceipt(string TransportId, long Version);
public sealed record TransportReadyReceipt(string TransportId, int HandoverSequence, long Version);
public sealed record TransportFactReceipt(string TransportId, int LegSequence, long Version);
public sealed record TransportHandoverReceipt(string TransportId, int HandoverSequence, long Version);
public sealed record TransportCancelReceipt(string TransportId, long Version);
public sealed record TransportSynchronizationReceipt(string TransportId, long Version);
public sealed record PackDispatchMessage(ExecutionIdentity Identity);
public sealed record WmsCompletionMessage(
    string TransportId,
    string ContainerId,
    string CompletionId,
    ExecutionIdentity FinalIdentity,
    Guid EventId = default);

public sealed class TransportOwner(TransportOwnerDbContext database, Guid actorId, TimeProvider? clock = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly int MaximumJsonCharacters = 1_000_000;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Guid TenantId => database.TenantId;
    public Guid ActorId { get; } = actorId != Guid.Empty
        ? actorId
        : throw new ArgumentException("Transport owner requires a fixed trusted internal actor.", nameof(actorId));

    public async Task<TransportCommandResult<TransportCreateReceipt>> CreateAsync(
        Guid operationId,
        Guid intentId,
        Guid executionId,
        string transportId,
        string containerId,
        string completionId,
        TransportPlan plan,
        CancellationToken cancellationToken = default)
    {
        RequireOperationId(operationId);
        RequireOperationId(intentId);
        RequireOperationId(executionId);
        ValidateIdentifier(transportId, nameof(transportId));
        ValidateIdentifier(containerId, nameof(containerId));
        ValidateIdentifier(completionId, nameof(completionId));
        ArgumentNullException.ThrowIfNull(plan);
        ValidatePlanIdentifiers(plan);
        var body = new CreateBody(intentId, executionId, transportId, containerId, completionId, StorePlan(plan));
        var bodyJson = Serialize(body);
        ValidateJson(bodyJson, nameof(plan));
        return await WriteAsync(operationId, "Create", transportId, null, bodyJson, async () =>
        {
            var conflict = await CreateConflictAsync(intentId, executionId, transportId, containerId, completionId,
                plan.Legs.Count > 0, cancellationToken);
            if (conflict is not null)
                return Rejected<TransportCreateReceipt>(TransportCommandDecision.Conflict, conflict);
            var (aggregate, _) = StageOrder(intentId, executionId, transportId, containerId, completionId, plan);

            var result = new TransportCreateReceipt(transportId, aggregate.Version);
            AddOperation(operationId, "Create", transportId, null, bodyJson, result);
            return new TransportCommandResult<TransportCreateReceipt>(TransportCommandDecision.Created, result);
        }, cancellationToken);
    }

    public async Task<WmsTransportAdmission> AdmitInboundAsync(
        WmsInboundTransportIntent intent,
        WmsTransportPlanningConfiguration? planningConfiguration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.TenantId != TenantId || intent.IntentId == Guid.Empty
            || intent.ActorId == Guid.Empty || intent.ActorId == ActorId)
            return Admission(WmsTransportIntegrationDecision.Rejected, intent);

        EnsureIndependentUnitOfWork();
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await AcquireTenantLockAsync(cancellationToken);
        var envelopeJson = Serialize(intent);
        var matches = await database.Orders.Where(row =>
                row.WmsIntentId == intent.IntentId || row.WmsEventId == intent.EventId
                    || row.ExecutionId == intent.ExecutionId)
            .Take(2)
            .ToListAsync(cancellationToken);
        if (matches.Count > 1)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Conflict, intent);
        }

        var existing = matches.SingleOrDefault();
        if (existing is not null)
        {
            if (existing.WmsIntentId != intent.IntentId
                || existing.WmsEventId != intent.EventId
                || !string.Equals(existing.WmsEnvelopeJson, envelopeJson, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return Admission(WmsTransportIntegrationDecision.Conflict, intent);
            }

            var replay = await ReadOriginalAdmissionAsync(existing, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return replay is null
                ? Admission(WmsTransportIntegrationDecision.Conflict, intent)
                : replay with { Decision = WmsTransportIntegrationDecision.Replayed };
        }

        if (planningConfiguration is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Unavailable, intent);
        }

        if (!IsValidWmsIntent(intent))
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Rejected, intent);
        }

        if (await database.Orders.AnyAsync(row => row.WmsEventId == intent.EventId, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Conflict, intent);
        }

        TransportPlan plan;
        try
        {
            var source = intent.SourceLocationId.ToString("D");
            var destination = intent.TargetLocationId.ToString("D");
            plan = TransportPlanner.Plan(source, destination,
                planningConfiguration.Packs.Select(pack => new PackCoverage(pack.PackId, pack.Version, pack.Locations, pack.Priority)),
                planningConfiguration.Handovers.Select(link => new HandoverLink(link.LinkId, link.Version,
                    link.FromPackId, link.FromLocation, link.ToPackId, link.ToLocation, link.Priority)));
        }
        catch (TransportDomainException)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Rejected, intent);
        }

        if (plan.IsNoTransport)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Rejected, intent);
        }

        try
        {
            ValidatePlanIdentifiers(plan);
        }
        catch (ArgumentException)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Rejected, intent);
        }

        var transportId = Guid.NewGuid();
        var completionId = Guid.NewGuid();
        var completionEventId = Guid.NewGuid();
        var admissionOperationId = Guid.NewGuid();
        var acknowledgementOperationId = Guid.NewGuid();
        var transportText = transportId.ToString("D");
        var completionText = completionId.ToString("D");
        var bodyJson = Serialize(new WmsAdmissionBody(intent, StorePlan(plan)));
        ValidateJson(bodyJson, nameof(intent));
        var conflict = await CreateConflictAsync(intent.IntentId, intent.ExecutionId, transportText,
            intent.ContainerId.ToString("D"), completionText, plan.Legs.Count > 0, cancellationToken);
        if (conflict is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return Admission(WmsTransportIntegrationDecision.Conflict, intent);
        }

        var (aggregate, row) = StageOrder(intent.IntentId, intent.ExecutionId, transportText,
            intent.ContainerId.ToString("D"), completionText, plan);
        row.WmsEventId = intent.EventId;
        row.WmsIntentId = intent.IntentId;
        row.WmsEnvelopeJson = envelopeJson;
        row.WmsCompletionEventId = completionEventId;
        row.WmsSynchronizationOperationId = acknowledgementOperationId;
        row.WmsAdmissionOperationId = admissionOperationId;
        var acceptance = Admission(WmsTransportIntegrationDecision.Accepted, intent, transportId);
        AddOperation(admissionOperationId, "AdmitWmsInbound", transportText, null, bodyJson, acceptance);
        await database.SaveChangesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken);
        return acceptance;
    }

    public async Task<WmsTransportCompletionLookup> FindInboundCompletionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        if (executionId == Guid.Empty)
            return new(WmsTransportIntegrationDecision.Rejected);
        EnsureIndependentUnitOfWork();
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var row = await database.Orders.SingleOrDefaultAsync(item => item.ExecutionId == executionId && item.WmsIntentId != null,
            cancellationToken);
        if (row is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(WmsTransportIntegrationDecision.NotFound);
        }

        var result = await ReadInboundCompletionAsync(row, null, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<WmsTransportCompletionLookup> VerifyInboundCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(completion);
        if (intent.TenantId != TenantId || intent.ActorId == ActorId || !IsValidWmsIntent(intent))
            return new(WmsTransportIntegrationDecision.Rejected);
        EnsureIndependentUnitOfWork();
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var row = await database.Orders.SingleOrDefaultAsync(item => item.WmsIntentId == intent.IntentId, cancellationToken);
        if (row is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(WmsTransportIntegrationDecision.NotFound);
        }

        var result = await ReadInboundCompletionAsync(row, intent, completion, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<WmsTransportIntegrationDecision> AcknowledgeInboundCompletionAsync(
        WmsInboundTransportIntent intent,
        WmsTransportCompletion completion,
        CancellationToken cancellationToken = default)
    {
        var verified = await VerifyInboundCompletionAsync(intent, completion, cancellationToken);
        if (verified.Decision is not (WmsTransportIntegrationDecision.Accepted or WmsTransportIntegrationDecision.Replayed)
            || verified.Completion is null)
            return verified.Decision;
        if (verified.Completion.AcknowledgementOperationId != completion.AcknowledgementOperationId
            || verified.Completion.ExpectedVersion != completion.ExpectedVersion)
            return WmsTransportIntegrationDecision.Conflict;

        var result = await AcknowledgeSynchronizationAsync(verified.Completion.AcknowledgementOperationId,
            verified.Completion.TransportId.ToString("D"), verified.Completion.CompletionId.ToString("D"),
            verified.Completion.ExpectedVersion, cancellationToken);
        return result.Decision switch
        {
            TransportCommandDecision.Applied => WmsTransportIntegrationDecision.Accepted,
            TransportCommandDecision.Replayed => WmsTransportIntegrationDecision.Replayed,
            TransportCommandDecision.Conflict => WmsTransportIntegrationDecision.Conflict,
            TransportCommandDecision.NotFound => WmsTransportIntegrationDecision.NotFound,
            _ => WmsTransportIntegrationDecision.Rejected,
        };
    }

    public async Task<TransportOrder?> ReadAsync(string transportId, CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(transportId, nameof(transportId));
        EnsureIndependentUnitOfWork();
        await using var transaction = await database.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var row = await database.Orders.AsNoTracking().SingleOrDefaultAsync(item => item.TransportId == transportId, cancellationToken);
        if (row is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var journal = await database.Journal.AsNoTracking().Where(item => item.TransportId == transportId)
            .OrderBy(item => item.Sequence).ToListAsync(cancellationToken);
        var result = Reconstruct(row, journal);
        await ValidateContainerProtectionAsync(row, result, journal, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public Task<TransportCommandResult<ExecutionIdentity>> DispatchAsync(
        Guid operationId,
        string transportId,
        int legSequence,
        long expectedVersion,
        string commandId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(transportId, nameof(transportId));
        ValidateIdentifier(commandId, nameof(commandId));
        var bodyJson = Serialize(new DispatchBody(legSequence, commandId));
        return MutateAsync(operationId, "Dispatch", transportId, expectedVersion, bodyJson, async (aggregate, row) =>
        {
            if (await database.Outbox.AnyAsync(item => item.MessageKind == "PackDispatch" && item.MessageId == commandId, cancellationToken))
                throw new TransportIdentityConflictException();
            var identity = aggregate.DispatchLeg(legSequence, expectedVersion, commandId);
            var messageJson = Serialize(new PackDispatchMessage(identity));
            ValidateJson(messageJson, nameof(commandId));
            database.Outbox.Add(new TransportOutboxEntity
            {
                TenantId = TenantId,
                OperationId = operationId,
                MessageKind = "PackDispatch",
                MessageSequence = legSequence,
                MessageId = commandId,
                TransportId = transportId,
                PayloadJson = messageJson,
                State = "Pending",
                CreatedAtUtcTicks = _clock.GetUtcNow().UtcTicks,
            });
            return identity;
        }, cancellationToken);
    }

    public Task<TransportCommandResult<TransportFactReceipt>> ApplyFactAsync(
        Guid operationId,
        string transportId,
        LegFact fact,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(fact.Identity);
        ValidateIdentifier(transportId, nameof(transportId));
        ValidateExecutionIdentifiers(fact.Identity);
        ValidateIdentifier(fact.EvidenceId, nameof(fact.EvidenceId));
        if (fact.ObservedLocation is not null) ValidateIdentifier(fact.ObservedLocation, nameof(fact.ObservedLocation));
        var bodyJson = Serialize(fact);
        return MutateAsync(operationId, "ApplyFact", transportId, expectedVersion, bodyJson, (aggregate, row) =>
        {
            if (row.WmsIntentId is not null
                && aggregate.Legs.Count > 0
                && fact.Kind == LegFactKind.Completed
                && fact.Identity.LegSequence == aggregate.Legs[^1].Sequence)
            {
                var originalIntent = Deserialize<WmsInboundTransportIntent>(
                    row.WmsEnvelopeJson ?? throw new InvalidDataException("The original WMS intent is missing."));
                var expectedLocation = originalIntent.TargetLocationId.ToString("D");
                if (!string.Equals(fact.ObservedLocation, expectedLocation, StringComparison.Ordinal))
                    throw new TransportDomainException(TransportFailure.IdentityMismatch,
                        "A WMS-bound final completion requires its original exact final location.");
            }

            var priorVersion = aggregate.Version;
            aggregate.ApplyFact(fact, expectedVersion);
            if (aggregate.Version != priorVersion && aggregate.WmsSynchronization == WmsSynchronizationStatus.Pending)
            {
                var finalIdentity = aggregate.Legs.Single(leg => leg.Sequence == fact.Identity.LegSequence).Identity
                    ?? throw new InvalidDataException("Completed final Leg has no original execution identity.");
                var completionEventId = row.WmsCompletionEventId ?? Guid.NewGuid();
                var payloadJson = Serialize(new WmsCompletionMessage(
                    transportId, aggregate.ContainerId, aggregate.CompletionId, finalIdentity, completionEventId));
                ValidateJson(payloadJson, nameof(fact));
                database.Outbox.Add(new TransportOutboxEntity
                {
                    TenantId = TenantId,
                    OperationId = operationId,
                    MessageKind = "WmsCompletion",
                    MessageId = aggregate.CompletionId,
                    TransportId = transportId,
                    PayloadJson = payloadJson,
                    State = "Pending",
                    CreatedAtUtcTicks = _clock.GetUtcNow().UtcTicks,
                });
            }

            return Task.FromResult(new TransportFactReceipt(transportId, fact.Identity.LegSequence, aggregate.Version));
        }, cancellationToken);
    }

    public Task<TransportCommandResult<TransportReadyReceipt>> ReadyAsync(
        Guid operationId,
        string transportId,
        RuntimeHandoverIdentity identity,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ValidateHandoverIdentifiers(identity);
        ValidateIdentifier(transportId, nameof(transportId));
        var bodyJson = Serialize(identity);
        return MutateAsync(operationId, "Ready", transportId, expectedVersion, bodyJson, (aggregate, _) =>
        {
            aggregate.MarkHandoverReady(identity, expectedVersion);
            return Task.FromResult(new TransportReadyReceipt(transportId, identity.FromLegSequence, aggregate.Version));
        }, cancellationToken);
    }

    public Task<TransportCommandResult<TransportHandoverReceipt>> AcceptHandoverAsync(
        Guid operationId,
        string transportId,
        RuntimeHandoverIdentity identity,
        string containerId,
        string evidenceId,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ValidateHandoverIdentifiers(identity);
        ValidateIdentifier(transportId, nameof(transportId));
        ValidateIdentifier(containerId, nameof(containerId));
        ValidateIdentifier(evidenceId, nameof(evidenceId));
        var bodyJson = Serialize(new AcceptBody(identity, containerId, evidenceId));
        return MutateAsync(operationId, "AcceptHandover", transportId, expectedVersion, bodyJson, (aggregate, _) =>
        {
            aggregate.AcceptHandover(identity, containerId, evidenceId, expectedVersion);
            return Task.FromResult(new TransportHandoverReceipt(transportId, identity.FromLegSequence, aggregate.Version));
        }, cancellationToken);
    }

    public Task<TransportCommandResult<TransportCancelReceipt>> CancelAsync(
        Guid operationId,
        string transportId,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(transportId, nameof(transportId));
        var bodyJson = Serialize(new CancelBody());
        return MutateAsync(operationId, "Cancel", transportId, expectedVersion, bodyJson, async (aggregate, row) =>
        {
            aggregate.RequestCancellation(expectedVersion);
            if (aggregate.State == TransportStatus.Cancelled
                && !await database.Journal.AnyAsync(item => item.TransportId == transportId && item.Kind == "Dispatch", cancellationToken))
            {
                var claim = await database.ContainerClaims.SingleOrDefaultAsync(
                    item => item.ContainerId == row.ContainerId && item.TransportId == transportId, cancellationToken)
                    ?? throw new InvalidDataException("Never-dispatched cancellation has no matching protected container claim.");
                database.ContainerClaims.Remove(claim);
            }
            return new TransportCancelReceipt(transportId, aggregate.Version);
        }, cancellationToken);
    }

    public Task<TransportCommandResult<TransportSynchronizationReceipt>> AcknowledgeSynchronizationAsync(
        Guid operationId,
        string transportId,
        string completionId,
        long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentifier(transportId, nameof(transportId));
        ValidateIdentifier(completionId, nameof(completionId));
        var bodyJson = Serialize(new SynchronizationBody(completionId));
        return MutateAsync(operationId, "AcknowledgeSynchronization", transportId, expectedVersion, bodyJson, async (aggregate, row) =>
        {
            var previousVersion = aggregate.Version;
            aggregate.AcknowledgeWmsSynchronization(completionId, expectedVersion);
            if (aggregate.Version != previousVersion && aggregate.Legs.Count > 0)
            {
                var claim = await database.ContainerClaims.SingleOrDefaultAsync(
                    item => item.ContainerId == row.ContainerId && item.TransportId == transportId, cancellationToken)
                    ?? throw new InvalidDataException("Final synchronization has no matching protected container claim.");
                database.ContainerClaims.Remove(claim);
            }
            return new TransportSynchronizationReceipt(transportId, aggregate.Version);
        }, cancellationToken);
    }

    private async Task<TransportCommandResult<T>> MutateAsync<T>(
        Guid operationId,
        string action,
        string transportId,
        long expectedVersion,
        string bodyJson,
        Func<TransportOrder, TransportOrderEntity, Task<T>> transition,
        CancellationToken cancellationToken)
    {
        RequireOperationId(operationId);
        ValidateJson(bodyJson, nameof(bodyJson));
        return await WriteAsync(operationId, action, transportId, expectedVersion, bodyJson, async () =>
        {
            var row = await database.Orders.SingleOrDefaultAsync(item => item.TransportId == transportId, cancellationToken);
            if (row is null) return Rejected<T>(TransportCommandDecision.NotFound);
            var history = await database.Journal.AsNoTracking().Where(item => item.TransportId == transportId)
                .OrderBy(item => item.Sequence).ToListAsync(cancellationToken);
            var aggregate = Reconstruct(row, history);
            await ValidateContainerProtectionAsync(row, aggregate, history, cancellationToken);
            try
            {
                var previousVersion = aggregate.Version;
                var value = await transition(aggregate, row);
                if (aggregate.Version != previousVersion)
                {
                    var transitionRow = MakeJournal(row, operationId, action, expectedVersion, aggregate.Version, bodyJson,
                        aggregate.Version - previousVersion);
                    database.Journal.Add(transitionRow);
                    row.Version = aggregate.Version;
                }

                AddOperation(operationId, action, transportId, expectedVersion, bodyJson, value);
                return new TransportCommandResult<T>(TransportCommandDecision.Applied, value);
            }
            catch (TransportDomainException error)
            {
                var failure = error.Failure == TransportFailure.VersionConflict
                    ? TransportOwnerFailure.VersionConflict : TransportOwnerFailure.DomainRejected;
                return Rejected<T>(TransportCommandDecision.Invalid, failure);
            }
            catch (TransportIdentityConflictException)
            {
                return Rejected<T>(TransportCommandDecision.Conflict, TransportOwnerFailure.OperationIdentityMismatch);
            }
        }, cancellationToken);
    }

    private async Task<TransportCommandResult<T>> WriteAsync<T>(
        Guid operationId,
        string action,
        string targetId,
        long? expectedVersion,
        string bodyJson,
        Func<Task<TransportCommandResult<T>>> work,
        CancellationToken cancellationToken)
    {
        EnsureIndependentUnitOfWork();
        await using var transaction = await database.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        await AcquireTenantLockAsync(cancellationToken);
        var existing = await database.OperationReceipts.AsNoTracking()
            .SingleOrDefaultAsync(row => row.OperationId == operationId, cancellationToken);
        if (existing is not null)
        {
            if (existing.ActorId != ActorId
                || !string.Equals(existing.Action, action, StringComparison.Ordinal)
                || !string.Equals(existing.TargetId, targetId, StringComparison.Ordinal)
                || existing.ExpectedVersion != expectedVersion
                || !string.Equals(existing.BodyJson, bodyJson, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return Rejected<T>(TransportCommandDecision.Conflict, TransportOwnerFailure.OperationIdentityMismatch);
            }

            var replay = Deserialize<T>(existing.ResultJson);
            await transaction.CommitAsync(cancellationToken);
            return new TransportCommandResult<T>(TransportCommandDecision.Replayed, replay);
        }

        var result = await work();
        if (result.Decision is TransportCommandDecision.Created or TransportCommandDecision.Applied)
            await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task AcquireTenantLockAsync(CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlRawAsync(
            "INSERT INTO bus_owner_locks (TenantId) VALUES ({0}) ON DUPLICATE KEY UPDATE TenantId = VALUES(TenantId)",
            [TenantId.ToByteArray()],
            cancellationToken);
        var mutex = await database.OwnerLocks.FromSqlRaw(
                "SELECT TenantId FROM bus_owner_locks WHERE TenantId = {0} FOR UPDATE",
                TenantId.ToByteArray())
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(cancellationToken);
        if (mutex.TenantId != TenantId)
            throw new InvalidDataException("Transport tenant mutex could not be established.");
    }

    private async Task<TransportOwnerFailure?> CreateConflictAsync(
        Guid intentId,
        Guid executionId,
        string transportId,
        string containerId,
        string completionId,
        bool claimContainer,
        CancellationToken cancellationToken)
    {
        if (await database.Orders.AnyAsync(row => row.IntentId == intentId, cancellationToken))
            return TransportOwnerFailure.IntentAlreadyExists;
        if (await database.Orders.AnyAsync(row => row.ExecutionId == executionId, cancellationToken))
            return TransportOwnerFailure.ExecutionAlreadyExists;
        if (await database.Orders.AnyAsync(row => row.TransportId == transportId, cancellationToken))
            return TransportOwnerFailure.TransportAlreadyExists;
        if (await database.Orders.AnyAsync(row => row.CompletionId == completionId, cancellationToken))
            return TransportOwnerFailure.CompletionAlreadyExists;
        if (claimContainer && await database.ContainerClaims.AnyAsync(row => row.ContainerId == containerId, cancellationToken))
            return TransportOwnerFailure.ContainerProtected;
        return null;
    }

    private (TransportOrder Aggregate, TransportOrderEntity Row) StageOrder(
        Guid intentId,
        Guid executionId,
        string transportId,
        string containerId,
        string completionId,
        TransportPlan plan)
    {
        var aggregate = TransportOrder.Create(transportId, containerId, completionId, plan);
        var initialJson = Serialize(StoreInitial(aggregate, plan));
        ValidateJson(initialJson, nameof(plan));
        var row = new TransportOrderEntity
        {
            TenantId = TenantId,
            TransportId = transportId,
            IntentId = intentId,
            ExecutionId = executionId,
            ContainerId = containerId,
            CompletionId = completionId,
            InitialJson = initialJson,
            Version = aggregate.Version,
        };
        database.Orders.Add(row);
        if (plan.Legs.Count > 0)
        {
            database.ContainerClaims.Add(new TransportContainerClaimEntity
            {
                TenantId = TenantId,
                ContainerId = containerId,
                TransportId = transportId,
            });
        }

        return (aggregate, row);
    }

    private async Task<WmsTransportAdmission?> ReadOriginalAdmissionAsync(
        TransportOrderEntity row,
        CancellationToken cancellationToken)
    {
        if (row.WmsIntentId is not Guid intentId || row.WmsEventId is not Guid eventId
            || row.WmsAdmissionOperationId is not Guid operationId || row.WmsEnvelopeJson is null
            || !Guid.TryParseExact(row.TransportId, "D", out var transportId))
            throw new InvalidDataException("The original WMS admission association is incomplete.");
        var operation = await database.OperationReceipts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OperationId == operationId, cancellationToken)
            ?? throw new InvalidDataException("The original WMS admission receipt is missing.");
        var original = Deserialize<WmsTransportAdmission>(operation.ResultJson);
        if (operation.ActorId != ActorId)
            return null;
        if (operation.Action != "AdmitWmsInbound"
            || operation.TargetId != row.TransportId
            || operation.ExpectedVersion is not null
            || original.Decision != WmsTransportIntegrationDecision.Accepted
            || original.TenantId != TenantId
            || original.IntentId != intentId
            || original.ExecutionId != row.ExecutionId
            || original.TransportId != transportId
            || original.SchemaVersion != 1
            || !Guid.TryParseExact(row.CompletionId, "D", out _)
            || row.WmsCompletionEventId is null
            || row.WmsSynchronizationOperationId is null
            || Deserialize<WmsInboundTransportIntent>(row.WmsEnvelopeJson).EventId != eventId)
            throw new InvalidDataException("The original WMS admission receipt does not match its stored association.");
        return original;
    }

    private async Task<WmsTransportCompletionLookup> ReadInboundCompletionAsync(
        TransportOrderEntity row,
        WmsInboundTransportIntent? expectedIntent,
        WmsTransportCompletion? expectedCompletion,
        CancellationToken cancellationToken)
    {
        if (row.WmsIntentId is not Guid intentId || row.WmsEventId is not Guid eventId
            || row.WmsCompletionEventId is not Guid completionEventId
            || row.WmsSynchronizationOperationId is not Guid acknowledgementOperationId
            || row.WmsEnvelopeJson is null
            || !Guid.TryParseExact(row.TransportId, "D", out var transportId)
            || !Guid.TryParseExact(row.CompletionId, "D", out var completionId))
            throw new InvalidDataException("The original WMS completion identities are incomplete.");
        var originalIntent = Deserialize<WmsInboundTransportIntent>(row.WmsEnvelopeJson);
        if (!IsValidWmsIntent(originalIntent)
            || originalIntent.TenantId != TenantId
            || originalIntent.IntentId != intentId
            || originalIntent.EventId != eventId
            || originalIntent.ExecutionId != row.ExecutionId
            || originalIntent.ContainerId.ToString("D") != row.ContainerId
            || row.IntentId != originalIntent.IntentId
            || row.ExecutionId != originalIntent.ExecutionId
            || expectedIntent is not null && !string.Equals(row.WmsEnvelopeJson, Serialize(expectedIntent), StringComparison.Ordinal))
            return new(WmsTransportIntegrationDecision.Rejected);

        var journal = await database.Journal.AsNoTracking().Where(item => item.TransportId == row.TransportId)
            .OrderBy(item => item.Sequence).ToListAsync(cancellationToken);
        var aggregate = Reconstruct(row, journal);
        await ValidateContainerProtectionAsync(row, aggregate, journal, cancellationToken);
        if (aggregate.State != TransportStatus.Completed
            || aggregate.WmsSynchronization is not (WmsSynchronizationStatus.Pending or WmsSynchronizationStatus.Synchronized)
            || aggregate.Legs.Count == 0
            || aggregate.Legs[^1].Status != ExecutionLegStatus.Completed
            || aggregate.Legs[^1].Identity is not ExecutionIdentity finalIdentity)
            return new(WmsTransportIntegrationDecision.Incomplete, originalIntent);

        var finalFacts = journal.Where(item => item.Kind == "ApplyFact")
            .Select(item => (Journal: item, Fact: Deserialize<LegFact>(item.PayloadJson)))
            .Where(item => item.Fact.Kind == LegFactKind.Completed && item.Fact.Identity == finalIdentity)
            .ToArray();
        if (finalFacts.Length != 1)
            throw new InvalidDataException("The completed final Leg has no unique original completion fact.");
        var finalFact = finalFacts[0];
        var expectedLocation = originalIntent.TargetLocationId.ToString("D");
        if (!string.Equals(finalFact.Fact.ObservedLocation, expectedLocation, StringComparison.Ordinal))
            return new(WmsTransportIntegrationDecision.Incomplete, originalIntent);

        var audit = await database.Audits.AsNoTracking().SingleOrDefaultAsync(item =>
            item.OperationId == finalFact.Journal.OperationId && item.Action == "ApplyFact", cancellationToken)
            ?? throw new InvalidDataException("The final completion fact has no original owner audit time.");
        var completedAt = new DateTimeOffset(new DateTime(audit.CreatedAtUtcTicks, DateTimeKind.Utc));
        if (completedAt < originalIntent.OccurredAt)
            return new(WmsTransportIntegrationDecision.Incomplete, originalIntent);

        var result = new WmsTransportCompletion(
            completionEventId,
            completionId,
            TenantId,
            intentId,
            originalIntent.ExecutionId,
            transportId,
            originalIntent.ContainerId,
            originalIntent.SourceLocationId,
            originalIntent.TargetLocationId,
            [finalFact.Fact.EvidenceId],
            completedAt,
            finalFact.Journal.ResultVersion,
            acknowledgementOperationId);
        if (expectedCompletion is not null && !Equivalent(result, expectedCompletion))
            return new(WmsTransportIntegrationDecision.Rejected);
        var decision = aggregate.WmsSynchronization == WmsSynchronizationStatus.Synchronized
            ? WmsTransportIntegrationDecision.Replayed
            : WmsTransportIntegrationDecision.Accepted;
        return new(decision, originalIntent, result);
    }

    private static bool IsValidWmsIntent(WmsInboundTransportIntent intent) =>
        intent.EventId != Guid.Empty
        && intent.SchemaVersion == 1
        && intent.TenantId != Guid.Empty
        && intent.IntentId != Guid.Empty
        && intent.DocumentId != Guid.Empty
        && intent.LineId != Guid.Empty
        && intent.ExecutionId != Guid.Empty
        && intent.WarehouseId != Guid.Empty
        && intent.ContainerId != Guid.Empty
        && intent.ItemId != Guid.Empty
        && intent.Batch is not null
        && intent.SourceLocationId != Guid.Empty
        && intent.TargetLocationId != Guid.Empty
        && intent.SourceLocationId != intent.TargetLocationId
        && decimal.TryParse(intent.Quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
        && quantity > 0m
        && intent.UnitId != Guid.Empty
        && intent.Precision is >= 0 and <= 6
        && intent.PolicyVersion == "WES-RULES-1.0"
        && intent.ActorId != Guid.Empty
        && intent.CorrelationId != Guid.Empty
        && intent.CausationId != Guid.Empty
        && intent.OccurredAt != default
        && intent.OccurredAt.Offset == TimeSpan.Zero;

    private WmsTransportAdmission Admission(
        WmsTransportIntegrationDecision decision,
        WmsInboundTransportIntent intent,
        Guid transportId = default) =>
        new(decision, TenantId, intent.IntentId, intent.ExecutionId, transportId, intent.SchemaVersion);

    private static bool Equivalent(WmsTransportCompletion left, WmsTransportCompletion right) =>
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

    private void AddOperation<T>(Guid operationId, string action, string targetId, long? expectedVersion, string bodyJson, T result)
    {
        ValidateJson(bodyJson, nameof(bodyJson));
        var resultJson = Serialize(result);
        ValidateJson(resultJson, nameof(result));
        var now = _clock.GetUtcNow().UtcTicks;
        database.OperationReceipts.Add(new TransportOperationReceiptEntity
        {
            TenantId = TenantId,
            OperationId = operationId,
            ActorId = ActorId,
            Action = action,
            TargetId = targetId,
            ExpectedVersion = expectedVersion,
            BodyJson = bodyJson,
            ResultJson = resultJson,
            CreatedAtUtcTicks = now,
        });
        database.Audits.Add(new TransportAuditEntity
        {
            TenantId = TenantId,
            Id = Guid.NewGuid(),
            OperationId = operationId,
            ActorId = ActorId,
            Action = action,
            TargetId = targetId,
            BodyJson = bodyJson,
            CreatedAtUtcTicks = now,
        });
    }

    private static TransportJournalEntity MakeJournal(
        TransportOrderEntity order,
        Guid operationId,
        string kind,
        long expectedVersion,
        long resultVersion,
        string payload,
        long versionDelta)
    {
        if (versionDelta != 1)
            throw new InvalidDataException("A single durable command must create exactly one domain version transition.");
        return new TransportJournalEntity
        {
            TenantId = order.TenantId,
            TransportId = order.TransportId,
            Sequence = checked((int)(resultVersion - 1)),
            Kind = kind switch
            {
                "Dispatch" => "Dispatch",
                "ApplyFact" => "ApplyFact",
                "Ready" => "Ready",
                "AcceptHandover" => "AcceptHandover",
                "Cancel" => "Cancel",
                "AcknowledgeSynchronization" => "Sync",
                _ => throw new InvalidDataException("Unknown transport journal transition."),
            },
            ExpectedVersion = expectedVersion,
            ResultVersion = resultVersion,
            OperationId = operationId,
            PayloadJson = payload,
        };
    }

    private TransportOrder Reconstruct(TransportOrderEntity row, IReadOnlyList<TransportJournalEntity> journal)
    {
        try
        {
            ValidateIdentifier(row.TransportId, nameof(row.TransportId));
            ValidateIdentifier(row.ContainerId, nameof(row.ContainerId));
            ValidateIdentifier(row.CompletionId, nameof(row.CompletionId));
            if (row.IntentId == Guid.Empty || row.ExecutionId == Guid.Empty)
                throw new InvalidDataException("Stored transport original identities are missing.");
            return ReconstructValidated(row, journal);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or TransportDomainException)
        {
            throw new InvalidDataException("Stored transport identities, plan or journal are malformed.", error);
        }
    }

    private TransportOrder ReconstructValidated(TransportOrderEntity row, IReadOnlyList<TransportJournalEntity> journal)
    {
        var initial = Deserialize<StoredInitial>(row.InitialJson);
        if (initial.Plan is null)
            throw new InvalidDataException("Stored transport initial plan is missing.");
        var plan = RestorePlan(initial.Plan);
        var identities = initial.Plan.Handovers.Select(item => new RuntimeHandoverIdentity(
            item.TokenId, row.TransportId, row.ContainerId, item.LinkId, item.LinkVersion,
            item.FromLegSequence, item.ToLegSequence, item.FromPackId, item.ToPackId)).ToArray();
        var order = TransportOrder.Rehydrate(row.TransportId, row.ContainerId, row.CompletionId, plan, identities);
        for (var index = 0; index < journal.Count; index++)
        {
            var item = journal[index];
            if (item.OperationId == Guid.Empty || item.Sequence != index + 1
                || item.ExpectedVersion != order.Version || item.ResultVersion != order.Version + 1)
                throw new InvalidDataException("Stored transport journal sequence or version is inconsistent.");
            try
            {
                switch (item.Kind)
                {
                    case "Dispatch":
                        var dispatch = Deserialize<DispatchBody>(item.PayloadJson);
                        order.DispatchLeg(dispatch.LegSequence, item.ExpectedVersion, dispatch.CommandId);
                        break;
                    case "ApplyFact":
                        order.ApplyFact(Deserialize<LegFact>(item.PayloadJson), item.ExpectedVersion);
                        break;
                    case "Ready":
                        order.MarkHandoverReady(Deserialize<RuntimeHandoverIdentity>(item.PayloadJson), item.ExpectedVersion);
                        break;
                    case "AcceptHandover":
                        var acceptance = Deserialize<AcceptBody>(item.PayloadJson);
                        order.AcceptHandover(acceptance.Identity, acceptance.ContainerId, acceptance.EvidenceId, item.ExpectedVersion);
                        break;
                    case "Cancel":
                        order.RequestCancellation(item.ExpectedVersion);
                        break;
                    case "Sync":
                        var synchronization = Deserialize<SynchronizationBody>(item.PayloadJson);
                        order.AcknowledgeWmsSynchronization(synchronization.CompletionId, item.ExpectedVersion);
                        break;
                    default:
                        throw new InvalidDataException("Unknown transport journal transition.");
                }
            }
            catch (TransportDomainException error)
            {
                throw new InvalidDataException("Stored transport journal cannot be replayed by the domain.", error);
            }

            if (order.Version != item.ResultVersion)
                throw new InvalidDataException("Stored transport journal replay produced an unexpected version.");
        }

        if (row.Version != order.Version || initial.Plan.Legs is null || initial.Plan.Handovers is null)
            throw new InvalidDataException("Transport owner projection does not match its immutable journal and plan.");
        return order;
    }

    private async Task ValidateContainerProtectionAsync(
        TransportOrderEntity row,
        TransportOrder order,
        IReadOnlyList<TransportJournalEntity> journal,
        CancellationToken cancellationToken)
    {
        if (order.Legs.Count == 0) return;
        var claim = await database.ContainerClaims.SingleOrDefaultAsync(
            item => item.ContainerId == row.ContainerId, cancellationToken);
        var released = order.State == TransportStatus.Completed
                && order.WmsSynchronization == WmsSynchronizationStatus.Synchronized
            || order.State == TransportStatus.Cancelled
                && journal.All(item => item.Kind != "Dispatch");
        if (released)
        {
            if (claim is not null && string.Equals(claim.TransportId, row.TransportId, StringComparison.Ordinal))
                throw new InvalidDataException("A safely released transport still owns a container claim.");
        }
        else if (claim is null || !string.Equals(claim.TransportId, row.TransportId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Transport container protection is missing or belongs to another order.");
        }
    }

    private static StoredTransportPlan StorePlan(TransportPlan plan) => new(
        plan.Source,
        plan.Destination,
        plan.SelectionPriority,
        plan.Legs.Select(item => new StoredLeg(item.Sequence, item.PackId, item.PackVersion, item.Source, item.Destination)).ToArray(),
        plan.Handovers.Select(item => new StoredHandover(item.LinkId, item.LinkVersion, item.FromLegSequence,
            item.ToLegSequence, item.FromPackId, item.FromLocation, item.ToPackId, item.ToLocation, Guid.Empty)).ToArray());

    private static StoredInitial StoreInitial(TransportOrder order, TransportPlan plan)
    {
        var storedPlan = StorePlan(plan);
        return new StoredInitial(storedPlan with
        {
            Handovers = storedPlan.Handovers.Select((item, index) => item with { TokenId = order.Handovers[index].Identity.TokenId }).ToArray(),
        });
    }

    private static TransportPlan RestorePlan(StoredTransportPlan stored)
    {
        if (stored.Legs is null || stored.Handovers is null
            || stored.Legs.Any(item => item is null)
            || stored.Handovers.Any(item => item is null)
            || stored.SelectionPriority < 0
            || stored.Legs.Count > 0 && string.Equals(stored.Source, stored.Destination, StringComparison.Ordinal)
            || stored.Legs.Count == 0 && !string.Equals(stored.Source, stored.Destination, StringComparison.Ordinal)
            || stored.Legs.Select((item, index) => item.Sequence == index).Any(valid => !valid)
            || stored.Legs.Any(item => item.PackVersion <= 0 || string.IsNullOrWhiteSpace(item.PackId)
                || string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Destination))
            || stored.Legs.Count > 0 && (!string.Equals(stored.Legs[0].Source, stored.Source, StringComparison.Ordinal)
                || !string.Equals(stored.Legs[^1].Destination, stored.Destination, StringComparison.Ordinal))
            || stored.Handovers.Count != Math.Max(0, stored.Legs.Count - 1)
            || stored.Handovers.Select((item, index) => item.FromLegSequence == index && item.ToLegSequence == index + 1
                && item.LinkVersion > 0 && !string.IsNullOrWhiteSpace(item.LinkId)
                && string.Equals(item.FromPackId, stored.Legs[index].PackId, StringComparison.Ordinal)
                && string.Equals(item.ToPackId, stored.Legs[index + 1].PackId, StringComparison.Ordinal)
                && string.Equals(item.FromLocation, stored.Legs[index].Destination, StringComparison.Ordinal)
                && string.Equals(item.ToLocation, stored.Legs[index + 1].Source, StringComparison.Ordinal)).Any(valid => !valid))
            throw new InvalidDataException("Stored transport initial plan is malformed.");
        TransportDomainException.RequireIdentifier(stored.Source, nameof(stored.Source));
        TransportDomainException.RequireIdentifier(stored.Destination, nameof(stored.Destination));
        var legs = stored.Legs.Select(item => new PlannedLeg(item.Sequence, item.PackId, item.PackVersion, item.Source, item.Destination)).ToArray();
        var handovers = stored.Handovers.Select(item => new PlannedHandover(item.LinkId, item.LinkVersion,
            item.FromLegSequence, item.ToLegSequence, item.FromPackId, item.FromLocation, item.ToPackId, item.ToLocation)).ToArray();
        var plan = new TransportPlan(stored.Source, stored.Destination, stored.SelectionPriority, legs, handovers);
        ValidatePlanIdentifiers(plan);
        return plan;
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static T Deserialize<T>(string json)
    {
        if (json is null || json.Length > MaximumJsonCharacters)
            throw new InvalidDataException("Stored transport JSON exceeds the supported one-million-character limit.");
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidDataException("Stored transport JSON is null or malformed.");
    }

    private static void ValidateJson(string json, string parameter)
    {
        if (json.Length > MaximumJsonCharacters)
            throw new ArgumentException("Transport semantic payload exceeds the supported one-million-character limit.", parameter);
    }

    private static void ValidateIdentifier(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.EndsWith(' ') || value.Any(char.IsControl)
            || value.Any(character => char.IsSurrogate(character)))
            throw new ArgumentException("Transport identifiers must contain 1-128 non-control BMP characters and cannot end in a space.", parameter);
    }

    private static void ValidatePlanIdentifiers(TransportPlan plan)
    {
        ValidateIdentifier(plan.Source, nameof(plan.Source));
        ValidateIdentifier(plan.Destination, nameof(plan.Destination));
        foreach (var leg in plan.Legs)
        {
            ValidateIdentifier(leg.PackId, nameof(leg.PackId));
            ValidateIdentifier(leg.Source, nameof(leg.Source));
            ValidateIdentifier(leg.Destination, nameof(leg.Destination));
        }
        foreach (var handover in plan.Handovers)
        {
            ValidateIdentifier(handover.LinkId, nameof(handover.LinkId));
            ValidateIdentifier(handover.FromPackId, nameof(handover.FromPackId));
            ValidateIdentifier(handover.ToPackId, nameof(handover.ToPackId));
            ValidateIdentifier(handover.FromLocation, nameof(handover.FromLocation));
            ValidateIdentifier(handover.ToLocation, nameof(handover.ToLocation));
        }
    }

    private static void ValidateExecutionIdentifiers(ExecutionIdentity identity)
    {
        ValidateIdentifier(identity.TransportId, nameof(identity.TransportId));
        ValidateIdentifier(identity.ContainerId, nameof(identity.ContainerId));
        ValidateIdentifier(identity.PackId, nameof(identity.PackId));
        ValidateIdentifier(identity.CommandId, nameof(identity.CommandId));
    }

    private static void ValidateHandoverIdentifiers(RuntimeHandoverIdentity identity)
    {
        ValidateIdentifier(identity.TransportId, nameof(identity.TransportId));
        ValidateIdentifier(identity.ContainerId, nameof(identity.ContainerId));
        ValidateIdentifier(identity.LinkId, nameof(identity.LinkId));
        ValidateIdentifier(identity.FromPackId, nameof(identity.FromPackId));
        ValidateIdentifier(identity.ToPackId, nameof(identity.ToPackId));
    }

    private static void RequireOperationId(Guid value)
    {
        if (value == Guid.Empty) throw new ArgumentException("Transport operation identities must be nonempty.", nameof(value));
    }

    private void EnsureIndependentUnitOfWork()
    {
        if (database.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Transport owner rejects caller-managed and ambient transactions.");
        if (database.ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Transport owner requires a clean independent DbContext unit of work.");
        database.ChangeTracker.Clear();
    }

    private static TransportCommandResult<T> Rejected<T>(
        TransportCommandDecision decision,
        TransportOwnerFailure? failure = null) => new(decision, default, failure);

    private sealed record CreateBody(Guid IntentId, Guid ExecutionId, string TransportId, string ContainerId, string CompletionId, StoredTransportPlan Plan);
    private sealed record WmsAdmissionBody(WmsInboundTransportIntent Intent, StoredTransportPlan Plan);
    private sealed record StoredInitial(StoredTransportPlan Plan);
    private sealed record DispatchBody(int LegSequence, string CommandId);
    private sealed record AcceptBody(RuntimeHandoverIdentity Identity, string ContainerId, string EvidenceId);
    private sealed record CancelBody;
    private sealed record SynchronizationBody(string CompletionId);
    private sealed class TransportIdentityConflictException : Exception { }
}
