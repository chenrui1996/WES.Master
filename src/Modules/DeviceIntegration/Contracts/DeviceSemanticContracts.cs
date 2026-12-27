using System.Collections.Immutable;

namespace Wes.DeviceIntegration.Contracts;

public enum SemanticValueKind
{
    Boolean,
    Integer,
    Decimal,
    Text
}

public readonly record struct SemanticValue
{
    [System.Text.Json.Serialization.JsonConstructor]
    public SemanticValue(SemanticValueKind kind, bool booleanValue, long integerValue, decimal decimalValue, string? textValue)
    {
        var valid = kind switch
        {
            SemanticValueKind.Boolean => integerValue == 0 && decimalValue == 0 && textValue is null,
            SemanticValueKind.Integer => !booleanValue && decimalValue == 0 && textValue is null,
            SemanticValueKind.Decimal => !booleanValue && integerValue == 0 && textValue is null,
            SemanticValueKind.Text => !booleanValue && integerValue == 0 && decimalValue == 0 && !string.IsNullOrWhiteSpace(textValue),
            _ => false
        };
        if (!valid) throw new ArgumentException("Semantic value kind and payload must agree.", nameof(kind));
        Kind = kind;
        BooleanValue = booleanValue;
        IntegerValue = integerValue;
        DecimalValue = decimalValue;
        TextValue = textValue;
    }

    public SemanticValueKind Kind { get; }
    public bool BooleanValue { get; }
    public long IntegerValue { get; }
    public decimal DecimalValue { get; }
    public string? TextValue { get; }
    public static SemanticValue Boolean(bool value) => new(SemanticValueKind.Boolean, value, 0, 0, null);
    public static SemanticValue Integer(long value) => new(SemanticValueKind.Integer, false, value, 0, null);
    public static SemanticValue Decimal(decimal value) => new(SemanticValueKind.Decimal, false, 0, value, null);
    public static SemanticValue Text(string value) => new(SemanticValueKind.Text, false, 0, 0,
        !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("Text values must be nonempty.", nameof(value)));
}

public sealed record SemanticRange(SemanticValue Minimum, SemanticValue Maximum);

public sealed record SemanticPoint(
    string PointId,
    SemanticValueKind ValueKind,
    bool Readable,
    bool Writable,
    SemanticRange? Range = null,
    SemanticValue? VirtualFixtureInitialValue = null);

public enum CapabilityStatus
{
    Supported,
    Unsupported,
    Unverified
}

public sealed record DeviceCapabilities(
    CapabilityStatus Submit,
    CapabilityStatus Query,
    CapabilityStatus Cancel,
    CapabilityStatus Deduplicate,
    CapabilityStatus SafeStop);

public sealed record VirtualDeviceConfiguration(
    string DeviceId,
    string ConfigurationVersion,
    string CapabilityVersion,
    ImmutableArray<SemanticPoint> Points,
    DeviceCapabilities Capabilities,
    bool IsVirtualFixture,
    bool Enabled,
    TimeSpan? TotalTimeout,
    TimeSpan? DefaultAwaitTimeout,
    int MaxConcurrentIo);

public enum RuleKind
{
    Monitor,
    MonitorThenRead,
    WriteThenAwait,
    Sequence
}

public enum ComparisonOperator
{
    Equal,
    NotEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    Changed,
    Rising,
    Falling
}

public enum ConditionComposition
{
    All,
    Any
}

public sealed record PointCondition(string PointId, ComparisonOperator Operator, SemanticValue? Value);

public sealed record RuleCondition(ConditionComposition Composition, ImmutableArray<PointCondition> Conditions);

public sealed record RuleStep(
    string StepId,
    string PointId,
    SemanticValue Value,
    RuleCondition? AwaitCondition,
    TimeSpan? AwaitTimeout,
    RuleKind? NestedKind = null);

public sealed record DeviceRuleDefinition(
    string RuleId,
    int Version,
    string ConfigurationVersion,
    RuleKind Kind,
    RuleCondition? Condition,
    string? ReadPointId,
    ImmutableArray<RuleStep> Steps,
    TimeSpan? TotalTimeout);

public enum RuleValidationCode
{
    Valid,
    InvalidIdentity,
    InvalidConfiguration,
    Disabled,
    NotVirtual,
    CapabilityUnverified,
    CapabilityUnsupported,
    InvalidPoint,
    PointDenied,
    InvalidValue,
    InvalidCondition,
    InvalidSequence,
    TooManySteps,
    NestedSequence,
    MissingAwait,
    MissingTimeout,
    Unbounded
}

public sealed record RuleValidationResult(RuleValidationCode Code, string? Detail = null)
{
    public bool IsValid => Code == RuleValidationCode.Valid;
    public static RuleValidationResult Valid() => new(RuleValidationCode.Valid);
    public static RuleValidationResult Invalid(RuleValidationCode code, string detail) => new(code, detail);
}

public enum SemanticExecutionStatus
{
    Unsupported,
    Unverified,
    Disabled,
    Accepted,
    Awaiting,
    Completed,
    Failed,
    Unknown,
    Conflict,
    Replayed
}

public sealed record DeviceExecutionRequest(
    Guid OperationId,
    string RuleId,
    int RuleVersion,
    string CorrelationId,
    string OriginalCorrelationId,
    long SourceGeneration,
    long SourceSequence);

public sealed record DeviceCommandIdentity(
    Guid OperationId,
    Guid ExecutionId,
    Guid CommandId,
    string StepId,
    string DeviceId,
    string RuleId,
    int RuleVersion,
    string ConfigurationVersion,
    string CapabilityVersion,
    long SourceGeneration,
    long ExpectedSequence,
    string CorrelationId,
    string OriginalCorrelationId);

public sealed record DeviceFeedbackIdentity(
    Guid EventId,
    Guid OperationId,
    Guid ExecutionId,
    Guid CommandId,
    string StepId,
    string DeviceId,
    string ConfigurationVersion,
    string CapabilityVersion,
    long SourceGeneration,
    long SourceSequence,
    string CorrelationId,
    string OriginalCorrelationId,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    int SchemaVersion);

public sealed record SemanticExecutionResult(
    Guid OperationId,
    Guid ExecutionId,
    SemanticExecutionStatus Status,
    ImmutableArray<DeviceCommandIdentity> Commands,
    string OriginalCorrelationId,
    string? Detail = null);
