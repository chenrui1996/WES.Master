namespace Wes.Orchestration.Domain.Transport;

public enum TransportStatus
{
    Planned,
    Executing,
    Suspended,
    CancellationRequested,
    Completed,
    Failed,
    Cancelled,
}

public enum ExecutionLegStatus
{
    Pending,
    Dispatching,
    Accepted,
    Running,
    Unknown,
    Completed,
    Failed,
    CancellationRequested,
    Cancelled,
}

public enum HandoverStatus
{
    Pending,
    Unknown,
    Confirmed,
}

public enum CustodyKind
{
    AtPack,
    Unknown,
    None,
}

public enum WmsSynchronizationStatus
{
    NotReady,
    Pending,
    Synchronized,
    NotRequired,
}

public enum LegFactKind
{
    Accepted,
    Started,
    Completed,
    Failed,
    Unknown,
    CancellationConfirmed,
}

public sealed record ExecutionIdentity(string TransportId, int LegSequence, long LegVersion, string PackId, string CommandId, string ContainerId);

public sealed record RuntimeHandoverIdentity(
    Guid TokenId,
    string TransportId,
    string ContainerId,
    string LinkId,
    long LinkVersion,
    int FromLegSequence,
    int ToLegSequence,
    string FromPackId,
    string ToPackId);

public sealed record LegFact(
    ExecutionIdentity Identity,
    LegFactKind Kind,
    string EvidenceId,
    long ObservationSequence = 0,
    string? ObservedLocation = null,
    long SourceGeneration = 0);

public sealed record ExecutionCustody(CustodyKind Kind, string? PackId, string? HandoverId);

public sealed class ExecutionLeg
{
    internal ExecutionLeg(PlannedLeg plan)
    {
        Sequence = plan.Sequence;
        PackId = plan.PackId;
        PackVersion = plan.PackVersion;
        Source = plan.Source;
        Destination = plan.Destination;
    }

    public int Sequence { get; }
    public string PackId { get; }
    public long PackVersion { get; }
    public string Source { get; }
    public string Destination { get; }
    public ExecutionLegStatus Status { get; internal set; }
    public ExecutionIdentity? Identity { get; internal set; }
}

public sealed class TransportHandover
{
    internal TransportHandover(PlannedHandover plan, string transportId, string containerId, RuntimeHandoverIdentity? identity = null)
    {
        LinkId = plan.LinkId;
        LinkVersion = plan.LinkVersion;
        FromLegSequence = plan.FromLegSequence;
        ToLegSequence = plan.ToLegSequence;
        FromPackId = plan.FromPackId;
        FromLocation = plan.FromLocation;
        ToPackId = plan.ToPackId;
        ToLocation = plan.ToLocation;
        ContainerId = containerId;
        Identity = identity ?? new RuntimeHandoverIdentity(
            Guid.NewGuid(), transportId, containerId, plan.LinkId, plan.LinkVersion,
            plan.FromLegSequence, plan.ToLegSequence, plan.FromPackId, plan.ToPackId);
    }

    public RuntimeHandoverIdentity Identity { get; }
    public string LinkId { get; }
    public long LinkVersion { get; }
    public int FromLegSequence { get; }
    public int ToLegSequence { get; }
    public string FromPackId { get; }
    public string FromLocation { get; }
    public string ToPackId { get; }
    public string ToLocation { get; }
    public string ContainerId { get; }
    public bool ReadyToReceive { get; internal set; }
    public bool SourceCompleted { get; internal set; }
    public bool DestinationAccepted { get; internal set; }
    public string? DestinationEvidenceId { get; internal set; }
    public HandoverStatus Status { get; internal set; }
}

public sealed class TransportOrder
{
    private readonly List<ExecutionLeg> _legs;
    private readonly List<TransportHandover> _handovers;
    private readonly Dictionary<string, LegFact> _facts = new(StringComparer.Ordinal);
    private bool _cancellationRequested;

