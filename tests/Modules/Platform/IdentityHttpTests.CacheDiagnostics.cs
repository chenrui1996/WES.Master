using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Wes.Host.Notifications;
using Wes.Host.Runtime;
using Wes.Platform.Domain;
using Xunit;

namespace Wes.Modules.Tests.Platform;

public sealed partial class IdentityHttpTests
{
    private static readonly string[] CacheReadFields = ["Owner", "Kind", "State", "ObservedAt"];

    [Fact]
    public void CacheDiagnosticsSettingsRejectMalformedOrUnsupportedValuesWithoutEcho()
    {
        Assert.False(CacheDiagnosticsSettings.Load(new ConfigurationBuilder().Build()).Enabled);
        foreach (var key in new[] { "Enabled", "Enabld", "Enabled:Nested", "Endpoint" })
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Wes:CacheDiagnostics:{key}"] = "private-value",
                ["Wes:Identity:Enabled"] = "true"
            }).Build();
            var failure = Assert.Throws<InvalidOperationException>(() => CacheDiagnosticsSettings.Load(configuration));
            Assert.DoesNotContain("private-value", failure.ToString());
        }
        Assert.Throws<InvalidOperationException>(() => CacheDiagnosticsSettings.Load(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Wes:CacheDiagnostics:Enabled"] = "true" }).Build()));
        foreach (var value in new string?[] { null, "" })
            Assert.Throws<InvalidOperationException>(() => CacheDiagnosticsSettings.Load(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Wes:CacheDiagnostics:Enabled"] = value }).Build()));
    }

    [Fact]
    public async Task CacheDiagnosticsAreAbsentUnlessExplicitlyAssembled()
    {
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CacheDiagnosticsReportActualDisabledCapabilitiesWithoutFabricatedHealth()
    {
        await using var server = CacheHost();
        await CacheSignInAsync(server);
        await GrantCacheAsync();
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "rows" }, body.EnumerateObject().Select(property => property.Name));
        var rows = body.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Cache", "HotStore" }, rows.Select(row => row.GetProperty("kind").GetString()));
        Assert.All(rows, row =>
        {
            Assert.Equal(new[] { "owner", "kind", "state", "observedAt" }, row.EnumerateObject().Select(property => property.Name));
            Assert.Equal("Host", row.GetProperty("owner").GetString());
            Assert.Equal("Disabled", row.GetProperty("state").GetString());
            Assert.Equal(_clock.GetUtcNow(), row.GetProperty("observedAt").GetDateTimeOffset());
        });
        using var write = await _client.PostAsJsonAsync("/api/notifications/cache", new { key = "reservation" });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
        using var arbitrary = await _client.GetAsync("/api/notifications/cache?check=Other");
        Assert.Equal(HttpStatusCode.BadRequest, arbitrary.StatusCode);
    }

    [Theory]
    [InlineData(HealthStatus.Healthy, "Available")]
    [InlineData(HealthStatus.Degraded, "Unavailable")]
    [InlineData(HealthStatus.Unhealthy, "Unavailable")]
    public async Task CacheDiagnosticsUseOnlyAllowlistedActualChecksAndNeverExposeTheirPayload(HealthStatus status, string expected)
    {
        var calls = 0;
        await using var server = CacheHost(services => services.AddHealthChecks()
            .AddCheck("Wes.Cache", () =>
            {
                calls++;
                return new HealthCheckResult(status, "private provider address", data: new Dictionary<string, object> { ["key"] = "private-key" });
            })
            .AddCheck("Other", () => throw new InvalidOperationException("Unrelated check must not run.")));
        await CacheSignInAsync(server);
        await GrantCacheAsync();
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(text);
        var rows = document.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(expected, rows[0].GetProperty("state").GetString());
        Assert.Equal("Disabled", rows[1].GetProperty("state").GetString());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("Kind")]
    [InlineData("State")]
    [InlineData("ObservedAt")]
    public async Task CacheDiagnosticsRequireEveryCurrentIndependentAllFieldBeforeProbing(string missing)
    {
        var calls = 0;
        await using var server = CacheHost(services => services.AddHealthChecks().AddCheck("Wes.Cache",
            () => { calls++; return HealthCheckResult.Healthy(); }));
        await CacheSignInAsync(server);
        await GrantCacheAsync(fields: CacheReadFields.Where(field => field != missing).ToArray());
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(DataScope.Own)]
    [InlineData(DataScope.Departments)]
    public async Task CacheDiagnosticsDoNotTurnRestrictedScopeIntoDeploymentAuthority(DataScope scope)
    {
        await using var server = CacheHost();
        await CacheSignInAsync(server);
        await GrantCacheAsync(scope);
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CacheDiagnosticsRecheckAuthorityAfterProbeAndRejectUnrelatedPermissions()
    {
        await using var server = CacheHost(services => services.AddHealthChecks().AddAsyncCheck("Wes.HotStore", async ct =>
        {
            await using var owner = Open();
            var role = await owner.Roles.SingleAsync(item => item.Code == "CACHE-READ", ct);
            role.Change(role.Version, false, role.Rules);
            await owner.SaveChangesAsync(ct);
            return HealthCheckResult.Healthy();
        }));
        await CacheSignInAsync(server);
        await GrantPlatformAsync();
        using (var unrelated = await _client.GetAsync("/api/notifications/cache"))
            Assert.Equal(HttpStatusCode.Forbidden, unrelated.StatusCode);
        await GrantCacheAsync();
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("Available", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CacheDiagnosticsRequireHttpsAuthenticatedCurrentSession()
    {
        await using var server = CacheHost();
        _client.Dispose();
        _client = server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _client.DefaultRequestHeaders.Add("X-WES-Client", "ops-web");
        using (var anonymous = await _client.GetAsync("/api/notifications/cache"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal("no-store", anonymous.Headers.CacheControl?.ToString());
        }
        await SignInAsync();
        await GrantCacheAsync();
        using (var insecure = await _client.GetAsync("http://localhost/api/notifications/cache"))
            Assert.Equal(HttpStatusCode.BadRequest, insecure.StatusCode);
        using var logout = await _client.PostAsync("/api/identity/logout", null);
        using var revoked = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task CacheDiagnosticsTimeoutFailsExplicitlyInsteadOfClaimingDisabledOrAvailable()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = CacheHost(services => services.AddHealthChecks().AddAsyncCheck("Wes.Cache", async ct =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { cancelled.TrySetResult(); }
            return HealthCheckResult.Healthy();
        }));
        await CacheSignInAsync(server);
        await GrantCacheAsync();
        var elapsed = Stopwatch.StartNew();
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(10));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("rows", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CacheDiagnosticsPropagateRequestCancellationToTheRunningProbe()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = CacheHost(services => services.AddHealthChecks().AddAsyncCheck("Wes.Cache", async ct =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { stopped.TrySetResult(); }
            return HealthCheckResult.Healthy();
        }));
        await CacheSignInAsync(server);
        await GrantCacheAsync();
        using var cancellation = new CancellationTokenSource();
        var response = _client.GetAsync("/api/notifications/cache", cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var result = await response; });
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CacheDiagnosticsSuppressProviderExceptionsAndReturnExplicitUnavailableState()
    {
        await using var server = CacheHost(services => services.AddHealthChecks().AddCheck("Wes.Cache",
            () => throw new InvalidOperationException("private-provider-details")));
        await CacheSignInAsync(server);
        await GrantCacheAsync();
        using var response = await _client.GetAsync("/api/notifications/cache");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private", text, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(text);
        Assert.Equal("Unavailable", document.RootElement.GetProperty("rows")[0].GetProperty("state").GetString());
    }

    [Fact]
    public async Task CacheDiagnosticsRealBrowserUsesHttpsCurrentAuthorityAndReadOnlyResponsivePage()
    {
        await GrantCacheAsync();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "WES.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root.FullName, "clients", "ops-web");
        Assert.True(File.Exists(Path.Combine(web, "dist", "index.html")), "Build the reviewed client before browser validation.");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), password: null);
        await using var server = CacheHost(services => services.AddHealthChecks().AddCheck("Wes.HotStore",
            () => HealthCheckResult.Unhealthy("private-provider-details")), Path.Combine(web, "dist"));
        server.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate)));
        server.StartServer();
        var address = Assert.Single(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var handler = new HttpClientHandler
        { ServerCertificateCustomValidationCallback = (_, actual, _, _) => actual?.Thumbprint == certificate.Thumbprint };
        using var probe = new HttpClient(handler);
        using var ready = await probe.GetAsync(address + "/health/live");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = web,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add(Path.Combine(web, "node_modules", "@playwright", "test", "cli.js"));
        start.ArgumentList.Add("test"); start.ArgumentList.Add("cache.spec.ts"); start.ArgumentList.Add("--config=playwright.config.ts");
        start.Environment["WES_E2E_URL"] = address; start.Environment["WES_E2E_TENANT"] = _tenant.ToString("D");
        start.Environment["WES_E2E_CACHE_FIXTURE"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        Assert.True(process.ExitCode == 0, await output + Environment.NewLine + await errors);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CacheHost(Action<IServiceCollection>? checks = null,
        string? webRoot = null) =>
        new Factory(_connection, _corpus, _clock, webRoot).WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Wes:CacheDiagnostics:Enabled"] = "true",
                    ["Features:Modules:Platform"] = "true"
                }));
            builder.ConfigureServices(services =>
            {
                checks?.Invoke(services);
                services.RemoveAll<FeatureSwitches>();
                services.RemoveAll<IOptions<FeatureSwitches>>();
                services.AddSingleton(provider => FeatureSwitchConfiguration.Load(provider.GetRequiredService<IConfiguration>()));
                services.AddSingleton(provider => Options.Create(provider.GetRequiredService<FeatureSwitches>()));
            });
        });

    private async Task CacheSignInAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> server)
    {
        _client.Dispose();
        _client = server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        _client.DefaultRequestHeaders.Add("X-WES-Client", "ops-web");
        await SignInAsync();
    }

    private async Task GrantCacheAsync(DataScope scope = DataScope.All, string[]? fields = null)
    {
        await using var platform = Open();
        var role = new AccessRole(_tenant, "CACHE-READ",
            [new("notifications.cache.read", scope, scope == DataScope.Departments ? ImmutableHashSet.Create(Guid.NewGuid()) : [],
                (fields ?? CacheReadFields).ToImmutableHashSet(StringComparer.Ordinal))]);
        platform.Roles.Add(role);
        platform.Memberships.Add(new(_tenant, _user, role.Id));
        await platform.SaveChangesAsync();
    }
}
