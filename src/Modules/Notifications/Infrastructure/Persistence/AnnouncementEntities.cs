namespace Wes.Notifications.Infrastructure.Persistence;

internal sealed class AnnouncementEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid CreatorId { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Audience { get; set; } = "";
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public bool PdaEnabled { get; set; }
    public string State { get; set; } = "Draft";
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; }
}
internal sealed class AnnouncementAudienceEntity
{
    public Guid TenantId { get; set; }
    public Guid AnnouncementId { get; set; }
    public string Kind { get; set; } = "";
    public Guid TargetId { get; set; }
}
internal sealed class AnnouncementOperationEntity
{
    public Guid TenantId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public Guid TargetId { get; set; }
    public string Kind { get; set; } = "";
    public string Body { get; set; } = "";
    public string Fingerprint { get; set; } = "";
}
internal sealed class AnnouncementAuditEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public Guid TargetId { get; set; }
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public long Version { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class AnnouncementLockEntity
{
    public Guid TenantId { get; set; }
}
