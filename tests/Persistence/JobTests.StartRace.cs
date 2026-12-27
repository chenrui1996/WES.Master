using System.Data.Common;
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
    public async Task RoundTwoInvocationEntrySerializesCancelButDoesNotLockAsyncHandlerLifetime()
    {
        using var entered = new ManualResetEventSlim();
        using var releaseStart = new ManualResetEventSlim();
        var finish = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("race.entered", (_, _) =>
        {
            entered.Set(); releaseStart.Wait();
            return finish.Task;
        });
        var (_, execution) = await Queued("race.entered");
        var runtime = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Start wins serialization"));
        var probe = new LockAttempt();
        var db = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(_connection,
            options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).AddInterceptors(probe).Options, _tenant);
        await using var otherOwner = new JobScope(db, _authority, _registry, _clock);
        Task<JobResult<JobExecution>>? cancelling = null;
        try
        {
            Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(20))));
            cancelling = otherOwner.CancelAsync(Subject, execution.Id, new(Guid.NewGuid(), 2, "Other node waits for entry"));
            await probe.Attempt.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.False(cancelling.IsCompleted);
            releaseStart.Set();
            Assert.Equal("CancelRequested", (await cancelling.WaitAsync(TimeSpan.FromSeconds(20))).Value!.State);
            Assert.False(processing.IsCompleted);
            runtime.SignalCancellation(_tenant, execution.Id);
            finish.TrySetResult(99);
            Assert.Equal("Cancelled", (await processing.WaitAsync(TimeSpan.FromSeconds(20))).Value!.State);
        }
        finally
        {
            releaseStart.Set(); finish.TrySetResult(0);
            if (cancelling is not null) await cancelling.WaitAsync(TimeSpan.FromSeconds(20));
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
            await DrainObservation(runtime, execution.Id);
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundTwoOtherNodeDurableCancelOrUnknownAfterRunningReadPreventsInvocation(bool observe)
    {
        var barrier = new RunningReadBarrier();
        var calls = 0;
        _registry.Register("race.start", (_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(17L); });
        var (_, execution) = await Queued("race.start");
        var opens = 0;
        JobScope OpenWithBarrier()
        {
            if (Interlocked.Increment(ref opens) != 2) return New();
            var db = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(_connection,
                options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).AddInterceptors(barrier).Options, _tenant);
            return new(db, _authority, _registry, _clock);
        }
        var runtime = new JobRunner(OpenWithBarrier, _registry, _clock);
        var otherNode = new JobRunner(New, _registry, _clock);
        var processing = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Original claim"), TimeSpan.FromSeconds(5));
        try
        {
            await barrier.Read.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (observe)
            {
                var result = await otherNode.ObserveAsync(Subject, execution.Id, new(Guid.NewGuid(), 2, "Other node lost observation"));
                Assert.Equal("Unknown", result.Value!.State);
            }
            else
            {
                await using var owner = New();
                Assert.Equal("CancelRequested", (await owner.CancelAsync(Subject, execution.Id,
                    new(Guid.NewGuid(), 2, "Other node durable cancellation"))).Value!.State);
                // No local signal: the database transition alone must revoke the stale Running read.
            }
            Assert.Equal(0, calls);
            barrier.Release.TrySetResult();
            var completed = await processing.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, calls);
            Assert.Equal("Unknown", completed.Value!.State);
            await using var db = Open();
            var row = await db.JobExecutions.SingleAsync();
            Assert.Equal("Unknown", row.State); Assert.Null(row.FinishedAt); Assert.Null(row.ResultCount);
            Assert.Equal(row.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        }
        finally
        {
            barrier.Release.TrySetResult();
            await processing.WaitAsync(TimeSpan.FromSeconds(20));
            await DrainObservation(runtime, execution.Id);
        }
        Assert.Equal(0, calls);
    }
    private sealed class RunningReadBarrier : DbCommandInterceptor
    {
        private int _used;
        public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ntf_job_executions", StringComparison.Ordinal) && Interlocked.Exchange(ref _used, 1) == 0)
            {
                Read.TrySetResult();
                await Release.Task;
            }
            return result;
        }
    }
    private sealed class LockAttempt : DbCommandInterceptor
    {
        public TaskCompletionSource Attempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ntf_job_locks", StringComparison.Ordinal)) Attempt.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
}
