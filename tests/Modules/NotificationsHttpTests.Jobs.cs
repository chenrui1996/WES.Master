using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Wes.Host.Notifications;
using Wes.Notifications.Features.Jobs;
using Wes.Platform.Domain;
using Xunit;

namespace Wes.Modules.Tests;

public sealed partial class NotificationsHttpTests
{
    [Fact]
    public async Task JobsConcurrentHttpCancelIsFeasibleAndDoesNotPretendTheHandlerStopped()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(jobs: true, jobRegistry: registry => registry.Register("http.cancel",
            (_, _) => { started.TrySetResult(); return stop.Task; }));
        await JobGrants();
        using var created = await _client.PostAsJsonAsync("/api/notifications/jobs",
            new { operationId = Guid.NewGuid(), expectedVersion = 0, reason = "Create", key = "http.cancel", enabled = true });
        var job = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("id").GetGuid();
        using var queued = await _client.PostAsJsonAsync($"/api/notifications/jobs/{job}/trigger",
            new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Queue" });
        var id = (await queued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("id").GetGuid();
        var processing = _client.PostAsJsonAsync($"/api/notifications/jobs/executions/{id}/process",
            new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Process" });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using var cancel = await _client.PostAsJsonAsync($"/api/notifications/jobs/executions/{id}/cancel",
                new { operationId = Guid.NewGuid(), expectedVersion = 2, reason = "Concurrent cancellation request" });
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            var request = (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value");
            Assert.Equal("CancelRequested", request.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, request.GetProperty("finishedAt").ValueKind);
            Assert.False(processing.IsCompleted);
            stop.SetResult(123);
            using var response = await processing.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Cancelled", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("state").GetString());
        }
        finally { stop.TrySetResult(0); using var response = await processing.WaitAsync(TimeSpan.FromSeconds(20)); }
    }
    [Fact]
    public async Task JobsLiveReadFieldRevocationDeniesCurrentProjectionAndOriginalReplay()
    {
        Start(jobs: true, diagnostic: true);
        await JobGrants();
        var body = JobBody();
        using var first = await _client.PostAsJsonAsync("/api/notifications/jobs", body);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await using (var platform = Platform())
        {
            var role = await platform.Roles.SingleAsync(row => row.Code == "jobs");
            role.Change(role.Version, true, role.Rules.Select(rule => rule.Permission == "notifications.jobs.read"
                ? rule with { Fields = rule.Fields.Remove("ResultCount") } : rule));
            await platform.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/notifications/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/notifications/jobs", body)).StatusCode);
    }
    [Fact]
    public void JobsConfigurationIsStrictIndependentAndDefaultDisabled()
    {
        Assert.Equal(new(false, false), JobSettings.Load(new ConfigurationBuilder().Build()));
        foreach (var (key, value) in new[] { ("Enabled", ""), ("Enabled", "private-value"), ("Enable", "true"), ("Enabled:Nested", "true") })
        {
            var error = Assert.Throws<InvalidOperationException>(() => JobSettings.Load(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [$"Wes:Jobs:{key}"] = value }).Build()));
            Assert.DoesNotContain("private-value", error.ToString());
        }
    }
    [Fact]
    public async Task JobsAreAbsentUnlessIndependentlyEnabledAndEmptyRegistryIsUnavailable()
    {
        Start();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/notifications/jobs")).StatusCode);
    }
    [Fact]
    public async Task JobsEmptyRegistryNeverExecutesSuccessfulNoOp()
    {
        Start(jobs: true);
        await JobGrants();
        Assert.Empty((await _client.GetFromJsonAsync<string[]>("/api/notifications/jobs/registered"))!);
        using var response = await _client.PostAsJsonAsync("/api/notifications/jobs", JobBody());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }
    [Fact]
    public async Task JobHttpActualOwnerCountsEnqueueProcessAndOriginalReplay()
    {
        Start(jobs: true, diagnostic: true);
        await JobGrants();
        var body = JobBody();
        using var created = await _client.PostAsJsonAsync("/api/notifications/jobs", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var definition = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value");
        Assert.Equal(new[] { "enabled", "id", "key", "version" }, definition.EnumerateObject().Select(row => row.Name).Order());
        var job = definition.GetProperty("id").GetGuid();
        var trigger = new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Current session enqueue" };
        using var queued = await _client.PostAsJsonAsync($"/api/notifications/jobs/{job}/trigger", trigger);
        Assert.Equal(HttpStatusCode.OK, queued.StatusCode);
        var run = (await queued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value");
        Assert.Equal("Queued", run.GetProperty("state").GetString());
        var id = run.GetProperty("id").GetGuid();
        var process = new { operationId = Guid.NewGuid(), expectedVersion = 1, reason = "Explicit processing" };
        using var completed = await _client.PostAsJsonAsync($"/api/notifications/jobs/executions/{id}/process", process);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var value = (await completed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value");
        Assert.Equal("Completed", value.GetProperty("state").GetString());
        Assert.Equal(0, value.GetProperty("resultCount").GetInt64());
        Assert.Equal(_actor, value.GetProperty("actorId").GetGuid());
        using var replay = await _client.PostAsJsonAsync($"/api/notifications/jobs/{job}/trigger", trigger);
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetProperty("id").GetGuid());
        using var processReplay = await _client.PostAsJsonAsync($"/api/notifications/jobs/executions/{id}/process", process);
        Assert.Equal("Replayed", (await processReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decision").GetString());
    }
    [Theory]
    [InlineData("Id")]
    [InlineData("ResultCount")]
    [InlineData("OperationId")]
    [InlineData("ExpectedVersion")]
    [InlineData("Reason")]
    public async Task JobsRequiresCompleteCurrentAllFields(string missing)
    {
        Start(jobs: true, diagnostic: true);
        await JobGrants(missing: missing);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/notifications/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/notifications/jobs", JobBody())).StatusCode);
    }
    [Theory]
    [InlineData(DataScope.Own)]
    [InlineData(DataScope.Departments)]
    public async Task JobsNeverBorrowsRestrictedScope(DataScope scope)
    {
        Start(jobs: true, diagnostic: true);
        await JobGrants(scope);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/notifications/jobs")).StatusCode);
    }
    [Theory]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("case")]
    [InlineData("null")]
    [InlineData("oversize")]
    [InlineData("uuid")]
    [InlineData("content")]
    public async Task JobsStrictJsonRejectsUntrustedShapes(string kind)
    {
        Start(jobs: true, diagnostic: true);
        await JobGrants();
        var json = JsonSerializer.Serialize(JobBody());
        json = kind switch
        {
            "unknown" => json.Insert(1, "\"tenantId\":\"untrusted\","),
            "duplicate" => json.Insert(1, "\"reason\":\"Shadow\","),
            "missing" => "{}",
            "case" => json.Replace("\"key\"", "\"Key\"", StringComparison.Ordinal),
            "null" => "null",
            "oversize" => json + new string(' ', 8192),
            "uuid" => json.Replace("-", "", StringComparison.Ordinal),
            _ => json
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notifications/jobs")
        { Content = new StringContent(json, Encoding.UTF8, kind == "content" ? "text/plain" : "application/json") };
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
    private static object JobBody() => new { operationId = Guid.NewGuid(), expectedVersion = 0, reason = "Create", key = "notifications.counts", enabled = true };
    private async Task JobGrants(DataScope scope = DataScope.All, string? missing = null)
    {
        await using var platform = Platform();
        var fields = JobFields.All.Where(field => field != missing).ToImmutableHashSet();
        var grants = new[] { "read", "create", "revise", "trigger", "process", "cancel", "observe" }
            .Select(action => new PermissionGrant($"notifications.jobs.{action}", scope, [], fields));
        var role = new AccessRole(_tenant, "jobs", grants);
        platform.Roles.Add(role); platform.Memberships.Add(new(_tenant, _actor, role.Id)); await platform.SaveChangesAsync();
    }
}
