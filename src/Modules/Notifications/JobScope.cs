using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wes.Notifications.Features.Jobs;
using Wes.Notifications.Infrastructure.Persistence;

namespace Wes.Notifications;

/// <summary>Safe persistence failure without connection, SQL or handler exception content.</summary>
public sealed class JobDatabaseException() : Exception("Jobs persistence is unavailable.");
/// <summary>Notifications tenant owner for explicit manual definitions, claims and permanent protection.</summary>
public sealed class JobScope : IAsyncDisposable
{
    private readonly NotificationsDbContext _database;
    private readonly IJobAuthorization _authority;
    private readonly JobRegistry _registry;
    private readonly TimeProvider _clock;
    private const long MaxVersion = 9007199254740991;
    /// <summary>No automatic migrations, grants or scheduler.</summary>
    public JobScope(string connection, Guid tenant, IJobAuthorization authority, JobRegistry registry, TimeProvider clock)
        : this(new(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(connection,
            options => options.MigrationsHistoryTable("__WesNotificationsMigrations")).Options, tenant), authority, registry, clock)
    { }
    internal JobScope(NotificationsDbContext database, IJobAuthorization authority, JobRegistry registry, TimeProvider clock)
    { _database = database; _authority = authority; _registry = registry; _clock = clock; }