    private TransportOrder(
        string transportId,
        string containerId,
        string completionId,
        TransportPlan plan,
        IReadOnlyList<RuntimeHandoverIdentity>? handoverIdentities = null)
    {
        TransportId = transportId;
        ContainerId = containerId;
        CompletionId = completionId;
        _legs = plan.Legs.Select(leg => new ExecutionLeg(leg)).ToList();
        _handovers = plan.Handovers.Select((handover, index) =>
            new TransportHandover(handover, transportId, containerId, handoverIdentities?[index])).ToList();
        State = _legs.Count == 0 ? TransportStatus.Completed : TransportStatus.Planned;
        ActiveLegSequence = _legs.Count == 0 ? null : 0;
        Custody = _legs.Count == 0 ? new ExecutionCustody(CustodyKind.None, null, null) : new ExecutionCustody(CustodyKind.AtPack, _legs[0].PackId, null);
        WmsSynchronization = _legs.Count == 0 ? WmsSynchronizationStatus.NotRequired : WmsSynchronizationStatus.NotReady;
    }

    public string TransportId { get; }
    public string ContainerId { get; }
    public string CompletionId { get; }
    public long Version { get; private set; } = 1;
    public TransportStatus State { get; private set; }
    public int? ActiveLegSequence { get; private set; }
    public ExecutionCustody Custody { get; private set; } = new(CustodyKind.None, null, null);
    public WmsSynchronizationStatus WmsSynchronization { get; private set; }
    public string? ObservedLocation { get; private set; }
    public long ObservationSequence { get; private set; }
    public int? ObservationLegSequence { get; private set; }
    public string? ObservationPackId { get; private set; }
    public long ObservationGeneration { get; private set; }
    public IReadOnlyList<ExecutionLeg> Legs => _legs.AsReadOnly();
    public IReadOnlyList<TransportHandover> Handovers => _handovers.AsReadOnly();

    public static TransportOrder Create(string transportId, string containerId, string completionId, TransportPlan plan)
    {
        TransportDomainException.RequireIdentifier(transportId, nameof(transportId));
        TransportDomainException.RequireIdentifier(containerId, nameof(containerId));
        TransportDomainException.RequireIdentifier(completionId, nameof(completionId));
        ArgumentNullException.ThrowIfNull(plan);
        return new TransportOrder(transportId, containerId, completionId, plan);
    }

    internal static TransportOrder Rehydrate(
        string transportId,
        string containerId,
        string completionId,
        TransportPlan plan,
        IReadOnlyList<RuntimeHandoverIdentity> handoverIdentities)
    {
        TransportDomainException.RequireIdentifier(transportId, nameof(transportId));
        TransportDomainException.RequireIdentifier(containerId, nameof(containerId));
        TransportDomainException.RequireIdentifier(completionId, nameof(completionId));
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(handoverIdentities);
        if (handoverIdentities.Count != plan.Handovers.Count
            || handoverIdentities.Any(identity => identity is null || identity.TokenId == Guid.Empty)
            || handoverIdentities.Select(identity => identity.TokenId).Distinct().Count() != handoverIdentities.Count)
        {
            throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Stored runtime handover identities are incomplete or duplicated.");
        }

        for (var index = 0; index < handoverIdentities.Count; index++)
        {
            var identity = handoverIdentities[index];
            var handover = plan.Handovers[index];
            if (!string.Equals(identity.TransportId, transportId, StringComparison.Ordinal)
                || !string.Equals(identity.ContainerId, containerId, StringComparison.Ordinal)
                || !string.Equals(identity.LinkId, handover.LinkId, StringComparison.Ordinal)
                || identity.LinkVersion != handover.LinkVersion
                || identity.FromLegSequence != handover.FromLegSequence
                || identity.ToLegSequence != handover.ToLegSequence
                || !string.Equals(identity.FromPackId, handover.FromPackId, StringComparison.Ordinal)
                || !string.Equals(identity.ToPackId, handover.ToPackId, StringComparison.Ordinal))
            {
                throw new TransportDomainException(TransportFailure.InvalidConfiguration, "Stored runtime handover identity is outside its original plan scope.");
            }
        }

        return new TransportOrder(transportId, containerId, completionId, plan, handoverIdentities);
    }

    public ExecutionIdentity DispatchLeg(int sequence, long expectedVersion, string commandId)
    {
        RequireVersion(expectedVersion);
        TransportDomainException.RequireIdentifier(commandId, nameof(commandId));
        if (State is not (TransportStatus.Planned or TransportStatus.Executing)
            || ActiveLegSequence != sequence
            || sequence < 0
            || sequence >= _legs.Count)
        {
            throw Failure(TransportFailure.InvalidState, "Only the active serial Leg can be dispatched.");
        }

        var leg = _legs[sequence];
        if (leg.Status != ExecutionLegStatus.Pending
            || Custody.Kind != CustodyKind.AtPack
            || !string.Equals(Custody.PackId, leg.PackId, StringComparison.Ordinal))
        {
            throw Failure(TransportFailure.InvalidState, "The active Leg is not eligible for dispatch.");
        }

        var nextVersion = checked(Version + 1);
        var identity = new ExecutionIdentity(TransportId, sequence, nextVersion, leg.PackId, commandId, ContainerId);
        leg.Identity = identity;
        leg.Status = ExecutionLegStatus.Dispatching;
        State = TransportStatus.Executing;
        Version = nextVersion;
        return identity;
    }

