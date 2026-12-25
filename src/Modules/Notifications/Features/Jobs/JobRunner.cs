using System.Collections.Concurrent;

namespace Wes.Notifications.Features.Jobs;

/// <summary>Explicit request-driven runner. No scheduling, worker, automatic retry or crash resumption.</summary>
public sealed class JobRunner(Func<JobScope> open, JobRegistry registry, TimeProvider clock)
{
    private sealed class Observed(Guid claim, CancellationToken request)
    {
        private readonly object _startGate = new();
        private bool _startForbidden;
        public Guid Claim { get; } = claim;
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(request);
        public JobExecution? Claimed { get; set; }
        public Task<JobResult<JobExecution>> Work { get; set; } = null!;
        public bool Invoked { get; private set; }
        public Task<long>? Handler { get; set; }
        public bool SynchronousThrow { get; set; }
        public bool HandlerCancelled { get; set; }
        public bool StopRequested { get { lock (_startGate) return _startForbidden; } }
        public bool Stopped => Invoked && (SynchronousThrow || Handler?.IsCompleted == true);
        public long? Count => Handler?.Status == TaskStatus.RanToCompletion &&
            Handler.Result is >= 0 and <= 9007199254740991 ? Handler.Result : null;
        public bool Start(Task deadline)
        {
            lock (_startGate)
            {
                if (_startForbidden || Cancellation.IsCancellationRequested || deadline.IsCompleted) return false;
                Invoked = true;
                return true;
            }
        }
        public void ForbidStart() { lock (_startGate) _startForbidden = true; }
        public void Cancel()
        {
            ForbidStart();
            try { Cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
        }
    }
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Execution), Observed> _observed = new();
    private readonly ConcurrentDictionary<Guid, Task> _pending = new();
    /// <summary>Durable claims with retained local observations, including startup not yet stopped.</summary>
    public int ActiveCount => _observed.Count;
    /// <summary>Tracked explicit processing and bounded reconciliation still executing; no untracked work.</summary>
    public int PendingCount => _pending.Count;
    private Task<T> Track<T>(Func<Task<T>> action)
    {
        var id = Guid.NewGuid();
        var task = Task.Run(action);
        _pending.TryAdd(id, task);
        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception;
            _pending.TryRemove(id, out _);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
    private void Signal(Observed observed)
    {
        observed.ForbidStart();
        _ = Track(async () => { observed.Cancel(); await Task.CompletedTask; return true; });
    }
    /// <summary>Signals only an explicit locally tracked handler after durable cancellation was committed.</summary>
    public void SignalCancellation(Guid tenant, Guid execution)
    {
        if (_observed.TryGetValue((tenant, execution), out var observed)) Signal(observed);
    }
    /// <summary>Entry deadline includes claim, authorization and synchronous startup; invoked termination alone proves stop.</summary>
    public async Task<JobResult<JobExecution>> ProcessAsync(JobSubject subject, Guid execution, JobAction command,
        TimeSpan? requestBudget = null, CancellationToken ct = default)
    {
        if (requestBudget is { } supplied && (supplied < TimeSpan.Zero || supplied > TimeSpan.FromSeconds(600)))
            return new("Invalid");
        var startedAt = clock.GetTimestamp();
        using var timers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var deadline = Task.Delay(requestBudget ?? TimeSpan.FromSeconds(600), clock, timers.Token);
        var observed = new Observed(command.OperationId, ct);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        observed.Work = Track(async () =>
        {
            await ready.Task;
            await using var owner = open();
            var claim = await owner.ClaimAsync(subject, execution, command, observed.Cancellation.Token);
            if (claim.Decision != "Applied") return claim;
            observed.Claimed = claim.Value;
            if (!_observed.TryAdd((subject.TenantId, execution), observed))
                throw new InvalidOperationException("Duplicate local job claim.");
            try
            {
                observed.Cancellation.Token.ThrowIfCancellationRequested();
                await using var authority = open();
                var key = await authority.ClaimedKeyAsync(subject, execution, observed.Claim, observed.Cancellation.Token);
                await authority.StartSerializedAsync(subject, execution, observed.Claim, key, () =>
                {
                    if (!observed.Start(deadline)) return;
                    try { observed.Handler = registry.Invoke(key, subject, observed.Cancellation.Token); }
                    catch (OperationCanceledException) { observed.HandlerCancelled = true; observed.SynchronousThrow = true; }
                    catch (Exception) { observed.SynchronousThrow = true; }
                }, observed.Cancellation.Token);
            }
            catch (Exception) { }
            // A startup-transaction failure cannot discard an already invoked handler observation.
            if (observed.Handler is { } handler)
                try { await handler; }
                catch (OperationCanceledException) { observed.HandlerCancelled = true; }
                catch (Exception) { }
            return claim;
        });
        ready.SetResult();
        var interrupted = Task.Delay(Timeout.InfiniteTimeSpan, timers.Token);
        var winner = await Task.WhenAny(observed.Work, deadline, interrupted);
        if (winner != observed.Work)
        {
            observed.ForbidStart();
            Signal(observed);
            if (observed.Claimed is not null)
                await Reconcile(async token =>
                {
                    await using var owner = open();
                    await owner.RequestCancellationAsync(subject, execution, observed.Claim, token);
                    return new JobResult<JobExecution>("Applied", observed.Claimed);
                });
            if (requestBudget is null && winner == deadline)
            {
                // Grace is measured from the absolute deadline, not from a slow cancellation/database check.
                var remaining = TimeSpan.FromSeconds(630) - clock.GetElapsedTime(startedAt);
                var grace = Task.Delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock, timers.Token);
                await Task.WhenAny(observed.Work, grace);
            }
        }
        await timers.CancelAsync();
        if (observed.Claimed is null)
        {
            if (observed.Work.IsCompleted)
            {
                try { return await observed.Work; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("Unavailable"); }
                finally { observed.Cancellation.Dispose(); }
            }
            _ = observed.Work.ContinueWith(_ =>
            {
                if (observed.Claimed is null) observed.Cancellation.Dispose();
            }, TaskScheduler.Default);
            return new("Unavailable");
        }
        var result = await CommitObserved(subject, execution, observed);
        if (result.Decision != "Unavailable")
        {
            if (observed.Work.IsCompleted) Remove(subject, execution, observed);
            else if (observed.Stopped) RemoveAfterWork(subject, execution, observed);
        }
        return result;
    }
    private Task<JobResult<JobExecution>> CommitObserved(JobSubject subject, Guid execution, Observed observed) =>
        Reconcile(async token =>
        {
            await using var owner = open();
            return await owner.FinishAsync(subject, execution, observed.Claim,
                observed.Stopped,
                observed.StopRequested || observed.Cancellation.IsCancellationRequested ||
                    observed.HandlerCancelled || observed.Handler?.IsCanceled == true, observed.Count, token);
        });
    private async Task<JobResult<JobExecution>> Reconcile(Func<CancellationToken, Task<JobResult<JobExecution>>> action)
    {
        using var timerCancellation = new CancellationTokenSource();
        var cancellation = new CancellationTokenSource();
        var work = Track(() => action(cancellation.Token));
        var deadline = Task.Delay(TimeSpan.FromSeconds(1), clock, timerCancellation.Token);
        if (await Task.WhenAny(work, deadline) == work)
        {
            await timerCancellation.CancelAsync();
            try { return await work; }
            finally { cancellation.Dispose(); }
        }
        _ = Track(async () => { await cancellation.CancelAsync(); return true; });
        _ = work.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
        return new("Unavailable");
    }
    /// <summary>Startup/lookup failure is not termination. Lost or uninvoked work remains Unknown and protected.</summary>
    public async Task<JobResult<JobExecution>> ObserveAsync(JobSubject subject, Guid execution, JobAction command, CancellationToken ct = default)
    {
        _observed.TryGetValue((subject.TenantId, execution), out var observed);
        await using var owner = open();
        var result = await owner.ObserveAsync(subject, execution, command, observed?.Claim,
            observed?.Stopped == true,
            observed?.StopRequested == true || observed?.Cancellation.IsCancellationRequested == true ||
                observed?.HandlerCancelled == true || observed?.Handler?.IsCanceled == true, observed?.Count, ct);
        if (observed is not null && result.Decision is "Applied" or "Replayed")
        {
            if (observed.Work.IsCompleted) Remove(subject, execution, observed);
            else if (observed.Stopped) RemoveAfterWork(subject, execution, observed);
        }
        return result;
    }
    private void RemoveAfterWork(JobSubject subject, Guid execution, Observed observed) =>
        _ = observed.Work.ContinueWith(_ => Remove(subject, execution, observed), TaskScheduler.Default);
    private void Remove(JobSubject subject, Guid execution, Observed observed)
    {
        _observed.TryRemove(new KeyValuePair<(Guid, Guid), Observed>((subject.TenantId, execution), observed));
        observed.Cancellation.Dispose();
    }
}
