using Wes.DeviceIntegration.Contracts;

namespace Wes.DeviceIntegration.Domain;

public static class RuleConditionEvaluator
{
    public static bool IsSatisfied(
        RuleCondition condition,
        IReadOnlyDictionary<string, SemanticValue> current,
        IReadOnlyDictionary<string, SemanticValue>? previous = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(current);
        if (condition.Conditions.IsDefaultOrEmpty) return false;
        var matches = condition.Conditions.Select(clause => Matches(clause, current, previous));
        return condition.Composition switch
        {
            ConditionComposition.All => matches.All(value => value),
            ConditionComposition.Any => matches.Any(value => value),
            _ => false
        };
    }

    private static bool Matches(
        PointCondition condition,
        IReadOnlyDictionary<string, SemanticValue> current,
        IReadOnlyDictionary<string, SemanticValue>? previous)
    {
        if (!current.TryGetValue(condition.PointId, out var value)) return false;
        if (condition.Operator is ComparisonOperator.Changed or ComparisonOperator.Rising or ComparisonOperator.Falling)
        {
            if (previous is null || !previous.TryGetValue(condition.PointId, out var oldValue) || oldValue.Kind != value.Kind)
                return false;
            return condition.Operator switch
            {
                ComparisonOperator.Changed => oldValue != value,
                ComparisonOperator.Rising => oldValue.Kind == SemanticValueKind.Boolean && !oldValue.BooleanValue && value.BooleanValue,
                ComparisonOperator.Falling => oldValue.Kind == SemanticValueKind.Boolean && oldValue.BooleanValue && !value.BooleanValue,
                _ => false
            };
        }

        if (condition.Value is not { } expected || expected.Kind != value.Kind) return false;
        var comparison = Compare(value, expected);
        return condition.Operator switch
        {
            ComparisonOperator.Equal => comparison == 0,
            ComparisonOperator.NotEqual => comparison != 0,
            ComparisonOperator.GreaterThan => comparison > 0,
            ComparisonOperator.GreaterThanOrEqual => comparison >= 0,
            ComparisonOperator.LessThan => comparison < 0,
            ComparisonOperator.LessThanOrEqual => comparison <= 0,
            _ => false
        };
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
