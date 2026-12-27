namespace Wes.DeviceIntegration.Infrastructure.Persistence;

internal sealed class DeviceRuleEntity
{
    public Guid TenantId { get; set; }
    public string RuleId { get; set; } = "";
    public int Version { get; set; }
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public string ConfigurationJson { get; set; } = "";
    public string DefinitionJson { get; set; } = "";
    public Guid ActorId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

internal sealed class DeviceExecutionEntity
{
    public Guid TenantId { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string WriterInstanceId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string RuleId { get; set; } = "";
    public int RuleVersion { get; set; }
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public string Status { get; set; } = "";
    public string CorrelationId { get; set; } = "";
    public string OriginalCorrelationId { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public string SnapshotJson { get; set; } = "";
    public int TotalSteps { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

internal sealed class DeviceCommandEntity
{
    public Guid TenantId { get; set; }
    public Guid CommandId { get; set; }
    public Guid ExecutionId { get; set; }
    public string StepId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string RuleId { get; set; } = "";
    public int RuleVersion { get; set; }
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long ExpectedSequence { get; set; }
    public string CorrelationId { get; set; } = "";
    public string OriginalCorrelationId { get; set; } = "";
    public Guid ActorId { get; set; }
    public int StepOrdinal { get; set; }
    public string Kind { get; set; } = "";
    public string PointId { get; set; } = "";
    public string ValueJson { get; set; } = "";
    public string AwaitJson { get; set; } = "";
    public long? AwaitTimeoutTicks { get; set; }
    public string Status { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
}

internal sealed class DeviceOperationReceiptEntity
{
    public Guid TenantId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}

internal sealed class DeviceAuditEntity
{
    public Guid TenantId { get; set; }
    public Guid AuditId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Action { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}

internal sealed class DeviceWriterFenceEntity
{
    public Guid TenantId { get; set; }
    public string DeviceId { get; set; } = "";
    public string WriterInstanceId { get; set; } = "";
    public long Fence { get; set; }
}

internal sealed class DeviceActiveScopeEntity
{
    public Guid TenantId { get; set; }
    public string DeviceId { get; set; } = "";
    public Guid ExecutionId { get; set; }
    public Guid OperationId { get; set; }
    public string Status { get; set; } = "";
}

internal sealed class DeviceFeedbackEntity
{
    public Guid TenantId { get; set; }
    public Guid EventId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid CommandId { get; set; }
    public string StepId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public string CorrelationId { get; set; } = "";
    public string OriginalCorrelationId { get; set; } = "";
    public string ValuesJson { get; set; } = "";
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
}

internal sealed class DevicePointTelemetryEntity
{
    public Guid TenantId { get; set; }
    public string DeviceId { get; set; } = "";
    public string PointId { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public string ValueJson { get; set; } = "";
    public DateTime ReceivedAtUtc { get; set; }
}

internal sealed class DeviceTargetReceiptEntity
{
    public Guid TenantId { get; set; }
    public Guid CommandId { get; set; }
    public Guid EventId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ExecutionId { get; set; }
    public string StepId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public string CorrelationId { get; set; } = "";
    public string OriginalCorrelationId { get; set; } = "";
    public bool AppliedWrite { get; set; }
    public string ValuesJson { get; set; } = "";
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
}

internal sealed class DeviceTargetEffectEntity
{
    public Guid TenantId { get; set; }
    public Guid CommandId { get; set; }
    public Guid ExecutionId { get; set; }
    public string DeviceId { get; set; } = "";
    public string PointId { get; set; } = "";
    public string ValueJson { get; set; } = "";
    public DateTime AppliedAtUtc { get; set; }
}

internal sealed class DeviceTargetPointEntity
{
    public Guid TenantId { get; set; }
    public string DeviceId { get; set; } = "";
    public string PointId { get; set; } = "";
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public string ValueJson { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
}

internal sealed class DeviceTargetObservationEntity
{
    public Guid TenantId { get; set; }
    public Guid EventId { get; set; }
    public Guid CommandId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ExecutionId { get; set; }
    public string StepId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string ConfigurationVersion { get; set; } = "";
    public string CapabilityVersion { get; set; } = "";
    public long SourceGeneration { get; set; }
    public long SourceSequence { get; set; }
    public string CorrelationId { get; set; } = "";
    public string OriginalCorrelationId { get; set; } = "";
    public string ValuesJson { get; set; } = "";
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
}
