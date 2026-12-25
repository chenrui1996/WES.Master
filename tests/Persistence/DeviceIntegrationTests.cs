using System.Collections.Immutable;
using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wes.DeviceIntegration.Contracts;
using Wes.DeviceIntegration.Domain;
using Wes.DeviceIntegration.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed class DeviceIntegrationTests : IAsyncLifetime
{
    private readonly HashSet<Guid> _tenants = [];
    private readonly object _tenantGate = new();
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private string _connection = "";

    public async Task InitializeAsync()
    {
        _connection = MySqlTestConnection.LoadAuthorizedTestConnection();
        await using var database = OpenOwner(_tenant);
        await database.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        Guid[] tenants;
        lock (_tenantGate) tenants = _tenants.ToArray();
        foreach (var tenant in tenants)
        {
            await using var database = OpenOwner(tenant);
            foreach (var sql in new[]
                     {
                         "DELETE FROM dev_target_observations WHERE TenantId = {0}",
                         "DELETE FROM dev_target_points WHERE TenantId = {0}",
                         "DELETE FROM dev_target_effects WHERE TenantId = {0}",
                         "DELETE FROM dev_target_receipts WHERE TenantId = {0}",
                         "DELETE FROM dev_feedback_facts WHERE TenantId = {0}",
                         "DELETE FROM dev_point_telemetry WHERE TenantId = {0}",
                         "DELETE FROM dev_commands WHERE TenantId = {0}",
                         "DELETE FROM dev_operation_receipts WHERE TenantId = {0}",
                         "DELETE FROM dev_audits WHERE TenantId = {0}",
                         "DELETE FROM dev_active_scopes WHERE TenantId = {0}",
                         "DELETE FROM dev_executions WHERE TenantId = {0}",
                         "DELETE FROM dev_rules WHERE TenantId = {0}",
                         "DELETE FROM dev_writer_fences WHERE TenantId = {0}"
                     })
                await database.Database.ExecuteSqlRawAsync(sql, tenant.ToByteArray());
        }
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-04")]
    [Trait("CaseId", "DEV-CORE-05")]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task AdmissionCommitsOriginalCommandBeforeVirtualEffectAndQueryRecoversLostReplyAfterRestart()
    {
        var (configuration, definition) = WriteFixture();
        var request = Request(definition);
        SemanticExecutionResult admitted;
        using (var database = OpenOwner(_tenant))
        {
            var owner = Owner(database, VirtualTargetFaultMode.ReplyLostAfterCommit);
            Assert.True((await owner.PublishRuleAsync(configuration, definition)).IsValid);
            admitted = await owner.StartAsync(configuration, request);
            Assert.Equal(SemanticExecutionStatus.Accepted, admitted.Status);
            Assert.NotEqual(Guid.Empty, admitted.ExecutionId);
        }

        await using (var evidence = OpenOwner(_tenant))
        {
            Assert.Equal(1, await evidence.Executions.CountAsync());
            Assert.Equal(1, await evidence.Commands.CountAsync());
            Assert.Equal(1, await evidence.OperationReceipts.CountAsync());
            Assert.Equal(1, await evidence.Audits.CountAsync());
            await using var target = OpenTarget(_tenant);
            Assert.Empty(await target.Effects.ToListAsync());
            Assert.Empty(await target.Receipts.ToListAsync());
        }

        SemanticExecutionResult lostReply;
        using (var database = OpenOwner(_tenant))
            lostReply = await Owner(database, VirtualTargetFaultMode.ReplyLostAfterCommit).AdvanceAsync(admitted.ExecutionId);
        Assert.Equal(SemanticExecutionStatus.Unknown, lostReply.Status);
        Assert.Single(lostReply.Commands);

        await using (var verify = OpenOwner(_tenant))
        {
            Assert.Equal("Unknown", (await verify.Executions.SingleAsync()).Status);
            Assert.Single(await verify.ActiveScopes.ToListAsync());
            Assert.Equal(1, await verify.OperationReceipts.CountAsync());
            await using var target = OpenTarget(_tenant);
            Assert.Single(await target.Effects.ToListAsync());
            Assert.Single(await target.Receipts.ToListAsync());
        }

        SemanticExecutionResult recovered;
        using (var fresh = OpenOwner(_tenant))
            recovered = await Owner(fresh).RecoverAsync(request.OperationId);
        Assert.Equal(SemanticExecutionStatus.Awaiting, recovered.Status);
        Assert.Equal(admitted.ExecutionId, recovered.ExecutionId);
        Assert.Equal(admitted.Commands.ToArray(), recovered.Commands.ToArray());

        using (var fresh = OpenOwner(_tenant))
        {
            var freshOwner = Owner(fresh);
            Assert.True((await freshOwner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                admitted.Commands[0].ExpectedSequence + 1,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true))
                    .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
            Assert.Equal(SemanticExecutionStatus.Completed,
                (await freshOwner.AdvanceAsync(admitted.ExecutionId)).Status);
        }

        using (var fresh = OpenOwner(_tenant))
        {
            var replay = await Owner(fresh).StartAsync(configuration, request);
            Assert.Equal(SemanticExecutionStatus.Replayed, replay.Status);
            Assert.Equal(admitted.ExecutionId, replay.ExecutionId);
            Assert.Equal(admitted.Commands.ToArray(), replay.Commands.ToArray());
        }
        await using (var target = OpenTarget(_tenant))
        {
            Assert.Single(await target.Effects.ToListAsync());
            Assert.Single(await target.Receipts.ToListAsync());
        }
        await using (var verify = OpenOwner(_tenant))
        {
            Assert.Equal(1, await verify.Feedback.CountAsync());
            Assert.Equal(2, await verify.PointTelemetry.CountAsync());
            Assert.Empty(await verify.ActiveScopes.ToListAsync());
        }
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task OwnerSaveFailureDoesNotRollbackIndependentTargetEffectAndFreshOwnerReconcilesIt()
    {
        var (configuration, definition) = WriteFixture();
        var request = Request(definition);
        var failOnFourthSave = new FailOnOwnerSave(4);
        var database = OpenOwner(_tenant, failOnFourthSave);
        var owner = Owner(database);
        Assert.True((await owner.PublishRuleAsync(configuration, definition)).IsValid);
        var admitted = await owner.StartAsync(configuration, request);
        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.AdvanceAsync(admitted.ExecutionId));
        await database.DisposeAsync();

        await using (var target = OpenTarget(_tenant))
        {
            Assert.Single(await target.Effects.ToListAsync());
            Assert.Single(await target.Receipts.ToListAsync());
        }
        SemanticExecutionResult recovered;
        using (var fresh = OpenOwner(_tenant))
            recovered = await Owner(fresh).RecoverAsync(request.OperationId);
        Assert.Equal(SemanticExecutionStatus.Awaiting, recovered.Status);
        using (var fresh = OpenOwner(_tenant))
        {
            var freshOwner = Owner(fresh);
            Assert.True((await freshOwner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                admitted.Commands[0].ExpectedSequence + 1,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true)))).IsValid);
            Assert.Equal(SemanticExecutionStatus.Completed,
                (await freshOwner.AdvanceAsync(admitted.ExecutionId)).Status);
        }
        await using (var verify = OpenOwner(_tenant))
        {
            Assert.Equal("Completed", (await verify.Executions.SingleAsync()).Status);
            Assert.Empty(await verify.ActiveScopes.ToListAsync());
            Assert.Equal(1, await verify.OperationReceipts.CountAsync());
        }
        await using (var target = OpenTarget(_tenant))
            Assert.Single(await target.Effects.ToListAsync());
    }

    [Theory]
    [InlineData(nameof(VirtualTargetFaultMode.WrongIdentity))]
    [InlineData(nameof(VirtualTargetFaultMode.OldGeneration))]
    [InlineData(nameof(VirtualTargetFaultMode.OutOfOrder))]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task WrongGenerationIdentityOrSequenceCannotCompleteOrOverwriteTelemetry(string fault)
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, Enum.Parse<VirtualTargetFaultMode>(fault));
        await owner.PublishRuleAsync(configuration, definition);
        var admitted = await owner.StartAsync(configuration, Request(definition));
        var result = await owner.AdvanceAsync(admitted.ExecutionId);

        Assert.Equal(SemanticExecutionStatus.Unknown, result.Status);
        Assert.Equal(0, await database.PointTelemetry.CountAsync());
        Assert.Equal(0, await database.PointTelemetry.CountAsync(row => row.PointId == "setpoint"));
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task AdmissionRejectsAnOlderSourceSequenceThanPersistedCurrentTelemetry()
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        await owner.PublishRuleAsync(configuration, definition);
        var firstRequest = Request(definition) with { SourceSequence = 10 };
        var first = await owner.StartAsync(configuration, firstRequest);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(first.ExecutionId)).Status);
        Assert.True((await owner.InjectVirtualObservationAsync(configuration, firstRequest.SourceGeneration,
            first.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true))
                .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(first.ExecutionId)).Status);

        var staleRequest = Request(definition) with { SourceSequence = 5 };
        var stale = await owner.StartAsync(configuration, staleRequest);

        Assert.Equal(SemanticExecutionStatus.Conflict, stale.Status);
        Assert.Equal(1, await database.Executions.CountAsync());
        var point = await database.PointTelemetry.SingleAsync(row => row.PointId == "setpoint");
        Assert.Equal(12, point.SourceSequence);
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
    }

    [Theory]
    [InlineData(CapabilityStatus.Unsupported, SemanticExecutionStatus.Unsupported)]
    [InlineData(CapabilityStatus.Unverified, SemanticExecutionStatus.Unverified)]
    [Trait("CaseId", "DEV-CORE-03")]
    public async Task StopCapabilityMustBeExplicitAndNeverClearsActiveProtection(
        CapabilityStatus capability,
        SemanticExecutionStatus expected)
    {
        var (fixture, definition) = WriteFixture();
        var configuration = fixture with
        {
            Capabilities = fixture.Capabilities with { SafeStop = capability }
        };
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        Assert.True((await owner.PublishRuleAsync(configuration, definition)).IsValid);
        var admitted = await owner.StartAsync(configuration, Request(definition));
        Assert.Equal(SemanticExecutionStatus.Accepted, admitted.Status);

        var stopped = await owner.StopAsync(admitted.ExecutionId);

        Assert.Equal(expected, stopped.Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-01")]
    [Trait("CaseId", "DEV-CORE-03")]
    public async Task MonitorAndMonitorThenReadUseVirtualQueriesWithoutApplyingEffects()
    {
        var (configuration, write) = WriteFixture();
        var monitor = write with
        {
            RuleId = write.RuleId + "-monitor",
            Kind = RuleKind.Monitor,
            Condition = write.Steps[0].AwaitCondition,
            ReadPointId = null,
            Steps = ImmutableArray<RuleStep>.Empty
        };
        var monitorThenRead = write with
        {
            RuleId = write.RuleId + "-monitor-read",
            Kind = RuleKind.MonitorThenRead,
            Condition = write.Steps[0].AwaitCondition,
            ReadPointId = "ready",
            Steps = ImmutableArray<RuleStep>.Empty
        };
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        Assert.True((await owner.PublishRuleAsync(configuration, monitor)).IsValid);
        Assert.True((await owner.PublishRuleAsync(configuration, monitorThenRead)).IsValid);

        var first = await owner.StartAsync(configuration, Request(monitor));
        Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(first.ExecutionId)).Status);
        var second = await owner.StartAsync(configuration, Request(monitorThenRead) with { SourceSequence = 12 });
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(second.ExecutionId)).Status);
        Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(second.ExecutionId)).Status);

        await using var target = OpenTarget(_tenant);
        Assert.Equal(3, await target.Receipts.CountAsync());
        Assert.Empty(await target.Effects.ToListAsync());
        Assert.Equal(3, await database.Commands.CountAsync());
        Assert.Equal(2, await database.Executions.CountAsync(row => row.Status == "Completed"));
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-04")]
    public async Task MonitorThenReadWaitsForConditionThenReadsCurrentValueAfterRestart()
    {
        var (fixture, write) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        var monitorThenRead = write with
        {
            RuleId = write.RuleId + "-ordered-monitor-read",
            Kind = RuleKind.MonitorThenRead,
            Condition = write.Steps[0].AwaitCondition,
            ReadPointId = "setpoint",
            Steps = ImmutableArray<RuleStep>.Empty
        };
        var request = Request(monitorThenRead);
        Guid executionId;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            Assert.True((await owner.PublishRuleAsync(configuration, monitorThenRead)).IsValid);
            var admitted = await owner.StartAsync(configuration, request);
            executionId = admitted.ExecutionId;

            var monitor = await owner.AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Awaiting, monitor.Status);
            Assert.Equal(2, monitor.Commands.Length);
            Assert.Equal("monitor", monitor.Commands[0].StepId);
            Assert.Equal("read", monitor.Commands[1].StepId);
            Assert.Equal("Awaiting", (await setup.Commands.SingleAsync(row => row.StepOrdinal == 0)).Status);
            Assert.Equal("Accepted", (await setup.Commands.SingleAsync(row => row.StepOrdinal == 1)).Status);
            await using var beforeSignal = OpenTarget(_tenant);
            Assert.Single(await beforeSignal.Receipts.ToListAsync());
        }

        using (var signal = OpenOwner(_tenant))
        {
            var owner = Owner(signal);
            Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                request.SourceSequence + 3,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true))
                    .Add("setpoint", SemanticValue.Integer(9)))).IsValid);
        }

        using (var recovered = OpenOwner(_tenant))
        {
            var owner = Owner(recovered);
            var condition = await owner.AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Awaiting, condition.Status);
            Assert.Equal("Completed", (await recovered.Commands.SingleAsync(row => row.StepOrdinal == 0)).Status);
            Assert.Equal("Accepted", (await recovered.Commands.SingleAsync(row => row.StepOrdinal == 1)).Status);
            await using var betweenPhases = OpenTarget(_tenant);
            Assert.Single(await betweenPhases.Receipts.ToListAsync());
        }

        using (var afterRestart = OpenOwner(_tenant))
        {
            var result = await Owner(afterRestart).AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Completed, result.Status);
            Assert.Equal(2, result.Commands.Length);
            Assert.Equal(3, await afterRestart.Feedback.CountAsync());
            var read = await afterRestart.Feedback.SingleAsync(row => row.CommandId == result.Commands[1].CommandId);
            var values = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, SemanticValue>>(read.ValuesJson,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            Assert.Equal(SemanticValue.Integer(9), values["setpoint"]);
        }

        await using var finalTarget = OpenTarget(_tenant);
        Assert.Equal(2, await finalTarget.Receipts.CountAsync());
        Assert.Empty(await finalTarget.Effects.ToListAsync());
    }

    [Theory]
    [InlineData(ComparisonOperator.Rising, false, true)]
    [InlineData(ComparisonOperator.Falling, true, false)]
    [InlineData(ComparisonOperator.Changed, false, true)]
    [Trait("CaseId", "DEV-CORE-04")]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task EdgeMonitorCompletesOnlyFromANewerCorrelatedVirtualObservation(
        ComparisonOperator comparison,
        bool initial,
        bool observed)
    {
        var (fixture, write) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(initial) }
                : point).ToImmutableArray()
        };
        var monitor = write with
        {
            RuleId = write.RuleId + "-edge",
            Kind = RuleKind.Monitor,
            Condition = new(ConditionComposition.All, [new("ready", comparison, null)]),
            ReadPointId = null,
            Steps = ImmutableArray<RuleStep>.Empty
        };
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        await owner.PublishRuleAsync(configuration, monitor);
        var request = Request(monitor);
        var accepted = await owner.StartAsync(configuration, request);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        var injected = await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            request.SourceSequence + 2, ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(observed)));

        Assert.True(injected.IsValid);
        Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        Assert.Empty(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
        Assert.Equal(2, await database.Feedback.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-04")]
    public async Task VirtualObservationMustStayWithinFrozenPointTypeAndRange()
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        await owner.PublishRuleAsync(configuration, definition);
        var accepted = await owner.StartAsync(configuration, Request(definition));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        var rejected = await owner.InjectVirtualObservationAsync(configuration, accepted.Commands[0].SourceGeneration,
            accepted.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("setpoint", SemanticValue.Integer(11)));

        Assert.Equal(RuleValidationCode.InvalidValue, rejected.Code);
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Observations.ToListAsync());
        var current = await target.Points.SingleAsync(row => row.PointId == "setpoint");
        Assert.Equal(SemanticValue.Integer(6),
            System.Text.Json.JsonSerializer.Deserialize<SemanticValue>(current.ValueJson,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-02")]
    [Trait("CaseId", "DEV-CORE-04")]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task ExactlyThirtyTwoStepsExecuteInOrderAndTargetStateSurvivesFreshOwnerReadback()
    {
        var (fixture, template) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "setpoint"
                ? point with
                {
                    Range = new(SemanticValue.Integer(0), SemanticValue.Integer(100)),
                    VirtualFixtureInitialValue = SemanticValue.Integer(0)
                }
                : point).ToImmutableArray()
        };
        var stepCondition = new RuleCondition(ConditionComposition.All,
            [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]);
        var sequence = template with
        {
            Kind = RuleKind.Sequence,
            Steps = Enumerable.Range(1, 32).Select(index => new RuleStep(
                $"step-{index}", "setpoint", SemanticValue.Integer(index), stepCondition, TimeSpan.FromSeconds(2)))
                .ToImmutableArray(),
            TotalTimeout = TimeSpan.FromSeconds(30)
        };
        var request = Request(sequence) with { SourceSequence = 100 };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        Guid executionId;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup, clock: clock);
            Assert.True((await owner.PublishRuleAsync(configuration, sequence)).IsValid);
            var admitted = await owner.StartAsync(configuration, request);
            Assert.Equal(SemanticExecutionStatus.Accepted, admitted.Status);
            Assert.Equal(32, admitted.Commands.Length);
            executionId = admitted.ExecutionId;
        }

        for (var index = 0; index < 32; index++)
        {
            using var database = OpenOwner(_tenant);
            var owner = Owner(database, clock: clock);
            var dispatch = await owner.AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Awaiting, dispatch.Status);
            var command = dispatch.Commands[index];
            var observation = await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                command.ExpectedSequence + 1, ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true))
                    .Add("setpoint", SemanticValue.Integer(index + 1)));
            Assert.True(observation.IsValid);
            var reconciled = await owner.AdvanceAsync(executionId);
            Assert.Equal(index == 31 ? SemanticExecutionStatus.Completed : SemanticExecutionStatus.Awaiting, reconciled.Status);
            Assert.Equal(command.StepId, reconciled.Commands[index].StepId);
        }

        await using (var verify = OpenOwner(_tenant))
        {
            Assert.Equal(32, await verify.Commands.CountAsync());
            Assert.All(await verify.Commands.OrderBy(row => row.StepOrdinal).ToListAsync(),
                command => Assert.Equal("Completed", command.Status));
            Assert.Empty(await verify.ActiveScopes.ToListAsync());
        }
        await using (var target = OpenTarget(_tenant))
            Assert.Equal(32, await target.Effects.CountAsync());

        var readback = sequence with
        {
            RuleId = sequence.RuleId + "-readback",
            Kind = RuleKind.MonitorThenRead,
            Condition = new(ConditionComposition.All,
                [new("setpoint", ComparisonOperator.Equal, SemanticValue.Integer(32))]),
            ReadPointId = "setpoint",
            Steps = ImmutableArray<RuleStep>.Empty,
            TotalTimeout = TimeSpan.FromSeconds(10)
        };
        using var freshDatabase = OpenOwner(_tenant);
        var freshOwner = Owner(freshDatabase, clock: clock);
        Assert.True((await freshOwner.PublishRuleAsync(configuration, readback)).IsValid);
        var readRequest = Request(readback) with { SourceSequence = 133 };
        var read = await freshOwner.StartAsync(configuration, readRequest);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await freshOwner.AdvanceAsync(read.ExecutionId)).Status);
        Assert.Equal(SemanticExecutionStatus.Completed, (await freshOwner.AdvanceAsync(read.ExecutionId)).Status);
        var latestSetpoint = await freshDatabase.PointTelemetry.SingleAsync(row => row.PointId == "setpoint");
        Assert.Equal(SemanticValue.Integer(32), System.Text.Json.JsonSerializer.Deserialize<SemanticValue>(latestSetpoint.ValueJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-04")]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task SequenceAcceptsMultipleObservationsBeforeNextFrozenCommand()
    {
        var (configuration, template) = WriteFixture();
        var condition = new RuleCondition(ConditionComposition.All,
            [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]);
        var sequence = template with
        {
            RuleId = template.RuleId + "-multi-observation",
            Kind = RuleKind.Sequence,
            Steps =
            [
                new("step-1", "setpoint", SemanticValue.Integer(6), condition, TimeSpan.FromSeconds(4)),
                new("step-2", "setpoint", SemanticValue.Integer(7), condition, TimeSpan.FromSeconds(4))
            ],
            TotalTimeout = TimeSpan.FromSeconds(20)
        };
        var request = Request(sequence);
        Guid executionId;
        ImmutableArray<DeviceCommandIdentity> originalCommands;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            Assert.True((await owner.PublishRuleAsync(configuration, sequence)).IsValid);
            var admitted = await owner.StartAsync(configuration, request);
            executionId = admitted.ExecutionId;
            originalCommands = admitted.Commands;
            Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(executionId)).Status);
            Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                originalCommands[0].ExpectedSequence + 1,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(false))
                    .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
            Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(executionId)).Status);
            Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                originalCommands[0].ExpectedSequence + 2,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true))
                    .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
            Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(executionId)).Status);
            Assert.Equal("Completed", (await setup.Commands.SingleAsync(row => row.StepOrdinal == 0)).Status);
            Assert.Equal("Accepted", (await setup.Commands.SingleAsync(row => row.StepOrdinal == 1)).Status);
        }

        using (var resumed = OpenOwner(_tenant))
        {
            var owner = Owner(resumed);
            var dispatch = await owner.AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Awaiting, dispatch.Status);
            Assert.Equal(originalCommands.ToArray(), dispatch.Commands.ToArray());
            Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
                originalCommands[0].ExpectedSequence + 3,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true))
                    .Add("setpoint", SemanticValue.Integer(7)))).IsValid);
            var completed = await owner.AdvanceAsync(executionId);
            Assert.Equal(SemanticExecutionStatus.Completed, completed.Status);
            Assert.Equal(originalCommands.ToArray(), completed.Commands.ToArray());
        }

        await using var verify = OpenOwner(_tenant);
        Assert.All(await verify.Commands.OrderBy(row => row.StepOrdinal).ToListAsync(),
            command => Assert.Equal("Completed", command.Status));
        Assert.Equal(3, await verify.Feedback.CountAsync());
        var latest = await verify.PointTelemetry.SingleAsync(row => row.PointId == "setpoint");
        Assert.Equal(request.SourceSequence + 4, latest.SourceSequence);
        Assert.Equal(SemanticValue.Integer(7), System.Text.Json.JsonSerializer.Deserialize<SemanticValue>(latest.ValueJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        await using var target = OpenTarget(_tenant);
        Assert.Equal(2, await target.Effects.CountAsync());
        Assert.Equal(2, await target.Receipts.CountAsync());
        foreach (var originalCommand in originalCommands)
            Assert.Equal(1, await target.Effects.CountAsync(effect => effect.CommandId == originalCommand.CommandId));
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task FalseMonitorExpiresAtTotalDeadlineWithoutReleasingProtection()
    {
        var (fixture, write) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        var condition = new RuleCondition(ConditionComposition.All,
            [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]);
        var monitor = write with
        {
            RuleId = write.RuleId + "-deadline-monitor",
            Kind = RuleKind.Monitor,
            Condition = condition,
            ReadPointId = null,
            Steps = ImmutableArray<RuleStep>.Empty,
            TotalTimeout = TimeSpan.FromSeconds(2)
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        Assert.True((await owner.PublishRuleAsync(configuration, monitor)).IsValid);
        var accepted = await owner.StartAsync(configuration, Request(monitor));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(2));
        var expired = await owner.AdvanceAsync(accepted.ExecutionId);

        Assert.Equal(SemanticExecutionStatus.Unknown, expired.Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task PerStepAwaitBoundaryIsAwaitingBeforeAndUnknownAtDeadline()
    {
        var (fixture, definition) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        await owner.PublishRuleAsync(configuration, definition);
        var accepted = await owner.StartAsync(configuration, Request(definition));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(2) - TimeSpan.FromTicks(1));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task SequenceOverflowIsRejectedBeforeAdmission()
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        await owner.PublishRuleAsync(configuration, definition);
        var result = await owner.StartAsync(configuration, Request(definition) with { SourceSequence = long.MaxValue });

        Assert.Equal(SemanticExecutionStatus.Conflict, result.Status);
        Assert.Equal(SemanticExecutionStatus.Conflict, (await owner.StartAsync(configuration, null!)).Status);
        Assert.Equal(0, await database.Executions.CountAsync());
        Assert.Equal(0, await database.Commands.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task OwnerAdmissionCommitFailureRollsBackEveryFactBeforeTargetCall()
    {
        var (configuration, definition) = WriteFixture();
        using (var setup = OpenOwner(_tenant))
            await Owner(setup).PublishRuleAsync(configuration, definition);

        var failed = OpenOwner(_tenant, new FailOwnerCommit());
        await using (failed)
        {
            var owner = Owner(failed);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                owner.StartAsync(configuration, Request(definition)));
        }

        await using var verify = OpenOwner(_tenant);
        Assert.Empty(await verify.Executions.ToListAsync());
        Assert.Empty(await verify.Commands.ToListAsync());
        Assert.Empty(await verify.OperationReceipts.ToListAsync());
        Assert.Empty(await verify.Audits.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task CancellationAfterIndependentTargetCommitRecoversByOriginalQuery()
    {
        var (fixture, definition) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        using var cancellation = new CancellationTokenSource();
        var cancelAfterCommit = new CancelAfterTargetCommit(cancellation);
        var database = OpenOwner(_tenant);
        var owner = Owner(database, targetInterceptors: [cancelAfterCommit]);
        await owner.PublishRuleAsync(configuration, definition);
        var request = Request(definition);
        var accepted = await owner.StartAsync(configuration, request);
        var result = await owner.AdvanceAsync(accepted.ExecutionId, cancellation.Token);

        Assert.Equal(SemanticExecutionStatus.Unknown, result.Status);
        await database.DisposeAsync();
        await using (var target = OpenTarget(_tenant))
        {
            Assert.Single(await target.Effects.ToListAsync());
            Assert.Single(await target.Receipts.ToListAsync());
        }

        using var freshDatabase = OpenOwner(_tenant);
        var freshOwner = Owner(freshDatabase);
        Assert.Equal(SemanticExecutionStatus.Awaiting,
            (await freshOwner.RecoverAsync(request.OperationId)).Status);
        Assert.Single(await freshDatabase.ActiveScopes.ToListAsync());
        Assert.True((await freshOwner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            accepted.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Completed,
            (await freshOwner.AdvanceAsync(accepted.ExecutionId)).Status);
        await using var verifyTarget = OpenTarget(_tenant);
        Assert.Single(await verifyTarget.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task BeforeEffectFaultDoesNotClaimTargetCommitted()
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, VirtualTargetFaultMode.BeforeEffect);
        await owner.PublishRuleAsync(configuration, definition);
        var accepted = await owner.StartAsync(configuration, Request(definition));

        var result = await owner.AdvanceAsync(accepted.ExecutionId);

        Assert.Equal(SemanticExecutionStatus.Unknown, result.Status);
        Assert.Contains("before", result.Detail ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    public async Task UnexpectedTargetFailureIsPropagatedAfterUnknownProtectionIsDurable()
    {
        var (configuration, definition) = WriteFixture();
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, targetInterceptors: [new FailTargetSave()]);
        await owner.PublishRuleAsync(configuration, definition);
        var accepted = await owner.StartAsync(configuration, Request(definition));

        await Assert.ThrowsAsync<InvalidOperationException>(() => owner.AdvanceAsync(accepted.ExecutionId));

        await using var verify = OpenOwner(_tenant);
        Assert.Equal("Unknown", (await verify.Executions.SingleAsync()).Status);
        Assert.Single(await verify.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task ImmutableExecutionAndCommandHistoryCannotBeDeletedByOwner()
    {
        var (configuration, definition) = WriteFixture();
        Guid executionId;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            await owner.PublishRuleAsync(configuration, definition);
            executionId = (await owner.StartAsync(configuration, Request(definition))).ExecutionId;
        }

        using (var deleteExecution = OpenOwner(_tenant))
        {
            var execution = await deleteExecution.Executions.SingleAsync(row => row.ExecutionId == executionId);
            deleteExecution.Executions.Remove(execution);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                deleteExecution.SaveOwnerChangesAsync(CancellationToken.None));
        }
        using (var deleteCommand = OpenOwner(_tenant))
        {
            var command = await deleteCommand.Commands.SingleAsync(row => row.ExecutionId == executionId);
            deleteCommand.Commands.Remove(command);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                deleteCommand.SaveOwnerChangesAsync(CancellationToken.None));
        }
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-01")]
    [Trait("CaseId", "DEV-CORE-03")]
    public async Task UnverifiedDisabledReadOnlyAndChangedOperationBindingsRejectWithoutEffect()
    {
        var (configuration, definition) = WriteFixture();
        var disabled = configuration with { Enabled = false };
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        await owner.PublishRuleAsync(configuration, definition);

        Assert.Equal(SemanticExecutionStatus.Disabled,
            (await owner.StartAsync(disabled, Request(definition))).Status);
        Assert.Equal(SemanticExecutionStatus.Unverified,
            (await owner.StartAsync(configuration with
            {
                Capabilities = configuration.Capabilities with { Submit = CapabilityStatus.Unverified }
            }, Request(definition))).Status);
        Assert.Equal(SemanticExecutionStatus.Unsupported,
            (await owner.StartAsync(configuration with
            {
                Capabilities = configuration.Capabilities with { Submit = CapabilityStatus.Unsupported }
            }, Request(definition))).Status);

        var readOnly = configuration with
        {
            Points = configuration.Points.Select(point => point.PointId == "setpoint" ? point with { Writable = false } : point)
                .ToImmutableArray()
        };
        Assert.Equal(SemanticExecutionStatus.Conflict,
            (await owner.StartAsync(readOnly, Request(definition))).Status);

        var firstRequest = Request(definition);
        var original = await owner.StartAsync(configuration, firstRequest);
        var mismatch = await owner.StartAsync(configuration, firstRequest with { OriginalCorrelationId = "changed-original" });
        Assert.Equal(SemanticExecutionStatus.Conflict, mismatch.Status);
        Assert.Equal(Guid.Empty, mismatch.ExecutionId);
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-03")]
    public async Task RuleV1SnapshotSurvivesV2PublicationAndReceiptBindsActorAndBody()
    {
        var (configuration, v1) = WriteFixture();
        var request = Request(v1);
        using var database = OpenOwner(_tenant);
        var owner = Owner(database);
        Assert.True((await owner.PublishRuleAsync(configuration, v1)).IsValid);
        var v2 = v1 with
        {
            Version = 2,
            Steps = v1.Steps.SetItem(0, v1.Steps[0] with { Value = SemanticValue.Integer(7) })
        };
        Assert.True((await owner.PublishRuleAsync(configuration, v2)).IsValid);
        var result = await owner.StartAsync(configuration, request);
        Assert.Equal(1, Assert.Single(result.Commands).RuleVersion);

        Assert.Equal(SemanticExecutionStatus.Conflict,
            (await owner.StartAsync(configuration, request with { CorrelationId = "different-body" })).Status);
        using var otherActorDatabase = OpenOwner(_tenant);
        var otherActor = new DeviceIntegrationOwner(otherActorDatabase, TargetOptions(), Guid.NewGuid(), "writer-a");
        Assert.Equal(SemanticExecutionStatus.Conflict, (await otherActor.StartAsync(configuration, request)).Status);
        Assert.Equal(1, await database.Executions.CountAsync());
        Assert.Equal(2, await database.Rules.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-07")]
    public async Task OverlappingWritersAndTriggersSerializeThroughPersistedFenceAndActiveScope()
    {
        var (configuration, definition) = WriteFixture();
        using (var setup = OpenOwner(_tenant))
            Assert.True((await Owner(setup).PublishRuleAsync(configuration, definition)).IsValid);

        var gate = new Barrier(2);
        async Task<SemanticExecutionResult> StartWith(string writer)
        {
            using var database = OpenOwner(_tenant);
            var owner = Owner(database, writer: writer);
            gate.SignalAndWait();
            return await owner.StartAsync(configuration, Request(definition));
        }
        var writers = await Task.WhenAll(Task.Run(() => StartWith("writer-a")), Task.Run(() => StartWith("writer-b")));
        Assert.Single(writers, result => result.Status == SemanticExecutionStatus.Accepted);
        Assert.Single(writers, result => result.Status == SemanticExecutionStatus.Conflict);

        var triggerTenant = Guid.NewGuid();
        Track(triggerTenant);
        using (var setup = OpenOwner(triggerTenant))
            Assert.True((await Owner(setup).PublishRuleAsync(configuration, definition)).IsValid);
        var triggerGate = new Barrier(2);
        async Task<SemanticExecutionResult> Trigger()
        {
            using var database = OpenOwner(triggerTenant);
            var owner = Owner(database, writer: "single-writer");
            triggerGate.SignalAndWait();
            return await owner.StartAsync(configuration, Request(definition));
        }
        var triggers = await Task.WhenAll(Task.Run(Trigger), Task.Run(Trigger));
        Assert.Single(triggers, result => result.Status == SemanticExecutionStatus.Accepted);
        Assert.Single(triggers, result => result.Status == SemanticExecutionStatus.Conflict);
        await using var target = OpenTarget(triggerTenant);
        Assert.Empty(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    [Trait("CaseId", "DEV-CORE-07")]
    public async Task SameWriterConcurrentAdvanceDispatchesOnceAndCannotDowngradeCompletion()
    {
        var (configuration, definition) = WriteFixture();
        Guid executionId;
        DeviceCommandIdentity command;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            Assert.True((await owner.PublishRuleAsync(configuration, definition)).IsValid);
            var accepted = await owner.StartAsync(configuration, Request(definition));
            Assert.Equal(SemanticExecutionStatus.Accepted, accepted.Status);
            executionId = accepted.ExecutionId;
            command = accepted.Commands[0];
        }

        var winnerBarrier = new OwnerDispatchBarrier(2);
        var targetProbe = new FirstTargetSavePause();
        using (var firstDb = OpenOwner(_tenant, winnerBarrier))
        using (var secondDb = OpenOwner(_tenant, winnerBarrier))
        {
            var firstOwner = Owner(firstDb, targetInterceptors: [targetProbe]);
            var secondOwner = Owner(secondDb, targetInterceptors: [targetProbe]);
            var first = Task.Run(() => firstOwner.AdvanceAsync(executionId));
            var second = Task.Run(() => secondOwner.AdvanceAsync(executionId));
            try
            {
                await targetProbe.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, targetProbe.SaveAttempts);
            }
            finally
            {
                targetProbe.Release();
            }
            var results = await Task.WhenAll(first, second);
            Assert.DoesNotContain(results, result => result.Status == SemanticExecutionStatus.Unknown);
            Assert.All(results, result => Assert.Equal(SemanticExecutionStatus.Awaiting, result.Status));
        }

        using (var completion = OpenOwner(_tenant))
        {
            var owner = Owner(completion);
            Assert.True((await owner.InjectVirtualObservationAsync(configuration, command.SourceGeneration,
                command.ExpectedSequence + 1,
                ImmutableDictionary<string, SemanticValue>.Empty
                    .Add("ready", SemanticValue.Boolean(true)))).IsValid);
            Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(executionId)).Status);
            Assert.Equal(SemanticExecutionStatus.Completed, (await owner.AdvanceAsync(executionId)).Status);
        }

        await using var verify = OpenOwner(_tenant);
        var execution = await verify.Executions.SingleAsync();
        Assert.Equal("Completed", execution.Status);
        Assert.Empty(await verify.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
        Assert.Single(await target.Receipts.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    [Trait("CaseId", "DEV-CORE-07")]
    public async Task DuplicateVirtualTargetCallsSerializeOnPersistedFenceAndReturnOriginalReceipt()
    {
        var (configuration, definition) = WriteFixture();
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            await owner.PublishRuleAsync(configuration, definition);
            var admitted = await owner.StartAsync(configuration, Request(definition));
            var identity = admitted.Commands[0];
            var gate = new Barrier(2);
            async Task<VirtualTargetResult> Apply(VirtualSemanticTarget target)
            {
                gate.SignalAndWait();
                return await target.ApplyAsync(configuration, identity, "Write", "setpoint",
                    SemanticValue.Integer(6), CancellationToken.None);
            }

            var firstTarget = new VirtualSemanticTarget(TargetOptions(), _tenant, TimeProvider.System, VirtualTargetFaultMode.None);
            var secondTarget = new VirtualSemanticTarget(TargetOptions(), _tenant, TimeProvider.System, VirtualTargetFaultMode.None);
            var results = await Task.WhenAll(Task.Run(() => Apply(firstTarget)), Task.Run(() => Apply(secondTarget)));
            Assert.All(results, result => Assert.Equal(identity.CommandId, result.Identity.CommandId));
        }

        await using var verify = OpenOwner(_tenant);
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
        Assert.Single(await target.Receipts.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-05")]
    [Trait("CaseId", "DEV-CORE-07")]
    public async Task QueryAndApplyOverlapSerializesOnPersistedDeviceFence()
    {
        var (configuration, definition) = WriteFixture();
        DeviceCommandIdentity identity;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            await owner.PublishRuleAsync(configuration, definition);
            identity = (await owner.StartAsync(configuration, Request(definition))).Commands[0];
        }

        var pauseApply = new FirstTargetSavePause();
        var fenceProbe = new SecondWriterFenceAttempt();
        var options = TargetOptions(pauseApply, fenceProbe);
        var queryTarget = new VirtualSemanticTarget(options, _tenant, TimeProvider.System, VirtualTargetFaultMode.None);
        using var ownerDatabase = OpenOwner(_tenant);
        var applyOwner = Owner(ownerDatabase, targetInterceptors: [pauseApply, fenceProbe]);
        var apply = Task.Run(() => applyOwner.AdvanceAsync(identity.ExecutionId));
        try
        {
            await pauseApply.FirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var query = Task.Run(() => queryTarget.QueryAsync(identity, CapabilityStatus.Supported, CancellationToken.None));
            var winner = await Task.WhenAny(fenceProbe.SecondAttempt.Task, query).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(fenceProbe.SecondAttempt.Task, winner);
            Assert.False(query.IsCompleted);

            pauseApply.Release();
            var applied = await apply;
            var queried = await query;
            Assert.Equal(SemanticExecutionStatus.Awaiting, applied.Status);
            Assert.NotNull(queried);
            Assert.Equal(identity.CommandId, queried!.Identity.CommandId);
            Assert.True(queried.AppliedWrite);
        }
        finally
        {
            pauseApply.Release();
        }

        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
        Assert.Single(await target.Receipts.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-06")]
    public async Task VirtualObservationsSerializeHighWaterAndRejectDelayedOldCommandAfterReplacement()
    {
        var (configuration, definition) = WriteFixture();
        DeviceCommandIdentity oldCommand;
        using (var setup = OpenOwner(_tenant))
        {
            var owner = Owner(setup);
            await owner.PublishRuleAsync(configuration, definition);
            var admitted = await owner.StartAsync(configuration, Request(definition));
            oldCommand = admitted.Commands[0];
            Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(admitted.ExecutionId)).Status);
        }

        var observationProbe = new ConcurrentObservationReadProbe();
        var observedTarget = new VirtualSemanticTarget(TargetOptions(observationProbe), _tenant,
            TimeProvider.System, VirtualTargetFaultMode.None);
        var older = Task.Run(() => observedTarget.InjectObservationAsync(configuration, oldCommand,
            oldCommand.SourceGeneration, oldCommand.ExpectedSequence + 2,
            ImmutableDictionary<string, SemanticValue>.Empty.Add("ready", SemanticValue.Boolean(false)),
            CancellationToken.None));
        await observationProbe.FirstPointRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var newer = Task.Run(() => observedTarget.InjectObservationAsync(configuration, oldCommand,
            oldCommand.SourceGeneration, oldCommand.ExpectedSequence + 3,
            ImmutableDictionary<string, SemanticValue>.Empty.Add("ready", SemanticValue.Boolean(true)),
            CancellationToken.None));
        try
        {
            var order = await Task.WhenAny(observationProbe.SecondFenceAttempt.Task,
                observationProbe.SecondPointRead.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(observationProbe.SecondFenceAttempt.Task, order);
        }
        finally
        {
            observationProbe.ReleaseFirstPointRead();
        }
        await Task.WhenAll(older, newer);

        await using (var target = OpenTarget(_tenant))
        {
            var current = await target.Points.SingleAsync(row => row.PointId == "ready");
            Assert.Equal(oldCommand.SourceGeneration, current.SourceGeneration);
            Assert.Equal(oldCommand.ExpectedSequence + 3, current.SourceSequence);
            Assert.Equal(SemanticValue.Boolean(true), System.Text.Json.JsonSerializer.Deserialize<SemanticValue>(
                current.ValueJson, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            Assert.Equal(2, await target.Observations.CountAsync());
        }

        using var ownerDatabase = OpenOwner(_tenant);
        var currentOwner = Owner(ownerDatabase);
        Assert.Equal(SemanticExecutionStatus.Completed,
            (await currentOwner.AdvanceAsync(oldCommand.ExecutionId)).Status);
        var nextRequest = Request(definition) with { SourceSequence = oldCommand.ExpectedSequence + 3 };
        var next = await currentOwner.StartAsync(configuration, nextRequest);
        Assert.Equal(SemanticExecutionStatus.Accepted, next.Status);
        var nextCommand = next.Commands[0];

        var staleInjectionGate = new BlockTargetFenceAttempt();
        var delayedTarget = new VirtualSemanticTarget(TargetOptions(staleInjectionGate), _tenant,
            TimeProvider.System, VirtualTargetFaultMode.None);
        var delayed = Task.Run(() => delayedTarget.InjectObservationAsync(configuration, oldCommand,
            oldCommand.SourceGeneration, oldCommand.ExpectedSequence + 4,
            ImmutableDictionary<string, SemanticValue>.Empty.Add("ready", SemanticValue.Boolean(false)),
            CancellationToken.None));
        var staleOrder = await Task.WhenAny(staleInjectionGate.Entered.Task, delayed).WaitAsync(TimeSpan.FromSeconds(10));
        if (staleOrder != staleInjectionGate.Entered.Task)
        {
            await delayed;
            Assert.Fail("A stale injection bypassed the persisted target fence.");
        }
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await currentOwner.AdvanceAsync(next.ExecutionId)).Status);
        staleInjectionGate.Release();
        await Assert.ThrowsAsync<InvalidOperationException>(() => delayed);

        await using var verify = OpenTarget(_tenant);
        var ready = await verify.Points.SingleAsync(row => row.PointId == "ready");
        Assert.Equal(oldCommand.ExpectedSequence + 3, ready.SourceSequence);
        Assert.Equal(SemanticValue.Boolean(true), System.Text.Json.JsonSerializer.Deserialize<SemanticValue>(
            ready.ValueJson, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        Assert.Equal(2, await verify.Observations.CountAsync());
        Assert.Equal(2, await verify.Effects.CountAsync());
        Assert.Equal(nextCommand.CommandId, (await ownerDatabase.Commands.SingleAsync(row => row.Status == "Awaiting")).CommandId);

        Assert.True((await currentOwner.InjectVirtualObservationAsync(configuration, nextCommand.SourceGeneration,
            nextCommand.ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true))
                .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Completed, (await currentOwner.AdvanceAsync(next.ExecutionId)).Status);

        var readRule = definition with
        {
            RuleId = definition.RuleId + "-after-observation-race",
            Kind = RuleKind.MonitorThenRead,
            Condition = new(ConditionComposition.All,
                [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
            ReadPointId = "ready",
            Steps = ImmutableArray<RuleStep>.Empty
        };
        Assert.True((await currentOwner.PublishRuleAsync(configuration, readRule)).IsValid);
        var readRequest = Request(readRule) with { SourceSequence = nextCommand.ExpectedSequence + 1 };
        var read = await currentOwner.StartAsync(configuration, readRequest);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await currentOwner.AdvanceAsync(read.ExecutionId)).Status);
        Assert.Equal(SemanticExecutionStatus.Completed, (await currentOwner.AdvanceAsync(read.ExecutionId)).Status);
        var readFact = await ownerDatabase.Feedback.SingleAsync(row => row.CommandId == read.Commands[1].CommandId);
        var readValues = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, SemanticValue>>(readFact.ValuesJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(SemanticValue.Boolean(true), readValues["ready"]);

        await using var readback = OpenTarget(_tenant);
        Assert.Equal(5, await readback.Observations.CountAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task TotalDeadlineAfterAnEarlierEffectRetainsUnknownProtection()
    {
        var (configuration, template) = WriteFixture();
        var condition = new RuleCondition(ConditionComposition.All,
            [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]);
        var sequence = template with
        {
            Kind = RuleKind.Sequence,
            Steps =
            [
                new("step-1", "setpoint", SemanticValue.Integer(6), condition, TimeSpan.FromSeconds(2)),
                new("step-2", "setpoint", SemanticValue.Integer(7), condition, TimeSpan.FromSeconds(2))
            ],
            TotalTimeout = TimeSpan.FromSeconds(30)
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        await owner.PublishRuleAsync(configuration, sequence);
        var request = Request(sequence);
        var accepted = await owner.StartAsync(configuration, request);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            accepted.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true))
                .Add("setpoint", SemanticValue.Integer(6)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(30));
        var expired = await owner.AdvanceAsync(accepted.ExecutionId);

        Assert.Equal(SemanticExecutionStatus.Unknown, expired.Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task ExplicitRecoveryCanResolveExpiredTotalDeadlineOnlyFromFreshOriginalQueryEvidence()
    {
        var (fixture, write) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        var monitor = write with
        {
            RuleId = write.RuleId + "-expired-total-recovery",
            Kind = RuleKind.Monitor,
            Condition = new(ConditionComposition.All,
                [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
            ReadPointId = null,
            Steps = ImmutableArray<RuleStep>.Empty,
            TotalTimeout = TimeSpan.FromSeconds(2)
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        Assert.True((await owner.PublishRuleAsync(configuration, monitor)).IsValid);
        var request = Request(monitor);
        var admitted = await owner.StartAsync(configuration, request);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(admitted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.AdvanceAsync(admitted.ExecutionId)).Status);
        Assert.Equal(SemanticExecutionStatus.Conflict,
            (await owner.StartAsync(configuration, request with { OperationId = Guid.NewGuid(), SourceSequence = 20 })).Status);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());

        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            request.SourceSequence + 3,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(false)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());

        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            request.SourceSequence + 4,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true)))).IsValid);
        var recovered = await owner.RecoverAsync(request.OperationId);

        Assert.Equal(SemanticExecutionStatus.Completed, recovered.Status);
        Assert.Equal(admitted.ExecutionId, recovered.ExecutionId);
        Assert.Equal(admitted.Commands.ToArray(), recovered.Commands.ToArray());
        Assert.Contains("deadline", recovered.Detail ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Empty(await target.Effects.ToListAsync());
        Assert.Single(await target.Receipts.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task ExplicitRecoveryCanResolveExpiredStepOnlyFromFreshOriginalQueryEvidence()
    {
        var (fixture, definition) = WriteFixture();
        var configuration = fixture with
        {
            Points = fixture.Points.Select(point => point.PointId == "ready"
                ? point with { VirtualFixtureInitialValue = SemanticValue.Boolean(false) }
                : point).ToImmutableArray()
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        Assert.True((await owner.PublishRuleAsync(configuration, definition)).IsValid);
        var request = Request(definition);
        var admitted = await owner.StartAsync(configuration, request);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(admitted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.AdvanceAsync(admitted.ExecutionId)).Status);
        Assert.Equal(SemanticExecutionStatus.Conflict,
            (await owner.StartAsync(configuration, request with { OperationId = Guid.NewGuid(), SourceSequence = 20 })).Status);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());

        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            admitted.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(false)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.RecoverAsync(request.OperationId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());

        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            admitted.Commands[0].ExpectedSequence + 2,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true)))).IsValid);
        var recovered = await owner.RecoverAsync(request.OperationId);

        Assert.Equal(SemanticExecutionStatus.Completed, recovered.Status);
        Assert.Equal(admitted.ExecutionId, recovered.ExecutionId);
        Assert.Equal(admitted.Commands.ToArray(), recovered.Commands.ToArray());
        Assert.Contains("deadline", recovered.Detail ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());
        Assert.Single(await target.Receipts.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task LaterSequenceStepGetsItsOwnAwaitDeadlineAtDispatch()
    {
        var (configuration, template) = WriteFixture();
        var condition = new RuleCondition(ConditionComposition.All,
            [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]);
        var sequence = template with
        {
            Kind = RuleKind.Sequence,
            Steps =
            [
                new("step-1", "setpoint", SemanticValue.Integer(6), condition, TimeSpan.FromSeconds(2)),
                new("step-2", "setpoint", SemanticValue.Integer(7), condition, TimeSpan.FromSeconds(2))
            ],
            TotalTimeout = TimeSpan.FromSeconds(30)
        };
        var clock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: clock);
        await owner.PublishRuleAsync(configuration, sequence);
        var request = Request(sequence);
        var accepted = await owner.StartAsync(configuration, request);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        Assert.True((await owner.InjectVirtualObservationAsync(configuration, request.SourceGeneration,
            accepted.Commands[0].ExpectedSequence + 1,
            ImmutableDictionary<string, SemanticValue>.Empty
                .Add("ready", SemanticValue.Boolean(true)))).IsValid);
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);

        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        clock.Advance(TimeSpan.FromSeconds(2) - TimeSpan.FromTicks(1));
        Assert.Equal(SemanticExecutionStatus.Awaiting, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(SemanticExecutionStatus.Unknown, (await owner.AdvanceAsync(accepted.ExecutionId)).Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-07")]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task UnresolvedActiveScopeDoesNotExpireAndDeadlinesAreControlledWithoutSleeps()
    {
        var (configuration, definition) = WriteFixture();
        var time = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using var database = OpenOwner(_tenant);
        var owner = Owner(database, clock: time, fault: VirtualTargetFaultMode.ReplyLostAfterCommit);
        await owner.PublishRuleAsync(configuration, definition);
        var admitted = await owner.StartAsync(configuration, Request(definition));
        var unknown = await owner.AdvanceAsync(admitted.ExecutionId);
        Assert.Equal(SemanticExecutionStatus.Unknown, unknown.Status);
        time.Advance(TimeSpan.FromDays(500));

        var otherOperation = Request(definition);
        var blocked = await owner.StartAsync(configuration, otherOperation);
        Assert.Equal(SemanticExecutionStatus.Conflict, blocked.Status);
        Assert.Single(await database.ActiveScopes.ToListAsync());
        await using var target = OpenTarget(_tenant);
        Assert.Single(await target.Effects.ToListAsync());

        var expiredTenant = Guid.NewGuid();
        Track(expiredTenant);
        var expiredConfig = configuration with { DeviceId = configuration.DeviceId + "-expired" };
        var expiredRule = definition with { RuleId = definition.RuleId + "-expired" };
        var expiredClock = new ControlledTimeProvider(new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero));
        using (var expiredDatabase = OpenOwner(expiredTenant))
        {
            var expiredOwner = Owner(expiredDatabase, clock: expiredClock);
            await expiredOwner.PublishRuleAsync(expiredConfig, expiredRule);
            var pending = await expiredOwner.StartAsync(expiredConfig, Request(expiredRule));
            expiredClock.Advance(TimeSpan.FromSeconds(31));
            Assert.Equal(SemanticExecutionStatus.Failed, (await expiredOwner.AdvanceAsync(pending.ExecutionId)).Status);
            Assert.Empty(await expiredDatabase.ActiveScopes.ToListAsync());
        }
        await using var expiredTarget = OpenTarget(expiredTenant);
        Assert.Empty(await expiredTarget.Effects.ToListAsync());
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public async Task DirtyAmbientTenantAndImmutableSaveGuardsRejectEverySavePath()
    {
        using (var dirty = OpenOwner(_tenant))
        {
            var dirtyConfiguration = WriteFixture().Configuration;
            dirty.Rules.Add(new DeviceRuleEntity
            {
                TenantId = _tenant,
                RuleId = "dirty",
                Version = 1,
                ConfigurationVersion = dirtyConfiguration.ConfigurationVersion,
                CapabilityVersion = dirtyConfiguration.CapabilityVersion,
                ConfigurationJson = "{}",
                DefinitionJson = "{}",
                ActorId = _actor,
                CreatedAtUtc = DateTime.UtcNow
            });
            var owner = Owner(dirty);
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.StartAsync(dirtyConfiguration,
                new(Guid.NewGuid(), "rule", 1, "corr", "original", 1, 0)));
            Assert.Single(dirty.ChangeTracker.Entries(), entry => entry.State == EntityState.Added);
            Assert.Throws<InvalidOperationException>(() => dirty.SaveChanges());
            Assert.Throws<InvalidOperationException>(() => dirty.SaveChanges(false));
            await Assert.ThrowsAsync<InvalidOperationException>(() => dirty.SaveChangesAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => dirty.SaveChangesAsync(false));
        }

        var (configuration, definition) = WriteFixture();
        using (var ambient = OpenOwner(_tenant))
        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            var owner = Owner(ambient);
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.StartAsync(configuration,
                Request(definition)));
        }

        using (var wrongTenant = OpenOwner(_tenant))
        {
            wrongTenant.Rules.Add(new DeviceRuleEntity
            {
                TenantId = Guid.NewGuid(),
                RuleId = "wrong-tenant",
                Version = 1,
                ConfigurationVersion = "cfg",
                CapabilityVersion = "cap",
                ConfigurationJson = "{}",
                DefinitionJson = "{}",
                ActorId = _actor,
                CreatedAtUtc = DateTime.UtcNow
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => wrongTenant.SaveChangesAsync());
        }

        using (var target = OpenTarget(_tenant))
        {
            target.Effects.Add(new DeviceTargetEffectEntity
            {
                TenantId = _tenant,
                CommandId = Guid.NewGuid(),
                ExecutionId = Guid.NewGuid(),
                DeviceId = "device",
                PointId = "point",
                ValueJson = "{}",
                AppliedAtUtc = DateTime.UtcNow
            });
            Assert.Throws<InvalidOperationException>(() => target.SaveChanges());
        }
    }

    private (VirtualDeviceConfiguration Configuration, DeviceRuleDefinition Definition) WriteFixture()
    {
        var tenantSuffix = _tenant.ToString("N");
        var configuration = new VirtualDeviceConfiguration(
            "virtual-device-" + tenantSuffix,
            "cfg-" + tenantSuffix,
            "cap-" + tenantSuffix,
            [
                new("ready", SemanticValueKind.Boolean, true, false, null, SemanticValue.Boolean(true)),
                new("setpoint", SemanticValueKind.Integer, true, true,
                    new(SemanticValue.Integer(0), SemanticValue.Integer(10)), SemanticValue.Integer(0))
            ],
            new(CapabilityStatus.Supported, CapabilityStatus.Supported, CapabilityStatus.Unsupported,
                CapabilityStatus.Supported, CapabilityStatus.Unsupported),
            true, true, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), 1);
        var definition = new DeviceRuleDefinition(
            "rule-" + _tenant.ToString("N"), 1, configuration.ConfigurationVersion,
            RuleKind.WriteThenAwait, null, null,
            [
                new("write-1", "setpoint", SemanticValue.Integer(6),
                    new(ConditionComposition.All, [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
                    TimeSpan.FromSeconds(2))
            ],
            TimeSpan.FromSeconds(30));
        Track(_tenant);
        return (configuration, definition);
    }

    private DeviceExecutionRequest Request(DeviceRuleDefinition definition) =>
        new(Guid.NewGuid(), definition.RuleId, definition.Version, "corr-" + Guid.NewGuid().ToString("N"),
            "origin-" + Guid.NewGuid().ToString("N"), 3, 10);

    private DeviceIntegrationOwner Owner(
        DeviceIntegrationDbContext database,
        VirtualTargetFaultMode fault = VirtualTargetFaultMode.None,
        string writer = "writer-a",
        TimeProvider? clock = null,
        IInterceptor[]? targetInterceptors = null) =>
        new(database, TargetOptions(targetInterceptors ?? []), _actor, writer, clock, fault);

    private DeviceIntegrationDbContext OpenOwner(Guid tenant, params IInterceptor[] interceptors)
    {
        Track(tenant);
        var builder = new DbContextOptionsBuilder<DeviceIntegrationDbContext>()
            .UseMySQL(_connection, mysql => mysql.MigrationsHistoryTable("__WesDeviceIntegrationMigrations"));
        if (interceptors.Length > 0) builder.AddInterceptors(interceptors);
        return new DeviceIntegrationDbContext(builder.Options, tenant);
    }

    private DbContextOptions<DeviceTargetDbContext> TargetOptions(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<DeviceTargetDbContext>().UseMySQL(_connection);
        if (interceptors.Length > 0) builder.AddInterceptors(interceptors);
        return builder.Options;
    }

    private DeviceTargetDbContext OpenTarget(Guid tenant, params IInterceptor[] interceptors)
    {
        Track(tenant);
        return new DeviceTargetDbContext(TargetOptions(interceptors), tenant);
    }

    private void Track(Guid tenant)
    {
        lock (_tenantGate) _tenants.Add(tenant);
    }

    private sealed class FailOnOwnerSave(int failAt) : SaveChangesInterceptor
    {
        private int _calls;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == failAt)
                throw new InvalidOperationException("Injected owner-save failure.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class OwnerDispatchBarrier(int participants) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _allParticipants = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO dev_writer_fences", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _arrivals) == participants)
                    _allParticipants.TrySetResult();
                await _allParticipants.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class FirstTargetSavePause : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _saveAttempts;

        internal TaskCompletionSource FirstEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int SaveAttempts => Volatile.Read(ref _saveAttempts);
        internal void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is DeviceTargetDbContext && Interlocked.Increment(ref _saveAttempts) == 1)
            {
                FirstEntered.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class SecondWriterFenceAttempt : DbCommandInterceptor
    {
        private int _attempts;

        internal TaskCompletionSource SecondAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("dev_writer_fences", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _attempts) == 2)
                SecondAttempt.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class ConcurrentObservationReadProbe : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _fenceAttempts;
        private int _pointReads;

        internal TaskCompletionSource FirstPointRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SecondFenceAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SecondPointRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ReleaseFirstPointRead() => _releaseFirst.TrySetResult();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("dev_writer_fences", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Increment(ref _fenceAttempts) == 2)
                SecondFenceAttempt.TrySetResult();
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("dev_target_points", StringComparison.OrdinalIgnoreCase))
            {
                var read = Interlocked.Increment(ref _pointReads);
                if (read == 1)
                {
                    FirstPointRead.TrySetResult();
                    await _releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                else if (read == 2)
                {
                    SecondPointRead.TrySetResult();
                }
            }
            return result;
        }
    }

    private sealed class BlockTargetFenceAttempt : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("dev_writer_fences", StringComparison.OrdinalIgnoreCase))
            {
                Entered.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class FailOwnerCommit : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Injected owner commit failure.");
    }

    private sealed class CancelAfterTargetCommit(CancellationTokenSource cancellation) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is DeviceTargetDbContext) cancellation.Cancel();
            return Task.CompletedTask;
        }
    }

    private sealed class FailTargetSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            eventData.Context is DeviceTargetDbContext
                ? throw new InvalidOperationException("Injected virtual target failure.")
                : ValueTask.FromResult(result);
    }

    private sealed class ControlledTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(TimeSpan by) => _now += by;
    }
}
