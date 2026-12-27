using Wes.DeviceIntegration.Contracts;

namespace Wes.DeviceIntegration.Domain;

public static class DeviceRuleValidator
{
    public static RuleValidationResult Validate(VirtualDeviceConfiguration configuration, DeviceRuleDefinition definition)
    {
        if (configuration is null || definition is null)
            return Invalid(RuleValidationCode.InvalidConfiguration, "A complete virtual configuration and rule are required.");

        if (!DeviceSemanticIdentifiers.IsValid(configuration.DeviceId)
            || !DeviceSemanticIdentifiers.IsValid(configuration.ConfigurationVersion)
            || !DeviceSemanticIdentifiers.IsValid(configuration.CapabilityVersion)
            || !DeviceSemanticIdentifiers.IsValid(definition.RuleId)
            || definition.Version <= 0 || !DeviceSemanticIdentifiers.IsValid(definition.ConfigurationVersion))
            return Invalid(RuleValidationCode.InvalidIdentity, "Device, configuration and rule identities must be stable and nonempty.");
        if (!StringComparer.Ordinal.Equals(configuration.ConfigurationVersion, definition.ConfigurationVersion))
            return Invalid(RuleValidationCode.InvalidConfiguration, "Rule configuration version does not match the immutable device configuration.");
        if (!configuration.Enabled) return Invalid(RuleValidationCode.Disabled, "Device configuration is disabled.");
        if (!configuration.IsVirtualFixture) return Invalid(RuleValidationCode.NotVirtual, "Only explicitly virtual fixtures are executable in this module slice.");
        if (configuration.Capabilities is null
            || !Enum.IsDefined(configuration.Capabilities.Submit)
            || !Enum.IsDefined(configuration.Capabilities.Query)
            || !Enum.IsDefined(configuration.Capabilities.Cancel)
            || !Enum.IsDefined(configuration.Capabilities.Deduplicate)
            || !Enum.IsDefined(configuration.Capabilities.SafeStop))
            return Invalid(RuleValidationCode.InvalidConfiguration, "Every capability must have an explicit supported, unsupported or unverified state.");
        if (configuration.Points.IsDefault || configuration.Points.Length == 0
            || configuration.Points.Any(point => point is null || !DeviceSemanticIdentifiers.IsValid(point.PointId)
                || !Enum.IsDefined(point.ValueKind))
            || configuration.Points.Select(point => point.PointId).Distinct(StringComparer.Ordinal).Count() != configuration.Points.Length)
            return Invalid(RuleValidationCode.InvalidConfiguration, "Point allowlist must contain unique stable identities.");
        if (configuration.Points.Any(point => point.VirtualFixtureInitialValue is { } initial
                && !IsAllowedValue(point, initial)))
            return Invalid(RuleValidationCode.InvalidConfiguration, "Virtual fixture values must match their typed point and configured range.");
        if (configuration.Points.Any(point => point.Range is { } range
                && (range.Minimum.Kind != point.ValueKind || range.Maximum.Kind != point.ValueKind
                    || Compare(range.Minimum, range.Maximum) > 0)))
            return Invalid(RuleValidationCode.InvalidConfiguration, "Point ranges must be ordered values of their declared type.");
        if (configuration.MaxConcurrentIo < 1 || configuration.TotalTimeout is null || configuration.TotalTimeout <= TimeSpan.Zero)
            return Invalid(RuleValidationCode.MissingTimeout, "Explicit positive virtual IO capacity and total timeout are required.");
        if (definition.TotalTimeout is null || definition.TotalTimeout <= TimeSpan.Zero
            || definition.TotalTimeout > configuration.TotalTimeout)
            return Invalid(RuleValidationCode.MissingTimeout, "Rule total timeout must be positive and within the frozen virtual limit.");
        if (configuration.Capabilities.Query == CapabilityStatus.Unverified)
            return Invalid(RuleValidationCode.CapabilityUnverified, "Virtual query capability is unverified.");
        if (configuration.Capabilities.Query == CapabilityStatus.Unsupported)
            return Invalid(RuleValidationCode.CapabilityUnsupported, "Virtual query capability is unsupported.");

        var points = configuration.Points.ToDictionary(point => point.PointId, StringComparer.Ordinal);
        RuleValidationResult ValidateCondition(RuleCondition? condition)
        {
            if (condition is null || condition.Conditions.IsDefaultOrEmpty || condition.Conditions.Length > 32)
                return Invalid(RuleValidationCode.InvalidCondition, "A bounded condition with at least one clause is required.");
            if (condition.Composition is not (ConditionComposition.All or ConditionComposition.Any))
                return Invalid(RuleValidationCode.InvalidCondition, "Condition composition must be All or Any.");
            if (condition.Conditions.Any(clause => clause is null))
                return Invalid(RuleValidationCode.InvalidCondition, "Condition clauses cannot be null.");
            foreach (var clause in condition.Conditions)
            {
                if (!DeviceSemanticIdentifiers.IsValid(clause.PointId)
                    || !points.TryGetValue(clause.PointId, out var point))
                    return Invalid(RuleValidationCode.InvalidPoint, "Condition point is not allowlisted.");
                if (!point.Readable) return Invalid(RuleValidationCode.PointDenied, "Condition point is not readable.");
                if (point.VirtualFixtureInitialValue is null)
                    return Invalid(RuleValidationCode.InvalidConfiguration, "Virtual conditions require explicit fixture values.");
                if (clause.Operator is < ComparisonOperator.Equal or > ComparisonOperator.Falling)
                    return Invalid(RuleValidationCode.InvalidCondition, "Condition operator is not in the typed whitelist.");
                var edge = clause.Operator is ComparisonOperator.Changed or ComparisonOperator.Rising or ComparisonOperator.Falling;
                if (edge != (clause.Value is null))
                    return Invalid(RuleValidationCode.InvalidCondition, "Edge operators omit a value; comparisons require one.");
                if (clause.Operator is ComparisonOperator.Rising or ComparisonOperator.Falling
                    && point.ValueKind != SemanticValueKind.Boolean)
                    return Invalid(RuleValidationCode.InvalidCondition, "Rising and falling require Boolean points.");
                if (clause.Operator is ComparisonOperator.GreaterThan or ComparisonOperator.GreaterThanOrEqual
                    or ComparisonOperator.LessThan or ComparisonOperator.LessThanOrEqual
                    && point.ValueKind is not (SemanticValueKind.Integer or SemanticValueKind.Decimal))
                    return Invalid(RuleValidationCode.InvalidCondition, "Ordered comparison requires numeric points.");
                if (clause.Value is { } value && !IsAllowedValue(point, value))
                    return Invalid(RuleValidationCode.InvalidValue, "Condition value type or range does not match its point.");
            }
            return RuleValidationResult.Valid();
        }

        if (definition.Kind is < RuleKind.Monitor or > RuleKind.Sequence)
            return Invalid(RuleValidationCode.InvalidSequence, "Rule operation is not in the typed whitelist.");
        switch (definition.Kind)
        {
            case RuleKind.Monitor:
                {
                    var condition = ValidateCondition(definition.Condition);
                    if (!condition.IsValid) return condition;
                    if (!definition.Steps.IsDefaultOrEmpty || definition.ReadPointId is not null)
                        return Invalid(RuleValidationCode.InvalidSequence, "Monitor has no action or step list.");
                    break;
                }
            case RuleKind.MonitorThenRead:
                {
                    var condition = ValidateCondition(definition.Condition);
                    if (!condition.IsValid) return condition;
                    if (!definition.Steps.IsDefaultOrEmpty || definition.ReadPointId is null)
                        return Invalid(RuleValidationCode.InvalidSequence, "MonitorThenRead requires exactly one explicit read point.");
                    if (!points.TryGetValue(definition.ReadPointId, out var point)) return Invalid(RuleValidationCode.InvalidPoint, "Read point is not allowlisted.");
                    if (!point.Readable) return Invalid(RuleValidationCode.PointDenied, "Read point is not readable.");
                    if (point.VirtualFixtureInitialValue is null)
                        return Invalid(RuleValidationCode.InvalidConfiguration, "Virtual reads require an explicit fixture value.");
                    break;
                }
            case RuleKind.WriteThenAwait:
            case RuleKind.Sequence:
                {
                    if (configuration.Capabilities.Submit == CapabilityStatus.Unverified)
                        return Invalid(RuleValidationCode.CapabilityUnverified, "Virtual submit capability is unverified.");
                    if (configuration.Capabilities.Submit == CapabilityStatus.Unsupported)
                        return Invalid(RuleValidationCode.CapabilityUnsupported, "Virtual submit capability is unsupported.");
                    if (configuration.Capabilities.Deduplicate == CapabilityStatus.Unverified)
                        return Invalid(RuleValidationCode.CapabilityUnverified, "Virtual command deduplication capability is unverified.");
                    if (configuration.Capabilities.Deduplicate == CapabilityStatus.Unsupported)
                        return Invalid(RuleValidationCode.CapabilityUnsupported, "Virtual command deduplication capability is unsupported.");
                    if (definition.Steps.IsDefaultOrEmpty)
                        return Invalid(RuleValidationCode.InvalidSequence, "Write rules require explicit nonempty steps.");
                    if (definition.Steps.Any(step => step is null))
                        return Invalid(RuleValidationCode.InvalidSequence, "Write steps cannot be null.");
                    if (definition.Kind == RuleKind.WriteThenAwait && definition.Steps.Length != 1)
                        return Invalid(RuleValidationCode.InvalidSequence, "WriteThenAwait requires one explicit write step.");
                    if (definition.Steps.Length > 32) return Invalid(RuleValidationCode.TooManySteps, "At most 32 steps are allowed.");
                    if (definition.Steps.Select(step => step.StepId).Distinct(StringComparer.Ordinal).Count() != definition.Steps.Length)
                        return Invalid(RuleValidationCode.InvalidSequence, "Step identities must be unique.");
                    foreach (var step in definition.Steps)
                    {
                        if (step.NestedKind is not null)
                            return Invalid(RuleValidationCode.NestedSequence, "Nested rules and sequences are not allowed.");
                        if (!DeviceSemanticIdentifiers.IsValid(step.StepId)) return Invalid(RuleValidationCode.InvalidIdentity, "Step identity is invalid.");
                        if (!DeviceSemanticIdentifiers.IsValid(step.PointId)
                            || !points.TryGetValue(step.PointId, out var point))
                            return Invalid(RuleValidationCode.InvalidPoint, "Write point is not allowlisted.");
                        if (!point.Writable) return Invalid(RuleValidationCode.PointDenied, "Write point is not writable.");
                        if (!IsAllowedValue(point, step.Value))
                            return Invalid(RuleValidationCode.InvalidValue, "Write value type or range does not match its point.");
                        if (step.AwaitCondition is null) return Invalid(RuleValidationCode.MissingAwait, "Every write step requires an explicit await condition.");
                        if (step.AwaitTimeout is null || step.AwaitTimeout <= TimeSpan.Zero
                            || step.AwaitTimeout > definition.TotalTimeout)
                            return Invalid(RuleValidationCode.MissingTimeout, "Every await requires a positive bounded timeout.");
                        var awaitCondition = ValidateCondition(step.AwaitCondition);
                        if (!awaitCondition.IsValid) return awaitCondition;
                    }
                    break;
                }
        }
        return RuleValidationResult.Valid();
    }

