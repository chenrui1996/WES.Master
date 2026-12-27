using Microsoft.EntityFrameworkCore;
using System.Threading.Channels;
using Wes.Notifications.Features.Jobs;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class JobTests
{
    [Fact]
    public async Task CooperativeObservedStopAfter600IsCancelledAndReleasesProtection()
    {
        var stopped = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("cooperative", (_, ct) => { ct.Register(() => stopped.TrySetCanceled(ct)); started.SetResult(); return stopped.Task; });
        var (definition, execution) = await Queued("cooperative");
        var runtime = new JobRunner(New, _registry, _clock);
        var run = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Explicit"));
        await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        _clock.Advance(600);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("Cancelled", result.Value!.State); Assert.NotNull(result.Value.FinishedAt); Assert.Null(result.Value.ResultCount);
        await using var db = Open(); Assert.Null((await db.JobDefinitions.SingleAsync(row => row.Id == definition.Id)).ProtectedExecutionId);
        Assert.Equal(0, runtime.ActiveCount);
    }
    [Fact]
    public async Task ExplicitConcurrentCancellationIsDurableBeforeSignalAndNotCompletion()
    {
        var stopped = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("cancel", (_, _) => { started.SetResult(); return stopped.Task; });
        var (_, execution) = await Queued("cancel");
        var runtime = new JobRunner(New, _registry, _clock);
        var run = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Process"));
        await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await using (var owner = New())
        {
            var requested = await owner.CancelAsync(Subject, execution.Id, new(Guid.NewGuid(), 2, "Request cancellation"));
            Assert.Equal("CancelRequested", requested.Value!.State); Assert.Null(requested.Value.FinishedAt);
        }
        runtime.SignalCancellation(_tenant, execution.Id);
        Assert.False(run.IsCompleted);
        stopped.SetResult(99);
        Assert.Equal("Cancelled", (await run.WaitAsync(TimeSpan.FromSeconds(20))).Value!.State);
        Assert.Equal(0, runtime.ActiveCount);
    }
    [Fact]
    public async Task TimeProvider599600629630CancellationAndObservedRecovery()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("clock", (_, ct) =>
        {
            ct.Register(() => cancelled.TrySetResult()); started.SetResult(); return stop.Task;
        });
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Clock", "clock", true))).Value!;
        JobExecution execution;
        await using (var owner = New()) execution = (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Clock"))).Value!;
        var runtime = new JobRunner(New, _registry, _clock);
        var run = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Manual"));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(TimeSpan.FromSeconds(600), await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)));
            _clock.Advance(599);
            Assert.False(cancelled.Task.IsCompleted); Assert.False(run.IsCompleted);
            _clock.Advance(1);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            TimeSpan grace;
            do { grace = await _clock.Created.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)); }
            while (grace == TimeSpan.FromSeconds(1));
            Assert.Equal(TimeSpan.FromSeconds(30), grace);
            await using (var db = Open()) Assert.Equal("CancelRequested", (await db.JobExecutions.SingleAsync()).State);
            _clock.Advance(29); Assert.False(run.IsCompleted);
            _clock.Advance(1);
            var unknown = await run.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Unknown", unknown.Value!.State); Assert.Null(unknown.Value.FinishedAt);
            await using (var owner = New()) Assert.Equal("StateConflict",
                (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Still protected"))).Decision);
            stop.SetResult(99);
            var observed = await runtime.ObserveAsync(Subject, execution.Id, new(Guid.NewGuid(), unknown.Value.Version, "Actual stop"));
            Assert.Equal("Cancelled", observed.Value!.State); Assert.Null(observed.Value.ResultCount); Assert.Equal(0, runtime.ActiveCount);
        }
        finally
        {
            stop.TrySetResult(0);
            _clock.Advance(1000);
            await run.WaitAsync(TimeSpan.FromSeconds(20));
        }
    }
    [Fact]
    public async Task AuthorityRevokedDuringRealHandlerLeavesUnknownAndNoResultOrUnlockedJob()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.Register("revocation", (_, _) => { started.SetResult(); return stop.Task; });
        JobDefinition definition;
        await using (var owner = New()) definition = (await owner.SaveAsync(Subject, null, new(Guid.NewGuid(), 0, "Create", "revocation", true))).Value!;
        JobExecution execution;
        await using (var owner = New()) execution = (await owner.TriggerAsync(Subject, definition.Id, new(Guid.NewGuid(), 1, "Trigger"))).Value!;
        var runtime = new JobRunner(New, _registry, _clock);
        var run = runtime.ProcessAsync(Subject, execution.Id, new(Guid.NewGuid(), 1, "Manual"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        _authority.RevokeAt = 0; stop.SetResult(123);
        Assert.Equal("Forbidden", (await run.WaitAsync(TimeSpan.FromSeconds(20))).Decision);
        await using var db = Open();
        var row = await db.JobExecutions.SingleAsync();
        Assert.Equal("Unknown", row.State); Assert.Null(row.ResultCount); Assert.Null(row.FinishedAt);
        Assert.Equal(row.Id, (await db.JobDefinitions.SingleAsync()).ProtectedExecutionId);
        Assert.Equal(0, runtime.ActiveCount);
    }
    private sealed class JobClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);
        private readonly List<Timer> _timers = [];
        public Channel<TimeSpan> Created { get; } = Channel.CreateUnbounded<TimeSpan>();
        public override DateTimeOffset GetUtcNow() { lock (_timers) return _now; }
        public override long GetTimestamp() { lock (_timers) return _now.UtcTicks; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            Timer timer;
            lock (_timers) { timer = new(callback, state, _now.Add(dueTime)); _timers.Add(timer); }
            Created.Writer.TryWrite(dueTime);
            return timer;
        }
        public void Advance(int seconds)
        {
            Timer[] due;
            lock (_timers) { _now = _now.AddSeconds(seconds); due = _timers.Where(timer => !timer.Disposed && timer.At <= _now).ToArray(); }
            foreach (var timer in due) { timer.Dispose(); timer.Fire(); }
        }
        private sealed class Timer(TimerCallback callback, object? state, DateTimeOffset at) : ITimer
        {
            public DateTimeOffset At { get; } = at;
            public bool Disposed { get; private set; }
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
