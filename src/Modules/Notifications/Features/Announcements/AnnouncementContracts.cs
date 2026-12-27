namespace Wes.Notifications.Features.Announcements;

/// <summary>Trusted current session, not request-body tenant/creator metadata.</summary>
public sealed record AnnouncementSubject(Guid TenantId, Guid ActorId, Guid SessionId);
/// <summary>Exact current departments intersect users or current enabled role members; each list is bounded to 100.</summary>
public sealed record AnnouncementAudience(Guid[] DepartmentIds, Guid[] UserIds, Guid[] RoleIds);
/// <summary>Current recipient facts from the directory owner; never cached or disclosed as a directory export.</summary>
public sealed record AnnouncementRecipient(bool Eligible, Guid DepartmentId, Guid[] RoleIds);
/// <summary>Current application authority, resolved through the Platform public boundary in Host.</summary>
public interface IAnnouncementAuthorization
{
    /// <summary>Management uses tenant-wide fields; feed uses current actor-owned recipient provenance.</summary>
    Task<IReadOnlySet<string>> FieldsAsync(AnnouncementSubject subject, string permission, bool management, CancellationToken ct);
    /// <summary>Rejects missing/disabled/foreign selectors and an empty current effective audience.</summary>
    Task<bool> ValidAudienceAsync(AnnouncementSubject subject, AnnouncementAudience audience, CancellationToken ct);
    /// <summary>Returns live session eligibility, department and enabled role identities.</summary>
    Task<AnnouncementRecipient> RecipientAsync(AnnouncementSubject subject, CancellationToken ct);
}
/// <summary>Explicit full projections; command fields never borrow rights from management reads.</summary>
public static class AnnouncementFields
{
    /// <summary>Management history including audience selectors, not a personal feed.</summary>
    public static IReadOnlyList<string> Management { get; } = Array.AsReadOnly(new[]
        { "Id", "CreatorId", "Title", "Content", "DepartmentIds", "UserIds", "RoleIds", "StartsAt", "EndsAt",
            "PdaEnabled", "State", "Version", "UpdatedAt" });
    /// <summary>Personal effective announcement; no selectors or other users' metadata.</summary>
    public static IReadOnlyList<string> Feed { get; } = Array.AsReadOnly(new[]
        { "Id", "Title", "Content", "StartsAt", "EndsAt", "Version" });
    /// <summary>Every management projection field plus permanent command identity, CAS and audit reason.</summary>
    public static IReadOnlyList<string> Command { get; } = Array.AsReadOnly(Management
        .Concat(new[] { "OperationId", "ExpectedVersion", "Reason" }).ToArray());
}
/// <summary>Draft creation (version 0) or revision, with seven-day expiry when EndsAt is absent.</summary>
public sealed record SaveAnnouncement(Guid OperationId, long ExpectedVersion, string Reason, string Title, string Content,
    Guid[] DepartmentIds, Guid[] UserIds, Guid[] RoleIds, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool PdaEnabled);
/// <summary>Versioned publication or withdrawal; reason is retained with the actor in an immutable audit.</summary>
public sealed record AnnouncementAction(Guid OperationId, long ExpectedVersion, string Reason);
/// <summary>Full authorized historical record; text is plain text, never executable HTML.</summary>
public sealed record AnnouncementRow(Guid Id, Guid CreatorId, string Title, string Content, Guid[] DepartmentIds,
    Guid[] UserIds, Guid[] RoleIds, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool PdaEnabled, string State,
    long Version, DateTimeOffset UpdatedAt);
/// <summary>Personal currently effective content, not a push/read acknowledgement.</summary>
public sealed record AnnouncementFeedRow(Guid Id, string Title, string Content, DateTimeOffset StartsAt, DateTimeOffset EndsAt, long Version);
/// <summary>SQL-authorized ordered page, not a cross-request snapshot.</summary>
public sealed record AnnouncementPage<T>(T[] Rows, int Offset, int Limit);
/// <summary>Explicit owner decision; rejected results contain no projection.</summary>
public sealed record AnnouncementResult<T>(string Decision, T? Value = default);
