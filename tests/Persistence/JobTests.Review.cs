using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Wes.Notifications;
using Wes.Notifications.Features.Jobs;
using Wes.Notifications.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class JobTests
{
    [Fact]
    public async Task ReviewSlowClaimAtEntryReturnsUnavailableWithoutLateInvocationOrUnsafeUnlock()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _registry.Register("review.claim", (_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(7L); });
        var (_, execution) = await Queued("review.claim");
        _authority.Calls = 0;
        _authority.Check = async (call, _) => { if (call == 1) { entered.SetResult(); await release.Task; } };
        var runtime = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Five seconds"), TimeSpan.FromSeconds(5));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(TimeSpan.FromSeconds(5), await _clock.Created.Reader.ReadAsync());
            _clock.Advance(4); Assert.False(processing.IsCompleted);
            _clock.Advance(1);
            Assert.Equal("Unavailable", (await processing.WaitAsync(TimeSpan.FromSeconds(20))).Decision);
            Assert.True(runtime.PendingCount >= 1);
            await using var db = Open();
            Assert.Equal("Queued", (await db.JobExecutions.SingleAsync()).State);
            Assert.Equal(execution.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        }
        finally
        {
            release.TrySetResult(); _authority.Check = null;
            await DrainObservation(runtime, execution.Id);
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
        }
        Assert.Equal(0, calls);
    }
    [Fact]
    public async Task ReviewTimedOutCompletionDatabaseCheckCannotCommitSuccessOrReleaseProtection()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("review.complete", (_, _) => Task.FromResult(17L));
        var (_, execution) = await Queued("review.complete");
        _authority.Calls = 0;
        _authority.Check = async (call, _) => { if (call == 9) { entered.SetResult(); await release.Task; } };
        var runtime = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Bounded completion check"), TimeSpan.FromSeconds(5));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(TimeSpan.FromSeconds(5), await _clock.Created.Reader.ReadAsync());
            Assert.Equal(TimeSpan.FromSeconds(1), await _clock.Created.Reader.ReadAsync());
            _clock.Advance(1);
            Assert.Equal("Unavailable", (await processing.WaitAsync(TimeSpan.FromSeconds(20))).Decision);
            await using var db = Open();
            var row = await db.JobExecutions.SingleAsync();
            Assert.Equal("Running", row.State); Assert.Null(row.ResultCount); Assert.Null(row.FinishedAt);
            Assert.Equal(row.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        }
        finally
        {
            release.TrySetResult(); _authority.Check = null;
            await DrainObservation(runtime, execution.Id);
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewPreInvocationAuthorityOrLookupFailureNeverProvesHandlerStop(bool provider)
    {
        var calls = 0;
        _registry.Register("review.failure", (_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(7L); });
        var (_, execution) = await Queued("review.failure");
        _authority.Calls = 0;
        _authority.Check = (call, _) => !provider && call == 7
            ? Task.FromException(new UnauthorizedAccessException())
            : Task.CompletedTask;
        var opens = 0;
        JobScope FaultOwner()
        {
            if (!provider || Interlocked.Increment(ref opens) != 2) return New();
            var database = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(_connection,
                options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).AddInterceptors(new LookupFailure()).Options, _tenant);
            return new(database, _authority, _registry, _clock);
        }
        var runtime = new JobRunner(FaultOwner, _registry, _clock);
        var result = await runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Pre-invocation failure"));
        Assert.Equal("Unknown", result.Value!.State);
        Assert.Equal(0, calls);
        await using var db = Open();
        var row = await db.JobExecutions.SingleAsync();
        Assert.Equal("Unknown", row.State); Assert.Null(row.FinishedAt); Assert.Null(row.ResultCount);
        Assert.Equal(row.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        Assert.Equal(0, runtime.ActiveCount);
        _authority.Check = null;
        var observed = await runtime.ObserveAsync(Subject, row.Id, new(Guid.NewGuid(), row.Version, "No actual handler termination"));
        Assert.Equal("Unknown", observed.Value!.State);
    }
    [Fact]
    public async Task ReviewAbsoluteHttpBudgetIncludesSlowPreInvocationAuthorityAndPreventsLateStart()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _registry.Register("review.slow", (_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(7L); });
        var (_, execution) = await Queued("review.slow");
        _authority.Calls = 0;
        _authority.Check = async (call, _) => { if (call == 7) { entered.SetResult(); await release.Task; } };
        var runtime = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Five seconds"), TimeSpan.FromSeconds(5));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(_clock.Created.Reader.TryRead(out var budget), "Deadline must exist before lookup/start.");
            Assert.Equal(TimeSpan.FromSeconds(5), budget);
            _clock.Advance(4); Assert.False(processing.IsCompleted);
            _clock.Advance(1);
            var result = await processing.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Unknown", result.Value!.State); Assert.Equal(0, calls);
            await using var db = Open();
            Assert.Equal(execution.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        }
        finally
        {
            release.TrySetResult(); _clock.Advance(1000);
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
            _authority.Check = null;
            await DrainObservation(runtime, execution.Id);
        }
        Assert.Equal(0, calls);
    }
    [Fact]
    public async Task ReviewSynchronousHandlerStartupCannotBypassAbsoluteBudgetAndIsTrackedUntilStopped()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("review.blocking", (_, ct) =>
        {
            ct.Register(() => cancelled.TrySetResult());
            entered.Set(); release.Wait();
            return Task.FromResult(99L);
        });
        var (_, execution) = await Queued("review.blocking");
        var runtime = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Five seconds"), TimeSpan.FromSeconds(5));
        try
        {
            Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(20))));
            Assert.True(_clock.Created.Reader.TryRead(out var budget), "Synchronous handler must not run before entry deadline exists.");
            Assert.Equal(TimeSpan.FromSeconds(5), budget);
            _clock.Advance(4); Assert.False(processing.IsCompleted);
            _clock.Advance(1);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(TimeSpan.FromSeconds(1), await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)));
            _clock.Advance(1);
            Assert.Equal(TimeSpan.FromSeconds(1), await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)));
            _clock.Advance(1);
            var result = await processing.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Unavailable", result.Decision);
            Assert.Equal(1, runtime.ActiveCount);
            await using var db = Open();
            Assert.Equal(execution.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
            var protectedRun = await db.JobExecutions.SingleAsync();
            Assert.Equal("Running", protectedRun.State); Assert.Null(protectedRun.ResultCount);
        }
        finally
        {
            release.Set(); _clock.Advance(1000);
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
            await DrainObservation(runtime, execution.Id);
        }
        await using var verify = Open();
        Assert.Equal("Cancelled", (await verify.JobExecutions.SingleAsync()).State);
        Assert.Null((await verify.JobExecutions.SingleAsync()).ResultCount);
    }
    private async Task DrainObservation(JobRunner runtime, Guid execution)
    {
        for (var attempt = 0; attempt < 100 && (runtime.ActiveCount != 0 || runtime.PendingCount != 0); attempt++)
        {
            await using var db = Open();
            var row = await db.JobExecutions.SingleAsync(item => item.Id == execution);
            await runtime.ObserveAsync(Subject, execution, new(Guid.NewGuid(), row.Version, "Drain actual explicit observation"));
            await Task.Yield();
        }
        Assert.Equal(0, runtime.ActiveCount);
        Assert.Equal(0, runtime.PendingCount);
    }
    private sealed class LookupFailure : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default) =>
            throw new LookupProviderException();
        private sealed class LookupProviderException : DbException { }
    }
}