    private static RuleValidationResult Invalid(RuleValidationCode code, string detail) => RuleValidationResult.Invalid(code, detail);

    internal static bool IsAllowedValue(SemanticPoint point, SemanticValue value) =>
        point.ValueKind == value.Kind && IsInRange(point, value);

    private static bool IsInRange(SemanticPoint point, SemanticValue value)
    {
        if (point.Range is null) return true;
        if (point.Range.Minimum.Kind != point.ValueKind || point.Range.Maximum.Kind != point.ValueKind
            || value.Kind != point.ValueKind || Compare(point.Range.Minimum, point.Range.Maximum) > 0)
            return false;
        return Compare(point.Range.Minimum, value) <= 0 && Compare(value, point.Range.Maximum) <= 0;
    }

    private static int Compare(SemanticValue left, SemanticValue right) => left.Kind switch
    {
        SemanticValueKind.Boolean => left.BooleanValue.CompareTo(right.BooleanValue),
        SemanticValueKind.Integer => left.IntegerValue.CompareTo(right.IntegerValue),
        SemanticValueKind.Decimal => left.DecimalValue.CompareTo(right.DecimalValue),
        SemanticValueKind.Text => StringComparer.Ordinal.Compare(left.TextValue, right.TextValue),
        _ => throw new ArgumentOutOfRangeException(nameof(left))
    };
}
