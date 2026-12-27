using Wes.Orchestration.Domain.Transport;
using Xunit;

namespace Wes.Modules.Tests.Orchestration;

public sealed class TransportPlanningTests
{
    [Fact]
    [Trait("CaseId", "BUS-TC-001")]
    public void DirectPackCoverage_ProducesOneVersionedLeg()
    {
        var plan = TransportPlanner.Plan(
            "A",
            "B",
            [new PackCoverage("pack-1", 7, ["A", "B"])],
            []);

        var leg = Assert.Single(plan.Legs);
        Assert.Equal("pack-1", leg.PackId);
        Assert.Equal(7, leg.PackVersion);
        Assert.Equal("A", leg.Source);
        Assert.Equal("B", leg.Destination);
        Assert.Empty(plan.Handovers);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-004")]
    public void SameLocation_ProducesNoEquipmentLeg()
    {
        var plan = TransportPlanner.Plan("A", "A", [], []);

        Assert.True(plan.IsNoTransport);
        Assert.Empty(plan.Legs);
        Assert.Empty(plan.Handovers);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-002")]
    public void CrossPackPlan_UsesDirectedVersionedLinkAndFreezesInputs()
    {
        var sourceLocations = new List<string> { "A", "Gate-A" };
        var packs = new List<PackCoverage>
        {
            new("pack-a", 3, sourceLocations),
            new("pack-b", 5, ["Gate-B", "Z"]),
        };
        var links = new List<HandoverLink>
        {
            new("z-link", 2, "pack-a", "Gate-A", "pack-b", "Gate-B", 1),
            new("a-link", 7, "pack-a", "Gate-A", "pack-b", "Gate-B", 1),
        };

        var plan = TransportPlanner.Plan("A", "Z", packs, links);
        sourceLocations.Clear();
        packs.Clear();
        links.Clear();

        Assert.Equal(new[] { "pack-a", "pack-b" }, plan.Legs.Select(leg => leg.PackId));
        Assert.Equal(new long[] { 3, 5 }, plan.Legs.Select(leg => leg.PackVersion));
        Assert.Equal("Gate-A", plan.Legs[0].Destination);
        Assert.Equal("Gate-B", plan.Legs[1].Source);
        var handover = Assert.Single(plan.Handovers);
        Assert.Equal("a-link", handover.LinkId);
        Assert.Equal(7, handover.LinkVersion);
        Assert.Throws<NotSupportedException>(() => ((IList<PlannedLeg>)plan.Legs).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<PlannedHandover>)plan.Handovers).Clear());
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-003")]
    public void CrossPackPlan_DoesNotInferReverseHandover()
    {
        var packs = new[]
        {
            new PackCoverage("pack-a", 1, ["A", "Gate-A"]),
            new PackCoverage("pack-b", 1, ["Gate-B", "B"]),
        };
        var links = new[] { new HandoverLink("a-to-b", 1, "pack-a", "Gate-A", "pack-b", "Gate-B", 0) };

        var failure = Assert.Throws<TransportDomainException>(() =>
            TransportPlanner.Plan("B", "A", packs, links));

        Assert.Equal(TransportFailure.NoRouteFound, failure.Failure);
    }

    [Theory]
    [InlineData("unknown-pack")]
    [InlineData("uncovered-endpoint")]
    [Trait("CaseId", "BUS-TC-010")]
    public void MalformedHandoverConfiguration_FailsExplicitly(string variant)
    {
        var link = variant == "unknown-pack"
            ? new HandoverLink("link-1", 1, "missing-pack", "Gate-A", "pack-b", "Gate-B", 0)
            : new HandoverLink("link-1", 1, "pack-a", "NotCovered", "pack-b", "Gate-B", 0);

        var failure = Assert.Throws<TransportDomainException>(() =>
            TransportPlanner.Plan(
                "A",
                "B",
                [
                    new PackCoverage("pack-a", 1, ["A", "Gate-A"]),
                    new PackCoverage("pack-b", 1, ["Gate-B", "B"]),
                ],
                [link]));

        Assert.Equal(TransportFailure.InvalidConfiguration, failure.Failure);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-003")]
    public void EqualPriorityPackSelection_UsesOrdinalIdentityRegardlessOfInputOrder()
    {
        var lexicallyLaterFirst = TransportPlanner.Plan(
            "A",
            "B",
            [new PackCoverage("z", 1, ["A", "B"]), new PackCoverage("aa", 1, ["A", "B"])],
            []);
        var lexicallyEarlierFirst = TransportPlanner.Plan(
            "A",
            "B",
            [new PackCoverage("aa", 1, ["A", "B"]), new PackCoverage("z", 1, ["A", "B"])],
            []);

        Assert.Equal("aa", Assert.Single(lexicallyLaterFirst.Legs).PackId);
        Assert.Equal("aa", Assert.Single(lexicallyEarlierFirst.Legs).PackId);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-010")]
    public void DuplicatePackIdentifiers_AreRejectedAsTypedConfigurationFailure()
    {
        var failure = Assert.Throws<TransportDomainException>(() =>
            TransportPlanner.Plan(
                "A",
                "B",
                [new PackCoverage("pack", 1, ["A", "B"]), new PackCoverage("pack", 2, ["A", "B"])],
                []));

        Assert.Equal(TransportFailure.InvalidConfiguration, failure.Failure);
    }
}
