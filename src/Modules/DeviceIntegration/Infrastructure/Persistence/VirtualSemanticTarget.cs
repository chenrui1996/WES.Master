using System.Collections.Immutable;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wes.DeviceIntegration.Contracts;
using Wes.DeviceIntegration.Domain;

namespace Wes.DeviceIntegration.Infrastructure.Persistence;

internal enum VirtualTargetFaultMode
{
    None,
    ReplyLostAfterCommit,
    BeforeEffect,
    WrongIdentity,
    OldGeneration,
    OutOfOrder
}

internal sealed record VirtualTargetResult(
    DeviceFeedbackIdentity Identity,
    ImmutableDictionary<string, SemanticValue> Values,
    bool AppliedWrite,
    bool IsObservation = false);

internal sealed class VirtualSemanticTarget(
    DbContextOptions<DeviceTargetDbContext> options,
    Guid tenantId,
    TimeProvider clock,
    VirtualTargetFaultMode faultMode)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private VirtualTargetFaultMode _faultMode = faultMode;

    internal async Task<VirtualTargetResult?> QueryAsync(
        DeviceCommandIdentity identity,
        CapabilityStatus queryCapability,
        CancellationToken cancellationToken)
    {
        if (queryCapability != CapabilityStatus.Supported) return null;
        await using var target = new DeviceTargetDbContext(options, tenantId);
        await using var transaction = await target.Database.BeginTransactionAsync(cancellationToken);
        await LockWriterFenceAsync(target, identity.DeviceId, cancellationToken);
        var observation = await target.Observations
            .Where(row => row.CommandId == identity.CommandId)
            .OrderByDescending(row => row.SourceGeneration)
            .ThenByDescending(row => row.SourceSequence)
            .FirstOrDefaultAsync(cancellationToken);
        var receipt = observation is null
            ? await target.Receipts.SingleOrDefaultAsync(row => row.CommandId == identity.CommandId, cancellationToken)
            : null;
        await transaction.CommitAsync(cancellationToken);
        return observation is not null ? ToResult(observation) : receipt is null ? null : ToResult(receipt);
    }

    internal async Task<VirtualTargetResult> ApplyAsync(
        VirtualDeviceConfiguration configuration,
        DeviceCommandIdentity identity,
        string kind,
        string pointId,
        SemanticValue? value,
        CancellationToken cancellationToken)
    {
        ValidateConfiguration(configuration, kind);
        var pointDefinition = configuration.Points.FirstOrDefault(point => point.PointId == pointId);
        if (pointDefinition is null
            || StringComparer.Ordinal.Equals(kind, "Write")
            && (!pointDefinition.Writable || value is null || !DeviceRuleValidator.IsAllowedValue(pointDefinition, value.Value))
            || !StringComparer.Ordinal.Equals(kind, "Write") && !pointDefinition.Readable)
            throw new InvalidOperationException("The virtual target point is not explicitly allowlisted, accessible and correctly typed.");
        if (_faultMode == VirtualTargetFaultMode.BeforeEffect)
        {
            _faultMode = VirtualTargetFaultMode.None;
            throw new VirtualTargetFailureBeforeEffectException("Virtual target rejected the call before any effect.");
        }

        var now = clock.GetUtcNow();
        var replyLost = _faultMode == VirtualTargetFaultMode.ReplyLostAfterCommit;
        await using var target = new DeviceTargetDbContext(options, tenantId);
        await using var transaction = await target.Database.BeginTransactionAsync(cancellationToken);
        await LockWriterFenceAsync(target, identity.DeviceId, cancellationToken);
        var active = await LockActiveScopeAsync(target, identity.DeviceId, cancellationToken);
        if (active is null || active.ExecutionId != identity.ExecutionId || active.OperationId != identity.OperationId)
            throw new InvalidDataException("The original execution must still own the persisted active device scope.");
        await EnsureCurrentCommandAsync(target, identity, cancellationToken, allowUndispatched: true);
        var prior = await target.Receipts.SingleOrDefaultAsync(row => row.CommandId == identity.CommandId, cancellationToken);
        if (prior is not null)
        {
            if (prior.ExecutionId != identity.ExecutionId || prior.OperationId != identity.OperationId
                || !StringComparer.Ordinal.Equals(prior.StepId, identity.StepId)
                || !StringComparer.Ordinal.Equals(prior.DeviceId, identity.DeviceId)
                || !StringComparer.Ordinal.Equals(prior.ConfigurationVersion, identity.ConfigurationVersion)
                || !StringComparer.Ordinal.Equals(prior.CapabilityVersion, identity.CapabilityVersion))
                throw new InvalidDataException("The original target receipt is bound to a different command tuple.");
            await transaction.CommitAsync(cancellationToken);
            return ToResult(prior);
        }

        foreach (var point in configuration.Points)
        {
            var state = await FindPointAsync(target, configuration, point.PointId, cancellationToken);
            if (state is null)
            {
                if (!point.VirtualFixtureInitialValue.HasValue)
                    continue;
                target.Points.Add(NewPoint(configuration, point.PointId, point.VirtualFixtureInitialValue.Value,
                    identity.SourceGeneration, identity.ExpectedSequence, now));
            }
        }

        var values = configuration.Points.Where(point => point.VirtualFixtureInitialValue.HasValue)
            .ToDictionary(point => point.PointId, point => point.VirtualFixtureInitialValue!.Value, StringComparer.Ordinal);
        var persistedPoints = await target.Points.Where(row => row.DeviceId == configuration.DeviceId
            && row.ConfigurationVersion == configuration.ConfigurationVersion
            && row.CapabilityVersion == configuration.CapabilityVersion).ToListAsync(cancellationToken);
        foreach (var point in persistedPoints)
            values[point.PointId] = JsonSerializer.Deserialize<SemanticValue>(point.ValueJson, JsonOptions);
        var appliedWrite = StringComparer.Ordinal.Equals(kind, "Write");
        if (appliedWrite)
        {
            if (value is null || !values.ContainsKey(pointId))
                throw new InvalidOperationException("The virtual write target must be an explicitly configured point and value.");
            values[pointId] = value.Value;
            var pointState = await FindPointAsync(target, configuration, pointId, cancellationToken)
                ?? throw new InvalidDataException("Virtual point state was not initialized.");
            pointState.ValueJson = JsonSerializer.Serialize(value.Value, JsonOptions);
            if (identity.SourceGeneration > pointState.SourceGeneration
                || identity.SourceGeneration == pointState.SourceGeneration
                && identity.ExpectedSequence > pointState.SourceSequence)
            {
                pointState.SourceGeneration = identity.SourceGeneration;
                pointState.SourceSequence = identity.ExpectedSequence;
            }
            pointState.OccurredAtUtc = now.UtcDateTime;
            pointState.ReceivedAtUtc = now.UtcDateTime;
            target.Effects.Add(new DeviceTargetEffectEntity
            {
                TenantId = tenantId,
                CommandId = identity.CommandId,
                ExecutionId = identity.ExecutionId,
                DeviceId = identity.DeviceId,
                PointId = pointId,
                ValueJson = JsonSerializer.Serialize(value, JsonOptions),
                AppliedAtUtc = now.UtcDateTime
            });
        }
        else if (!values.ContainsKey(pointId))
        {
            throw new InvalidOperationException("The virtual read has no explicitly configured fixture value.");
        }

        var eventId = Guid.NewGuid();
        var observedIdentity = identity;
        if (!appliedWrite)
        {
            var highWater = await LatestSourceAsync(target, identity.DeviceId, cancellationToken);
            if (highWater is { } latest)
            {
                if (latest.Generation > identity.SourceGeneration)
                    throw new InvalidOperationException("A virtual read cannot infer a generation transition.");
                if (latest.Generation == identity.SourceGeneration && latest.Sequence >= observedIdentity.ExpectedSequence)
                {
                    if (latest.Sequence == long.MaxValue)
                        throw new InvalidOperationException("The virtual source sequence is exhausted.");
                    observedIdentity = observedIdentity with { ExpectedSequence = latest.Sequence + 1 };
                }
            }
        }
        var savedIdentity = ApplyIdentityFault(observedIdentity) with { EventId = eventId };
        var receipt = NewReceipt(savedIdentity, eventId, appliedWrite, values, now);
        target.Receipts.Add(receipt);
        if (!appliedWrite)
            target.Observations.Add(NewObservation(savedIdentity, values, now));
        await target.SaveTargetChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var result = ToResult(receipt);
        if (replyLost)
        {
            throw new VirtualTargetReplyLostException();
        }
        return appliedWrite ? result : result with { IsObservation = true };
    }

    internal async Task InjectObservationAsync(
        VirtualDeviceConfiguration configuration,
        DeviceCommandIdentity command,
        long sourceGeneration,
        long sourceSequence,
        IReadOnlyDictionary<string, SemanticValue> values,
        CancellationToken cancellationToken)
    {
        if (!configuration.IsVirtualFixture || !configuration.Enabled || values.Count == 0
            || sourceGeneration < command.SourceGeneration
            || sourceGeneration == command.SourceGeneration && sourceSequence <= command.ExpectedSequence)
            throw new InvalidOperationException("Virtual observation identity or configuration is invalid.");

        var now = clock.GetUtcNow();
        await using var target = new DeviceTargetDbContext(options, tenantId);
        await using var transaction = await target.Database.BeginTransactionAsync(cancellationToken);
        await LockWriterFenceAsync(target, command.DeviceId, cancellationToken);
        var active = await LockActiveScopeAsync(target, command.DeviceId, cancellationToken);
        if (active is null || active.ExecutionId != command.ExecutionId || active.OperationId != command.OperationId)
            throw new InvalidOperationException("A virtual observation must match the persisted active execution and operation.");
        await EnsureCurrentCommandAsync(target, command, cancellationToken);

        var latest = await LatestSourceAsync(target, command.DeviceId, cancellationToken);
        if (latest is { } highWater
            && (sourceGeneration < highWater.Generation
                || sourceGeneration == highWater.Generation && sourceSequence <= highWater.Sequence))
            throw new InvalidOperationException("Virtual observation source identity is not newer than the persisted target high-water mark.");

        var prior = await target.Observations.AnyAsync(row => row.DeviceId == command.DeviceId
            && row.ConfigurationVersion == command.ConfigurationVersion
            && row.CapabilityVersion == command.CapabilityVersion
            && row.SourceGeneration == sourceGeneration
            && row.SourceSequence == sourceSequence, cancellationToken);
        if (prior) throw new InvalidOperationException("Virtual source sequence has already been observed.");

        foreach (var (pointId, observedValue) in values)
        {
            var definition = configuration.Points.SingleOrDefault(point => point.PointId == pointId);
            if (definition is null || !definition.Readable || !DeviceRuleValidator.IsAllowedValue(definition, observedValue))
                throw new InvalidOperationException("Virtual observation contains an unconfigured or unreadable point.");
            var state = await FindPointAsync(target, configuration, pointId, cancellationToken);
            if (state is null)
            {
                state = NewPoint(configuration, pointId, observedValue,
                    sourceGeneration, sourceSequence, now);
                target.Points.Add(state);
            }
            if (sourceGeneration > state.SourceGeneration
                || sourceGeneration == state.SourceGeneration && sourceSequence > state.SourceSequence)
            {
                state.ValueJson = JsonSerializer.Serialize(observedValue, JsonOptions);
                state.SourceGeneration = sourceGeneration;
                state.SourceSequence = sourceSequence;
                state.OccurredAtUtc = now.UtcDateTime;
                state.ReceivedAtUtc = now.UtcDateTime;
            }
        }

        var eventId = Guid.NewGuid();
        var observedIdentity = new DeviceFeedbackIdentity(eventId, command.OperationId, command.ExecutionId,
            command.CommandId, command.StepId, command.DeviceId, command.ConfigurationVersion,
            command.CapabilityVersion, sourceGeneration, sourceSequence, command.CorrelationId,
            command.OriginalCorrelationId, now, now, 1);
        target.Observations.Add(NewObservation(observedIdentity, values, now));
        await target.SaveTargetChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task LockWriterFenceAsync(
        DeviceTargetDbContext target,
        string deviceId,
        CancellationToken cancellationToken)
    {
        var fence = await target.WriterFences.FromSqlInterpolated(
                $"SELECT * FROM dev_writer_fences WHERE TenantId = {tenantId.ToByteArray()} AND DeviceId = {deviceId} FOR UPDATE")
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(cancellationToken);
        if (fence is null)
            throw new InvalidDataException("A persisted owner writer fence is required before virtual target IO.");
    }

    private async Task<DeviceActiveScopeEntity?> LockActiveScopeAsync(
        DeviceTargetDbContext target,
        string deviceId,
        CancellationToken cancellationToken) =>
        await target.ActiveScopes.FromSqlInterpolated(
                $"SELECT * FROM dev_active_scopes WHERE TenantId = {tenantId.ToByteArray()} AND DeviceId = {deviceId} FOR UPDATE")
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(cancellationToken);

    private async Task EnsureCurrentCommandAsync(
        DeviceTargetDbContext target,
        DeviceCommandIdentity identity,
        CancellationToken cancellationToken,
        bool allowUndispatched = false)
    {
        var statusPredicate = allowUndispatched
            ? "c.Status IN ('Accepted', 'Dispatching', 'Awaiting', 'Unknown')"
            : "c.Status IN ('Dispatching', 'Awaiting', 'Unknown')";
        await using var command = target.Database.GetDbConnection().CreateCommand();
        command.Transaction = target.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"""
            SELECT COUNT(*)
            FROM dev_commands c
            INNER JOIN dev_executions e
                ON e.TenantId = c.TenantId AND e.ExecutionId = c.ExecutionId
            INNER JOIN dev_active_scopes a
                ON a.TenantId = c.TenantId AND a.DeviceId = c.DeviceId
            WHERE c.TenantId = @tenantId
              AND c.CommandId = @commandId
              AND c.ExecutionId = @executionId
              AND e.OperationId = @operationId
              AND a.ExecutionId = @executionId
              AND a.OperationId = @operationId
              AND c.DeviceId = @deviceId
              AND c.StepId = @stepId
              AND c.RuleId = @ruleId
              AND c.RuleVersion = @ruleVersion
              AND c.ConfigurationVersion = @configurationVersion
              AND c.CapabilityVersion = @capabilityVersion
              AND c.SourceGeneration = @sourceGeneration
              AND c.ExpectedSequence = @expectedSequence
              AND c.CorrelationId = @correlationId
              AND c.OriginalCorrelationId = @originalCorrelationId
              AND c.StepOrdinal = (
                  SELECT MIN(currentCommand.StepOrdinal)
                  FROM dev_commands currentCommand
                  WHERE currentCommand.TenantId = c.TenantId
                    AND currentCommand.ExecutionId = c.ExecutionId
                    AND currentCommand.Status <> 'Completed')
              AND {statusPredicate}
              AND e.Status IN ('Awaiting', 'Unknown', 'Accepted')
            """;
        AddParameter(command, "@tenantId", tenantId.ToByteArray());
        AddParameter(command, "@commandId", identity.CommandId.ToByteArray());
        AddParameter(command, "@executionId", identity.ExecutionId.ToByteArray());
        AddParameter(command, "@operationId", identity.OperationId.ToByteArray());
        AddParameter(command, "@deviceId", identity.DeviceId);
        AddParameter(command, "@stepId", identity.StepId);
        AddParameter(command, "@ruleId", identity.RuleId);
        AddParameter(command, "@ruleVersion", identity.RuleVersion);
        AddParameter(command, "@configurationVersion", identity.ConfigurationVersion);
        AddParameter(command, "@capabilityVersion", identity.CapabilityVersion);
        AddParameter(command, "@sourceGeneration", identity.SourceGeneration);
        AddParameter(command, "@expectedSequence", identity.ExpectedSequence);
        AddParameter(command, "@correlationId", identity.CorrelationId);
        AddParameter(command, "@originalCorrelationId", identity.OriginalCorrelationId);
        var count = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (count != 1)
            throw new InvalidOperationException("The original command is no longer the active current command.");
    }

    private async Task<SourceHighWater?> LatestSourceAsync(
        DeviceTargetDbContext target,
        string deviceId,
        CancellationToken cancellationToken)
    {
        var latestPoint = await target.Points.Where(row => row.DeviceId == deviceId)
            .OrderByDescending(row => row.SourceGeneration).ThenByDescending(row => row.SourceSequence)
            .Select(row => new SourceHighWater(row.SourceGeneration, row.SourceSequence))
            .FirstOrDefaultAsync(cancellationToken);
        var latestObservation = await target.Observations.Where(row => row.DeviceId == deviceId)
            .OrderByDescending(row => row.SourceGeneration).ThenByDescending(row => row.SourceSequence)
            .Select(row => new SourceHighWater(row.SourceGeneration, row.SourceSequence))
            .FirstOrDefaultAsync(cancellationToken);
        if (latestPoint == default) return latestObservation == default ? null : latestObservation;
        if (latestObservation == default) return latestPoint;
        return latestObservation.Generation > latestPoint.Generation
            || latestObservation.Generation == latestPoint.Generation
            && latestObservation.Sequence > latestPoint.Sequence
            ? latestObservation : latestPoint;
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private readonly record struct SourceHighWater(long Generation, long Sequence);

    private static void ValidateConfiguration(VirtualDeviceConfiguration configuration, string kind)
    {
        if (!configuration.IsVirtualFixture)
            throw new InvalidOperationException("Only a named virtual fixture can be passed to the semantic target.");
        if (!configuration.Enabled)
            throw new InvalidOperationException("The virtual target configuration is disabled.");
        if (StringComparer.Ordinal.Equals(kind, "Write")
            && (configuration.Capabilities.Submit != CapabilityStatus.Supported
                || configuration.Capabilities.Deduplicate != CapabilityStatus.Supported))
            throw new InvalidOperationException("Virtual target submit and command deduplication must be explicitly supported.");
        if (!StringComparer.Ordinal.Equals(kind, "Write") && configuration.Capabilities.Query != CapabilityStatus.Supported)
            throw new InvalidOperationException("Virtual target query must be explicitly supported.");
    }

    private DeviceFeedbackIdentity ApplyIdentityFault(DeviceCommandIdentity identity)
    {
        var fault = _faultMode;
        _faultMode = VirtualTargetFaultMode.None;
        var saved = fault switch
        {
            VirtualTargetFaultMode.WrongIdentity => identity with { StepId = identity.StepId + "-wrong" },
            VirtualTargetFaultMode.OldGeneration => identity with { SourceGeneration = Math.Max(0, identity.SourceGeneration - 1) },
            VirtualTargetFaultMode.OutOfOrder => identity with { ExpectedSequence = Math.Max(0, identity.ExpectedSequence - 1) },
            _ => identity
        };
        return new DeviceFeedbackIdentity(Guid.NewGuid(), saved.OperationId, saved.ExecutionId, saved.CommandId,
            saved.StepId, saved.DeviceId, saved.ConfigurationVersion, saved.CapabilityVersion, saved.SourceGeneration,
            saved.ExpectedSequence, saved.CorrelationId, saved.OriginalCorrelationId,
            clock.GetUtcNow(), clock.GetUtcNow(), 1);
    }

    private static async Task<DeviceTargetPointEntity?> FindPointAsync(
        DeviceTargetDbContext target,
        VirtualDeviceConfiguration configuration,
        string pointId,
        CancellationToken cancellationToken)
    {
        var tracked = target.Points.Local.FirstOrDefault(row => row.DeviceId == configuration.DeviceId
            && row.PointId == pointId && row.ConfigurationVersion == configuration.ConfigurationVersion
            && row.CapabilityVersion == configuration.CapabilityVersion);
        return tracked ?? await target.Points.SingleOrDefaultAsync(row => row.DeviceId == configuration.DeviceId
            && row.PointId == pointId && row.ConfigurationVersion == configuration.ConfigurationVersion
            && row.CapabilityVersion == configuration.CapabilityVersion, cancellationToken);
    }

    private DeviceTargetPointEntity NewPoint(
        VirtualDeviceConfiguration configuration,
        string pointId,
        SemanticValue value,
        long sourceGeneration,
        long sourceSequence,
        DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            DeviceId = configuration.DeviceId,
            PointId = pointId,
            ConfigurationVersion = configuration.ConfigurationVersion,
            CapabilityVersion = configuration.CapabilityVersion,
            ValueJson = JsonSerializer.Serialize(value, JsonOptions),
            SourceGeneration = sourceGeneration,
            SourceSequence = sourceSequence,
            OccurredAtUtc = now.UtcDateTime,
            ReceivedAtUtc = now.UtcDateTime
        };

    private DeviceTargetReceiptEntity NewReceipt(
        DeviceFeedbackIdentity identity,
        Guid eventId,
        bool appliedWrite,
        IReadOnlyDictionary<string, SemanticValue> values,
        DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            CommandId = identity.CommandId,
            EventId = eventId,
            OperationId = identity.OperationId,
            ExecutionId = identity.ExecutionId,
            StepId = identity.StepId,
            DeviceId = identity.DeviceId,
            ConfigurationVersion = identity.ConfigurationVersion,
            CapabilityVersion = identity.CapabilityVersion,
            SourceGeneration = identity.SourceGeneration,
            SourceSequence = identity.SourceSequence,
            CorrelationId = identity.CorrelationId,
            OriginalCorrelationId = identity.OriginalCorrelationId,
            AppliedWrite = appliedWrite,
            ValuesJson = JsonSerializer.Serialize(values, JsonOptions),
            OccurredAtUtc = now.UtcDateTime,
            ReceivedAtUtc = now.UtcDateTime
        };

    private DeviceTargetObservationEntity NewObservation(
        DeviceFeedbackIdentity identity,
        IReadOnlyDictionary<string, SemanticValue> values,
        DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            EventId = identity.EventId,
            CommandId = identity.CommandId,
            OperationId = identity.OperationId,
            ExecutionId = identity.ExecutionId,
            StepId = identity.StepId,
            DeviceId = identity.DeviceId,
            ConfigurationVersion = identity.ConfigurationVersion,
            CapabilityVersion = identity.CapabilityVersion,
            SourceGeneration = identity.SourceGeneration,
            SourceSequence = identity.SourceSequence,
            CorrelationId = identity.CorrelationId,
            OriginalCorrelationId = identity.OriginalCorrelationId,
            ValuesJson = JsonSerializer.Serialize(values, JsonOptions),
            OccurredAtUtc = identity.OccurredAt.UtcDateTime,
            ReceivedAtUtc = now.UtcDateTime
        };

    private static VirtualTargetResult ToResult(DeviceTargetReceiptEntity receipt)
    {
        var values = JsonSerializer.Deserialize<Dictionary<string, SemanticValue>>(receipt.ValuesJson, JsonOptions)
            ?? throw new InvalidDataException("Virtual target receipt values are invalid.");
        var identity = new DeviceFeedbackIdentity(receipt.EventId, receipt.OperationId, receipt.ExecutionId,
            receipt.CommandId, receipt.StepId, receipt.DeviceId, receipt.ConfigurationVersion,
            receipt.CapabilityVersion, receipt.SourceGeneration, receipt.SourceSequence,
            receipt.CorrelationId, receipt.OriginalCorrelationId,
            new DateTimeOffset(DateTime.SpecifyKind(receipt.OccurredAtUtc, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(receipt.ReceivedAtUtc, DateTimeKind.Utc)), 1);
        return new(identity, values.ToImmutableDictionary(StringComparer.Ordinal), receipt.AppliedWrite);
    }

    private static VirtualTargetResult ToResult(DeviceTargetObservationEntity observation)
    {
        var values = JsonSerializer.Deserialize<Dictionary<string, SemanticValue>>(observation.ValuesJson, JsonOptions)
            ?? throw new InvalidDataException("Virtual target observation values are invalid.");
        var identity = new DeviceFeedbackIdentity(observation.EventId, observation.OperationId,
            observation.ExecutionId, observation.CommandId, observation.StepId, observation.DeviceId,
            observation.ConfigurationVersion, observation.CapabilityVersion, observation.SourceGeneration,
            observation.SourceSequence, observation.CorrelationId, observation.OriginalCorrelationId,
            new DateTimeOffset(DateTime.SpecifyKind(observation.OccurredAtUtc, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(observation.ReceivedAtUtc, DateTimeKind.Utc)), 1);
        return new(identity, values.ToImmutableDictionary(StringComparer.Ordinal), false, true);
    }
}

internal sealed class VirtualTargetFailureBeforeEffectException(string message) : Exception(message);
internal sealed class VirtualTargetReplyLostException : Exception;
