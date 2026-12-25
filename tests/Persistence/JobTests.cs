using Microsoft.EntityFrameworkCore;
using Wes.Notifications;
using Wes.Notifications.Features.Jobs;
using Wes.Notifications.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed partial class JobTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly JobSubject _subject = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private readonly Authority _authority = new();
    private string _connection = "";
    private readonly JobRegistry _registry = new();
    private readonly JobClock _clock = new();
    public async Task InitializeAsync()
    {
        _connection = MySqlTestConnection.LoadAuthorizedTestConnection();
        MySqlTestConnection.ValidateTarget(_connection);
        await using var db = Open();
        await db.Database.MigrateAsync();
        _registry.Register("actual.count", async (subject, ct) =>
        {
            await using var owner = New();
            return await owner.CountNotificationsAsync(subject, ct);
        });
    }
    private JobSubject Subject => _subject with { TenantId = _tenant };
    private NotificationsDbContext Open() => new(new DbContextOptionsBuilder<NotificationsDbContext>()
        .UseMySQL(_connection, options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).Options, _tenant);
    private JobScope New() => new(_connection, _tenant, _authority, _registry, _clock);
    [Fact]
    public async Task RegisteredEnabledDefinitionEnqueueAndPermanentReplay()
    {
        await using var unknown = New();
        Assert.Equal("Unavailable", (await unknown.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "reason", "missing", true))).Decision);
        var body = new SaveJob(Guid.NewGuid(), 0, "Create", "actual.count", true);
        JobDefinition row;
        await using (var owner = New()) row = (await owner.SaveAsync(Subject, null, body)).Value!;
        var trigger = new JobAction(Guid.NewGuid(), 1, "Manual explicit request");
        JobExecution run;
        await using (var owner = New()) run = (await owner.TriggerAsync(Subject, row.Id, trigger)).Value!;
        await using (var owner = New()) Assert.Equal(run.Id, (await owner.TriggerAsync(Subject, row.Id, trigger)).Value!.Id);
        await using (var owner = New()) Assert.Equal("IdempotencyConflict",
            (await owner.TriggerAsync(Subject, row.Id, trigger with { Reason = "different" })).Decision);
        await using (var owner = New()) Assert.Equal("StateConflict",
            (await owner.TriggerAsync(Subject, row.Id, trigger with { OperationId = Guid.NewGuid() })).Decision);
        var runtime = new JobRunner(New, _registry, TimeProvider.System);
        var process = new JobAction(Guid.NewGuid(), 1, "Process once");
        Assert.Equal("Completed", (await runtime.ProcessAsync(Subject, run.Id, process)).Value!.State);
        Assert.Equal("Replayed", (await runtime.ProcessAsync(Subject, run.Id, process)).Decision);
        await using var verify = Open();
        Assert.Equal(3, await verify.JobOperations.CountAsync());
        Assert.Equal(4, await verify.JobAudits.CountAsync());
    }
    [Fact]
    public async Task ConcurrentOwnersStartExactlyOneHandlerAndUnknownRetainsProtectionAcrossRevision()
    {
        var stop = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _registry.Register("held", (_, _) => { Interlocked.Increment(ref calls); started.TrySetResult(); return stop.Task; });
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", "held", true))).Value!;
        JobExecution execution;
        await using (var owner = New()) execution = (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Trigger"))).Value!;
        var runtime = new JobRunner(New, _registry, _clock);
        var other = new JobRunner(New, _registry, _clock);
        var first = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Start"), TimeSpan.FromSeconds(5));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("StateConflict", (await other.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Second"))).Decision);
        _clock.Advance(5);
        Assert.Equal("Unknown", (await first).Value!.State);
        Assert.Equal(1, calls);
        await using (var owner = New()) Assert.Equal("Applied",
            (await owner.SaveAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Revise", "held", true))).Decision);
        await using (var owner = New()) Assert.Equal("StateConflict",
            (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 2, "New run blocked"))).Decision);
        stop.SetResult(7);
        await stop.Task;
        var observed = await runtime.ObserveAsync(Subject, execution.Id, new(Guid.NewGuid(), 4, "Observe actual stop"));
        Assert.Equal("Cancelled", observed.Value!.State);
        Assert.Null(observed.Value.ResultCount);
        Assert.Equal(0, runtime.ActiveCount);
    }
    [Fact]
    public async Task CurrentAuthorityLossLeavesNoDefinitionOrReceipt()
    {
        _authority.Calls = 0;
        _authority.RevokeAt = 6;
        await using (var owner = New()) Assert.Equal("Forbidden",
            (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", "actual.count", true))).Decision);
        await using var db = Open();
        Assert.Equal(6, _authority.Calls);
        Assert.Empty(await db.JobDefinitions.ToArrayAsync());
        Assert.Empty(await db.JobOperations.ToArrayAsync());
    }
    [Fact]
    public async Task ClaimedCrashNeverRerunsOrReleasesProtection()
    {
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", "actual.count", true))).Value!;
        JobExecution run;
        await using (var owner = New()) run = (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Trigger"))).Value!;
        await using (var owner = New()) Assert.Equal("Applied",
            (await owner.ClaimAsync(Subject, run.Id, new(Guid.NewGuid(), 1, "Claim"))).Decision);
        var restarted = new JobRunner(New, _registry, TimeProvider.System);
        Assert.Equal("Unknown", (await restarted.ObserveAsync(Subject, run.Id, new(Guid.NewGuid(), 2, "Lost process"))).Value!.State);
        Assert.Equal("StateConflict", (await restarted.ProcessAsync(Subject, run.Id, new(Guid.NewGuid(), 3, "No rerun"))).Decision);
        await using var owner2 = New();
        Assert.Equal("StateConflict", (await owner2.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Blocked"))).Decision);
    }
    public Task DisposeAsync() => Task.CompletedTask;
    private sealed class Authority : IJobAuthorization
    {
        public int Calls;
        public int RevokeAt = int.MaxValue;
        public Func<int, CancellationToken, Task>? Check;
        public async Task<IReadOnlySet<string>> FieldsAsync(JobSubject subject, string permission, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref Calls);
            if (Check is not null) await Check(call, ct);
            return call >= RevokeAt ? new HashSet<string>() : JobFields.All.ToHashSet();
        }
    }
}
