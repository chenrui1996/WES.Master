using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wes.Host.Notifications;
using Wes.Notifications;
using Wes.Notifications.Features.Announcements;
using Wes.Platform;
using Wes.Platform.Domain;
using Xunit;

namespace Wes.Modules.Tests;

public sealed partial class NotificationsHttpTests
{
    [Fact]
    public void AnnouncementConfigurationIsIndependentStrictAndDefaultDisabled()
    {
        Assert.False(AnnouncementSettings.Load(new ConfigurationBuilder().Build()).Enabled);
        foreach (var (key, value) in new (string, string?)[]
        { ("Enabled", null), ("Enabled", ""), ("Enabled", "private-value"), ("Enable", "true"), ("Enabled:Nested", "true") })
        {
            var failure = Assert.Throws<InvalidOperationException>(() => AnnouncementSettings.Load(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [$"Wes:Announcements:{key}"] = value }).Build()));
            Assert.DoesNotContain("private-value", failure.ToString());
        }
        Assert.Throws<InvalidOperationException>(() => AnnouncementSettings.Load(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Wes:Announcements:Enabled"] = "true" }).Build()));
    }

    [Fact]
    public async Task AnnouncementsAreAbsentWithoutTheirOwnAssemblySwitch()
    {
        Start();
        using var response = await _client.GetAsync("/api/notifications/announcements/feed");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnnouncementHttpLifecycleHasExactProjectionsAndLiveWithdrawal()
    {
        Start(enabled: false, announcements: true);
        await AnnouncementGrants();
        var body = await AnnouncementBody();
        using var created = await _client.PostAsJsonAsync("/api/notifications/announcements", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal("no-store", created.Headers.CacheControl?.ToString());
        var receipt = await created.Content.ReadFromJsonAsync<JsonElement>();
        var value = receipt.GetProperty("value");
        Assert.Equal(AnnouncementFields.Management.Select(Camel).Order(), value.EnumerateObject().Select(property => property.Name).Order());
        var id = value.GetProperty("id").GetGuid();
        Assert.Equal("Draft", value.GetProperty("state").GetString());
        Assert.False(value.GetProperty("pdaEnabled").GetBoolean());
        Assert.Equal(_clock.GetUtcNow().AddDays(7), value.GetProperty("endsAt").GetDateTimeOffset());
        using var publish = await _client.PostAsJsonAsync($"/api/notifications/announcements/{id:D}/publish",
            new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Publish" });
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        var feed = await AnnouncementFeed();
        var row = Assert.Single(feed.GetProperty("rows").EnumerateArray());
        Assert.Equal(AnnouncementFields.Feed.Select(Camel).Order(), row.EnumerateObject().Select(property => property.Name).Order());
        Assert.Empty((await AnnouncementFeed("Pda")).GetProperty("rows").EnumerateArray());
        using var withdrawn = await _client.PostAsJsonAsync($"/api/notifications/announcements/{id:D}/withdraw",
            new { operationId = Guid.NewGuid(), expectedVersion = 2, reason = "Retain history" });
        Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Assert.Empty((await AnnouncementFeed()).GetProperty("rows").EnumerateArray());
        using var replay = await _client.PostAsJsonAsync("/api/notifications/announcements", body);
        Assert.Equal("Withdrawn", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("state").GetString());
        static string Camel(string field) => char.ToLowerInvariant(field[0]) + field[1..];
    }

    [Theory]
    [InlineData(DataScope.Own)]
    [InlineData(DataScope.Departments)]
    public async Task AnnouncementManagementNeverBorrowsRestrictedScope(DataScope scope)
    {
        Start(announcements: true);
        await AnnouncementGrants(scope);
        using var response = await _client.GetAsync("/api/notifications/announcements");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var write = await _client.PostAsJsonAsync("/api/notifications/announcements", await AnnouncementBody());
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("Content")]
    [InlineData("DepartmentIds")]
    [InlineData("Version")]
    public async Task AnnouncementFullManagementProjectionRequiresEveryCurrentField(string missing)
    {
        Start(announcements: true);
        await AnnouncementGrants(missing: missing);
        using var read = await _client.GetAsync("/api/notifications/announcements");
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        using var create = await _client.PostAsJsonAsync("/api/notifications/announcements", await AnnouncementBody());
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task AnnouncementCurrentDirectoryMembershipNotFrozenAudienceDrivesFeed()
    {
        Start(announcements: true);
        await AnnouncementGrants();
        var body = await AnnouncementBody();
        Guid roleId;
        await using (var platform = Platform()) roleId = (await platform.Roles.SingleAsync(role => role.Code == "announcements")).Id;
        body["userIds"] = Array.Empty<Guid>(); body["roleIds"] = new[] { roleId };
        using var created = await _client.PostAsJsonAsync("/api/notifications/announcements", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("id").GetGuid();
        using var published = await _client.PostAsJsonAsync($"/api/notifications/announcements/{id:D}/publish",
            new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Current role" });
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Single((await AnnouncementFeed()).GetProperty("rows").EnumerateArray());
        await using (var platform = Platform())
        {
            var other = new AccessRole(_tenant, "feed-only", [
                new("notifications.announcements.read", DataScope.Own, [], AnnouncementFields.Feed.ToImmutableHashSet())]);
            platform.Roles.Add(other); platform.Memberships.Add(new(_tenant, _actor, other.Id));
            platform.Memberships.Remove(await platform.Memberships.SingleAsync(member => member.RoleId == roleId));
            await platform.SaveChangesAsync();
        }
        Assert.Empty((await AnnouncementFeed()).GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task AnnouncementDirectoryRejectsForeignMissingDisabledAndEmptyIntersection()
    {
        Start(announcements: true);
        await AnnouncementGrants();
        var valid = await AnnouncementBody();
        foreach (var key in new[] { "departmentIds", "userIds", "roleIds" })
        {
            var invalid = new Dictionary<string, object?>(valid) { [key] = new[] { Guid.NewGuid() } };
            using var response = await _client.PostAsJsonAsync("/api/notifications/announcements", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        await using (var platform = Platform())
        {
            var other = new DirectoryDepartment(_tenant, "empty-announcement", "No recipients");
            platform.Departments.Add(other); await platform.SaveChangesAsync();
            valid["departmentIds"] = new[] { other.Id };
        }
        using var empty = await _client.PostAsJsonAsync("/api/notifications/announcements", valid);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        await using var publicOwner = new PlatformScope(_connection, _tenant, _clock, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        Assert.True((await publicOwner.ReadDirectoryRecipientAsync(new(_tenant, _actor, _session))).Eligible);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("actor")]
    [InlineData("unsafe-time")]
    [InlineData("oversize")]
    [InlineData("key")]
    [InlineData("client")]
    public async Task AnnouncementStrictTransportRejectsAmbiguousBodies(string invalid)
    {
        Start(announcements: true);
        await AnnouncementGrants();
        var body = await AnnouncementBody();
        var json = JsonSerializer.Serialize(body);
        if (invalid == "duplicate") json = json.Insert(1, "\"title\":\"duplicate\",");
        if (invalid is "unknown" or "actor") json = json.Insert(1, invalid == "actor" ? "\"creatorId\":\"untrusted\"," : "\"extra\":true,");
        if (invalid == "unsafe-time") { body["startsAt"] = "2026-11-01T12:00:00"; json = JsonSerializer.Serialize(body); }
        if (invalid == "oversize") json += new string(' ', 32768);
        if (invalid == "key") _client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        if (invalid == "client") _client.DefaultRequestHeaders.Remove("X-WES-Client");
        using var response = await _client.PostAsync("/api/notifications/announcements", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnnouncementCurrentRevocationAndStrictFeedQueryFailClosed()
    {
        Start(announcements: true);
        await AnnouncementGrants();
        foreach (var query in new[] { "?channel=All", "?offset=-1", "?limit=1", "?offset=0&offset=1", "?tenant=other" })
        {
            using var response = await _client.GetAsync("/api/notifications/announcements/feed" + query);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        await RemoveAnnouncementField("notifications.announcements.read", "Content");
        using var denied = await _client.GetAsync("/api/notifications/announcements/feed");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task AnnouncementAuthorityProviderFaultIsExplicit503WithoutPrivateDetails()
    {
        Start(announcements: true);
        var authorization = _client.DefaultRequestHeaders.Authorization;
        await using var server = _factory!.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<IAnnouncementAuthorization>(new AnnouncementFaultAuthority())));
        _client.Dispose();
        _client = server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _client.DefaultRequestHeaders.Authorization = authorization;
        using var response = await _client.GetAsync("/api/notifications/announcements/feed");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private", text); Assert.DoesNotContain("rows", text);
        Assert.Contains("503", text);
    }

    private sealed class AnnouncementProviderFault() : DbException("private authority provider connection");
    private sealed class AnnouncementFaultAuthority : IAnnouncementAuthorization
    {
        public Task<IReadOnlySet<string>> FieldsAsync(AnnouncementSubject subject, string permission, bool management, CancellationToken ct) =>
            throw new AnnouncementProviderFault();
        public Task<bool> ValidAudienceAsync(AnnouncementSubject subject, AnnouncementAudience audience, CancellationToken ct) =>
            throw new AnnouncementProviderFault();
        public Task<AnnouncementRecipient> RecipientAsync(AnnouncementSubject subject, CancellationToken ct) =>
            throw new AnnouncementProviderFault();
    }

    private async Task AnnouncementGrants(DataScope scope = DataScope.All, string? missing = null)
    {
        await using var platform = Platform();
        var department = (await platform.Departments.SingleAsync()).Id;
        var fields = AnnouncementFields.Command.Where(field => field != missing).ToImmutableHashSet();
        var grants = new[] { "create", "revise", "publish", "withdraw", "manage.read" }.Select(action =>
            new PermissionGrant($"notifications.announcements.{action}", scope,
                scope == DataScope.Departments ? ImmutableHashSet.Create(department) : [], fields)).Append(
            new("notifications.announcements.read", DataScope.Own, [], AnnouncementFields.Feed.ToImmutableHashSet()));
        var role = new AccessRole(_tenant, "announcements", grants);
        platform.Roles.Add(role); platform.Memberships.Add(new(_tenant, _actor, role.Id)); await platform.SaveChangesAsync();
    }
    private async Task RemoveAnnouncementField(string permission, string field)
    {
        await using var platform = Platform();
        var role = await platform.Roles.SingleAsync(row => row.Code == "announcements");
        role.Change(role.Version, true, role.Rules.Select(rule => rule.Permission == permission ? rule with { Fields = rule.Fields.Remove(field) } : rule));
        await platform.SaveChangesAsync();
    }
    private async Task<Dictionary<string, object?>> AnnouncementBody()
    {
        await using var platform = Platform();
        return new()
        {
            ["operationId"] = Guid.NewGuid(),
            ["expectedVersion"] = 0,
            ["reason"] = "Explicit reviewed draft",
            ["title"] = "Announcement",
            ["content"] = "Literal <b>announcement</b>",
            ["departmentIds"] = new[] { (await platform.Departments.SingleAsync()).Id },
            ["userIds"] = new[] { _actor },
            ["roleIds"] = Array.Empty<Guid>(),
            ["startsAt"] = _clock.GetUtcNow()
        };
    }
    private async Task<JsonElement> AnnouncementFeed(string channel = "Web")
    {
        await using var owner = new AnnouncementScope(_connection, _tenant,
            _factory!.Services.GetRequiredService<IAnnouncementAuthorization>(), _clock);
        Assert.Equal("Success", (await owner.FeedAsync(new(_tenant, _actor, _session), channel)).Decision);
        using var response = await _client.GetAsync("/api/notifications/announcements/feed?channel=" + channel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
