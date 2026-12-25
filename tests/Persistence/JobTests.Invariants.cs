using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wes.Notifications;
using Wes.Notifications.Features.Jobs;
using Wes.Notifications.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class JobTests
{
    [Fact]
    public async Task SimultaneousOriginalEnqueueReceiptsShareOneExecution()
    {
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", "actual.count", true))).Value!;
        var command = new JobAction(Guid.NewGuid(), 1, "Same original enqueue");
        async Task<JobResult<JobExecution>> Enqueue()
        { await using var owner = New(); return await owner.TriggerAsync(Subject, definition.Id, command); }
        var results = await Task.WhenAll(Enqueue(), Enqueue());
        Assert.Equal(new[] { "Applied", "Replayed" }, results.Select(row => row.Decision).Order());
        Assert.Equal(results[0].Value!.Id, results[1].Value!.Id);
        await using var db = Open(); Assert.Single(await db.JobExecutions.ToArrayAsync()); Assert.Equal(2, await db.JobOperations.CountAsync());
    }
    private async Task<(JobDefinition Definition, JobExecution Execution)> Queued(string key = "actual.count")
    {
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", key, true))).Value!;
        await using var trigger = New();
        return (definition, (await trigger.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Trigger"))).Value!);
    }
    [Fact]
    public async Task SequentialManualFiresAtTheSameClockStillHaveDistinctLogicalUtcIdentity()
    {
        var (definition, execution) = await Queued();
        var runtime = new JobRunner(New, _registry, _clock);
        Assert.Equal("Completed", (await runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Process"))).Value!.State);
        await using var owner = New();
        var next = (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Next manual fire"))).Value!;
        Assert.NotEqual(execution.Id, next.Id); Assert.True(next.QueuedAt > execution.QueuedAt);
    }
    [Fact]
    public async Task DiagnosticHandlerComputesActualTenantFactsNotSuccessfulNoOp()
    {
        await using (var db = Open())
        {
            db.Occurrences.Add(new AlarmOccurrenceEntity
            {
                TenantId = _tenant,
                Id = Guid.NewGuid(),
                SourceOwner = "JobTest",
                SourceEventId = Guid.NewGuid(),
                Code = "JobTest",
                ResourceId = Guid.NewGuid(),
                Severity = Wes.Notifications.Features.Alarms.AlarmSeverity.Warning,
                SourceKind = Wes.Notifications.Features.Alarms.AlarmSourceKind.Manual,
                CorrelationId = Guid.NewGuid(),
                Summary = "Count this actual fact",
                Fingerprint = new string('A', 64),
                OccurredAt = _clock.GetUtcNow(),
                ReceivedAt = _clock.GetUtcNow()
            });
            await db.SaveChangesAsync();
        }
        var (_, execution) = await Queued();
        var result = await new JobRunner(New, _registry, _clock).ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Actual count"));
        Assert.Equal(1, result.Value!.ResultCount);
    }
    [Fact]
    public async Task FailedRegisteredHandlerIsFailedNotSuccessAndObservedStopReleasesProtection()
    {
        _registry.Register("fails", (_, _) => Task.FromException<long>(new InvalidOperationException("Private internal detail")));
        var (definition, execution) = await Queued("fails");
        var result = await new JobRunner(New, _registry, _clock).ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Process"));
        Assert.Equal("Failed", result.Value!.State); Assert.Null(result.Value.ResultCount);
        await using var db = Open();
        Assert.Null((await db.JobDefinitions.SingleAsync(row => row.Id == definition.Id)).ProtectedExecutionId);
    }
    [Fact]
    public async Task DisabledRegistryCasTenantAndCurrentSessionBoundaries()
    {
        await using (var owner = New()) Assert.Equal("Applied",
            (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Disabled", "actual.count", false))).Decision);
        Guid id;
        await using (var db = Open()) id = (await db.JobDefinitions.SingleAsync()).Id;
        await using (var owner = New()) Assert.Equal("StateConflict",
            (await owner.TriggerAsync(Subject, id, new(Guid.NewGuid(), 1, "Disabled"))).Decision);
        await using (var owner = New()) Assert.Equal("VersionConflict",
            (await owner.SaveAsync(Subject, id, new(Guid.NewGuid(), 2, "Wrong CAS", "actual.count", true))).Decision);
        var foreignTenant = Guid.NewGuid();
        await using (var foreign = new JobScope(_connection, foreignTenant, _authority, _registry, _clock))
            Assert.Empty((await foreign.QueryAsync(Subject with { TenantId = foreignTenant }, 0, 25)).Value!.Rows);
    }
    [Fact]
    public async Task DifferentCurrentSessionCannotProcessAnInitiatorsClaim()
    {
        var (_, execution) = await Queued();
        Assert.Equal("Forbidden", (await new JobRunner(New, _registry, _clock).ProcessAsync(Subject with { SessionId = Guid.NewGuid() },
            execution.Id, new(Guid.NewGuid(), 1, "Another session"))).Decision);
    }
    [Fact]
    public async Task PermanentReceiptsAuditAndTerminalFactsRejectDirectRewrite()
    {
        var (_, execution) = await Queued();
        await new JobRunner(New, _registry, _clock).ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Process"));
        await using (var db = Open())
        {
            (await db.JobOperations.FirstAsync()).Body = "Changed";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = Open())
        {
            (await db.JobAudits.FirstAsync()).Reason = "Changed";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = Open())
        {
            var row = await db.JobExecutions.SingleAsync(); row.State = "Running"; row.Version++;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }
    [Fact]
    public async Task DirtyAndAmbientOwnersAreRejectedWithoutWrites()
    {
        await using (var db = Open())
        {
            db.JobDefinitions.Add(new() { TenantId = _tenant, Id = Guid.NewGuid(), Key = "tracked" });
            await using var owner = new JobScope(db, _authority, _registry, _clock);
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.QueryAsync(Subject, 0, 25));
        }
        using var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
        await using var clean = New();
        await Assert.ThrowsAsync<InvalidOperationException>(() => clean.QueryAsync(Subject, 0, 25));
    }
    [Fact]
    public async Task ProviderSaveFailureRollsBackDefinitionReceiptAndAuditWithSafeError()
    {
        await using (var db = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(_connection,
                options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).AddInterceptors(new SaveFailure()).Options, _tenant))
        {
            await using var owner = new JobScope(db, _authority, _registry, _clock);
            var error = await Assert.ThrowsAsync<JobDatabaseException>(() =>
                owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Rollback", "actual.count", true)));
            Assert.DoesNotContain("provider-private", error.ToString());
        }
        await using var verify = Open();
        Assert.Empty(await verify.JobDefinitions.ToArrayAsync()); Assert.Empty(await verify.JobOperations.ToArrayAsync()); Assert.Empty(await verify.JobAudits.ToArrayAsync());
    }
    private sealed class SaveFailure : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) => throw new DbUpdateException("provider-private", new ProviderFailure());
        private sealed class ProviderFailure : DbException { }
    }
}
