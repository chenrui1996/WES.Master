using System.Net.Http.Headers;
using System.Text.Json;
using Wes.Host.Identity;
using Wes.Notifications;
using Wes.Notifications.Features.Announcements;

namespace Wes.Host.Notifications;

/// <summary>Independent default-disabled announcement software assembly; no migration, push or automatic grants.</summary>
public sealed record AnnouncementSettings(bool Enabled)
{
    /// <summary>Strict deployment configuration, never reflecting connection or unrecognized values.</summary>
    public static AnnouncementSettings Load(IConfiguration configuration)
    {
        var section = configuration.GetSection("Wes:Announcements");
        var children = section.GetChildren().ToArray();
        if (section.Value is not null || children.Any(child => child.Key != "Enabled" || child.GetChildren().Any()))
            throw new InvalidOperationException("Announcements deployment configuration is invalid.");
        var enabled = false;
        if (children.Length != 0 && !bool.TryParse(children[0].Value, out enabled))
            throw new InvalidOperationException("Announcements deployment configuration is invalid.");
        if (enabled && (!bool.TryParse(configuration["Wes:Identity:Enabled"], out var identity) || !identity))
            throw new InvalidOperationException("Announcements requires authenticated identity deployment.");
        return new(enabled);
    }
}

/// <summary>Strict HTTPS adapter and public directory authority; no cross-owner database or entity access.</summary>
public static class AnnouncementEndpoints
{
    /// <summary>Registers settings and request-local authority; leaves alarms/cache deployment independent.</summary>
    public static IServiceCollection AddWesAnnouncements(this IServiceCollection services)
    {
        services.AddSingleton(provider => AnnouncementSettings.Load(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<IAnnouncementAuthorization, PlatformAnnouncementAuthority>();
        return services;
    }
    /// <summary>Maps authenticated no-store endpoints only after explicit deployment assembly.</summary>
    public static void MapWesAnnouncements(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<AnnouncementSettings>().Enabled) return;
        var group = app.MapGroup("/api/notifications/announcements").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            return http.Request.IsHttps ? await next(invocation) : Results.BadRequest();
        });
        group.MapGet("", (int? offset, int? limit, HttpContext http, CancellationToken ct) =>
            Query(http, ["offset", "limit"]) ? Run(http, owner => owner.QueryAsync(Subject(http), offset ?? 0, limit ?? 25, ct)) :
                Task.FromResult<IResult>(Results.BadRequest()));
        group.MapGet("/{id:guid}", (Guid id, HttpContext http, CancellationToken ct) =>
            Query(http, []) ? Run(http, owner => owner.ReadAsync(Subject(http), id, ct)) : Task.FromResult<IResult>(Results.BadRequest()));
        group.MapGet("/feed", (string? channel, int? offset, int? limit, HttpContext http, CancellationToken ct) =>
            Query(http, ["channel", "offset", "limit"]) ? Run(http, owner =>
                owner.FeedAsync(Subject(http), channel ?? "Web", offset ?? 0, limit ?? 25, ct)) : Task.FromResult<IResult>(Results.BadRequest()));
        group.MapPost("", (HttpContext http, CancellationToken ct) => Save(null, http, ct));
        group.MapPut("/{id:guid}", (Guid id, HttpContext http, CancellationToken ct) => Save(id, http, ct));
        group.MapPost("/{id:guid}/publish", (Guid id, HttpContext http, CancellationToken ct) => Act(id, "publish", http, ct));
        group.MapPost("/{id:guid}/withdraw", (Guid id, HttpContext http, CancellationToken ct) => Act(id, "withdraw", http, ct));
    }
    private static async Task<IResult> Save(Guid? id, HttpContext http, CancellationToken ct)
    {
        var command = await Body<SaveAnnouncement>(http,
            ["operationId", "expectedVersion", "reason", "title", "content", "departmentIds", "userIds", "roleIds", "startsAt"],
            ["endsAt", "pdaEnabled"], ct);
        if (command is null || !Matches(http, command.OperationId)) return Results.BadRequest();
        return await Run(http, owner => owner.SaveAsync(Subject(http), id, command, ct), true);
    }
    private static async Task<IResult> Act(Guid id, string kind, HttpContext http, CancellationToken ct)
    {
        var command = await Body<AnnouncementAction>(http, ["operationId", "expectedVersion", "reason"], [], ct);
        if (command is null || !Matches(http, command.OperationId)) return Results.BadRequest();
        return await Run(http, owner => owner.ActAsync(Subject(http), id, kind, command, ct), true);
    }
    private static AnnouncementSubject Subject(HttpContext http)
    {
        var subject = IdentityRuntime.Subject(http.User);
        return new(subject.TenantId, subject.ActorId, subject.SessionId);
    }
    private static bool Query(HttpContext http, string[] allowed) =>
        http.Request.Query.All(pair => allowed.Contains(pair.Key, StringComparer.Ordinal) && pair.Value.Count == 1);
    private static bool Matches(HttpContext http, Guid operation)
    {
        if (!Query(http, []) || operation == Guid.Empty || http.Request.Headers["X-WES-Client"] is not (["ops-web"] or ["pda"])) return false;
        var key = http.Request.Headers["Idempotency-Key"];
        return key.Count == 0 || key.Count == 1 && Guid.TryParseExact(key[0], "D", out var id) && id == operation;
    }
    private static async Task<T?> Body<T>(HttpContext http, string[] required, string[] optional, CancellationToken ct) where T : class
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var content) ||
            !string.Equals(content.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            content.CharSet is not null && !string.Equals(content.CharSet, "utf-8", StringComparison.OrdinalIgnoreCase) ||
            http.Request.ContentLength > 32768) return null;
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        while (true)
        {
            var read = await http.Request.Body.ReadAsync(bytes, ct);
            if (read == 0) break;
            if (buffer.Length + read > 32768) return null;
            await buffer.WriteAsync(bytes.AsMemory(0, read), ct);
        }
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var names = root.EnumerateObject().Select(property => property.Name).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                required.Any(name => !names.Contains(name, StringComparer.Ordinal)) ||
                names.Any(name => !required.Contains(name, StringComparer.Ordinal) && !optional.Contains(name, StringComparer.Ordinal))) return null;
            foreach (var name in new[] { "startsAt", "endsAt" })
                if (root.TryGetProperty(name, out var date) && date.ValueKind != JsonValueKind.Null &&
                    (date.ValueKind != JsonValueKind.String || date.GetString() is not { } text ||
                     !(text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal)) || !date.TryGetDateTimeOffset(out _))) return null;
            return root.Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = false });
        }
        catch (JsonException) { return null; }
    }
    private static async Task<IResult> Run<T>(HttpContext http, Func<AnnouncementScope, Task<AnnouncementResult<T>>> action, bool mutation = false)
    {
        try
        {
            await using var owner = new AnnouncementScope(http.RequestServices.GetRequiredService<IdentitySettings>().ConnectionString,
                Subject(http).TenantId, http.RequestServices.GetRequiredService<IAnnouncementAuthorization>(),
                http.RequestServices.GetRequiredService<TimeProvider>());
            var result = await action(owner);
            return result.Decision switch
            {
                "Success" => Results.Ok(result.Value),
                "Applied" or "Replayed" when mutation => Results.Ok(new { result.Decision, result.Value }),
                "Forbidden" => Results.Forbid(),
                "Invalid" => Results.BadRequest(),
                "NotFound" => Results.NotFound(),
                "VersionConflict" or "StateConflict" or "IdempotencyConflict" => Results.Conflict(),
                _ => throw new InvalidOperationException("Unknown announcement owner decision.")
            };
        }
        catch (AnnouncementDatabaseException)
        {
            http.RequestServices.GetRequiredService<ILogger<AnnouncementSettings>>()
                .LogWarning("Announcement persistence or current directory authority is unavailable.");
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Announcements persistence is unavailable.");
        }
    }
    private sealed class PlatformAnnouncementAuthority(IdentityDatabase database) : IAnnouncementAuthorization
    {
        public async Task<IReadOnlySet<string>> FieldsAsync(AnnouncementSubject subject, string permission, bool management, CancellationToken ct)
        {
            await using var owner = database.Open(subject.TenantId);
            var context = new Wes.Platform.Features.Tenancy.TenantContext(subject.TenantId, subject.ActorId, subject.SessionId);
            return management ? await owner.VisibleTenantResourceFieldsAsync(context, permission, ct) :
                await owner.VisibleOwnedResourceFieldsAsync(context, permission, subject.TenantId, subject.ActorId, ct);
        }
        public async Task<bool> ValidAudienceAsync(AnnouncementSubject subject, AnnouncementAudience audience, CancellationToken ct)
        {
            await using var owner = database.Open(subject.TenantId);
            return await owner.IsDirectoryAudienceValidAsync(new(subject.TenantId, subject.ActorId, subject.SessionId),
                audience.DepartmentIds, audience.UserIds, audience.RoleIds, ct);
        }
        public async Task<AnnouncementRecipient> RecipientAsync(AnnouncementSubject subject, CancellationToken ct)
        {
            await using var owner = database.Open(subject.TenantId);
            var recipient = await owner.ReadDirectoryRecipientAsync(new(subject.TenantId, subject.ActorId, subject.SessionId), ct);
            return new(recipient.Eligible, recipient.DepartmentId, recipient.RoleIds);
        }
    }
}
