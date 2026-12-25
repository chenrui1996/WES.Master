using System.Collections.Immutable;
using Wes.DeviceIntegration.Contracts;
using Wes.DeviceIntegration.Domain;
using Xunit;

namespace Wes.Modules.Tests;

public sealed class DeviceRuleTests
{
    [Fact]
    [Trait("CaseId", "DEV-CORE-02")]
    public void ExactlyThirtyTwoBoundedStepsValidateButThirtyThreeAndNestedSequencesDoNot()
    {
        var config = Fixture();
        var step = new RuleStep("step", "setpoint", SemanticValue.Integer(5),
            new(ConditionComposition.All, [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
            TimeSpan.FromSeconds(2));
        var legal = new DeviceRuleDefinition("rule", 1, "cfg-1", RuleKind.Sequence, null, null,
            Enumerable.Range(1, 32).Select(index => step with { StepId = $"step-{index}" }).ToImmutableArray(),
            TimeSpan.FromSeconds(30));
        Assert.True(DeviceRuleValidator.Validate(config, legal).IsValid);

        var tooMany = legal with { Steps = legal.Steps.Add(step with { StepId = "step-33" }) };
        Assert.Equal(RuleValidationCode.TooManySteps, DeviceRuleValidator.Validate(config, tooMany).Code);
        var nested = legal with
        {
            Steps = legal.Steps.SetItem(0, legal.Steps[0] with { NestedKind = RuleKind.Sequence })
        };
        Assert.Equal(RuleValidationCode.NestedSequence, DeviceRuleValidator.Validate(config, nested).Code);
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-01")]
    public void UnverifiedOrReadOnlyWriteConfigurationIsRejected()
    {
        var config = Fixture();
        var write = new DeviceRuleDefinition("rule", 1, "cfg-1", RuleKind.WriteThenAwait,
            null, null, [new("write-1", "setpoint", SemanticValue.Integer(6),
                new(ConditionComposition.All, [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
                TimeSpan.FromSeconds(2))], TimeSpan.FromSeconds(10));

        Assert.Equal(RuleValidationCode.CapabilityUnverified,
            DeviceRuleValidator.Validate(config with
            {
                Capabilities = config.Capabilities with { Submit = CapabilityStatus.Unverified }
            }, write).Code);
        Assert.Equal(RuleValidationCode.PointDenied,
            DeviceRuleValidator.Validate(config with
            {
                Points = config.Points.Select(point => point.PointId == "setpoint" ? point with { Writable = false } : point)
                    .ToImmutableArray()
            }, write).Code);
        Assert.Equal(RuleValidationCode.CapabilityUnverified,
            DeviceRuleValidator.Validate(config with
            {
                Capabilities = config.Capabilities with { Query = CapabilityStatus.Unverified }
            }, write).Code);
        Assert.Equal(RuleValidationCode.CapabilityUnsupported,
            DeviceRuleValidator.Validate(config with
            {
                Capabilities = config.Capabilities with { Query = CapabilityStatus.Unsupported }
            }, write).Code);
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-08")]
    public void MissingPerStepAwaitAndTotalTimingRejectsRules()
    {
        var config = Fixture();
        var step = new RuleStep("step-1", "setpoint", SemanticValue.Integer(4), null, null);
        var invalid = new DeviceRuleDefinition("rule", 1, "cfg-1", RuleKind.Sequence, null, null,
            [step], null);
        var result = DeviceRuleValidator.Validate(config, invalid);

        Assert.False(result.IsValid);
        Assert.Contains(result.Code, new[] { RuleValidationCode.MissingAwait, RuleValidationCode.MissingTimeout });
    }

    [Fact]
    [Trait("CaseId", "DEV-CORE-02")]
    public void MalformedDefinitionsAndCapabilitiesReturnTypedRejections()
    {
        var config = Fixture();
        var write = new DeviceRuleDefinition("rule", 1, "cfg-1", RuleKind.WriteThenAwait,
            null, null, [new("step-1", "setpoint", SemanticValue.Integer(6),
                new(ConditionComposition.All, [new("ready", ComparisonOperator.Equal, SemanticValue.Boolean(true))]),
                TimeSpan.FromSeconds(2))], TimeSpan.FromSeconds(10));

        Assert.Equal(RuleValidationCode.InvalidConfiguration,
            DeviceRuleValidator.Validate(config with { Capabilities = null! }, write).Code);
        Assert.Equal(RuleValidationCode.InvalidConfiguration,
            DeviceRuleValidator.Validate(config with
            {
                Capabilities = config.Capabilities with { Query = (CapabilityStatus)123 }
            }, write).Code);
        Assert.Equal(RuleValidationCode.InvalidIdentity,
            DeviceRuleValidator.Validate(config with { DeviceId = "device\u0001id" }, write).Code);
        Assert.Equal(RuleValidationCode.InvalidSequence,
            DeviceRuleValidator.Validate(config, write with { Steps = [null!] }).Code);
        Assert.Equal(RuleValidationCode.InvalidCondition,
            DeviceRuleValidator.Validate(config, write with
            {
                Steps = [write.Steps[0] with { AwaitCondition = new(ConditionComposition.All, [null!]) }]
            }).Code);
        Assert.Equal(RuleValidationCode.InvalidPoint,
            DeviceRuleValidator.Validate(config, write with
            {
                Steps = [write.Steps[0] with { PointId = null! }]
            }).Code);
        Assert.Equal(RuleValidationCode.InvalidPoint,
            DeviceRuleValidator.Validate(config, write with
            {
                Steps = [write.Steps[0] with
                {
                    AwaitCondition = write.Steps[0].AwaitCondition! with
                    {
                        Conditions = [write.Steps[0].AwaitCondition!.Conditions[0] with { PointId = null! }]
                    }
                }]
            }).Code);
        Assert.Equal(RuleValidationCode.InvalidSequence,
            DeviceRuleValidator.Validate(config, write with { Kind = (RuleKind)123 }).Code);
    }

    internal static VirtualDeviceConfiguration Fixture() => new(
        "virtual-device-1", "cfg-1", "cap-1",
        [
            new("ready", SemanticValueKind.Boolean, true, false, null, SemanticValue.Boolean(true)),
            new("setpoint", SemanticValueKind.Integer, true, true,
                new(SemanticValue.Integer(0), SemanticValue.Integer(10)), SemanticValue.Integer(0))
        ],
        new(CapabilityStatus.Supported, CapabilityStatus.Supported, CapabilityStatus.Unsupported,
            CapabilityStatus.Supported, CapabilityStatus.Unsupported),
        true, true, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2), 1);
}