    public void ApplyFact(LegFact fact, long expectedVersion)
    {
        RequireVersion(expectedVersion);
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(fact.Identity);
        TransportDomainException.RequireIdentifier(fact.EvidenceId, nameof(fact.EvidenceId));
        if (fact.ObservationSequence < 0 || fact.SourceGeneration < 0 || !Enum.IsDefined(fact.Kind))
        {
            throw Failure(TransportFailure.InvalidConfiguration, "Leg fact kind or observation sequence is invalid.");
        }

        if (fact.ObservedLocation is not null)
        {
            TransportDomainException.RequireIdentifier(fact.ObservedLocation, nameof(fact.ObservedLocation));
        }

        if (_facts.TryGetValue(fact.EvidenceId, out var previous))
        {
            if (previous == fact)
            {
                return;
            }

            throw Failure(TransportFailure.IdentityMismatch, "An evidence identifier cannot be reused for a different fact.");
        }

        if (!TryGetLeg(fact.Identity.LegSequence, out var leg)
            || leg.Identity is null
            || leg.Identity != fact.Identity)
        {
            throw Failure(TransportFailure.IdentityMismatch, "Leg fact does not match the current Pack, command, Leg, version, or container.");
        }

        EnsureCanApply(leg, fact.Kind);
        _facts.Add(fact.EvidenceId, fact);
        ApplyObservation(fact, leg);

        switch (fact.Kind)
        {
            case LegFactKind.Accepted:
                leg.Status = ExecutionLegStatus.Accepted;
                ResumeIfQueried();
                break;
            case LegFactKind.Started:
                leg.Status = ExecutionLegStatus.Running;
                ResumeIfQueried();
                break;
            case LegFactKind.Unknown:
                leg.Status = ExecutionLegStatus.Unknown;
                Custody = new ExecutionCustody(CustodyKind.Unknown, null, null);
                State = _cancellationRequested ? TransportStatus.CancellationRequested : TransportStatus.Suspended;
                break;
            case LegFactKind.Failed:
                leg.Status = ExecutionLegStatus.Failed;
                ActiveLegSequence = null;
                Custody = new ExecutionCustody(CustodyKind.Unknown, null, null);
                State = TransportStatus.Failed;
                break;
            case LegFactKind.CancellationConfirmed:
                ApplyCancellationConfirmation(leg);
                break;
            case LegFactKind.Completed:
                ApplyCompletion(leg);
                break;
            default:
                throw Failure(TransportFailure.InvalidConfiguration, "Unsupported Leg fact.");
        }

        Version = checked(Version + 1);
    }

    public void MarkHandoverReady(RuntimeHandoverIdentity identity, long expectedVersion)
    {
        RequireVersion(expectedVersion);
        var handover = FindHandover(identity);

        if (handover.ReadyToReceive)
        {
            return;
        }

        RequireNonterminal();
        handover.ReadyToReceive = true;
        Version = checked(Version + 1);
    }

    public void AcceptHandover(RuntimeHandoverIdentity identity, string containerId, string evidenceId, long expectedVersion)
    {
        RequireVersion(expectedVersion);
        TransportDomainException.RequireIdentifier(evidenceId, nameof(evidenceId));
        var handover = FindHandover(identity);
        if (!string.Equals(handover.ContainerId, containerId, StringComparison.Ordinal))
        {
            throw Failure(TransportFailure.IdentityMismatch, "Handover acceptance does not match its bound container.");
        }

        if (handover.DestinationAccepted)
        {
            if (string.Equals(handover.DestinationEvidenceId, evidenceId, StringComparison.Ordinal))
            {
                return;
            }

            throw Failure(TransportFailure.IdentityMismatch, "A handover cannot be accepted with conflicting evidence.");
        }

        RequireNonterminal();
        handover.DestinationAccepted = true;
        handover.DestinationEvidenceId = evidenceId;
        CompleteHandoverIfReady(handover);
        Version = checked(Version + 1);
    }

