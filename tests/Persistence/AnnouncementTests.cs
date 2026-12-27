using Microsoft.EntityFrameworkCore;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wes.Notifications;
using Wes.Notifications.Features.Announcements;
using Wes.Notifications.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

[Collection("PlatformPersistence")]
[Trait("Provider", "MySQL")]
public sealed partial class AnnouncementTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private string _connection = "";
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Guid _department = Guid.NewGuid();
    private readonly Guid _role = Guid.NewGuid();
    private readonly Clock _clock = new();
    private readonly Authority _authority = new();
    private AnnouncementSubject Subject => new(_tenant, _actor, Guid.NewGuid());

    public async Task InitializeAsync()
    {
        _connection = MySqlTestConnection.LoadAuthorizedTestConnection();
        MySqlTestConnection.ValidateTarget(_connection);
        _authority.Recipient = new(true, _department, [_role]);
        await using var database = Open();
        await database.Database.MigrateAsync();
    }

    [Fact]
    public async Task AnnouncementSchemaExistsInTheNotificationsOwner()
    {
        using var database = Open();
        var tables = database.Model.GetEntityTypes().Select(entity => entity.GetTableName()).ToArray();
        Assert.Contains("ntf_announcements", tables);
        Assert.Contains("ntf_announcement_operations", tables);
        Assert.Contains("ntf_announcement_audits", tables);
        Assert.Contains("ntf_announcement_audience", tables);
        var columns = await database.Database.SqlQueryRaw<string>(
            "SELECT CONCAT(TABLE_NAME,'.',COLUMN_NAME,':',DATA_TYPE,':',COALESCE(COLLATION_NAME,'')) AS Value " +
            "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN " +
            "('ntf_announcements','ntf_announcement_operations','ntf_announcement_audits')").ToArrayAsync();
        Assert.Contains("ntf_announcements.Content:longtext:utf8mb4_bin", columns);
        Assert.Contains("ntf_announcements.Audience:longtext:utf8mb4_bin", columns);
        Assert.Contains("ntf_announcements.StartsAt:bigint:", columns);
        Assert.Contains("ntf_announcement_operations.Body:longtext:utf8mb4_bin", columns);
        Assert.Contains("ntf_announcement_operations.Kind:varchar:ascii_bin", columns);
        Assert.Contains("ntf_announcement_audits.Reason:varchar:utf8mb4_bin", columns);
    }

    [Fact]
    public async Task DraftRevisionPublicationFeedWithdrawalAndPermanentReplay()
    {
        var command = Command();
        var draft = (await Save(null, command)).Value!;
        Assert.Equal("Draft", draft.State);
        Assert.Equal(command.StartsAt.AddDays(7), draft.EndsAt);
        Assert.False(draft.PdaEnabled);
        Assert.Empty((await Feed()).Value!.Rows);
        var revision = command with { OperationId = Guid.NewGuid(), ExpectedVersion = 1, Title = "Revised literal <b>text</b>" };
        var revised = (await Save(draft.Id, revision)).Value!;
        Assert.Equal(2, revised.Version);
        var publish = new AnnouncementAction(Guid.NewGuid(), revised.Version, "Publish reviewed announcement");
        var published = (await Act(draft.Id, "publish", publish)).Value!;
        Assert.Equal("Published", published.State);
        Assert.Equal(revised.Title, Assert.Single((await Feed()).Value!.Rows).Title);
        Assert.Empty((await Feed("Pda")).Value!.Rows);
        Assert.Equal("StateConflict", (await Save(draft.Id, revision with { OperationId = Guid.NewGuid(), ExpectedVersion = published.Version })).Decision);
        var withdrawn = await Act(draft.Id, "withdraw", new(Guid.NewGuid(), published.Version, "Withdraw while retaining history"));
        Assert.Equal("Withdrawn", withdrawn.Value!.State);
        Assert.Empty((await Feed()).Value!.Rows);
        var replay = await Act(draft.Id, "publish", publish);
        Assert.Equal("Replayed", replay.Decision);
        Assert.Equal("Withdrawn", replay.Value!.State);
        Assert.Equal("Replayed", (await Save(null, command)).Decision);
        Assert.Equal("IdempotencyConflict", (await Save(null, command with { Title = "Another body" })).Decision);
        Assert.Equal("IdempotencyConflict", (await Act(draft.Id, "withdraw", publish)).Decision);
        await using var verify = Open();
        Assert.Equal(4, await verify.AnnouncementOperations.CountAsync());
        Assert.Equal(4, await verify.AnnouncementAudits.CountAsync());
        Assert.Equal(2, await verify.AnnouncementAudience.CountAsync());
        Assert.Equal("Withdrawn", (await Read(draft.Id)).Value!.State);
    }

    [Fact]
    public async Task CurrentAudienceTimeAndExplicitPdaAreAppliedBeforePaging()
    {
        var command = Command() with { UserIds = [], RoleIds = [_role], PdaEnabled = true, StartsAt = _clock.UtcNow.AddMinutes(1) };
        var draft = (await Save(null, command)).Value!;
        await Act(draft.Id, "publish", new(Guid.NewGuid(), draft.Version, "Scheduled"));
        Assert.Empty((await Feed()).Value!.Rows);
        _clock.UtcNow = command.StartsAt;
        Assert.Single((await Feed("Pda")).Value!.Rows);
        _authority.Recipient = new(true, Guid.NewGuid(), [_role]);
        Assert.Empty((await Feed()).Value!.Rows);
        _authority.Recipient = new(true, _department, []);
        Assert.Empty((await Feed()).Value!.Rows);
        _authority.Recipient = new(true, _department, [_role]);
        _clock.UtcNow = command.StartsAt.AddDays(7).AddTicks(-1);
        Assert.Single((await Feed()).Value!.Rows);
        _clock.UtcNow = command.StartsAt.AddDays(7);
        Assert.Empty((await Feed()).Value!.Rows);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("content")]
    [InlineData("empty-title")]
    [InlineData("null-content")]
    [InlineData("duplicate")]
    [InlineData("empty-id")]
    [InlineData("many-ids")]
    [InlineData("no-department")]
    [InlineData("no-recipient")]
    [InlineData("null-users")]
    [InlineData("offset-time")]
    [InlineData("end")]
    [InlineData("reason")]
    [InlineData("version")]
    public async Task InvalidDraftCannotLeaveAnyFacts(string invalid)
    {
        var input = Command();
        input = invalid switch
        {
            "title" => input with { Title = new('t', 129) },
            "content" => input with { Content = new('c', 4001) },
            "empty-title" => input with { Title = " " },
            "null-content" => input with { Content = null! },
            "duplicate" => input with { DepartmentIds = [_department, _department] },
            "empty-id" => input with { UserIds = [Guid.Empty] },
            "many-ids" => input with { UserIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() },
            "no-department" => input with { DepartmentIds = [] },
            "no-recipient" => input with { UserIds = [], RoleIds = [] },
            "null-users" => input with { UserIds = null! },
            "offset-time" => input with { StartsAt = input.StartsAt.ToOffset(TimeSpan.FromHours(1)) },
            "end" => input with { EndsAt = input.StartsAt },
            "reason" => input with { Reason = "" },
            "version" => input with { ExpectedVersion = 1 },
            _ => throw new InvalidOperationException()
        };
        Assert.Equal("Invalid", (await Save(null, input)).Decision);
        await using var verify = Open();
        Assert.Empty(await verify.Announcements.ToListAsync());
        Assert.Empty(await verify.AnnouncementOperations.ToListAsync());
        Assert.Empty(await verify.AnnouncementAudits.ToListAsync());
    }

    [Fact]
    public async Task MaximumTextAndAudienceBoundariesRoundTripWithoutTruncation()
    {
        var input = Command() with
        {
            Title = new('文', 128),
            Content = new('文', 4000),
            Reason = new('文', 512),
            DepartmentIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray(),
            UserIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray(),
            RoleIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray()
        };
        var result = await Save(null, input);
        Assert.Equal("Applied", result.Decision);
        Assert.Equal(input.Content, (await Read(result.Value!.Id)).Value!.Content);
        Assert.Equal("Replayed", (await Save(null, input)).Decision);
    }

    [Fact]
    public async Task CurrentFieldsAudienceAndEligibilityNeverFallBackToSuccess()
    {
        var input = Command();
        _authority.DeniedField = "Content";
        Assert.Equal("Forbidden", (await Save(null, input)).Decision);
        Assert.Equal("Forbidden", (await Feed()).Decision);
        _authority.DeniedField = null;
        _authority.ValidAudience = false;
        Assert.Equal("Invalid", (await Save(null, input)).Decision);
        _authority.ValidAudience = true;
        var draft = (await Save(null, input)).Value!;
        _authority.ValidAudience = false;
        Assert.Equal("Invalid", (await Act(draft.Id, "publish", new(Guid.NewGuid(), 1, "No current audience"))).Decision);
        _authority.Recipient = new(false, _department, []);
        Assert.Equal("Forbidden", (await Feed()).Decision);
        _authority.DeniedField = "OperationId";
        Assert.Equal("Forbidden", (await Save(null, input)).Decision);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("publish")]
    [InlineData("withdraw")]
    [InlineData("revise")]
    public async Task PostSaveAuthorityLossRollsBackStateReceiptAndAudit(string kind)
    {
        AnnouncementRow? original = null;
        if (kind != "create") original = (await Save(null, Command())).Value!;
        if (kind == "withdraw") original = (await Act(original!.Id, "publish", new(Guid.NewGuid(), 1, "Publish"))).Value!;
        var initial = kind == "create" ? 0 : kind == "withdraw" ? 2 : 1;
        await using (var owner = Scope(new AfterSave(() => _authority.DeniedField = "Title")))
        {
            var result = kind is "create" or "revise"
                ? await owner.SaveAsync(Subject, original?.Id, Command() with { ExpectedVersion = original?.Version ?? 0 })
                : await owner.ActAsync(Subject, original!.Id, kind, new(Guid.NewGuid(), original.Version, "Post-save revoke"));
            Assert.Equal("Forbidden", result.Decision);
        }
        await using var verify = Open();
        Assert.Equal(initial, await verify.AnnouncementOperations.CountAsync());
        Assert.Equal(initial, await verify.AnnouncementAudits.CountAsync());
        if (original is not null) Assert.Equal(original.Version, (await verify.Announcements.SingleAsync()).Version);
        else Assert.Empty(await verify.Announcements.ToListAsync());
    }

    [Fact]
    public async Task PostSaveAudienceLossAndCancellationRollBackAndAllowSameBodyRetry()
    {
        var command = Command();
        await using (var owner = Scope(new AfterSave(() => _authority.ValidAudience = false)))
            Assert.Equal("Invalid", (await owner.SaveAsync(Subject, null, command)).Decision);
        _authority.ValidAudience = true;
        using var cancel = new CancellationTokenSource();
        await using (var owner = Scope(new AfterSave(cancel.Cancel)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.SaveAsync(Subject, null, command, cancel.Token));
        Assert.Equal("Applied", (await Save(null, command)).Decision);
        await using var verify = Open();
        Assert.Equal(1, await verify.AnnouncementOperations.CountAsync());
        Assert.Equal(1, await verify.AnnouncementAudits.CountAsync());
    }

    [Fact]
    public async Task ConcurrentPermanentCreateAndCompareAndSwapPublishProduceOneFact()
    {
        var input = Command();
        var creates = await Task.WhenAll(Save(null, input), Save(null, input));
        Assert.Equal(new[] { "Applied", "Replayed" }, creates.Select(result => result.Decision).Order().ToArray());
        var id = creates[0].Value!.Id;
        var actions = await Task.WhenAll(Act(id, "publish", new(Guid.NewGuid(), 1, "A")),
            Act(id, "publish", new(Guid.NewGuid(), 1, "B")));
        Assert.Equal(new[] { "Applied", "VersionConflict" }, actions.Select(result => result.Decision).Order().ToArray());
        await using var verify = Open();
        Assert.Equal(2, await verify.AnnouncementOperations.CountAsync());
        Assert.Equal(2, await verify.AnnouncementAudits.CountAsync());
    }

    [Fact]
    public async Task PublicationAndReceiptsCannotBeRewrittenOrDeleted()
    {
        var draft = (await Save(null, Command())).Value!;
        await Act(draft.Id, "publish", new(Guid.NewGuid(), 1, "Publish"));
        await using (var database = Open())
        {
            var entity = await database.Announcements.SingleAsync();
            entity.Content = "Rewrite history"; entity.Version++;
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync());
        }

        await using (var database = Open())
        {
            database.AnnouncementAudience.Remove(await database.AnnouncementAudience.FirstAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync());
        }
        await using (var database = Open())
        {
            (await database.AnnouncementOperations.FirstAsync()).Body = "Rewrite";
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync());
        }
        await using (var database = Open())
        {
            database.AnnouncementAudits.Remove(await database.AnnouncementAudits.FirstAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task SelectorRevisionRemovesOldAudienceAndFeedFiltersBeforeSqlPaging()
    {
        var old = (await Save(null, Command())).Value!;
        var moved = (await Save(old.Id, Command() with { ExpectedVersion = 1, DepartmentIds = [Guid.NewGuid()] })).Value!;
        await Act(moved.Id, "publish", new(Guid.NewGuid(), moved.Version, "Outside recipient department"));
        for (var index = 0; index < 26; index++)
        {
            var input = Command() with { UserIds = [], RoleIds = [_role, Guid.NewGuid()], Title = $"Visible {index}" };
            var draft = (await Save(null, input)).Value!;
            await Act(draft.Id, "publish", new(Guid.NewGuid(), 1, "Visible role publication"));
        }
        _authority.Recipient = new(true, _department, [_role, Guid.NewGuid(), Guid.NewGuid()]);
        var first = (await Feed()).Value!.Rows;
        Assert.Equal(25, first.Length);
        Assert.DoesNotContain(first, row => row.Id == moved.Id);
        await using var owner = Scope();
        var next = (await owner.FeedAsync(Subject, "Web", 25)).Value!.Rows;
        Assert.Single(next); Assert.DoesNotContain(next[0].Id, first.Select(row => row.Id));
        await using var verify = Open();
        Assert.DoesNotContain(await verify.AnnouncementAudience.Where(row => row.AnnouncementId == moved.Id).ToArrayAsync(),
            row => row.Kind == "Department" && row.TargetId == _department);
    }

    [Fact]
    public async Task ProviderCommitFailureRollsBackAndNeverDisclosesProviderMaterial()
    {
        var command = Command();
        await using (var owner = Scope(new CommitFault()))
        {
            var failure = await Assert.ThrowsAsync<AnnouncementDatabaseException>(() => owner.SaveAsync(Subject, null, command));
            Assert.DoesNotContain("private", failure.ToString());
        }
        await using (var verify = Open())
        {
            Assert.Empty(await verify.Announcements.ToListAsync()); Assert.Empty(await verify.AnnouncementOperations.ToListAsync());
            Assert.Empty(await verify.AnnouncementAudits.ToListAsync());
        }
        Assert.Equal("Applied", (await Save(null, command)).Decision);
    }

    [Fact]
    public async Task TenantMismatchAndDirtyOrAmbientOwnersCannotBeUsed()
    {
        await using (var owner = Scope())
            await Assert.ThrowsAsync<ArgumentException>(() => owner.QueryAsync(Subject with { TenantId = Guid.NewGuid() }));
        await using (var database = Open())
        {
            database.AnnouncementOperations.Add(new() { TenantId = _tenant, OperationId = Guid.NewGuid() });
            await using var owner = new AnnouncementScope(database, _authority, _clock);
            await Assert.ThrowsAsync<InvalidOperationException>(() => owner.SaveAsync(Subject, null, Command()));
        }
        using var transaction = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        await using var ambient = Scope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ambient.SaveAsync(Subject, null, Command()));
    }

    [Fact]
    public async Task WithdrawalCommittedDuringFinalRecipientCheckCannotLeakIntoFeed()
    {
        var draft = (await Save(null, Command())).Value!;
        await Act(draft.Id, "publish", new(Guid.NewGuid(), 1, "Publish"));
        _authority.AfterSecondRecipient = async () =>
            Assert.Equal("Applied", (await Act(draft.Id, "withdraw", new(Guid.NewGuid(), 2, "Withdraw while feed checks recipient"))).Decision);
        Assert.Empty((await Feed()).Value!.Rows);
    }

    [Fact]
    public async Task CurrentRecipientLossDuringReadDiscardsTheEntireFeedProjection()
    {
        var draft = (await Save(null, Command())).Value!;
        await Act(draft.Id, "publish", new(Guid.NewGuid(), 1, "Publish"));
        _authority.AfterSecondRecipient = () => { _authority.Recipient = new(false, Guid.Empty, []); return Task.CompletedTask; };
        var result = await Feed();
        Assert.Equal("Forbidden", result.Decision); Assert.Null(result.Value);
    }

    private sealed class ProviderFault() : DbException("private provider connection material");
    private sealed class CommitFault : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData data,
            InterceptionResult result, CancellationToken ct = default) => throw new ProviderFault();
    }
    private NotificationsDbContext Open(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<NotificationsDbContext>().UseMySQL(
        _connection, mysql => mysql.MigrationsHistoryTable("__WesNotificationsMigrations")).AddInterceptors(interceptors).Options, _tenant);
    private AnnouncementScope Scope(params IInterceptor[] interceptors) => new(Open(interceptors), _authority, _clock);
    private SaveAnnouncement Command() => new(Guid.NewGuid(), 0, "Reviewed plain text announcement", "Operations",
        "Literal <script>not executable</script>", [_department], [_actor], [], _clock.UtcNow, null, false);
    private async Task<AnnouncementResult<AnnouncementRow>> Save(Guid? id, SaveAnnouncement command)
    { await using var owner = Scope(); return await owner.SaveAsync(Subject, id, command); }
    private async Task<AnnouncementResult<AnnouncementRow>> Act(Guid id, string kind, AnnouncementAction command)
    { await using var owner = Scope(); return await owner.ActAsync(Subject, id, kind, command); }
    private async Task<AnnouncementResult<AnnouncementRow>> Read(Guid id)
    { await using var owner = Scope(); return await owner.ReadAsync(Subject, id); }
    private async Task<AnnouncementResult<AnnouncementPage<AnnouncementFeedRow>>> Feed(string channel = "Web")
    { await using var owner = Scope(); return await owner.FeedAsync(Subject, channel); }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
    private sealed class Authority : IAnnouncementAuthorization
    {
        public string? DeniedField { get; set; }
        public bool ValidAudience { get; set; } = true;
        public AnnouncementRecipient Recipient { get; set; } = new(false, Guid.Empty, []);
        public Func<Task>? AfterSecondRecipient { get; set; }
        private int _recipientReads;
        public Task<IReadOnlySet<string>> FieldsAsync(AnnouncementSubject subject, string permission, bool management, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(AnnouncementFields.Command.Where(field => field != DeniedField).ToHashSet());
        public Task<bool> ValidAudienceAsync(AnnouncementSubject subject, AnnouncementAudience audience, CancellationToken ct) =>
            Task.FromResult(ValidAudience);
        public async Task<AnnouncementRecipient> RecipientAsync(AnnouncementSubject subject, CancellationToken ct)
        {
            if (++_recipientReads == 2 && AfterSecondRecipient is not null) await AfterSecondRecipient();
            return Recipient;
        }
    }
    private sealed class AfterSave(Action action) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken ct = default)
        { action(); return ValueTask.FromResult(result); }
    }

    public async Task DisposeAsync()
    {
        await using var database = Open();
        foreach (var sql in new[]
        {
            "DELETE FROM ntf_announcement_audits WHERE TenantId = {0}",
            "DELETE FROM ntf_announcement_operations WHERE TenantId = {0}",
            "DELETE FROM ntf_announcement_audience WHERE TenantId = {0}",
            "DELETE FROM ntf_announcements WHERE TenantId = {0}",
            "DELETE FROM ntf_announcement_locks WHERE TenantId = {0}"
        })
            await database.Database.ExecuteSqlRawAsync(sql, _tenant.ToString("D"));
        await DisposePlatformAsync();
    }
}
