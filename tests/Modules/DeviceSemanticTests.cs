using Wes.DeviceIntegration.Contracts;
using Xunit;

namespace Wes.Modules.Tests;

public sealed class DeviceSemanticTests
{
    [Fact]
    [Trait("CaseId", "DEV-CORE-01")]
    public void SemanticValuesKeepTheirDeclaredType()
    {
        var integer = SemanticValue.Integer(4);
        var decimalValue = SemanticValue.Decimal(4m);

        Assert.Equal(SemanticValueKind.Integer, integer.Kind);
        Assert.Equal(SemanticValueKind.Decimal, decimalValue.Kind);
        Assert.NotEqual(integer, decimalValue);
    }
}