    public void RequestCancellation(long expectedVersion)
    {
        RequireVersion(expectedVersion);
        if (State is TransportStatus.Completed or TransportStatus.Failed or TransportStatus.Cancelled)
        {
            throw Failure(TransportFailure.InvalidState, "A terminal transport cannot be cancelled.");
        }

        if (State == TransportStatus.Planned)
        {
            foreach (var pending in _legs.Where(leg => leg.Status == ExecutionLegStatus.Pending))
            {
                pending.Status = ExecutionLegStatus.Cancelled;
            }

            ActiveLegSequence = null;
            Custody = new ExecutionCustody(CustodyKind.None, null, null);
            State = TransportStatus.Cancelled;
            _cancellationRequested = true;
            Version = checked(Version + 1);
            return;
        }

        _cancellationRequested = true;
        if (ActiveLegSequence is int sequence)
        {
            var active = _legs[sequence];
            if (active.Status == ExecutionLegStatus.Pending)
            {
                CancelPendingLegs();
                ActiveLegSequence = null;
                State = TransportStatus.Cancelled;
                Version = checked(Version + 1);
                return;
            }

            if (active.Status is ExecutionLegStatus.Dispatching or ExecutionLegStatus.Accepted or ExecutionLegStatus.Running)
            {
                active.Status = ExecutionLegStatus.CancellationRequested;
            }
        }

        State = TransportStatus.CancellationRequested;
        Version = checked(Version + 1);
    }

    public void AcknowledgeWmsSynchronization(string completionId, long expectedVersion)
    {
        RequireVersion(expectedVersion);
        if (WmsSynchronization == WmsSynchronizationStatus.Synchronized
            && string.Equals(CompletionId, completionId, StringComparison.Ordinal))
        {
            return;
        }

        if (WmsSynchronization != WmsSynchronizationStatus.Pending || State != TransportStatus.Completed)
        {
            throw Failure(TransportFailure.InvalidState, "WMS synchronization is not pending.");
        }

        if (!string.Equals(CompletionId, completionId, StringComparison.Ordinal))
        {
            throw Failure(TransportFailure.IdentityMismatch, "WMS acknowledgement does not match the final completion.");
        }

        WmsSynchronization = WmsSynchronizationStatus.Synchronized;
        Version = checked(Version + 1);
    }

    private void EnsureCanApply(ExecutionLeg leg, LegFactKind kind)
    {
        if (State is TransportStatus.Completed or TransportStatus.Failed or TransportStatus.Cancelled)
        {
            throw Failure(TransportFailure.InvalidState, "Terminal transport facts cannot advance execution.");
        }

        var allowed = kind switch
        {
            LegFactKind.Accepted => (leg.Status is ExecutionLegStatus.Dispatching or ExecutionLegStatus.Unknown) && !_cancellationRequested,
            LegFactKind.Started => (leg.Status is ExecutionLegStatus.Accepted or ExecutionLegStatus.Unknown) && !_cancellationRequested,
            LegFactKind.Completed => leg.Status is ExecutionLegStatus.Accepted or ExecutionLegStatus.Running or ExecutionLegStatus.CancellationRequested or ExecutionLegStatus.Unknown,
            LegFactKind.Failed => leg.Status is ExecutionLegStatus.Dispatching or ExecutionLegStatus.Accepted or ExecutionLegStatus.Running or ExecutionLegStatus.CancellationRequested or ExecutionLegStatus.Unknown,
            LegFactKind.Unknown => leg.Status is ExecutionLegStatus.Dispatching or ExecutionLegStatus.Accepted or ExecutionLegStatus.Running or ExecutionLegStatus.CancellationRequested or ExecutionLegStatus.Unknown,
            LegFactKind.CancellationConfirmed => _cancellationRequested && (leg.Status is ExecutionLegStatus.CancellationRequested or ExecutionLegStatus.Unknown),
            _ => false,
        };
        if (!allowed)
        {
            throw Failure(TransportFailure.InvalidState, "Leg fact is out of order or conflicts with cancellation.");
        }
    }

