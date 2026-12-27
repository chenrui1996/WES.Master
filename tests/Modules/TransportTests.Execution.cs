using Wes.Orchestration.Domain.Transport;
using Xunit;

namespace Wes.Modules.Tests.Orchestration;

public sealed class TransportExecutionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("CaseId", "BUS-TC-002")]
    public void NextLegActivatesOnlyAfterBothHandoverSides(bool destinationAcceptsFirst)
    {
        var order = CrossPackOrder();
        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(0, order.Version - 1, "stale-version"));
        Assert.Equal(ExecutionLegStatus.Pending, order.Legs[0].Status);
        var sourceIdentity = order.DispatchLeg(0, order.Version, "source-command");
        Assert.Throws<NotSupportedException>(() => ((IList<ExecutionLeg>)order.Legs).Clear());
        var handoverIdentity = Assert.Single(order.Handovers).Identity;

        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "premature-command"));
        order.MarkHandoverReady(handoverIdentity, order.Version);
        Assert.Equal(0, order.ActiveLegSequence);
        Assert.Equal(CustodyKind.AtPack, order.Custody.Kind);
        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "ready-is-not-acceptance"));
        var beforeWrongHandoverVersion = order.Version;
        var wrongHandover = Assert.Throws<TransportDomainException>(() =>
            order.AcceptHandover(handoverIdentity with { LinkVersion = 5 }, "container-1", "wrong-version", order.Version));
        Assert.Equal(TransportFailure.IdentityMismatch, wrongHandover.Failure);
        Assert.Equal(beforeWrongHandoverVersion, order.Version);

        var acceptedFact = new LegFact(sourceIdentity, LegFactKind.Accepted, "accepted");
        order.ApplyFact(acceptedFact, order.Version);
        var acceptedVersion = order.Version;
        order.ApplyFact(acceptedFact, order.Version);
        Assert.Equal(acceptedVersion, order.Version);
        order.ApplyFact(new(sourceIdentity, LegFactKind.Started, "started"), order.Version);

        if (destinationAcceptsFirst)
        {
            order.AcceptHandover(handoverIdentity, "container-1", "destination-accepted", order.Version);
            Assert.Equal(0, order.ActiveLegSequence);
            Assert.Equal("pack-a", order.Custody.PackId);
            Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "acceptance-is-not-source-completion"));
        }

        var versionBeforeCompletion = order.Version;
        var wrongFact = new LegFact(sourceIdentity with { PackId = "other-pack" }, LegFactKind.Completed, "wrong-pack-completion");
        var mismatch = Assert.Throws<TransportDomainException>(() => order.ApplyFact(wrongFact, versionBeforeCompletion));
        Assert.Equal(TransportFailure.IdentityMismatch, mismatch.Failure);
        Assert.Equal(versionBeforeCompletion, order.Version);

        order.ApplyFact(new(sourceIdentity, LegFactKind.Completed, "source-completed", 10, "Gate-A"), order.Version);
        if (!destinationAcceptsFirst)
        {
            Assert.Equal(CustodyKind.Unknown, order.Custody.Kind);
            Assert.Equal(TransportStatus.Suspended, order.State);
            Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "still-blocked"));
            order.AcceptHandover(handoverIdentity, "container-1", "destination-accepted", order.Version);
        }

        Assert.Equal(1, order.ActiveLegSequence);
        Assert.Equal(TransportStatus.Executing, order.State);
        Assert.Equal(CustodyKind.AtPack, order.Custody.Kind);
        Assert.Equal("pack-b", order.Custody.PackId);
        Assert.Equal(HandoverStatus.Confirmed, Assert.Single(order.Handovers).Status);
        Assert.Equal("Gate-A", order.ObservedLocation);
        Assert.Equal(10, order.ObservationSequence);
        Assert.Equal(WmsSynchronizationStatus.NotReady, order.WmsSynchronization);

        var destinationIdentity = order.DispatchLeg(1, order.Version, "destination-command");
        Assert.Equal("pack-b", destinationIdentity.PackId);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-007")]
    public void UnknownResultAndCancellationRequest_RetainCustodyProtection()
    {
        var order = CrossPackOrder();
        var identity = order.DispatchLeg(0, order.Version, "uncertain-command");
        order.ApplyFact(new(identity, LegFactKind.Unknown, "accept-timeout"), order.Version);

        Assert.Equal(TransportStatus.Suspended, order.State);
        Assert.Equal(ExecutionLegStatus.Unknown, order.Legs[0].Status);
        Assert.Equal(CustodyKind.Unknown, order.Custody.Kind);
        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(0, order.Version, "replacement-command"));

        order.RequestCancellation(order.Version);
        Assert.Equal(TransportStatus.CancellationRequested, order.State);
        Assert.Equal(ExecutionLegStatus.Unknown, order.Legs[0].Status);
        Assert.Equal(CustodyKind.Unknown, order.Custody.Kind);

        order.ApplyFact(new(identity, LegFactKind.CancellationConfirmed, "safe-stop-confirmed"), order.Version);
        Assert.Equal(TransportStatus.Cancelled, order.State);
        Assert.Equal(CustodyKind.Unknown, order.Custody.Kind);
        Assert.Equal(ExecutionLegStatus.Cancelled, order.Legs[0].Status);
        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "after-cancel"));
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-011")]
    public void CompletionRacingCancellation_PreservesPhysicalCompletionAndRequiresWmsAck()
    {
        var order = SinglePackOrder();
        var identity = order.DispatchLeg(0, order.Version, "final-command");
        order.ApplyFact(new(identity, LegFactKind.Accepted, "accepted"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Started, "started"), order.Version);
        order.RequestCancellation(order.Version);

        order.ApplyFact(new(identity, LegFactKind.Completed, "completed-after-cancel", 20, "B"), order.Version);

        Assert.Equal(TransportStatus.Completed, order.State);
        Assert.Equal(ExecutionLegStatus.Completed, Assert.Single(order.Legs).Status);
        Assert.Equal(WmsSynchronizationStatus.Pending, order.WmsSynchronization);
        Assert.Throws<TransportDomainException>(() => order.AcknowledgeWmsSynchronization("wrong-completion", order.Version));
        Assert.Throws<TransportDomainException>(() => order.AcknowledgeWmsSynchronization("completion-1", order.Version - 1));
        Assert.Equal(WmsSynchronizationStatus.Pending, order.WmsSynchronization);

        order.AcknowledgeWmsSynchronization("completion-1", order.Version);

        Assert.Equal(WmsSynchronizationStatus.Synchronized, order.WmsSynchronization);
        Assert.Equal(TransportStatus.Completed, order.State);
        var synchronizedVersion = order.Version;
        order.AcknowledgeWmsSynchronization("completion-1", order.Version);
        Assert.Equal(synchronizedVersion, order.Version);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-009")]
    public void FailedFirstLeg_DoesNotActivateLaterLeg()
    {
        var order = CrossPackOrder();
        var identity = order.DispatchLeg(0, order.Version, "failing-command");
        order.ApplyFact(new(identity, LegFactKind.Accepted, "accepted"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Started, "started"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Failed, "failed"), order.Version);

        Assert.Equal(TransportStatus.Failed, order.State);
        Assert.Equal(ExecutionLegStatus.Failed, order.Legs[0].Status);
        Assert.Equal(ExecutionLegStatus.Pending, order.Legs[1].Status);
        Assert.Throws<TransportDomainException>(() => order.DispatchLeg(1, order.Version, "blocked-command"));
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-008")]
    public void LateCompletion_DoesNotOverwriteNewerObservedLocation()
    {
        var order = SinglePackOrder();
        var identity = order.DispatchLeg(0, order.Version, "late-command");
        order.ApplyFact(new(identity, LegFactKind.Accepted, "accepted"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Started, "newer-observation", 20, "newer-location"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Unknown, "result-became-unknown", 25), order.Version);

        order.ApplyFact(new(identity, LegFactKind.Completed, "late-completion", 10, "older-location"), order.Version);

        Assert.Equal(TransportStatus.Completed, order.State);
        Assert.Equal("newer-location", order.ObservedLocation);
        Assert.Equal(25, order.ObservationSequence);
        Assert.Equal(WmsSynchronizationStatus.Pending, order.WmsSynchronization);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-008")]
    public void AcceptedCommand_CanCompleteWithoutOptionalStartedFact()
    {
        var order = SinglePackOrder();
        var identity = order.DispatchLeg(0, order.Version, "accepted-command");
        order.ApplyFact(new(identity, LegFactKind.Accepted, "accepted"), order.Version);

        order.ApplyFact(new(identity, LegFactKind.Completed, "completed-without-progress", 4, "B"), order.Version);

        Assert.Equal(TransportStatus.Completed, order.State);
        Assert.Equal(ExecutionLegStatus.Completed, Assert.Single(order.Legs).Status);
        Assert.Equal(WmsSynchronizationStatus.Pending, order.WmsSynchronization);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-007")]
    public void DispatchingWithoutAcceptance_CannotCompleteFromUncertainResult()
    {
        var order = SinglePackOrder();
        var identity = order.DispatchLeg(0, order.Version, "uncertain-accept-command");

        var failure = Assert.Throws<TransportDomainException>(() =>
            order.ApplyFact(new(identity, LegFactKind.Completed, "unaccepted-completion"), order.Version));

        Assert.Equal(TransportFailure.InvalidState, failure.Failure);
        Assert.Equal(ExecutionLegStatus.Dispatching, Assert.Single(order.Legs).Status);
        Assert.Equal(TransportStatus.Executing, order.State);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-002")]
    public void CancellationAfterConfirmedHandover_StopsUndispatchedLegAndRetainsCustody()
    {
        var order = CrossPackOrder();
        var identity = order.DispatchLeg(0, order.Version, "source-command");
        order.ApplyFact(new(identity, LegFactKind.Accepted, "source-accepted"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Started, "source-started"), order.Version);
        order.ApplyFact(new(identity, LegFactKind.Completed, "source-completed"), order.Version);
        var handoverIdentity = Assert.Single(order.Handovers).Identity;
        order.AcceptHandover(handoverIdentity, "container-1", "destination-accepted", order.Version);

        order.RequestCancellation(order.Version);

        Assert.Equal(TransportStatus.Cancelled, order.State);
        Assert.Null(order.ActiveLegSequence);
        Assert.Equal(ExecutionLegStatus.Completed, order.Legs[0].Status);
        Assert.Equal(ExecutionLegStatus.Cancelled, order.Legs[1].Status);
        Assert.Equal(CustodyKind.AtPack, order.Custody.Kind);
        Assert.Equal("pack-b", order.Custody.PackId);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-002")]
    public void HandoverIdentityFromEarlierTransport_CannotSatisfyCurrentTransport()
    {
        var earlier = CrossPackOrder("transport-earlier");
        var staleIdentity = Assert.Single(earlier.Handovers).Identity;
        earlier.AcceptHandover(staleIdentity, "container-1", "earlier-evidence", earlier.Version);

        var current = CrossPackOrder("transport-current");
        var sourceIdentity = current.DispatchLeg(0, current.Version, "current-source-command");
        current.ApplyFact(new(sourceIdentity, LegFactKind.Accepted, "current-accepted"), current.Version);
        current.ApplyFact(new(sourceIdentity, LegFactKind.Started, "current-started"), current.Version);
        current.ApplyFact(new(sourceIdentity, LegFactKind.Completed, "current-completed"), current.Version);
        var versionBeforeStaleEvidence = current.Version;

        var failure = Assert.Throws<TransportDomainException>(() =>
            current.AcceptHandover(staleIdentity, "container-1", "earlier-evidence", current.Version));

        Assert.Equal(TransportFailure.IdentityMismatch, failure.Failure);
        Assert.Equal(versionBeforeStaleEvidence, current.Version);
        Assert.False(Assert.Single(current.Handovers).DestinationAccepted);
        Assert.Equal(CustodyKind.Unknown, current.Custody.Kind);
    }

    [Fact]
    [Trait("CaseId", "BUS-TC-008")]
    public void ObservationSequenceResetsPerLeg_AndOldLegFactCannotReplaceCurrentLocation()
    {
        var order = CrossPackOrder();
        var sourceIdentity = order.DispatchLeg(0, order.Version, "source-command");
        order.ApplyFact(new(sourceIdentity, LegFactKind.Accepted, "source-accepted"), order.Version);
        order.ApplyFact(new(sourceIdentity, LegFactKind.Started, "source-started", 100, "source-location", 7), order.Version);
        order.ApplyFact(new(sourceIdentity, LegFactKind.Completed, "source-completed", 101, "handover-location", 7), order.Version);
        var handoverIdentity = Assert.Single(order.Handovers).Identity;
        order.AcceptHandover(handoverIdentity, "container-1", "destination-accepted", order.Version);
        var destinationIdentity = order.DispatchLeg(1, order.Version, "destination-command");
        order.ApplyFact(new(destinationIdentity, LegFactKind.Accepted, "destination-accepted"), order.Version);

        order.ApplyFact(new(destinationIdentity, LegFactKind.Started, "destination-location", 1, "destination-location", 1), order.Version);

        Assert.Equal("destination-location", order.ObservedLocation);
        Assert.Equal(1, order.ObservationSequence);
        Assert.Equal(1, order.ObservationLegSequence);
        Assert.Equal("pack-b", order.ObservationPackId);
        Assert.Equal(1, order.ObservationGeneration);
        var staleOldLegFact = new LegFact(sourceIdentity, LegFactKind.Completed, "late-old-leg-completion", 500, "stale-source-location", 7);
        Assert.Throws<TransportDomainException>(() => order.ApplyFact(staleOldLegFact, order.Version));
        Assert.Equal("destination-location", order.ObservedLocation);
        Assert.Equal(1, order.ObservationSequence);
    }

    private static TransportOrder CrossPackOrder(string transportId = "transport-1") => TransportOrder.Create(
        transportId,
        "container-1",
        "completion-1",
        TransportPlanner.Plan(
            "A",
            "Z",
            [
                new PackCoverage("pack-a", 3, ["A", "Gate-A"]),
                new PackCoverage("pack-b", 5, ["Gate-B", "Z"]),
            ],
            [new HandoverLink("link-1", 4, "pack-a", "Gate-A", "pack-b", "Gate-B", 0)]));

    private static TransportOrder SinglePackOrder() => TransportOrder.Create(
        "transport-1",
        "container-1",
        "completion-1",
        TransportPlanner.Plan("A", "B", [new PackCoverage("pack-a", 3, ["A", "B"])], []));
}
