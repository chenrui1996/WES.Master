using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Wes.Notifications;
using Wes.Notifications.Features.Announcements;
using Wes.Platform;
using Wes.Platform.Domain;
using Wes.Platform.Infrastructure.Persistence;
using Xunit;

namespace Wes.Persistence.Tests;

public sealed partial class AnnouncementTests
{
    private bool _platformReady;
    [Theory]
    [InlineData("create")]
    [InlineData("revise")]
    [InlineData("publish")]
    [InlineData("withdraw")]
    public async Task RealPlatformPostSaveRevocationRollsBackAndDeniesPermanentReplay(string kind)
    {
        var (subject, department, roleId) = await SeedPlatform();
        var authority = new LiveAuthority(_connection, _clock);
        var command = Command() with { DepartmentIds = [department] };
        AnnouncementRow? original = null;
        if (kind != "create")
        {
            await using var owner = new AnnouncementScope(Open(), authority, _clock);
            original = (await owner.SaveAsync(subject, null, command)).Value!;
        }
        if (kind == "withdraw")
        {
            await using var owner = new AnnouncementScope(Open(), authority, _clock);
            original = (await owner.ActAsync(subject, original!.Id, "publish", new(Guid.NewGuid(), 1, "Publish"))).Value!;
        }
        var save = command with { OperationId = Guid.NewGuid(), ExpectedVersion = original?.Version ?? 0 };
        var action = new AnnouncementAction(Guid.NewGuid(), original?.Version ?? 0, "Review current authority");
        async Task<string> Execute(AnnouncementScope owner) => kind is "create" or "revise"
            ? (await owner.SaveAsync(subject, original?.Id, save)).Decision
            : (await owner.ActAsync(subject, original!.Id, kind, action)).Decision;
        async Task Revoke()
        {
            await using var platform = OpenPlatformAnnouncements();
            var role = await platform.Roles.SingleAsync(row => row.Id == roleId);
            role.Change(role.Version, false, role.Rules); await platform.SaveChangesAsync();
        }
        await using (var owner = new AnnouncementScope(Open(new AsyncAfterSave(Revoke)), authority, _clock))
            Assert.Equal("Forbidden", await Execute(owner));
        await using (var owner = new AnnouncementScope(Open(), authority, _clock))
            Assert.Equal("Forbidden", await Execute(owner));
        await using var verify = Open();
        Assert.Equal(kind == "create" ? 0 : kind == "withdraw" ? 2 : 1, await verify.AnnouncementOperations.CountAsync());
        Assert.Equal(kind == "create" ? 0 : kind == "withdraw" ? 2 : 1, await verify.AnnouncementAudits.CountAsync());
        if (original is not null) Assert.Equal(original.Version, (await verify.Announcements.SingleAsync()).Version);
    }

    [Fact]
    public async Task RealDirectoryMultiSelectorsUnionAndDepartmentIntersectionRejectForeignAndDisabledReferences()
    {
        var (subject, department, role) = await SeedPlatform();
        var otherUser = Guid.NewGuid(); Guid otherDepartment; Guid otherRole;
        await using (var platform = OpenPlatformAnnouncements())
        {
            var dept = new DirectoryDepartment(_tenant, "other-announcement", "Other");
            var secondRole = new AccessRole(_tenant, "second-announcement", []);
            platform.Departments.Add(dept); platform.Roles.Add(secondRole);
            platform.DirectoryUsers.Add(new(_tenant, otherUser, "OTHER", "Other", dept.Id));
            platform.Memberships.Add(new(_tenant, otherUser, secondRole.Id));
            await platform.SaveChangesAsync(); otherDepartment = dept.Id; otherRole = secondRole.Id;
        }
        await using var owner = new PlatformScope(_connection, _tenant, _clock, NullLoggerFactory.Instance);
        var context = new Wes.Platform.Features.Tenancy.TenantContext(_tenant, _actor, subject.SessionId);
        Assert.True(await owner.IsDirectoryAudienceValidAsync(context, [department, otherDepartment], [_actor, otherUser], [role, otherRole]));
        Assert.True(await owner.IsDirectoryAudienceValidAsync(context, [department], [], [role, otherRole]));
        Assert.False(await owner.IsDirectoryAudienceValidAsync(context, [otherDepartment], [_actor], [role]));
        Assert.False(await owner.IsDirectoryAudienceValidAsync(context, [department], [otherUser, Guid.NewGuid()], [role]));
        await using (var platform = OpenPlatformAnnouncements())
        {
            var disabled = await platform.Roles.SingleAsync(row => row.Id == otherRole);
            disabled.Change(disabled.Version, false, disabled.Rules); await platform.SaveChangesAsync();
        }
        Assert.False(await owner.IsDirectoryAudienceValidAsync(context, [department], [_actor], [role, otherRole]));
    }