    private void ApplyCompletion(ExecutionLeg leg)
    {
        leg.Status = ExecutionLegStatus.Completed;
        if (leg.Sequence == _legs.Count - 1)
        {
            ActiveLegSequence = null;
            Custody = new ExecutionCustody(CustodyKind.None, null, null);
            State = TransportStatus.Completed;
            WmsSynchronization = WmsSynchronizationStatus.Pending;
            _cancellationRequested = false;
            return;
        }

        var handover = _handovers.Single(item => item.FromLegSequence == leg.Sequence);
        handover.SourceCompleted = true;
        ActiveLegSequence = null;
        if (handover.DestinationAccepted)
        {
            CompleteHandoverIfReady(handover);
        }
        else
        {
            handover.Status = HandoverStatus.Unknown;
            Custody = new ExecutionCustody(CustodyKind.Unknown, null, handover.LinkId);
            State = _cancellationRequested ? TransportStatus.CancellationRequested : TransportStatus.Suspended;
        }
    }

    private void CompleteHandoverIfReady(TransportHandover handover)
    {
        if (!handover.SourceCompleted || !handover.DestinationAccepted)
        {
            return;
        }

        handover.Status = HandoverStatus.Confirmed;
        Custody = new ExecutionCustody(CustodyKind.AtPack, handover.ToPackId, handover.LinkId);
        if (_cancellationRequested)
        {
            CancelPendingLegs();
            ActiveLegSequence = null;
            State = TransportStatus.Cancelled;
            return;
        }

        ActiveLegSequence = handover.ToLegSequence;
        State = TransportStatus.Executing;
    }

    private void ApplyCancellationConfirmation(ExecutionLeg leg)
    {
        leg.Status = ExecutionLegStatus.Cancelled;
        CancelPendingLegs();
        ActiveLegSequence = null;
        if (Custody.Kind != CustodyKind.Unknown)
        {
            Custody = new ExecutionCustody(CustodyKind.Unknown, null, null);
        }

        State = TransportStatus.Cancelled;
    }

    private void CancelPendingLegs()
    {
        foreach (var pending in _legs.Where(leg => leg.Status == ExecutionLegStatus.Pending))
        {
            pending.Status = ExecutionLegStatus.Cancelled;
        }
    }

    private void ApplyObservation(LegFact fact, ExecutionLeg leg)
    {
        if (fact.ObservationSequence == 0 && fact.ObservedLocation is null)
        {
            return;
        }

        var isNewerLeg = ObservationLegSequence is null || leg.Sequence > ObservationLegSequence.Value;
        var isNewerGeneration = leg.Sequence == ObservationLegSequence && fact.SourceGeneration > ObservationGeneration;
        var isNewerSequence = leg.Sequence == ObservationLegSequence
            && fact.SourceGeneration == ObservationGeneration
            && fact.ObservationSequence > ObservationSequence;
        if (!isNewerLeg && !isNewerGeneration && !isNewerSequence)
        {
            return;
        }

        ObservationLegSequence = leg.Sequence;
        ObservationPackId = leg.PackId;
        ObservationGeneration = fact.SourceGeneration;
        ObservationSequence = fact.ObservationSequence;
        if (fact.ObservedLocation is not null || isNewerLeg || isNewerGeneration)
        {
            ObservedLocation = fact.ObservedLocation;
        }
    }

    private void ResumeIfQueried()
    {
        if (State == TransportStatus.Suspended)
        {
            State = TransportStatus.Executing;
        }
    }

    private TransportHandover FindHandover(RuntimeHandoverIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var handover = _handovers.FirstOrDefault(item => item.Identity.TokenId == identity.TokenId);
        if (handover is null || handover.Identity != identity)
        {
            throw Failure(TransportFailure.IdentityMismatch, "Runtime handover identity does not match this transport and its planned Legs.");
        }

        return handover;
    }

    private bool TryGetLeg(int sequence, out ExecutionLeg leg)
    {
        if (sequence >= 0 && sequence < _legs.Count)
        {
            leg = _legs[sequence];
            return true;
        }

        leg = null!;
        return false;
    }

    private void RequireVersion(long expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw Failure(TransportFailure.VersionConflict, "Transport version does not match.");
        }
    }

    private void RequireNonterminal()
    {
        if (State is TransportStatus.Completed or TransportStatus.Failed or TransportStatus.Cancelled)
        {
            throw Failure(TransportFailure.InvalidState, "Terminal transport cannot accept new handover evidence.");
        }
    }

    private static TransportDomainException Failure(TransportFailure failure, string message) => new(failure, message);
}
