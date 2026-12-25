using System.Net.Http.Headers;
using System.Text.Json;
using Wes.Host.Identity;
using Wes.Notifications;
using Wes.Notifications.Features.Jobs;

namespace Wes.Host.Notifications;

/// <summary>Independent manual Jobs deployment; no Quartz, workers or implicit grants.</summary>
public sealed record JobSettings(bool Enabled, bool NotificationsDiagnosticEnabled)
{
    /// <summary>Strict default-false settings without reflecting unrecognized values.</summary>
    public static JobSettings Load(IConfiguration configuration)
    {
        var section = configuration.GetSection("Wes:Jobs");
        var children = section.GetChildren().ToArray();
        if (section.Value is not null || children.Any(child => child.Key is not ("Enabled" or "NotificationsDiagnosticEnabled") ||
                child.GetChildren().Any() || !bool.TryParse(child.Value, out _)))
            throw new InvalidOperationException("Jobs deployment configuration is invalid.");
        var enabled = bool.TryParse(section["Enabled"], out var flag) && flag;
        var diagnostic = bool.TryParse(section["NotificationsDiagnosticEnabled"], out flag) && flag;
        if (diagnostic && !enabled || enabled && (!bool.TryParse(configuration["Wes:Identity:Enabled"], out flag) || !flag))
            throw new InvalidOperationException("Jobs requires explicit authenticated deployment.");
        return new(enabled, diagnostic);
    }
}
/// <summary>Thin current-authorized HTTPS manual adapter, with explicit bounded processing and no-store.</summary>
public static class JobEndpoints
{
    /// <summary>Explicit registration only; the optional diagnostic computes real owner-local counts.</summary>
    public static IServiceCollection AddWesJobs(this IServiceCollection services)
    {
        services.AddSingleton(provider => JobSettings.Load(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<IJobAuthorization, PlatformJobAuthority>();
        services.AddSingleton(provider =>
        {
            var registry = new JobRegistry();
            if (provider.GetRequiredService<JobSettings>().NotificationsDiagnosticEnabled)
                registry.Register("notifications.counts", async (subject, ct) =>
                { await using var owner = Open(provider, subject.TenantId, registry); return await owner.CountNotificationsAsync(subject, ct); });
            return registry;
        });
        services.AddSingleton<JobRuntime>();
        return services;
    }
    private sealed class JobRuntime(IServiceProvider provider)
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, JobRunner> _tenants = new();
        public JobRunner For(Guid tenant) => _tenants.GetOrAdd(tenant, id =>
            new(() => Open(provider, id, provider.GetRequiredService<JobRegistry>()),
                provider.GetRequiredService<JobRegistry>(), provider.GetRequiredService<TimeProvider>()));
    }
    private static JobScope Open(IServiceProvider provider, Guid tenant, JobRegistry registry) =>
        new(provider.GetRequiredService<IdentitySettings>().ConnectionString, tenant,
            provider.GetRequiredService<IJobAuthorization>(), registry, provider.GetRequiredService<TimeProvider>());
    /// <summary>No endpoints without the independent switch; no read-triggered processing.</summary>
    public static void MapWesJobs(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<JobSettings>().Enabled) return;
        var group = app.MapGroup("/api/notifications/jobs").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        { invocation.HttpContext.Response.Headers.CacheControl = "no-store"; return invocation.HttpContext.Request.IsHttps ? await next(invocation) : Results.BadRequest(); });
        group.MapGet("", (int? offset, int? limit, HttpContext http, CancellationToken ct) =>
            Query(http, ["offset", "limit"]) ? Run(http, owner => owner.QueryAsync(Subject(http), offset ?? 0, limit ?? 25, ct)) :
                Task.FromResult<IResult>(Results.BadRequest()));
        group.MapGet("/registered", (HttpContext http, CancellationToken ct) => Query(http, []) ?
            Run(http, owner => owner.RegisteredAsync(Subject(http), ct)) : Task.FromResult<IResult>(Results.BadRequest()));
        group.MapGet("/{id:guid}/executions", (Guid id, int? offset, int? limit, HttpContext http, CancellationToken ct) =>
            Query(http, ["offset", "limit"]) ? Run(http, owner => owner.HistoryAsync(Subject(http), id, offset ?? 0, limit ?? 25, ct)) :
                Task.FromResult<IResult>(Results.BadRequest()));
        group.MapPost("", (HttpContext http, CancellationToken ct) => Save(null, http, ct));
        group.MapPut("/{id:guid}", (Guid id, HttpContext http, CancellationToken ct) => Save(id, http, ct));
        group.MapPost("/{id:guid}/trigger", (Guid id, HttpContext http, CancellationToken ct) => Act(id, "trigger", http, ct));
        foreach (var kind in new[] { "process", "cancel", "observe" })
            group.MapPost($"/executions/{{id:guid}}/{kind}", (Guid id, HttpContext http, CancellationToken ct) => Act(id, kind, http, ct));
    }
    private static JobSubject Subject(HttpContext http)
    { var current = IdentityRuntime.Subject(http.User); return new(current.TenantId, current.ActorId, current.SessionId); }
    private static async Task<IResult> Save(Guid? id, HttpContext http, CancellationToken ct)
    {
        var command = await Body<SaveJob>(http, ["operationId", "expectedVersion", "reason", "key", "enabled"], ct);
        if (command is null || !Headers(http, command.OperationId)) return Results.BadRequest();
        return await Run(http, owner => owner.SaveAsync(Subject(http), id, command, ct), true);
    }
    private static async Task<IResult> Act(Guid id, string kind, HttpContext http, CancellationToken ct)
    {
        var command = await Body<JobAction>(http, ["operationId", "expectedVersion", "reason"], ct);
        if (command is null || !Headers(http, command.OperationId)) return Results.BadRequest();
        var subject = Subject(http);
        var runtime = http.RequestServices.GetRequiredService<JobRuntime>().For(subject.TenantId);
        return await Run(http, async owner =>
        {
            if (kind == "trigger") return await owner.TriggerAsync(subject, id, command, ct);
            if (kind == "process") return await runtime.ProcessAsync(subject, id, command, TimeSpan.FromSeconds(5), ct);
            if (kind == "observe") return await runtime.ObserveAsync(subject, id, command, ct);
            var result = await owner.CancelAsync(subject, id, command, ct);
            if (result.Decision is "Applied" or "Replayed") runtime.SignalCancellation(subject.TenantId, id);
            return result;
        }, true);
    }
    private static bool Query(HttpContext http, string[] allowed) =>
        http.Request.Query.All(pair => allowed.Contains(pair.Key, StringComparer.Ordinal) && pair.Value.Count == 1);
    private static bool Headers(HttpContext http, Guid operation) => Query(http, []) && operation != Guid.Empty &&
        http.Request.Headers["X-WES-Client"] is ["ops-web"] &&
        (http.Request.Headers["Idempotency-Key"].Count == 0 || http.Request.Headers["Idempotency-Key"] is [var key] &&
            Guid.TryParseExact(key, "D", out var id) && id == operation);
    private static async Task<T?> Body<T>(HttpContext http, string[] fields, CancellationToken ct) where T : class
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var content) ||
            !string.Equals(content.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            content.CharSet is not null && !string.Equals(content.CharSet, "utf-8", StringComparison.OrdinalIgnoreCase)) return null;
        using var buffer = new MemoryStream();
        var bytes = new byte[2048];
        while (true)
        {
            var read = await http.Request.Body.ReadAsync(bytes, ct);
            if (read == 0) break;
            if (buffer.Length + read > 8192) return null;
            await buffer.WriteAsync(bytes.AsMemory(0, read), ct);
        }
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
            if (names.Length != fields.Length || names.Distinct(StringComparer.Ordinal).Count() != fields.Length ||
                !fields.All(field => names.Contains(field, StringComparer.Ordinal))) return null;
            var operation = document.RootElement.GetProperty("operationId");
            if (operation.ValueKind != JsonValueKind.String || !Guid.TryParseExact(operation.GetString(), "D", out _)) return null;
            return document.RootElement.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = false });
        }
        catch (JsonException) { return null; }
    }
    private static async Task<IResult> Run<T>(HttpContext http, Func<JobScope, Task<JobResult<T>>> action, bool mutation = false)
    {
        try
        {
            await using var owner = Open(http.RequestServices, Subject(http).TenantId, http.RequestServices.GetRequiredService<JobRegistry>());
            var result = await action(owner);
            return result.Decision switch
            {
                "Success" => Results.Ok(result.Value),
                "Applied" or "Replayed" when mutation => Results.Ok(new { result.Decision, result.Value }),
                "Invalid" => Results.BadRequest(),
                "Forbidden" => Results.Forbid(),
                "NotFound" => Results.NotFound(),
                "StateConflict" or "VersionConflict" or "IdempotencyConflict" => Results.Conflict(),
                "Unavailable" => Results.Problem(statusCode: 503, title: "Registered job is unavailable."),
                _ => throw new InvalidOperationException("Unknown Jobs decision.")
            };
        }
        catch (JobDatabaseException) { return Results.Problem(statusCode: 503, title: "Jobs persistence is unavailable."); }
    }
    private sealed class PlatformJobAuthority(IdentityDatabase database) : IJobAuthorization
    {
        public async Task<IReadOnlySet<string>> FieldsAsync(JobSubject subject, string permission, CancellationToken ct)
        {
            await using var owner = database.Open(subject.TenantId);
            return await owner.VisibleTenantResourceFieldsAsync(new(subject.TenantId, subject.ActorId, subject.SessionId), permission, ct);
        }
    }
}
