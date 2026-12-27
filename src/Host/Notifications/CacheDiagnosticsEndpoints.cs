using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wes.Host.Identity;

namespace Wes.Host.Notifications;

/// <summary>Independent read-only diagnostics exposure; never enables a cache or grants runtime control.</summary>
public sealed record CacheDiagnosticsSettings(bool Enabled)
{
    /// <summary>Captures the startup switch and rejects unsupported configuration without reflecting its values.</summary>
    public static CacheDiagnosticsSettings Load(IConfiguration configuration)
    {
        var section = configuration.GetSection("Wes:CacheDiagnostics");
        var children = section.GetChildren().ToArray();
        if (section.Value is not null || children.Any(child =>
                child.Key != "Enabled" || child.GetChildren().Any()))
            throw new InvalidOperationException("Cache diagnostics deployment configuration is invalid.");
        var enabled = false;
        if (children.Length != 0 && !bool.TryParse(children[0].Value, out enabled))
            throw new InvalidOperationException("Cache diagnostics deployment configuration is invalid.");
        if (enabled && (!bool.TryParse(configuration["Wes:Identity:Enabled"], out var identity) || !identity))
            throw new InvalidOperationException("Cache diagnostics requires authenticated identity deployment.");
        return new(enabled);
    }
}

/// <summary>Safe Host capability observation; contains no key, health payload, address or business authority.</summary>
public sealed record CacheDiagnosticRow(string Owner, string Kind, string State, DateTimeOffset ObservedAt);

/// <summary>Bounded, current-authorized observations of explicitly registered cache health checks.</summary>
public static class CacheDiagnosticsEndpoints
{
    private static readonly string[] Fields = ["Owner", "Kind", "State", "ObservedAt"];

    /// <summary>Registers only startup settings; no cache provider or synthetic healthy check is installed.</summary>
    public static IServiceCollection AddWesCacheDiagnostics(this IServiceCollection services)
    {
        services.AddSingleton(provider => CacheDiagnosticsSettings.Load(provider.GetRequiredService<IConfiguration>()));
        return services;
    }

    /// <summary>Maps the independently gated HTTPS no-store query; no mutation endpoints exist.</summary>
    public static void MapWesCacheDiagnostics(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<CacheDiagnosticsSettings>().Enabled) return;
        app.MapGet("/api/notifications/cache", Read).RequireAuthorization();
    }

    private static async Task<IResult> Read(HttpContext http, IdentityDatabase database, HealthCheckService health,
        TimeProvider clock, ILogger<CacheDiagnosticRow> logger, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps || http.Request.Query.Count != 0) return Results.BadRequest();
        if (!await Authorized()) return Results.Forbid();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        HealthReport report;
        try
        {
            report = await health.CheckHealthAsync(check => check.Name is "Wes.Cache" or "Wes.HotStore", timeout.Token)
                .WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Cache capability diagnostics timed out; no observation was returned.");
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Cache capability diagnostics timed out.");
        }
        ct.ThrowIfCancellationRequested();
        if (!await Authorized()) return Results.Forbid();
        var observedAt = clock.GetUtcNow();
        var rows = new[] { Row("Cache"), Row("HotStore") };
        return Results.Ok(new { Rows = rows });

        async Task<bool> Authorized()
        {
            var subject = IdentityRuntime.Subject(http.User);
            await using var owner = database.Open(subject.TenantId);
            var fields = await owner.VisibleTenantResourceFieldsAsync(subject, "notifications.cache.read", ct);
            var exact = fields.ToHashSet(StringComparer.Ordinal);
            return Fields.All(exact.Contains);
        }
        CacheDiagnosticRow Row(string kind)
        {
            var state = !report.Entries.TryGetValue($"Wes.{kind}", out var result) ? "Disabled"
                : result.Status == HealthStatus.Healthy ? "Available" : "Unavailable";
            if (state == "Unavailable")
                logger.LogWarning("Cache capability {Kind} is unavailable.", kind);
            return new("Host", kind, state, observedAt);
        }
    }
}
