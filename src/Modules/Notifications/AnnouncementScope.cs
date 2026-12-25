using System.Data.Common;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wes.Notifications.Features.Announcements;
using Wes.Notifications.Infrastructure.Persistence;

namespace Wes.Notifications;

/// <summary>Safe explicit Notifications persistence failure, without provider connection or SQL detail.</summary>
public sealed class AnnouncementDatabaseException() : Exception("Announcement persistence is unavailable.");

/// <summary>Clean Notifications owner for atomic versioned announcements and live personal-feed authorization.</summary>
public sealed class AnnouncementScope : IAsyncDisposable
{
    private readonly NotificationsDbContext _database;
    private readonly IAnnouncementAuthorization _authorization;
    private readonly TimeProvider _clock;
    private const long MaximumVersion = 9007199254740991L;
    /// <summary>Opens a tenant owner with deployment-only connection material; no automatic migration.</summary>
    public AnnouncementScope(string connection, Guid tenant, IAnnouncementAuthorization authorization, TimeProvider clock)
        : this(new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(connection,
            mysql => mysql.MigrationsHistoryTable("__WesNotificationsMigrations")).Options, tenant), authorization, clock)
    { }
    internal AnnouncementScope(NotificationsDbContext database, IAnnouncementAuthorization authorization, TimeProvider clock)
    { _database = database; _authorization = authorization; _clock = clock; }

    /// <summary>Creates or revises only a draft; null id means creation. No publication or notification side effect.</summary>
    public Task<AnnouncementResult<AnnouncementRow>> SaveAsync(AnnouncementSubject subject, Guid? id, SaveAnnouncement command,
        CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        var kind = id.HasValue ? "revise" : "create";
        if (id == Guid.Empty || command.OperationId == Guid.Empty || !Reason(command.Reason) ||
            (id.HasValue ? command.ExpectedVersion is < 1 or > MaximumVersion : command.ExpectedVersion != 0) ||
            !Text(command.Title, 128) || !Text(command.Content, 4000) || !Utc(command.StartsAt) ||
            command.EndsAt is null && command.StartsAt > DateTimeOffset.MaxValue.AddDays(-7) ||
            command.EndsAt is { } supplied && !Utc(supplied) ||
            !ValidIds(command.DepartmentIds) || !ValidIds(command.UserIds) || !ValidIds(command.RoleIds) ||
            command.DepartmentIds.Length == 0 || command.UserIds.Length + command.RoleIds.Length == 0)
            return new AnnouncementResult<AnnouncementRow>("Invalid");
        var endsAt = command.EndsAt ?? command.StartsAt.AddDays(7);
        if (endsAt <= command.StartsAt) return new("Invalid");
        var audience = Normalize(new(command.DepartmentIds, command.UserIds, command.RoleIds));
        if (!await Manage(subject, kind, ct)) return new("Forbidden");
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        if (!await Manage(subject, kind, ct)) return new("Forbidden");
        var body = JsonSerializer.Serialize(new
        {
            Id = id,
            Command = command with
            { DepartmentIds = audience.DepartmentIds, UserIds = audience.UserIds, RoleIds = audience.RoleIds }
        });
        var receipt = await _database.AnnouncementOperations.SingleOrDefaultAsync(row => row.OperationId == command.OperationId, ct);
        if (receipt is not null) return await Replay(subject, kind, body, receipt, ct);
        if (!await _authorization.ValidAudienceAsync(subject, audience, ct)) return new("Invalid");
        AnnouncementEntity entity;
        if (id is { } target)
        {
            var existing = await _database.Announcements.SingleOrDefaultAsync(row => row.Id == target, ct);
            if (existing is null) return new("NotFound");
            entity = existing;
            if (entity.Version != command.ExpectedVersion) return new("VersionConflict");
            if (entity.State != "Draft") return new("StateConflict");
            if (entity.Version == MaximumVersion) return new("VersionConflict");
            entity.Version++;
            var selections = await _database.AnnouncementAudience.Where(row => row.AnnouncementId == entity.Id).ToListAsync(ct);
            var wanted = Selectors(entity.Id, audience).ToArray();
            _database.AnnouncementAudience.RemoveRange(selections.Where(row =>
                !wanted.Any(candidate => candidate.Kind == row.Kind && candidate.TargetId == row.TargetId)));
            _database.AnnouncementAudience.AddRange(wanted.Where(candidate =>
                !selections.Any(row => row.Kind == candidate.Kind && row.TargetId == candidate.TargetId)));
        }
        else
        {
            entity = new() { TenantId = subject.TenantId, Id = Guid.NewGuid(), CreatorId = subject.ActorId };
            _database.Announcements.Add(entity);
            _database.AnnouncementAudience.AddRange(Selectors(entity.Id, audience));
        }
        entity.Title = command.Title; entity.Content = command.Content; entity.Audience = JsonSerializer.Serialize(audience);
        entity.StartsAt = command.StartsAt; entity.EndsAt = endsAt; entity.PdaEnabled = command.PdaEnabled; entity.UpdatedAt = Now;
        Record(subject, command.OperationId, entity, kind, body, command.Reason);
        await _database.SaveChangesAsync(ct);
        if (!await Manage(subject, kind, ct)) return new("Forbidden");
        if (!await _authorization.ValidAudienceAsync(subject, audience, ct)) return new("Invalid");
        await transaction.CommitAsync(ct);
        return new("Applied", Project(entity));
    }, ct);

    /// <summary>Publishes a current valid/nonempty draft or withdraws a publication without deleting its history.</summary>
    public Task<AnnouncementResult<AnnouncementRow>> ActAsync(AnnouncementSubject subject, Guid id, string action,
        AnnouncementAction command, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (id == Guid.Empty || action is not ("publish" or "withdraw") || command.OperationId == Guid.Empty ||
            command.ExpectedVersion is < 1 or > MaximumVersion || !Reason(command.Reason))
            return new AnnouncementResult<AnnouncementRow>("Invalid");
        if (!await Manage(subject, action, ct)) return new("Forbidden");
        await using var transaction = await _database.Database.BeginTransactionAsync(ct);
        await Lock(ct);
        if (!await Manage(subject, action, ct)) return new("Forbidden");
        var body = JsonSerializer.Serialize(new { Id = id, Command = command });
        var receipt = await _database.AnnouncementOperations.SingleOrDefaultAsync(row => row.OperationId == command.OperationId, ct);
        if (receipt is not null) return await Replay(subject, action, body, receipt, ct);
        var entity = await _database.Announcements.SingleOrDefaultAsync(row => row.Id == id, ct);
        if (entity is null) return new("NotFound");
        if (entity.Version != command.ExpectedVersion || entity.Version == MaximumVersion) return new("VersionConflict");
        if (action == "publish" ? entity.State != "Draft" : entity.State != "Published") return new("StateConflict");
        var audience = Audience(entity);
        if (action == "publish" && (entity.EndsAt <= Now || !await _authorization.ValidAudienceAsync(subject, audience, ct)))
            return new("Invalid");
        entity.State = action == "publish" ? "Published" : "Withdrawn";
        entity.Version++; entity.UpdatedAt = Now;
        Record(subject, command.OperationId, entity, action, body, command.Reason);
        await _database.SaveChangesAsync(ct);
        if (!await Manage(subject, action, ct)) return new("Forbidden");
        if (action == "publish" && (entity.EndsAt <= Now || !await _authorization.ValidAudienceAsync(subject, audience, ct)))
            return new("Invalid");
        await transaction.CommitAsync(ct);
        return new("Applied", Project(entity));
    }, ct);

    /// <summary>Reads retained management records only under complete current tenant-wide authority.</summary>
    public Task<AnnouncementResult<AnnouncementPage<AnnouncementRow>>> QueryAsync(AnnouncementSubject subject,
        int offset = 0, int limit = 25, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (!Page(offset, limit)) return new AnnouncementResult<AnnouncementPage<AnnouncementRow>>("Invalid");
        if (!await Allowed(subject, "notifications.announcements.manage.read", AnnouncementFields.Management, true, ct)) return new("Forbidden");
        var rows = await _database.Announcements.AsNoTracking().OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id)
            .Skip(offset).Take(limit).ToArrayAsync(ct);
        if (!await Allowed(subject, "notifications.announcements.manage.read", AnnouncementFields.Management, true, ct)) return new("Forbidden");
        return new("Success", new(rows.Select(Project).ToArray(), offset, limit));
    }, ct);

    /// <summary>Reads one historical management record; audience membership is not administrative authority.</summary>
    public Task<AnnouncementResult<AnnouncementRow>> ReadAsync(AnnouncementSubject subject, Guid id, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (id == Guid.Empty) return new AnnouncementResult<AnnouncementRow>("Invalid");
        if (!await Allowed(subject, "notifications.announcements.manage.read", AnnouncementFields.Management, true, ct)) return new("Forbidden");
        var row = await _database.Announcements.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (!await Allowed(subject, "notifications.announcements.manage.read", AnnouncementFields.Management, true, ct)) return new("Forbidden");
        return row is null ? new("NotFound") : new("Success", Project(row));
    }, ct);

    /// <summary>Filters current recipient selectors/time/channel before SQL paging; never exposes audience identifiers.</summary>
    public Task<AnnouncementResult<AnnouncementPage<AnnouncementFeedRow>>> FeedAsync(AnnouncementSubject subject, string channel,
        int offset = 0, int limit = 25, CancellationToken ct = default) => Safe(async () =>
    {
        Clean(subject);
        if (!Page(offset, limit) || channel is not ("Web" or "Pda"))
            return new AnnouncementResult<AnnouncementPage<AnnouncementFeedRow>>("Invalid");
        if (!await Allowed(subject, "notifications.announcements.read", AnnouncementFields.Feed, false, ct)) return new("Forbidden");
        var recipient = await _authorization.RecipientAsync(subject, ct);
        if (!recipient.Eligible) return new("Forbidden");
        // ReadCommitted permits withdrawal committed during authority checks to be observed by the final state read.
        await using var transaction = await _database.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var now = Now;
        var selectors = _database.AnnouncementAudience.AsNoTracking();
        var roleSelections = selectors.Where(MatchingIds<AnnouncementAudienceEntity>(selection => selection.TargetId, recipient.RoleIds));
        var rows = await _database.Announcements.AsNoTracking()
            .Where(row => row.State == "Published" && row.StartsAt <= now && row.EndsAt > now && (channel == "Web" || row.PdaEnabled)
                && selectors.Any(selection => selection.AnnouncementId == row.Id && selection.Kind == "Department" && selection.TargetId == recipient.DepartmentId)
                && (selectors.Any(selection => selection.AnnouncementId == row.Id && selection.Kind == "User" && selection.TargetId == subject.ActorId)
                    || roleSelections.Any(selection => selection.AnnouncementId == row.Id && selection.Kind == "Role")))
            .OrderByDescending(row => row.StartsAt).ThenBy(row => row.Id).Skip(offset).Take(limit).ToArrayAsync(ct);
        if (!await Allowed(subject, "notifications.announcements.read", AnnouncementFields.Feed, false, ct)) return new("Forbidden");
        var current = await _authorization.RecipientAsync(subject, ct);
        if (!current.Eligible || current.DepartmentId != recipient.DepartmentId ||
            !current.RoleIds.Order().SequenceEqual(recipient.RoleIds.Order())) return new("Forbidden");
        var ids = rows.Select(row => row.Id).ToArray();
        var live = await _database.Announcements.AsNoTracking().Where(MatchingIds<AnnouncementEntity>(row => row.Id, ids))
            .Where(row => row.State == "Published" && row.StartsAt <= Now && row.EndsAt > Now).Select(row => row.Id).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new("Success", new(rows.Where(row => live.Contains(row.Id))
            .Select(row => new AnnouncementFeedRow(row.Id, row.Title, row.Content, row.StartsAt, row.EndsAt, row.Version)).ToArray(), offset, limit));
    }, ct);

    private async Task<AnnouncementResult<AnnouncementRow>> Replay(AnnouncementSubject subject, string kind, string body,
        AnnouncementOperationEntity receipt, CancellationToken ct)
    {
        if (receipt.ActorId != subject.ActorId || receipt.Kind != kind || receipt.Fingerprint != Hash(body) || receipt.Body != body)
            return new("IdempotencyConflict");
        if (!await Manage(subject, kind, ct)) return new("Forbidden");
        var entity = await _database.Announcements.AsNoTracking().SingleAsync(row => row.Id == receipt.TargetId, ct);
        if (!await Manage(subject, kind, ct)) return new("Forbidden");
        return new("Replayed", Project(entity));
    }
    private async Task<bool> Manage(AnnouncementSubject subject, string kind, CancellationToken ct) =>
        await Allowed(subject, $"notifications.announcements.{kind}", AnnouncementFields.Command, true, ct) &&
        await Allowed(subject, "notifications.announcements.manage.read", AnnouncementFields.Management, true, ct);
    private async Task<bool> Allowed(AnnouncementSubject subject, string permission, IReadOnlyList<string> fields, bool management, CancellationToken ct)
    {
        var granted = await _authorization.FieldsAsync(subject, permission, management, ct);
        return fields.All(granted.Contains);
    }
    private async Task Lock(CancellationToken ct)
    {
        var tenant = _database.TenantId.ToString("D");
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO ntf_announcement_locks (TenantId) VALUES ({tenant}) ON DUPLICATE KEY UPDATE TenantId=TenantId", ct);
        await _database.Database.SqlQuery<int>($"SELECT 1 AS Value FROM ntf_announcement_locks WHERE TenantId={tenant} FOR UPDATE").ToListAsync(ct);
    }
    private void Record(AnnouncementSubject subject, Guid operation, AnnouncementEntity entity, string kind, string body, string reason)
    {
        _database.AnnouncementOperations.Add(new()
        {
            TenantId = subject.TenantId,
            OperationId = operation,
            ActorId = subject.ActorId,
            TargetId = entity.Id,
            Kind = kind,
            Body = body,
            Fingerprint = Hash(body)
        });
        _database.AnnouncementAudits.Add(new()
        {
            TenantId = subject.TenantId,
            Id = Guid.NewGuid(),
            OperationId = operation,
            ActorId = subject.ActorId,
            TargetId = entity.Id,
            Kind = kind,
            Reason = reason,
            Version = entity.Version,
            At = Now
        });
    }
    private IEnumerable<AnnouncementAudienceEntity> Selectors(Guid id, AnnouncementAudience audience) =>
        audience.DepartmentIds.Select(target => Selection(id, "Department", target))
            .Concat(audience.UserIds.Select(target => Selection(id, "User", target)))
            .Concat(audience.RoleIds.Select(target => Selection(id, "Role", target)));
    private AnnouncementAudienceEntity Selection(Guid id, string kind, Guid target) => new()
    { TenantId = _database.TenantId, AnnouncementId = id, Kind = kind, TargetId = target };
    private static AnnouncementAudience Normalize(AnnouncementAudience value) =>
        new(value.DepartmentIds.Order().ToArray(), value.UserIds.Order().ToArray(), value.RoleIds.Order().ToArray());
    private static AnnouncementAudience Audience(AnnouncementEntity entity) =>
        JsonSerializer.Deserialize<AnnouncementAudience>(entity.Audience) ?? throw new InvalidOperationException("Announcement audience is corrupt.");
    private static AnnouncementRow Project(AnnouncementEntity entity)
    {
        var audience = Audience(entity);
        return new(entity.Id, entity.CreatorId, entity.Title, entity.Content, audience.DepartmentIds, audience.UserIds,
            audience.RoleIds, entity.StartsAt, entity.EndsAt, entity.PdaEnabled, entity.State, entity.Version, entity.UpdatedAt);
    }
    private static bool ValidIds(Guid[]? ids) => ids is { Length: <= 100 } && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length;
    private static bool Text(string? text, int limit) => !string.IsNullOrWhiteSpace(text) && text.Length <= limit && !text.Contains('\0');
    private static bool Reason(string? reason) => Text(reason, 512);
    private static bool Utc(DateTimeOffset value) => value.Offset == TimeSpan.Zero;
    private static bool Page(int offset, int limit) => offset is >= 0 and <= 10000 && limit is 25 or 50 or 100;
    private DateTimeOffset Now => _clock.GetUtcNow();
    private static string Hash(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
    private static Expression<Func<T, bool>> MatchingIds<T>(Expression<Func<T, Guid>> selector, IEnumerable<Guid> ids)
    {
        // Keep Guid varchar conversions on scalar comparisons; this owner cannot borrow Platform's private query helper.
        Expression body = Expression.Constant(false);
        foreach (var id in ids.Distinct())
            body = Expression.OrElse(body, Expression.Equal(selector.Body, Expression.Constant(id)));
        return Expression.Lambda<Func<T, bool>>(body, selector.Parameters);
    }
    private void Clean(AnnouncementSubject subject)
    {
        if (subject.TenantId != _database.TenantId || subject.ActorId == Guid.Empty || subject.SessionId == Guid.Empty)
            throw new ArgumentException("Announcements require a trusted current subject.");
        if (_database.ChangeTracker.Entries().Any() || _database.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Announcements require a clean independent owner.");
    }
    private static async Task<T> Safe<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { ct.ThrowIfCancellationRequested(); return await action(); }
        catch (DbUpdateException error) when (error.InnerException is DbException || error is DbUpdateConcurrencyException)
        { ct.ThrowIfCancellationRequested(); throw new AnnouncementDatabaseException(); }
        catch (DbException) { ct.ThrowIfCancellationRequested(); throw new AnnouncementDatabaseException(); }
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _database.DisposeAsync();
}