    [Fact]
    public async Task ForeignDirectoryRecordsCannotBecomeTenantAudienceSelectors()
    {
        var (subject, department, role) = await SeedPlatform();
        var foreignTenant = Guid.NewGuid(); var foreignUser = Guid.NewGuid();
        await using var foreign = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseMySQL(
            _connection, mysql => mysql.MigrationsHistoryTable("__WesPlatformMigrations")).Options, foreignTenant);
        DirectoryTestFixture.Add(foreign, foreignUser); await foreign.SaveChangesAsync();
        try
        {
            var foreignDepartment = (await foreign.Departments.SingleAsync()).Id;
            await using var owner = new PlatformScope(_connection, _tenant, _clock, NullLoggerFactory.Instance);
            var context = new Wes.Platform.Features.Tenancy.TenantContext(_tenant, _actor, subject.SessionId);
            Assert.False(await owner.IsDirectoryAudienceValidAsync(context, [foreignDepartment], [_actor], [role]));
            Assert.False(await owner.IsDirectoryAudienceValidAsync(context, [department], [foreignUser], [role]));
        }
        finally { await DirectoryTestFixture.RemoveAsync(foreign); await foreign.SaveChangesAsync(); }
    }

    private async Task<(AnnouncementSubject Subject, Guid Department, Guid Role)> SeedPlatform()
    {
        await using var platform = OpenPlatformAnnouncements();
        await platform.Database.MigrateAsync(); _platformReady = true;
        DirectoryTestFixture.Add(platform, _actor);
        var session = new Session(_tenant, _actor, SessionClient.Web, _clock.UtcNow, new string('A', 64));
        var grants = new[] { "manage.read", "create", "revise", "publish", "withdraw", "read" }.Select(action =>
            new PermissionGrant($"notifications.announcements.{action}", DataScope.All, [], AnnouncementFields.Command.ToImmutableHashSet()));
        var role = new AccessRole(_tenant, "announcement-live", grants);
        platform.Sessions.Add(session); platform.Roles.Add(role); platform.Memberships.Add(new(_tenant, _actor, role.Id));
        await platform.SaveChangesAsync();
        return (new(_tenant, _actor, session.Id), (await platform.Departments.SingleAsync()).Id, role.Id);
    }
    private PlatformDbContext OpenPlatformAnnouncements() => new(new DbContextOptionsBuilder<PlatformDbContext>().UseMySQL(
        _connection, mysql => mysql.MigrationsHistoryTable("__WesPlatformMigrations")).Options, _tenant);
    private async Task DisposePlatformAsync()
    {
        if (!_platformReady) return;
        await using var platform = OpenPlatformAnnouncements();
        platform.Memberships.RemoveRange(await platform.Memberships.ToListAsync());
        platform.Sessions.RemoveRange(await platform.Sessions.ToListAsync()); platform.Roles.RemoveRange(await platform.Roles.ToListAsync());
        await DirectoryTestFixture.RemoveAsync(platform); await platform.SaveChangesAsync();
    }
    private sealed class AsyncAfterSave(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken ct = default)
        { await action(); return result; }
    }
    private sealed class LiveAuthority(string connection, TimeProvider clock) : IAnnouncementAuthorization
    {
        public async Task<IReadOnlySet<string>> FieldsAsync(AnnouncementSubject subject, string permission, bool management, CancellationToken ct)
        {
            await using var owner = new PlatformScope(connection, subject.TenantId, clock, NullLoggerFactory.Instance);
            var context = new Wes.Platform.Features.Tenancy.TenantContext(subject.TenantId, subject.ActorId, subject.SessionId);
            return management ? await owner.VisibleTenantResourceFieldsAsync(context, permission, ct) :
                await owner.VisibleOwnedResourceFieldsAsync(context, permission, subject.TenantId, subject.ActorId, ct);
        }
        public async Task<bool> ValidAudienceAsync(AnnouncementSubject subject, AnnouncementAudience audience, CancellationToken ct)
        {
            await using var owner = new PlatformScope(connection, subject.TenantId, clock, NullLoggerFactory.Instance);
            return await owner.IsDirectoryAudienceValidAsync(new(subject.TenantId, subject.ActorId, subject.SessionId),
                audience.DepartmentIds, audience.UserIds, audience.RoleIds, ct);
        }
        public async Task<AnnouncementRecipient> RecipientAsync(AnnouncementSubject subject, CancellationToken ct)
        {
            await using var owner = new PlatformScope(connection, subject.TenantId, clock, NullLoggerFactory.Instance);
            var recipient = await owner.ReadDirectoryRecipientAsync(new(subject.TenantId, subject.ActorId, subject.SessionId), ct);
            return new(recipient.Eligible, recipient.DepartmentId, recipient.RoleIds);
        }
    }
}
