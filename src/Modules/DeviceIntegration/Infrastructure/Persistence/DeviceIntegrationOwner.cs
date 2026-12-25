using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wes.DeviceIntegration.Contracts;
using Wes.DeviceIntegration.Domain;

namespace Wes.DeviceIntegration.Infrastructure.Persistence;

internal sealed class DeviceIntegrationOwner
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly DeviceIntegrationDbContext _database;
    private readonly DbContextOptions<DeviceTargetDbContext> _targetOptions;
    private readonly Guid _actorId;
    private readonly string _writerInstanceId;
    private readonly TimeProvider _clock;
    private readonly VirtualSemanticTarget _target;

    internal DeviceIntegrationOwner(
        DeviceIntegrationDbContext database,
        DbContextOptions<DeviceTargetDbContext> targetOptions,
        Guid actorId,
        string writerInstanceId,
        TimeProvider? clock = null,
        VirtualTargetFaultMode targetFault = VirtualTargetFaultMode.None)
    {
        _database = database;
        _targetOptions = targetOptions;
        _actorId = actorId != Guid.Empty ? actorId : throw new ArgumentException("A trusted internal actor is required.", nameof(actorId));
        _writerInstanceId = DeviceSemanticIdentifiers.IsValid(writerInstanceId)
            ? writerInstanceId
            : throw new ArgumentException("A fixed writer instance identity is required.", nameof(writerInstanceId));
        _clock = clock ?? TimeProvider.System;
        _target = new(targetOptions, database.TenantId, _clock, targetFault);
    }

    internal async Task<RuleValidationResult> PublishRuleAsync(
        VirtualDeviceConfiguration configuration,
        DeviceRuleDefinition definition,
        CancellationToken cancellationToken = default)
    {
        var validation = DeviceRuleValidator.Validate(configuration, definition);
        if (!validation.IsValid) return validation;
        _database.EnsureCleanOwnerBoundary();
        await using var transaction = await _database.Database.BeginTransactionAsync(cancellationToken);
        var json = JsonSerializer.Serialize(definition, JsonOptions);
        var existing = await _database.Rules.SingleOrDefaultAsync(
            row => row.RuleId == definition.RuleId && row.Version == definition.Version, cancellationToken);
        var configurationJson = JsonSerializer.Serialize(configuration, JsonOptions);
        if (existing is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return StringComparer.Ordinal.Equals(existing.DefinitionJson, json)
                && StringComparer.Ordinal.Equals(existing.ConfigurationJson, configurationJson)
                && StringComparer.Ordinal.Equals(existing.ConfigurationVersion, configuration.ConfigurationVersion)
                && StringComparer.Ordinal.Equals(existing.CapabilityVersion, configuration.CapabilityVersion)
                ? RuleValidationResult.Valid()
                : RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity, "Published rule versions are immutable.");
        }

        _database.Rules.Add(new DeviceRuleEntity
        {
            TenantId = _database.TenantId,
            RuleId = definition.RuleId,
            Version = definition.Version,
            ConfigurationVersion = configuration.ConfigurationVersion,
            CapabilityVersion = configuration.CapabilityVersion,
            ConfigurationJson = configurationJson,
            DefinitionJson = json,
            ActorId = _actorId,
            CreatedAtUtc = UtcNow()
        });
        await _database.SaveOwnerChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RuleValidationResult.Valid();
    }

    internal async Task<SemanticExecutionResult> StartAsync(
        VirtualDeviceConfiguration configuration,
        DeviceExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidRequest(request))
            return EmptyResult(request?.OperationId ?? Guid.Empty, SemanticExecutionStatus.Conflict,
                "Execution identity is invalid.");

        var result = await LoadPublishedRuleAsync(configuration, request, cancellationToken);
        if (result.Validation is not null)
            return EmptyResult(request.OperationId, ToStatus(result.Validation.Code), result.Validation.Detail);
        var definition = result.Definition!;
        configuration = result.Configuration!;
        var validation = DeviceRuleValidator.Validate(configuration, definition);
        if (!validation.IsValid) return EmptyResult(request.OperationId, ToStatus(validation.Code), validation.Detail);
        var steps = BuildSteps(definition);
        if (request.SourceSequence > long.MaxValue - steps.Length)
            return EmptyResult(request.OperationId, SemanticExecutionStatus.Conflict,
                "The source sequence cannot represent every frozen command identity.");

        _database.EnsureCleanOwnerBoundary();
        var snapshotJson = JsonSerializer.Serialize(new SemanticSnapshot(configuration, definition), JsonOptions);
        var binding = JsonSerializer.Serialize(new
        {
            _database.TenantId,
            _actorId,
            _writerInstanceId,
            Request = request,
            Snapshot = snapshotJson
        }, JsonOptions);
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
        await using var transaction = await _database.Database.BeginTransactionAsync(cancellationToken);
        var fence = await LockWriterFenceAsync(configuration.DeviceId, cancellationToken);
        if (!StringComparer.Ordinal.Equals(fence.WriterInstanceId, _writerInstanceId))
            return EmptyResult(request.OperationId, SemanticExecutionStatus.Conflict,
                "A different persisted writer owns this device; takeover is not available in this slice.");

        var priorReceipt = await _database.OperationReceipts.SingleOrDefaultAsync(
            row => row.OperationId == request.OperationId, cancellationToken);
        if (priorReceipt is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            if (priorReceipt.ActorId != _actorId || !StringComparer.Ordinal.Equals(priorReceipt.PayloadHash, payloadHash))
                return EmptyResult(request.OperationId, SemanticExecutionStatus.Conflict,
                    "Operation identity is permanently bound to its original actor and semantic tuple.");
            var original = JsonSerializer.Deserialize<SemanticExecutionResult>(priorReceipt.ResultJson, JsonOptions)
                ?? throw new InvalidDataException("Device operation receipt result is invalid.");
            return original with { Status = SemanticExecutionStatus.Replayed, Detail = "Original admission result replayed." };
        }

        var active = await _database.ActiveScopes.SingleOrDefaultAsync(
            row => row.DeviceId == configuration.DeviceId, cancellationToken);
        if (active is not null)
            return EmptyResult(request.OperationId, SemanticExecutionStatus.Conflict,
                "An active or unresolved execution still protects this device scope.");

        var latestTelemetry = await _database.PointTelemetry
            .Where(row => row.DeviceId == configuration.DeviceId)
            .OrderByDescending(row => row.SourceGeneration)
            .ThenByDescending(row => row.SourceSequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (latestTelemetry is not null
            && (request.SourceGeneration < latestTelemetry.SourceGeneration
                || request.SourceGeneration == latestTelemetry.SourceGeneration
                && request.SourceSequence < latestTelemetry.SourceSequence))
            return EmptyResult(request.OperationId, SemanticExecutionStatus.Conflict,
                "The request source identity is older than persisted current device telemetry.");

        var executionId = Guid.NewGuid();
        if (executionId == Guid.Empty) throw new InvalidOperationException("Generated execution identity cannot be empty.");
        var commandRows = new List<DeviceCommandEntity>(steps.Length);
        var identities = ImmutableArray.CreateBuilder<DeviceCommandIdentity>(steps.Length);
        for (var index = 0; index < steps.Length; index++)
        {
            var step = steps[index];
            var commandId = Guid.NewGuid();
            var expectedSequence = checked(request.SourceSequence + index + 1);
            var identity = new DeviceCommandIdentity(request.OperationId, executionId, commandId, step.StepId,
                configuration.DeviceId, definition.RuleId, definition.Version, configuration.ConfigurationVersion,
                configuration.CapabilityVersion, request.SourceGeneration, expectedSequence, request.CorrelationId,
                request.OriginalCorrelationId);
            if (!IsValidIdentity(identity)) throw new InvalidOperationException("Generated semantic command identity failed admission validation.");
            identities.Add(identity);
            commandRows.Add(new DeviceCommandEntity
            {
                TenantId = _database.TenantId,
                CommandId = commandId,
                ExecutionId = executionId,
                StepId = step.StepId,
                DeviceId = configuration.DeviceId,
                RuleId = definition.RuleId,
                RuleVersion = definition.Version,
                ConfigurationVersion = configuration.ConfigurationVersion,
                CapabilityVersion = configuration.CapabilityVersion,
                SourceGeneration = request.SourceGeneration,
                ExpectedSequence = expectedSequence,
                CorrelationId = request.CorrelationId,
                OriginalCorrelationId = request.OriginalCorrelationId,
                ActorId = _actorId,
                StepOrdinal = index,
                Kind = step.Kind,
                PointId = step.PointId,
                ValueJson = step.Value is null ? "null" : JsonSerializer.Serialize(step.Value, JsonOptions),
                AwaitJson = step.AwaitCondition is null ? "null" : JsonSerializer.Serialize(step.AwaitCondition, JsonOptions),
                AwaitTimeoutTicks = step.AwaitTimeout?.Ticks,
                Status = "Accepted",
                CreatedAtUtc = UtcNow()
            });
        }

        var admitted = new SemanticExecutionResult(request.OperationId, executionId, SemanticExecutionStatus.Accepted,
            identities.ToImmutable(), request.OriginalCorrelationId);
        var admittedJson = JsonSerializer.Serialize(admitted, JsonOptions);
        var now = UtcNow();
        _database.Executions.Add(new DeviceExecutionEntity
        {
            TenantId = _database.TenantId,
            ExecutionId = executionId,
            OperationId = request.OperationId,
            ActorId = _actorId,
            WriterInstanceId = _writerInstanceId,
            DeviceId = configuration.DeviceId,
            RuleId = definition.RuleId,
            RuleVersion = definition.Version,
            ConfigurationVersion = configuration.ConfigurationVersion,
            CapabilityVersion = configuration.CapabilityVersion,
            Status = "Accepted",
            CorrelationId = request.CorrelationId,
            OriginalCorrelationId = request.OriginalCorrelationId,
            SourceGeneration = request.SourceGeneration,
            SourceSequence = request.SourceSequence,
            SnapshotJson = snapshotJson,
            TotalSteps = commandRows.Count,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });
        _database.Commands.AddRange(commandRows);
        _database.ActiveScopes.Add(new DeviceActiveScopeEntity
        {
            TenantId = _database.TenantId,
            DeviceId = configuration.DeviceId,
            ExecutionId = executionId,
            OperationId = request.OperationId,
            Status = "Accepted"
        });
        var receipt = new DeviceOperationReceiptEntity
        {
            TenantId = _database.TenantId,
            OperationId = request.OperationId,
            ActorId = _actorId,
            Action = "Start",
            TargetId = configuration.DeviceId,
            PayloadHash = payloadHash,
            ResultJson = admittedJson,
            CreatedAtUtc = now
        };
        _database.OperationReceipts.Add(receipt);
        _database.Audits.Add(new DeviceAuditEntity
        {
            TenantId = _database.TenantId,
            AuditId = Guid.NewGuid(),
            OperationId = request.OperationId,
            ActorId = _actorId,
            Action = receipt.Action,
            TargetId = receipt.TargetId,
            PayloadHash = payloadHash,
            CreatedAtUtc = now
        });
        await _database.SaveOwnerChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return admitted;
    }

    internal Task<SemanticExecutionResult> AdvanceAsync(Guid executionId, CancellationToken cancellationToken = default) =>
        AdvanceCoreAsync(executionId, allowDispatch: true, cancellationToken);

    private async Task<SemanticExecutionResult> AdvanceCoreAsync(
        Guid executionId,
        bool allowDispatch,
        CancellationToken cancellationToken)
    {
        if (executionId == Guid.Empty) return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Execution identity is empty.");
        _database.EnsureCleanOwnerBoundary();
        var probe = await _database.Executions.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ExecutionId == executionId, cancellationToken);
        if (probe is null) return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Execution does not exist in this tenant.");
        if (!StringComparer.Ordinal.Equals(probe.WriterInstanceId, _writerInstanceId))
            return EmptyResult(probe.OperationId, SemanticExecutionStatus.Conflict, "A different writer owns this execution.");

        DeviceExecutionEntity execution;
        DeviceCommandEntity command;
        DeviceActiveScopeEntity active;
        SemanticSnapshot snapshot;
        DeviceCommandIdentity identity;
        var dispatchWinner = false;
        await using (var transaction = await _database.Database.BeginTransactionAsync(cancellationToken))
        {
            var fence = await LockWriterFenceAsync(probe.DeviceId, cancellationToken);
            if (!StringComparer.Ordinal.Equals(fence.WriterInstanceId, _writerInstanceId))
                return EmptyResult(probe.OperationId, SemanticExecutionStatus.Conflict, "Persisted writer fence does not match.");

            _database.ChangeTracker.Clear();
            execution = await _database.Executions.SingleAsync(row => row.ExecutionId == executionId, cancellationToken);
            if (execution.Status is "Completed" or "Failed")
            {
                await transaction.CommitAsync(cancellationToken);
                return CurrentResult(execution, ParseStatus(execution.Status), null);
            }

            command = await _database.Commands.Where(row => row.ExecutionId == executionId)
                .OrderBy(row => row.StepOrdinal).FirstOrDefaultAsync(row => row.Status != "Completed", cancellationToken)
                ?? throw new InvalidDataException("A nonterminal execution has no current command.");
            active = await LockActiveScopeAsync(execution.DeviceId, cancellationToken)
                ?? throw new InvalidDataException("A nonterminal execution has no persisted active scope.");
            if (active.ExecutionId != executionId)
                return CurrentResult(execution, SemanticExecutionStatus.Conflict,
                    "Another execution owns the protected device scope.");
            snapshot = DeserializeSnapshot(execution.SnapshotJson);
            identity = ToIdentity(execution, command);

            var totalDeadlineElapsed = IsDeadlineElapsed(
                _clock.GetUtcNow(), execution.CreatedAtUtc, snapshot.Definition.TotalTimeout!.Value);
            if (totalDeadlineElapsed && (allowDispatch || command.Status == "Accepted"))
            {
                var anyTargetCallStarted = await _database.Commands.AnyAsync(
                    row => row.ExecutionId == executionId && row.DispatchedAtUtc != null, cancellationToken);
                if (!anyTargetCallStarted && command.StepOrdinal == 0 && command.Status == "Accepted")
                {
                    command.Status = "Failed";
                    execution.Status = "Failed";
                    execution.UpdatedAtUtc = UtcNow();
                    _database.ActiveScopes.Remove(active);
                    await _database.SaveOwnerChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return CurrentResult(execution, SemanticExecutionStatus.Failed,
                        "The virtual execution deadline elapsed before its first target call.");
                }

                command.Status = "Unknown";
                execution.Status = "Unknown";
                execution.UpdatedAtUtc = UtcNow();
                active.Status = "Unknown";
                await _database.SaveOwnerChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                    "The virtual execution deadline elapsed with an unresolved target result; protection remains.");
            }

            var awaitDeadlineElapsed = command.AwaitTimeoutTicks is long awaitTimeout
                && command.DispatchedAtUtc is DateTime dispatchedAt
                && IsDeadlineElapsed(_clock.GetUtcNow(), dispatchedAt, TimeSpan.FromTicks(awaitTimeout));
            if (allowDispatch && awaitDeadlineElapsed)
            {
                command.Status = "Unknown";
                execution.Status = "Unknown";
                execution.UpdatedAtUtc = UtcNow();
                active.Status = "Unknown";
                await _database.SaveOwnerChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                    "The per-step await deadline elapsed without verified completion; protection remains.");
            }

            if (!allowDispatch && (totalDeadlineElapsed || awaitDeadlineElapsed))
            {
                command.Status = "Unknown";
                execution.Status = "Unknown";
                execution.UpdatedAtUtc = UtcNow();
                active.Status = "Unknown";
                await _database.SaveOwnerChangesAsync(cancellationToken);
            }

            if (command.Status == "Accepted" && allowDispatch)
            {
                var latestTelemetry = await _database.PointTelemetry
                    .Where(row => row.DeviceId == execution.DeviceId)
                    .OrderByDescending(row => row.SourceGeneration)
                    .ThenByDescending(row => row.SourceSequence)
                    .FirstOrDefaultAsync(cancellationToken);
                // ExpectedSequence is a frozen minimum; prior same-execution feedback is the persisted high-water anchor.
                var previousStepObservation = command.StepOrdinal > 0
                    && latestTelemetry is not null
                    && latestTelemetry.SourceGeneration == command.SourceGeneration
                    && await _database.Feedback.AnyAsync(row => row.ExecutionId == executionId
                        && row.SourceGeneration == command.SourceGeneration
                        && row.SourceSequence >= command.ExpectedSequence, cancellationToken);
                if (latestTelemetry is not null
                    && (command.SourceGeneration < latestTelemetry.SourceGeneration
                        || command.SourceGeneration == latestTelemetry.SourceGeneration
                        && command.ExpectedSequence < latestTelemetry.SourceSequence
                        && !previousStepObservation))
                {
                    command.Status = "Unknown";
                    execution.Status = "Unknown";
                    execution.UpdatedAtUtc = UtcNow();
                    active.Status = "Unknown";
                    await _database.SaveOwnerChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                        "Current telemetry is newer than the frozen command sequence; protection remains.");
                }

                command.Status = "Dispatching";
                command.DispatchedAtUtc ??= UtcNow();
                execution.Status = "Awaiting";
                execution.UpdatedAtUtc = UtcNow();
                active.Status = "Awaiting";
                await _database.SaveOwnerChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                dispatchWinner = true;
            }
            else
            {
                await transaction.CommitAsync(cancellationToken);
            }

            if (!dispatchWinner)
            {
                var currentStatus = ParseStatus(execution.Status);
                if (command.Status == "Accepted")
                    return CurrentResult(execution, currentStatus, "No target call was made during recovery of an undispatched command.");
            }
        }

        if (dispatchWinner)
        {
            VirtualTargetResult targetResult;
            try
            {
                targetResult = await _target.ApplyAsync(snapshot.Configuration, identity, command.Kind, command.PointId,
                    command.Kind == "Write" ? JsonSerializer.Deserialize<SemanticValue>(command.ValueJson, JsonOptions) : null,
                    cancellationToken);
            }
            catch (VirtualTargetFailureBeforeEffectException error)
            {
                return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId, error.Message, CancellationToken.None);
            }
            catch (VirtualTargetReplyLostException error)
            {
                return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId, error.Message, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId,
                    "The caller cancelled after dispatch; target outcome requires original-command query.", CancellationToken.None);
            }
            catch (Exception error)
            {
                await MarkUnknownAsync(execution.ExecutionId, identity.CommandId,
                    $"Unexpected virtual-target failure ({error.GetType().Name}): {error.Message}", CancellationToken.None);
                throw;
            }

            if (cancellationToken.IsCancellationRequested)
                return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId,
                    "The caller cancelled after the target call; query the original command before reconciliation.", CancellationToken.None);

            if (command.Kind == "Write")
            {
                if (!IdentityMatches(identity, targetResult.Identity) || !targetResult.AppliedWrite)
                    return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId,
                        "The original write acknowledgement identity did not match; protection remains.", CancellationToken.None);
                return await MarkAwaitingObservationAsync(execution.ExecutionId, identity.CommandId, cancellationToken);
            }
            return await SaveFeedbackAsync(execution.ExecutionId, identity, targetResult, command.Kind, command.AwaitJson,
                command.AwaitTimeoutTicks, explicitRecovery: false, cancellationToken);
        }

        if (snapshot.Configuration.Capabilities.Query != CapabilityStatus.Supported)
        {
            var detail = snapshot.Configuration.Capabilities.Query == CapabilityStatus.Unsupported
                ? "Original command query is explicitly unsupported; protection remains."
                : "Original command query is unverified; protection remains.";
            return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId, detail, CancellationToken.None);
        }

        var targetObservation = await _target.QueryAsync(identity, snapshot.Configuration.Capabilities.Query, cancellationToken);
        if (targetObservation is null)
            return await ReadCurrentAsync(execution.ExecutionId,
                "The original command has no queryable receipt yet; protection remains and no write was resent.",
                cancellationToken);
        if (command.Kind == "Write" && !targetObservation.IsObservation)
        {
            if (!IdentityMatches(identity, targetObservation.Identity) || !targetObservation.AppliedWrite)
                return await MarkUnknownAsync(execution.ExecutionId, identity.CommandId,
                    "The original write receipt identity did not match; protection remains.", CancellationToken.None);
            if (IsDeadlineElapsed(_clock.GetUtcNow(), execution.CreatedAtUtc, snapshot.Definition.TotalTimeout!.Value)
                || command.AwaitTimeoutTicks is long expiredTimeout
                && command.DispatchedAtUtc is DateTime dispatched
                && IsDeadlineElapsed(_clock.GetUtcNow(), dispatched, TimeSpan.FromTicks(expiredTimeout)))
                return await ReadCurrentAsync(execution.ExecutionId,
                    "The original write receipt is verified, but its await deadline elapsed; protection remains.",
                    cancellationToken);
            return await MarkAwaitingObservationAsync(execution.ExecutionId, identity.CommandId, cancellationToken);
        }
        return await SaveFeedbackAsync(execution.ExecutionId, identity, targetObservation, command.Kind,
            command.AwaitJson, command.AwaitTimeoutTicks, explicitRecovery: !allowDispatch, cancellationToken);
    }

    internal async Task<SemanticExecutionResult> RecoverAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty) return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Operation identity is empty.");
        _database.EnsureCleanOwnerBoundary();
        var executionId = await _database.Executions.AsNoTracking()
            .Where(row => row.OperationId == operationId)
            .Select(row => (Guid?)row.ExecutionId)
            .SingleOrDefaultAsync(cancellationToken);
        if (executionId is null) return EmptyResult(operationId, SemanticExecutionStatus.Conflict, "Operation has no admitted execution.");
        return await AdvanceCoreAsync(executionId.Value, allowDispatch: false, cancellationToken);
    }

    internal async Task<SemanticExecutionResult> StopAsync(Guid executionId, CancellationToken cancellationToken = default)
    {
        _database.EnsureCleanOwnerBoundary();
        var execution = await _database.Executions.SingleOrDefaultAsync(row => row.ExecutionId == executionId, cancellationToken);
        if (execution is null) return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Execution does not exist.");
        var snapshot = DeserializeSnapshot(execution.SnapshotJson);
        return snapshot.Configuration.Capabilities.SafeStop switch
        {
            CapabilityStatus.Unsupported => CurrentResult(execution, SemanticExecutionStatus.Unsupported,
                "Virtual stop capability is explicitly unsupported; active protection is unchanged."),
            CapabilityStatus.Unverified => CurrentResult(execution, SemanticExecutionStatus.Unverified,
                "Virtual stop capability is unverified; active protection is unchanged."),
            _ => CurrentResult(execution, SemanticExecutionStatus.Unknown,
                "No stop implementation is enabled in this slice; active protection is unchanged.")
        };
    }

    internal async Task<RuleValidationResult> InjectVirtualObservationAsync(
        VirtualDeviceConfiguration configuration,
        long sourceGeneration,
        long sourceSequence,
        IReadOnlyDictionary<string, SemanticValue> values,
        CancellationToken cancellationToken = default)
    {
        if (configuration is null || values is null || values.Count == 0
            || sourceGeneration <= 0 || sourceSequence <= 0)
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "A bounded virtual observation identity and at least one typed point value are required.");
        if (!configuration.Enabled || !configuration.IsVirtualFixture)
            return RuleValidationResult.Invalid(RuleValidationCode.NotVirtual,
                "Observation injection is restricted to enabled named virtual fixtures.");
        if (configuration.Capabilities.Query != CapabilityStatus.Supported)
            return RuleValidationResult.Invalid(configuration.Capabilities.Query == CapabilityStatus.Unverified
                    ? RuleValidationCode.CapabilityUnverified : RuleValidationCode.CapabilityUnsupported,
                "Virtual observation query capability is not explicitly supported.");

        _database.EnsureCleanOwnerBoundary();
        var active = await _database.ActiveScopes.AsNoTracking()
            .SingleOrDefaultAsync(row => row.DeviceId == configuration.DeviceId, cancellationToken);
        if (active is null)
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "A virtual observation must belong to a currently protected execution.");
        var execution = await _database.Executions.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ExecutionId == active.ExecutionId, cancellationToken);
        if (execution is null || execution.Status is "Completed" or "Failed")
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "The protected execution is not eligible for a virtual observation.");
        var snapshot = DeserializeSnapshot(execution.SnapshotJson);
        if (!StringComparer.Ordinal.Equals(JsonSerializer.Serialize(configuration, JsonOptions),
                JsonSerializer.Serialize(snapshot.Configuration, JsonOptions)))
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidConfiguration,
                "Virtual observation configuration differs from the frozen execution version.");

        var command = await _database.Commands.AsNoTracking().Where(row => row.ExecutionId == execution.ExecutionId)
            .OrderBy(row => row.StepOrdinal).FirstOrDefaultAsync(row => row.Status != "Completed", cancellationToken);
        if (command is null || command.Status == "Accepted")
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "The execution has no dispatched command for this observation.");
        var identity = ToIdentity(execution, command);
        if (sourceGeneration < identity.SourceGeneration
            || sourceGeneration == identity.SourceGeneration && sourceSequence <= identity.ExpectedSequence)
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "A virtual observation must be newer than the frozen command source sequence.");
        var latestTelemetry = await _database.PointTelemetry.Where(row => row.DeviceId == configuration.DeviceId)
            .OrderByDescending(row => row.SourceGeneration).ThenByDescending(row => row.SourceSequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (latestTelemetry is not null
            && (sourceGeneration < latestTelemetry.SourceGeneration
                || sourceGeneration == latestTelemetry.SourceGeneration
                && sourceSequence <= latestTelemetry.SourceSequence))
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity,
                "A virtual observation must be newer than current persisted owner telemetry.");
        foreach (var (pointId, value) in values)
        {
            var point = configuration.Points.FirstOrDefault(candidate => candidate.PointId == pointId);
            if (point is null || !point.Readable || !DeviceRuleValidator.IsAllowedValue(point, value))
                return RuleValidationResult.Invalid(RuleValidationCode.InvalidValue,
                    "Virtual observation contains an unknown, unreadable or mistyped point.");
        }

        try
        {
            await _target.InjectObservationAsync(configuration, identity, sourceGeneration, sourceSequence,
                values, cancellationToken);
        }
        catch (InvalidOperationException error)
        {
            return RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity, error.Message);
        }
        return RuleValidationResult.Valid();
    }

    private async Task<(VirtualDeviceConfiguration? Configuration, DeviceRuleDefinition? Definition, RuleValidationResult? Validation)> LoadPublishedRuleAsync(
        VirtualDeviceConfiguration configuration,
        DeviceExecutionRequest request,
        CancellationToken cancellationToken)
    {
        _database.EnsureCleanOwnerBoundary();
        if (!DeviceSemanticIdentifiers.IsValid(request.RuleId) || request.RuleVersion <= 0)
            return (null, null, RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity, "A published rule identity is required."));
        var rule = await _database.Rules.SingleOrDefaultAsync(
            row => row.RuleId == request.RuleId && row.Version == request.RuleVersion, cancellationToken);
        if (rule is null)
            return (null, null, RuleValidationResult.Invalid(RuleValidationCode.InvalidIdentity, "The requested immutable rule version is not published."));
        var definition = JsonSerializer.Deserialize<DeviceRuleDefinition>(rule.DefinitionJson, JsonOptions)
            ?? throw new InvalidDataException("Published device rule is invalid.");
        var publishedConfiguration = JsonSerializer.Deserialize<VirtualDeviceConfiguration>(rule.ConfigurationJson, JsonOptions)
            ?? throw new InvalidDataException("Published virtual device configuration is invalid.");
        if (!configuration.Enabled)
            return (null, null, RuleValidationResult.Invalid(RuleValidationCode.Disabled, "Device configuration is disabled."));
        if (!configuration.IsVirtualFixture)
            return (null, null, RuleValidationResult.Invalid(RuleValidationCode.NotVirtual, "Only virtual fixtures can execute here."));
        if (configuration.Capabilities.Query != CapabilityStatus.Supported)
            return (null, null, RuleValidationResult.Invalid(
                configuration.Capabilities.Query == CapabilityStatus.Unverified
                    ? RuleValidationCode.CapabilityUnverified : RuleValidationCode.CapabilityUnsupported,
                "Virtual query capability is not explicitly supported."));
        if (definition.Kind is RuleKind.WriteThenAwait or RuleKind.Sequence)
        {
            if (configuration.Capabilities.Submit != CapabilityStatus.Supported)
                return (null, null, RuleValidationResult.Invalid(
                    configuration.Capabilities.Submit == CapabilityStatus.Unverified
                        ? RuleValidationCode.CapabilityUnverified : RuleValidationCode.CapabilityUnsupported,
                    "Virtual submit capability is not explicitly supported."));
            if (configuration.Capabilities.Deduplicate != CapabilityStatus.Supported)
                return (null, null, RuleValidationResult.Invalid(
                    configuration.Capabilities.Deduplicate == CapabilityStatus.Unverified
                        ? RuleValidationCode.CapabilityUnverified : RuleValidationCode.CapabilityUnsupported,
                    "Virtual command deduplication is not explicitly supported."));
        }
        if (!StringComparer.Ordinal.Equals(configuration.DeviceId, publishedConfiguration.DeviceId)
            || !StringComparer.Ordinal.Equals(configuration.ConfigurationVersion, rule.ConfigurationVersion)
            || !StringComparer.Ordinal.Equals(configuration.CapabilityVersion, rule.CapabilityVersion)
            || !StringComparer.Ordinal.Equals(JsonSerializer.Serialize(configuration, JsonOptions), rule.ConfigurationJson))
            return (null, null, RuleValidationResult.Invalid(RuleValidationCode.InvalidConfiguration,
                "Configuration body differs from its immutable published version."));
        return (publishedConfiguration, definition, null);
    }

    private async Task<DeviceWriterFenceEntity> LockWriterFenceAsync(string deviceId, CancellationToken cancellationToken)
    {
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO dev_writer_fences (TenantId, DeviceId, WriterInstanceId, Fence) VALUES ({_database.TenantId.ToByteArray()}, {deviceId}, {_writerInstanceId}, 1) ON DUPLICATE KEY UPDATE Fence = Fence",
            cancellationToken);
        return await _database.WriterFences.FromSqlInterpolated(
                $"SELECT * FROM dev_writer_fences WHERE TenantId = {_database.TenantId.ToByteArray()} AND DeviceId = {deviceId} FOR UPDATE")
            .SingleAsync(cancellationToken);
    }

    private async Task<DeviceActiveScopeEntity?> LockActiveScopeAsync(string deviceId, CancellationToken cancellationToken) =>
        await _database.ActiveScopes.FromSqlInterpolated(
                $"SELECT * FROM dev_active_scopes WHERE TenantId = {_database.TenantId.ToByteArray()} AND DeviceId = {deviceId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<SemanticExecutionResult> SaveFeedbackAsync(
        Guid executionId,
        DeviceCommandIdentity commandIdentity,
        VirtualTargetResult targetResult,
        string kind,
        string awaitJson,
        long? awaitTimeoutTicks,
        bool explicitRecovery,
        CancellationToken cancellationToken)
    {
        _database.EnsureCleanOwnerBoundary();
        await using var transaction = await _database.Database.BeginTransactionAsync(cancellationToken);
        var fence = await LockWriterFenceAsync(commandIdentity.DeviceId, cancellationToken);
        if (!StringComparer.Ordinal.Equals(fence.WriterInstanceId, _writerInstanceId))
            return EmptyResult(commandIdentity.OperationId, SemanticExecutionStatus.Conflict, "Persisted writer fence does not match.");
        _database.ChangeTracker.Clear();
        var execution = await _database.Executions.SingleAsync(row => row.ExecutionId == executionId, cancellationToken);
        if (execution.Status is "Completed" or "Failed")
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status), "A terminal execution state cannot be downgraded.");
        }
        var command = await _database.Commands.SingleAsync(row => row.CommandId == commandIdentity.CommandId, cancellationToken);
        var current = await _database.Commands.Where(row => row.ExecutionId == executionId && row.Status != "Completed")
            .OrderBy(row => row.StepOrdinal).FirstOrDefaultAsync(cancellationToken);
        var active = await LockActiveScopeAsync(command.DeviceId, cancellationToken);
        if (current is null || current.CommandId != commandIdentity.CommandId)
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status),
                "A stale response cannot change the current command or execution.");
        }
        if (active is null || active.ExecutionId != executionId)
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, SemanticExecutionStatus.Unknown, "Active scope was not released or replaced.");
        }
        var isWriteAwait = StringComparer.Ordinal.Equals(kind, "Write");
        var identityMatches = FeedbackIdentityMatches(commandIdentity, targetResult.Identity,
            requireNewerObservation: isWriteAwait);
        if (!identityMatches || targetResult.AppliedWrite || !targetResult.IsObservation)
        {
            command.Status = "Unknown";
            execution.Status = "Unknown";
            execution.UpdatedAtUtc = UtcNow();
            active.Status = "Unknown";
            await _database.SaveOwnerChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, SemanticExecutionStatus.Unknown, "Feedback identity did not match the original current command.");
        }

        var condition = string.IsNullOrEmpty(awaitJson) || awaitJson == "null"
            ? null
            : JsonSerializer.Deserialize<RuleCondition>(awaitJson, JsonOptions);
        var previousValues = new Dictionary<string, SemanticValue>(StringComparer.Ordinal);
        foreach (var point in await _database.PointTelemetry.Where(row => row.DeviceId == command.DeviceId)
                     .ToListAsync(cancellationToken))
        {
            var oldValue = JsonSerializer.Deserialize<SemanticValue>(point.ValueJson, JsonOptions);
            previousValues[point.PointId] = oldValue;
        }
        var satisfied = condition is null
            || RuleConditionEvaluator.IsSatisfied(condition, targetResult.Values, previousValues);
        var totalTimeout = DeserializeSnapshot(execution.SnapshotJson).Definition.TotalTimeout!.Value;
        var totalExpiredAtObservation = IsDeadlineElapsed(targetResult.Identity.OccurredAt,
            execution.CreatedAtUtc, totalTimeout);
        var totalExpiredAtRecovery = IsDeadlineElapsed(_clock.GetUtcNow(), execution.CreatedAtUtc, totalTimeout);
        var awaitExpired = !satisfied && awaitTimeoutTicks is long timeoutTicks
            && command.DispatchedAtUtc is DateTime dispatchedAt
            && IsDeadlineElapsed(_clock.GetUtcNow(), dispatchedAt, TimeSpan.FromTicks(timeoutTicks));
        var awaitExpiredAtRecovery = awaitTimeoutTicks is long recoveredTimeoutTicks
            && command.DispatchedAtUtc is DateTime recoveredDispatch
            && IsDeadlineElapsed(_clock.GetUtcNow(), recoveredDispatch, TimeSpan.FromTicks(recoveredTimeoutTicks));
        var deadlineExpired = totalExpiredAtObservation || totalExpiredAtRecovery || awaitExpiredAtRecovery;
        var receivedAt = targetResult.Identity.ReceivedAt.UtcDateTime;
        var priorFeedback = await _database.Feedback.SingleOrDefaultAsync(
            row => row.EventId == targetResult.Identity.EventId, cancellationToken);
        if (priorFeedback is not null)
        {
            if (!satisfied && awaitExpired)
            {
                command.Status = "Unknown";
                execution.Status = "Unknown";
                execution.UpdatedAtUtc = UtcNow();
                active.Status = "Unknown";
                await _database.SaveOwnerChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                    "Per-step await expired without verified completion; device scope remains protected.");
            }
            return CurrentResult(execution, ParseStatus(execution.Status),
                "The original feedback fact was already persisted; no later fact was inferred.");
        }
        var latestTelemetry = await _database.PointTelemetry.Where(row => row.DeviceId == command.DeviceId)
            .OrderByDescending(row => row.SourceGeneration).ThenByDescending(row => row.SourceSequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (latestTelemetry is not null
            && !IsAtLeast(targetResult.Identity.SourceGeneration, targetResult.Identity.SourceSequence,
                latestTelemetry.SourceGeneration, latestTelemetry.SourceSequence))
        {
            command.Status = "Unknown";
            execution.Status = "Unknown";
            execution.UpdatedAtUtc = UtcNow();
            active.Status = "Unknown";
            await _database.SaveOwnerChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                "A stale observation cannot overwrite newer persisted telemetry; protection remains.");
        }
        var duplicateSequence = await _database.Feedback.AnyAsync(row => row.DeviceId == command.DeviceId
            && row.SourceGeneration == targetResult.Identity.SourceGeneration
            && row.SourceSequence == targetResult.Identity.SourceSequence
            && row.EventId != targetResult.Identity.EventId, cancellationToken);
        if (duplicateSequence)
        {
            command.Status = "Unknown";
            execution.Status = "Unknown";
            execution.UpdatedAtUtc = UtcNow();
            active.Status = "Unknown";
            await _database.SaveOwnerChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, SemanticExecutionStatus.Unknown,
                "A different immutable feedback event already owns this device source sequence.");
        }
        _database.Feedback.Add(new DeviceFeedbackEntity
        {
            TenantId = _database.TenantId,
            EventId = targetResult.Identity.EventId,
            OperationId = targetResult.Identity.OperationId,
            ExecutionId = targetResult.Identity.ExecutionId,
            CommandId = targetResult.Identity.CommandId,
            StepId = targetResult.Identity.StepId,
            DeviceId = targetResult.Identity.DeviceId,
            ConfigurationVersion = targetResult.Identity.ConfigurationVersion,
            CapabilityVersion = targetResult.Identity.CapabilityVersion,
            SourceGeneration = targetResult.Identity.SourceGeneration,
            SourceSequence = targetResult.Identity.SourceSequence,
            CorrelationId = targetResult.Identity.CorrelationId,
            OriginalCorrelationId = targetResult.Identity.OriginalCorrelationId,
            ValuesJson = JsonSerializer.Serialize(targetResult.Values, JsonOptions),
            OccurredAtUtc = targetResult.Identity.OccurredAt.UtcDateTime,
            ReceivedAtUtc = receivedAt
        });
        foreach (var (pointId, value) in targetResult.Values)
        {
            var telemetry = await _database.PointTelemetry.SingleOrDefaultAsync(
                row => row.DeviceId == command.DeviceId && row.PointId == pointId, cancellationToken);
            if (telemetry is null)
            {
                _database.PointTelemetry.Add(new DevicePointTelemetryEntity
                {
                    TenantId = _database.TenantId,
                    DeviceId = command.DeviceId,
                    PointId = pointId,
                    SourceGeneration = targetResult.Identity.SourceGeneration,
                    SourceSequence = targetResult.Identity.SourceSequence,
                    ValueJson = JsonSerializer.Serialize(value, JsonOptions),
                    ReceivedAtUtc = receivedAt
                });
            }
            else if (targetResult.Identity.SourceGeneration > telemetry.SourceGeneration
                     || targetResult.Identity.SourceGeneration == telemetry.SourceGeneration
                     && targetResult.Identity.SourceSequence > telemetry.SourceSequence)
            {
                telemetry.SourceGeneration = targetResult.Identity.SourceGeneration;
                telemetry.SourceSequence = targetResult.Identity.SourceSequence;
                telemetry.ValueJson = JsonSerializer.Serialize(value, JsonOptions);
                telemetry.ReceivedAtUtc = receivedAt;
            }
        }

        var completionVerified = satisfied && (!deadlineExpired || explicitRecovery);
        command.Status = completionVerified ? "Completed" : deadlineExpired || awaitExpired ? "Unknown" : "Awaiting";
        var remaining = await _database.Commands.AnyAsync(
            row => row.ExecutionId == executionId && row.StepOrdinal > command.StepOrdinal && row.Status != "Completed",
            cancellationToken);
        if (completionVerified && remaining && deadlineExpired)
        {
            execution.Status = "Unknown";
            active.Status = "Unknown";
        }
        else if (!completionVerified)
        {
            var unknown = deadlineExpired || awaitExpired;
            execution.Status = unknown ? "Unknown" : "Awaiting";
            active.Status = unknown ? "Unknown" : "Awaiting";
        }
        else if (remaining)
        {
            execution.Status = "Awaiting";
            active.Status = "Awaiting";
        }
        else
        {
            execution.Status = "Completed";
            _database.ActiveScopes.Remove(active);
        }
        execution.UpdatedAtUtc = UtcNow();
        await _database.SaveOwnerChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var detail = deadlineExpired
            ? completionVerified && !remaining
                ? "The original command condition was verified during explicit recovery after its frozen deadline; deadline diagnostic retained."
                : completionVerified
                    ? "The current command was verified during explicit recovery after deadline; later frozen commands remain undispatched and protected."
                    : "Deadline elapsed without a satisfying original-command observation; protection remains."
            : completionVerified
                ? null
                : "Await condition is not satisfied; device scope remains protected.";
        return CurrentResult(execution, completionVerified && (!remaining || !deadlineExpired)
                ? ParseStatus(execution.Status)
                : deadlineExpired ? SemanticExecutionStatus.Unknown : SemanticExecutionStatus.Awaiting,
            detail);
    }

    private async Task<SemanticExecutionResult> MarkUnknownAsync(
        Guid executionId,
        Guid commandId,
        string detail,
        CancellationToken cancellationToken)
    {
        _database.EnsureCleanOwnerBoundary();
        await using var transaction = await _database.Database.BeginTransactionAsync(cancellationToken);
        var probe = await _database.Executions.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ExecutionId == executionId, cancellationToken);
        var probeCommand = await _database.Commands.AsNoTracking()
            .SingleOrDefaultAsync(row => row.CommandId == commandId, cancellationToken);
        if (probe is null || probeCommand is null)
            return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Original execution or command no longer exists.");
        var fence = await LockWriterFenceAsync(probe.DeviceId, cancellationToken);
        if (!StringComparer.Ordinal.Equals(fence.WriterInstanceId, _writerInstanceId))
            return EmptyResult(probe.OperationId, SemanticExecutionStatus.Conflict, "Persisted writer fence does not match.");
        _database.ChangeTracker.Clear();
        var execution = await _database.Executions.SingleAsync(row => row.ExecutionId == executionId, cancellationToken);
        if (execution.Status is "Completed" or "Failed")
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status), "A terminal execution state cannot be downgraded.");
        }
        var command = await _database.Commands.SingleAsync(row => row.CommandId == commandId, cancellationToken);
        var current = await _database.Commands.Where(row => row.ExecutionId == executionId && row.Status != "Completed")
            .OrderBy(row => row.StepOrdinal).FirstOrDefaultAsync(cancellationToken);
        var active = await LockActiveScopeAsync(execution.DeviceId, cancellationToken);
        if (current is null || current.CommandId != commandId || active is null || active.ExecutionId != executionId)
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status),
                "A stale failure cannot change the current command or active device scope.");
        }
        command.Status = "Unknown";
        execution.Status = "Unknown";
        execution.UpdatedAtUtc = UtcNow();
        active.Status = "Unknown";
        await _database.SaveOwnerChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CurrentResult(execution, SemanticExecutionStatus.Unknown, detail);
    }

    private async Task<SemanticExecutionResult> MarkAwaitingObservationAsync(
        Guid executionId,
        Guid commandId,
        CancellationToken cancellationToken)
    {
        _database.EnsureCleanOwnerBoundary();
        await using var transaction = await _database.Database.BeginTransactionAsync(cancellationToken);
        var commandProbe = await _database.Commands.AsNoTracking()
            .SingleOrDefaultAsync(row => row.CommandId == commandId, cancellationToken);
        if (commandProbe is null) return EmptyResult(Guid.Empty, SemanticExecutionStatus.Conflict, "Original command no longer exists.");
        var fence = await LockWriterFenceAsync(commandProbe.DeviceId, cancellationToken);
        if (!StringComparer.Ordinal.Equals(fence.WriterInstanceId, _writerInstanceId))
            return EmptyResult(commandProbe.ExecutionId, SemanticExecutionStatus.Conflict, "Persisted writer fence does not match.");
        _database.ChangeTracker.Clear();
        var execution = await _database.Executions.SingleAsync(row => row.ExecutionId == executionId, cancellationToken);
        if (execution.Status is "Completed" or "Failed")
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status), "A terminal execution state cannot be downgraded.");
        }
        var command = await _database.Commands.SingleAsync(row => row.CommandId == commandId, cancellationToken);
        var current = await _database.Commands.Where(row => row.ExecutionId == executionId && row.Status != "Completed")
            .OrderBy(row => row.StepOrdinal).FirstOrDefaultAsync(cancellationToken);
        var active = await LockActiveScopeAsync(command.DeviceId, cancellationToken);
        if (current is null || current.CommandId != commandId || active is null || active.ExecutionId != executionId)
        {
            await transaction.CommitAsync(cancellationToken);
            return CurrentResult(execution, ParseStatus(execution.Status),
                "A stale target receipt cannot change the current command or active device scope.");
        }
        command.Status = "Awaiting";
        execution.Status = "Awaiting";
        execution.UpdatedAtUtc = UtcNow();
        active.Status = "Awaiting";
        await _database.SaveOwnerChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return CurrentResult(execution, SemanticExecutionStatus.Awaiting,
            "The original write is durable; a later correlated observation is still required.");
    }

    private async Task<SemanticExecutionResult> ReadCurrentAsync(
        Guid executionId,
        string? detail,
        CancellationToken cancellationToken)
    {
        _database.EnsureCleanOwnerBoundary();
        var execution = await _database.Executions.AsNoTracking()
            .SingleAsync(row => row.ExecutionId == executionId, cancellationToken);
        return CurrentResult(execution, ParseStatus(execution.Status), detail);
    }

    private SemanticExecutionResult CurrentResult(
        DeviceExecutionEntity execution,
        SemanticExecutionStatus status,
        string? detail)
    {
        var commands = _database.Commands.Where(row => row.ExecutionId == execution.ExecutionId)
            .OrderBy(row => row.StepOrdinal).AsEnumerable()
            .Select(row => ToIdentity(execution, row)).ToImmutableArray();
        return new(execution.OperationId, execution.ExecutionId, status, commands,
            execution.OriginalCorrelationId, detail);
    }

    private static SemanticSnapshot DeserializeSnapshot(string json) =>
        JsonSerializer.Deserialize<SemanticSnapshot>(json, JsonOptions)
        ?? throw new InvalidDataException("Device execution snapshot is invalid.");

    private static ImmutableArray<ExecutionStep> BuildSteps(DeviceRuleDefinition definition)
    {
        if (definition.Kind is RuleKind.Sequence or RuleKind.WriteThenAwait)
            return definition.Steps.Select(step => new ExecutionStep(step.StepId, "Write", step.PointId, step.Value,
                    step.AwaitCondition, step.AwaitTimeout))
                .ToImmutableArray();
        if (definition.Kind == RuleKind.MonitorThenRead)
        {
            var conditionPointId = definition.Condition?.Conditions[0].PointId
                ?? throw new InvalidDataException("MonitorThenRead definition has no condition point.");
            return
            [
                new("monitor", "Monitor", conditionPointId, null, definition.Condition, null),
                new("read", "Read", definition.ReadPointId!, null, null, null)
            ];
        }
        var pointId = definition.Condition?.Conditions[0].PointId
            ?? throw new InvalidDataException("Monitor definition has no condition point.");
        return [new("monitor", "Monitor", pointId, null, definition.Condition, null)];
    }

    private static DeviceCommandIdentity ToIdentity(DeviceExecutionEntity execution, DeviceCommandEntity command) =>
        new(execution.OperationId, execution.ExecutionId, command.CommandId, command.StepId,
            command.DeviceId, command.RuleId, command.RuleVersion, command.ConfigurationVersion,
            command.CapabilityVersion, command.SourceGeneration, command.ExpectedSequence,
            command.CorrelationId, command.OriginalCorrelationId);

    private static bool IdentityMatches(DeviceCommandIdentity expected, DeviceFeedbackIdentity actual) =>
        actual.EventId != Guid.Empty && actual.SchemaVersion == 1
        && actual.OperationId == expected.OperationId && actual.ExecutionId == expected.ExecutionId
        && actual.CommandId == expected.CommandId && StringComparer.Ordinal.Equals(actual.StepId, expected.StepId)
        && StringComparer.Ordinal.Equals(actual.DeviceId, expected.DeviceId)
        && StringComparer.Ordinal.Equals(actual.ConfigurationVersion, expected.ConfigurationVersion)
        && StringComparer.Ordinal.Equals(actual.CapabilityVersion, expected.CapabilityVersion)
        && actual.SourceGeneration == expected.SourceGeneration && actual.SourceSequence == expected.ExpectedSequence
        && StringComparer.Ordinal.Equals(actual.CorrelationId, expected.CorrelationId)
        && StringComparer.Ordinal.Equals(actual.OriginalCorrelationId, expected.OriginalCorrelationId)
        && actual.OccurredAt.Offset == TimeSpan.Zero && actual.ReceivedAt.Offset == TimeSpan.Zero
        && actual.ReceivedAt >= actual.OccurredAt;

    private static bool FeedbackIdentityMatches(
        DeviceCommandIdentity expected,
        DeviceFeedbackIdentity actual,
        bool requireNewerObservation)
    {
        var sourceIsCurrentOrNewer = actual.SourceGeneration > expected.SourceGeneration
            || actual.SourceGeneration == expected.SourceGeneration
            && actual.SourceSequence >= expected.ExpectedSequence;
        var sourceIsStrictlyNewer = actual.SourceGeneration > expected.SourceGeneration
            || actual.SourceGeneration == expected.SourceGeneration
            && actual.SourceSequence > expected.ExpectedSequence;
        return actual.EventId != Guid.Empty && actual.SchemaVersion == 1
            && actual.OperationId == expected.OperationId && actual.ExecutionId == expected.ExecutionId
            && actual.CommandId == expected.CommandId && StringComparer.Ordinal.Equals(actual.StepId, expected.StepId)
            && StringComparer.Ordinal.Equals(actual.DeviceId, expected.DeviceId)
            && StringComparer.Ordinal.Equals(actual.ConfigurationVersion, expected.ConfigurationVersion)
            && StringComparer.Ordinal.Equals(actual.CapabilityVersion, expected.CapabilityVersion)
            && sourceIsCurrentOrNewer && (!requireNewerObservation || sourceIsStrictlyNewer)
            && StringComparer.Ordinal.Equals(actual.CorrelationId, expected.CorrelationId)
            && StringComparer.Ordinal.Equals(actual.OriginalCorrelationId, expected.OriginalCorrelationId)
            && actual.SourceGeneration > 0 && actual.SourceSequence > 0
            && actual.OccurredAt.Offset == TimeSpan.Zero && actual.ReceivedAt.Offset == TimeSpan.Zero
            && actual.ReceivedAt >= actual.OccurredAt;
    }

    private static bool IsAtLeast(long generation, long sequence, long otherGeneration, long otherSequence) =>
        generation > otherGeneration || generation == otherGeneration && sequence >= otherSequence;

    private static bool IsDeadlineElapsed(DateTimeOffset now, DateTime startUtc, TimeSpan timeout)
    {
        var start = new DateTimeOffset(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc));
        return now >= start && now - start >= timeout;
    }

    private static SemanticExecutionStatus ToStatus(RuleValidationCode code) => code switch
    {
        RuleValidationCode.Disabled => SemanticExecutionStatus.Disabled,
        RuleValidationCode.CapabilityUnsupported => SemanticExecutionStatus.Unsupported,
        RuleValidationCode.CapabilityUnverified or RuleValidationCode.NotVirtual => SemanticExecutionStatus.Unverified,
        _ => SemanticExecutionStatus.Conflict
    };

    private static SemanticExecutionStatus ParseStatus(string status) => status switch
    {
        "Accepted" => SemanticExecutionStatus.Accepted,
        "Awaiting" => SemanticExecutionStatus.Awaiting,
        "Completed" => SemanticExecutionStatus.Completed,
        "Failed" => SemanticExecutionStatus.Failed,
        "Unknown" => SemanticExecutionStatus.Unknown,
        _ => SemanticExecutionStatus.Conflict
    };

    private static SemanticExecutionResult EmptyResult(Guid operationId, SemanticExecutionStatus status, string? detail) =>
        new(operationId, Guid.Empty, status, [], "", detail);

    private static bool IsValidRequest(DeviceExecutionRequest? request) =>
        request is not null && request.OperationId != Guid.Empty && DeviceSemanticIdentifiers.IsValid(request.RuleId)
        && request.RuleVersion > 0 && DeviceSemanticIdentifiers.IsValid(request.CorrelationId)
        && DeviceSemanticIdentifiers.IsValid(request.OriginalCorrelationId)
        && request.SourceGeneration > 0 && request.SourceSequence >= 0;

    private static bool IsValidIdentity(DeviceCommandIdentity identity) =>
        identity.OperationId != Guid.Empty && identity.ExecutionId != Guid.Empty && identity.CommandId != Guid.Empty
        && DeviceSemanticIdentifiers.IsValid(identity.StepId) && DeviceSemanticIdentifiers.IsValid(identity.DeviceId)
        && DeviceSemanticIdentifiers.IsValid(identity.RuleId) && identity.RuleVersion > 0
        && DeviceSemanticIdentifiers.IsValid(identity.ConfigurationVersion)
        && DeviceSemanticIdentifiers.IsValid(identity.CapabilityVersion)
        && identity.SourceGeneration > 0 && identity.ExpectedSequence > 0
        && DeviceSemanticIdentifiers.IsValid(identity.CorrelationId)
        && DeviceSemanticIdentifiers.IsValid(identity.OriginalCorrelationId);

    private DateTime UtcNow() => _clock.GetUtcNow().UtcDateTime;

    private sealed record SemanticSnapshot(VirtualDeviceConfiguration Configuration, DeviceRuleDefinition Definition);
    private sealed record ExecutionStep(
        string StepId,
        string Kind,
        string PointId,
        SemanticValue? Value,
        RuleCondition? AwaitCondition,
        TimeSpan? AwaitTimeout);
}