    /// <summary>Creates a registered definition or revises enabled state using CAS and permanent receipt.</summary>
    public Task<JobResult<JobDefinition>> SaveAsync(JobSubject subject, Guid? id, SaveJob command, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        var kind = id.HasValue ? "revise" : "create";
        if (!Valid(new(command.OperationId, command.ExpectedVersion, command.Reason), id.HasValue) || id == Guid.Empty)
            return new JobResult<JobDefinition>("Invalid");
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        var body = JsonSerializer.Serialize(new { Id = id, Command = command });
        var receipt = await Receipt(subject, kind, body, command.OperationId, ct);
        if (receipt is { } replay)
        {
            if (!replay.Match) return new("IdempotencyConflict");
            var replayed = await _database.JobDefinitions.AsNoTracking().SingleAsync(row => row.Id == replay.Target, ct);
            return await Authorized(subject, kind, ct) ? new("Replayed", Project(replayed)) : new("Forbidden");
        }
        if (!_registry.Contains(command.Key)) return new("Unavailable");
        JobDefinitionEntity entity;
        if (id is { } target)
        {
            var found = await _database.JobDefinitions.SingleOrDefaultAsync(row => row.Id == target, ct);
            if (found is null) return new("NotFound");
            if (found.Version != command.ExpectedVersion || found.Version == MaxVersion) return new("VersionConflict");
            if (found.Key != command.Key) return new("StateConflict");
            entity = found; entity.Version++;
        }
        else
        {
            if (await _database.JobDefinitions.AnyAsync(row => row.Key == command.Key, ct)) return new("StateConflict");
            entity = new() { TenantId = subject.TenantId, Id = Guid.NewGuid(), Key = command.Key };
            _database.JobDefinitions.Add(entity);
        }
        entity.Enabled = command.Enabled;
        Record(subject, kind, command.OperationId, entity.Id, body, command.Reason, entity.Version);
        await _database.SaveChangesAsync(ct);
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        await transaction.CommitAsync(ct);
        return new("Applied", Project(entity));
    }, ct);

    /// <summary>Enqueues one logical owner-assigned UTC execution; never invokes a handler.</summary>
    public Task<JobResult<JobExecution>> TriggerAsync(JobSubject subject, Guid job, JobAction command, CancellationToken ct = default) =>
        Mutate(subject, job, "trigger", command, async () =>
        {
            var definition = await _database.JobDefinitions.SingleOrDefaultAsync(row => row.Id == job, ct);
            if (definition is null) return new("NotFound");
            if (definition.Version != command.ExpectedVersion) return new("VersionConflict");
            if (!definition.Enabled || definition.ProtectedExecutionId.HasValue) return new("StateConflict");
            if (!_registry.Contains(definition.Key)) return new("Unavailable");
            var lastFire = await _database.JobExecutions.Where(row => row.JobId == job && row.DefinitionVersion == definition.Version)
                .OrderByDescending(row => row.QueuedAt).Select(row => row.QueuedAt).FirstOrDefaultAsync(ct);
            var logicalFire = _clock.GetUtcNow();
            if (logicalFire <= lastFire) logicalFire = lastFire.AddTicks(1);
            var entity = new JobExecutionEntity
            {
                TenantId = subject.TenantId,
                Id = Guid.NewGuid(),
                JobId = job,
                Key = definition.Key,
                DefinitionVersion = definition.Version,
                ActorId = subject.ActorId,
                SessionId = subject.SessionId,
                QueuedAt = logicalFire
            };
            definition.ProtectedExecutionId = entity.Id;
            _database.JobExecutions.Add(entity);
            return new("Applied", Project(entity));
        }, ct);

    /// <summary>Commits a claim before a handler starts; an existing claim is never started again.</summary>
    internal Task<JobResult<JobExecution>> ClaimAsync(JobSubject subject, Guid execution, JobAction command, CancellationToken ct = default) =>
        Mutate(subject, execution, "process", command, async () =>
        {
            var row = await _database.JobExecutions.SingleOrDefaultAsync(row => row.Id == execution, ct);
            if (row is null) return new("NotFound");
            if (row.State != "Queued" || row.ClaimId.HasValue) return new("StateConflict");
            if (row.Version != command.ExpectedVersion) return new("VersionConflict");
            if (row.ActorId != subject.ActorId || row.SessionId != subject.SessionId) return new("Forbidden");
            if (!_registry.Contains(row.Key)) return new("Unavailable");
            var definition = await _database.JobDefinitions.SingleAsync(item => item.Id == row.JobId, ct);
            if (!definition.Enabled || definition.ProtectedExecutionId != row.Id) return new("StateConflict");
            row.State = "Running"; row.ClaimId = command.OperationId;
            row.StartedAt = _clock.GetUtcNow() < row.QueuedAt ? row.QueuedAt : _clock.GetUtcNow(); row.Version++;
            return new("Applied", Project(row));
        }, ct);

    /// <summary>Durable cancellation request only; observed termination is a separate action.</summary>
    public Task<JobResult<JobExecution>> CancelAsync(JobSubject subject, Guid execution, JobAction command, CancellationToken ct = default) =>
        Mutate(subject, execution, "cancel", command, async () =>
        {
            var row = await _database.JobExecutions.SingleOrDefaultAsync(item => item.Id == execution, ct);
            if (row is null) return new("NotFound");
            if (row.Version != command.ExpectedVersion) return new("VersionConflict");
            if (row.State is not ("Running" or "Unknown" or "CancelRequested")) return new("StateConflict");
            if (row.State != "Unknown") row.State = "CancelRequested";
            row.Version++;
            return new("Applied", Project(row));
        }, ct);

    internal Task<JobResult<JobExecution>> ObserveAsync(JobSubject subject, Guid execution, JobAction command,
        Guid? claim, bool stopped, bool cancelled, long? count, CancellationToken ct = default) =>
        Mutate(subject, execution, "observe", command, async () =>
        {
            var row = await _database.JobExecutions.SingleOrDefaultAsync(item => item.Id == execution, ct);
            if (row is null) return new("NotFound");
            if (row.Version != command.ExpectedVersion) return new("VersionConflict");
            return await Finish(row, subject, claim, stopped, cancelled, count, ct);
        }, ct);

    internal Task<JobResult<JobExecution>> FinishAsync(JobSubject subject, Guid execution, Guid claim, bool stopped,
        bool cancelled, long? count, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        var row = await _database.JobExecutions.SingleAsync(item => item.Id == execution, ct);
        var result = await Finish(row, subject, claim, stopped, cancelled, count, ct);
        if (result.Decision != "Applied") return result;
        Audit(subject, stopped ? "completion" : "unobserved", claim, execution,
            stopped ? "Observed manual handler termination" : "Handler termination not established; protection retained", row.Version);
        await _database.SaveChangesAsync(ct);
        if (!await Authorized(subject, "process", ct))
        {
            await transaction.RollbackAsync(ct);
            _database.ChangeTracker.Clear();
            await using var safe = await _database.Database.BeginTransactionAsync(ct);
            await Lock(ct);
            row = await _database.JobExecutions.SingleAsync(item => item.Id == execution, ct);
            row.State = "Unknown"; row.ResultCount = null; row.FinishedAt = null; row.Version++;
            Audit(subject, "authority-lost", claim, execution, "Current execution authority lost", row.Version);
            await _database.SaveChangesAsync(ct); await safe.CommitAsync(ct);
            return new("Forbidden");
        }
        await transaction.CommitAsync(ct);
        return result;
    }, ct);
    internal Task RequestCancellationAsync(JobSubject subject, Guid execution, Guid claim, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        var row = await _database.JobExecutions.SingleAsync(item => item.Id == execution, ct);
        if (row.ClaimId == claim && row.State == "Running")
        {
            row.State = "CancelRequested"; row.Version++;
            Audit(subject, "cancellation-request", claim, execution, "Manual runner budget reached; stopping not yet observed", row.Version);
            await _database.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }, ct);
    private async Task<JobResult<JobExecution>> Finish(JobExecutionEntity row, JobSubject subject, Guid? claim,
        bool stopped, bool cancelled, long? count, CancellationToken ct)
    {
        if (row.State is not ("Running" or "CancelRequested" or "Unknown")) return new("StateConflict");
        var authorized = row.ActorId == subject.ActorId && row.SessionId == subject.SessionId && await Authorized(subject, "process", ct);
        var proved = stopped && claim.HasValue && row.ClaimId == claim && authorized;
        row.State = !proved ? "Unknown" : cancelled || row.State == "CancelRequested" ? "Cancelled" : count.HasValue ? "Completed" : "Failed";
        row.FinishedAt = proved ? _clock.GetUtcNow() < row.StartedAt ? row.StartedAt : _clock.GetUtcNow() : null;
        row.ResultCount = row.State == "Completed" ? count : null;
        row.Version++;
        if (proved)
        {
            var definition = await _database.JobDefinitions.SingleAsync(item => item.Id == row.JobId, ct);
            if (definition.ProtectedExecutionId != row.Id) throw new InvalidOperationException("Job protection is inconsistent.");
            definition.ProtectedExecutionId = null;
        }
        return new("Applied", Project(row));
    }
    private Task<JobResult<JobExecution>> Mutate(JobSubject subject, Guid target, string kind, JobAction command,
        Func<Task<JobResult<JobExecution>>> change, CancellationToken ct) => Safe(async () =>
    {
        Clean(subject);
        if (target == Guid.Empty || !Valid(command, true)) return new JobResult<JobExecution>("Invalid");
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        var body = JsonSerializer.Serialize(new { Target = target, Command = command });
        var receipt = await Receipt(subject, kind, body, command.OperationId, ct);
        if (receipt is { } replay)
        {
            if (!replay.Match) return new("IdempotencyConflict");
            var row = await _database.JobExecutions.AsNoTracking().SingleAsync(item => item.Id == replay.Target, ct);
            return await Authorized(subject, kind, ct) ? new("Replayed", Project(row)) : new("Forbidden");
        }
        var result = await change();
        if (result.Decision != "Applied") return result;
        Record(subject, kind, command.OperationId, result.Value!.Id, body, command.Reason, result.Value.Version);
        await _database.SaveChangesAsync(ct);
        if (!await Authorized(subject, kind, ct)) return new("Forbidden");
        await transaction.CommitAsync(ct);
        return result;
    }, ct);

    /// <summary>Current authorized registered deployment keys, not implicit execution capability.</summary>
    public Task<JobResult<string[]>> RegisteredAsync(JobSubject subject, CancellationToken ct = default) => Safe(async () =>
    { Clean(subject); return await Authorized(subject, "read", ct) ? new JobResult<string[]>("Success", _registry.Keys) : new("Forbidden"); }, ct);
    /// <summary>Tenant definitions, fixed bounded SQL page with live authority revalidation.</summary>
    public Task<JobResult<JobPage<JobDefinition>>> QueryAsync(JobSubject subject, int offset, int limit, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (!Page(offset, limit)) return new JobResult<JobPage<JobDefinition>>("Invalid");
        if (!await Authorized(subject, "read", ct)) return new("Forbidden");
        var rows = await _database.JobDefinitions.AsNoTracking().OrderBy(row => row.Key).ThenBy(row => row.Id).Skip(offset).Take(limit).ToArrayAsync(ct);
        return await Authorized(subject, "read", ct) ? new("Success", new(rows.Select(Project).ToArray(), offset, limit)) : new("Forbidden");
    }, ct);
    /// <summary>Execution history without any read-triggered scheduling or recovery.</summary>
    public Task<JobResult<JobPage<JobExecution>>> HistoryAsync(JobSubject subject, Guid job, int offset, int limit, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (!Page(offset, limit)) return new JobResult<JobPage<JobExecution>>("Invalid");
        if (!await Authorized(subject, "read", ct)) return new("Forbidden");
        var rows = await _database.JobExecutions.AsNoTracking().Where(row => row.JobId == job)
            .OrderByDescending(row => row.QueuedAt).ThenBy(row => row.Id).Skip(offset).Take(limit).ToArrayAsync(ct);
        return await Authorized(subject, "read", ct) ? new("Success", new(rows.Select(Project).ToArray(), offset, limit)) : new("Forbidden");
    }, ct);
    /// <summary>Real optional diagnostic computation of this tenant's current Notifications facts.</summary>
    public Task<long> CountNotificationsAsync(JobSubject subject, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (!await Authorized(subject, "process", ct)) throw new UnauthorizedAccessException();
        var count = await _database.Occurrences.LongCountAsync(ct) + await _database.Announcements.LongCountAsync(ct);
        if (!await Authorized(subject, "process", ct)) throw new UnauthorizedAccessException();
        return count;
    }, ct);
    internal async Task<string> ClaimedKeyAsync(JobSubject subject, Guid execution, Guid claim, CancellationToken ct)
    {
        Clean(subject);
        if (!await Authorized(subject, "process", ct)) throw new UnauthorizedAccessException();
        var row = await _database.JobExecutions.AsNoTracking().SingleAsync(item => item.Id == execution, ct);
        if (row.ActorId != subject.ActorId || row.SessionId != subject.SessionId || row.ClaimId != claim || row.State != "Running")
            throw new UnauthorizedAccessException();
        return row.Key;
    }
    private async Task<bool> Authorized(JobSubject subject, string kind, CancellationToken ct)
    {
        var read = await _authority.FieldsAsync(subject, "notifications.jobs.read", ct);
        if (!JobFields.All.All(read.Contains)) return false;
        return kind == "read" || JobFields.All.All((await _authority.FieldsAsync(subject, $"notifications.jobs.{kind}", ct)).Contains);
    }
    internal Task<bool> StartSerializedAsync(JobSubject subject, Guid execution, Guid claim, string key,
        Action invoke, CancellationToken ct) => Safe(async () =>
    {
        Clean(subject);
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        var row = await _database.JobExecutions.AsNoTracking().SingleAsync(item => item.Id == execution, ct);
        var definition = await _database.JobDefinitions.AsNoTracking().SingleAsync(item => item.Id == row.JobId, ct);
        if (row.State != "Running" || row.ClaimId != claim || row.ActorId != subject.ActorId ||
            row.SessionId != subject.SessionId || row.Key != key || !definition.Enabled || definition.ProtectedExecutionId != execution)
            return false;
        ct.ThrowIfCancellationRequested();
        // Serialize only synchronous delegate entry/return, never its asynchronous execution, with every durable transition.
        invoke();
        return true;
    }, ct);
    private async Task Lock(CancellationToken ct) =>
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO ntf_job_locks (TenantId) VALUES ({_database.TenantId.ToString("D")}) ON DUPLICATE KEY UPDATE TenantId=TenantId", ct);
    private async Task<(bool Match, Guid Target)?> Receipt(JobSubject subject, string kind, string body, Guid operation, CancellationToken ct)
    {
        var receipt = await _database.JobOperations.AsNoTracking().SingleOrDefaultAsync(row => row.OperationId == operation, ct);
        return receipt is null ? null : (receipt.ActorId == subject.ActorId && receipt.SessionId == subject.SessionId &&
            receipt.Kind == kind && receipt.Body == body, receipt.TargetId);
    }
    private void Record(JobSubject subject, string kind, Guid operation, Guid target, string body, string reason, long version)
    {
        _database.JobOperations.Add(new()
        {
            TenantId = subject.TenantId,
            ActorId = subject.ActorId,
            SessionId = subject.SessionId,
            OperationId = operation,
            TargetId = target,
            Kind = kind,
            Body = body
        });
        Audit(subject, kind, operation, target, reason, version);
    }
    private void Audit(JobSubject subject, string kind, Guid operation, Guid target, string reason, long version) =>
        _database.JobAudits.Add(new()
        {
            TenantId = subject.TenantId,
            Id = Guid.NewGuid(),
            ActorId = subject.ActorId,
            TargetId = target,
            OperationId = operation,
            Kind = kind,
            Reason = reason,
            Version = version,
            At = _clock.GetUtcNow()
        });
    private static JobDefinition Project(JobDefinitionEntity row) => new(row.Id, row.Key, row.Enabled, row.Version);
    private static JobExecution Project(JobExecutionEntity row) => new(row.Id, row.JobId, row.DefinitionVersion, row.Version, row.State,
        row.ActorId, row.QueuedAt, row.StartedAt, row.FinishedAt, row.ResultCount);
    private static bool Valid(JobAction command, bool existing) => command.OperationId != Guid.Empty &&
        (existing ? command.ExpectedVersion is >= 1 and < MaxVersion : command.ExpectedVersion == 0) &&
        !string.IsNullOrWhiteSpace(command.Reason) && command.Reason.Length <= 512 && !command.Reason.Contains('\0');
    private static bool Page(int offset, int limit) => offset is >= 0 and <= 10000 && limit is 25 or 50 or 100;
    private void Clean(JobSubject subject)
    {
        if (subject.TenantId != _database.TenantId || subject.ActorId == Guid.Empty || subject.SessionId == Guid.Empty)
            throw new ArgumentException("Jobs require a trusted current manual subject.");
        if (_database.ChangeTracker.Entries().Any() || _database.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Jobs require a clean independent owner.");
    }
    private static async Task<T> Safe<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { ct.ThrowIfCancellationRequested(); return await action(); }
        catch (DbUpdateException error) when (error.InnerException is DbException || error is DbUpdateConcurrencyException)
        { ct.ThrowIfCancellationRequested(); throw new JobDatabaseException(); }
        catch (DbException) { ct.ThrowIfCancellationRequested(); throw new JobDatabaseException(); }
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _database.DisposeAsync();
}
