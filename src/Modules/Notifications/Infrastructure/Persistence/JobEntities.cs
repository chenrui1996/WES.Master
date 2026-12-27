namespace Wes.Notifications.Infrastructure.Persistence;

internal sealed class JobDefinitionEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public string Key { get; set; } = "";
    public bool Enabled { get; set; }
    public long Version { get; set; } = 1;
    public Guid? ProtectedExecutionId { get; set; }
}
internal sealed class JobExecutionEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string Key { get; set; } = "";
    public long DefinitionVersion { get; set; }
    public long Version { get; set; } = 1;
    public string State { get; set; } = "Queued";
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public Guid? ClaimId { get; set; }
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long? ResultCount { get; set; }
}
internal sealed class JobOperationEntity
{
    public Guid TenantId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public Guid TargetId { get; set; }
    public string Kind { get; set; } = "";
    public string Body { get; set; } = "";
}
internal sealed class JobAuditEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid TargetId { get; set; }
    public Guid OperationId { get; set; }
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public long Version { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class JobLockEntity
{
    public Guid TenantId { get; set; }
}
