# T15 transport planning and execution domain core

- Status: implemented and verified for this domain-only subset; T15 remains incomplete.
- Requirements: SCOPE-BUS-01, REQ-BUS-001..012, FUNC-BUS-001..003; domain portions of DTC-BUS-001..004 and BUS-TC-001..013.
- Authority: [module](../modules/orchestration.md), [detailed design](../detailed-design/orchestration.md), [contracts section 5](../contracts/01-business-and-execution-contracts.md), [T15 work package](../superpowers/plans/2026-10-23-wes-development-work-packages.md).

## Boundary and implementation

Continue the approved T15 design rather than extending the already delivered manual Jobs subset into an unapproved background identity. Orchestration owns a separate domain project with no WMS, Pack, Host or persistence dependency. This first subset implements deterministic planning and the ordered transport/Leg/handover state machine. It is not a dispatcher, trusted feedback adapter, database store or production capability.

Planning consumes explicit versioned Pack coverage and directed handover links supplied by a trusted future application adapter. Source equals destination yields no Leg and no equipment execution. Missing coverage, malformed or ambiguous configuration, invalid direction and unreachable destinations fail explicitly. Multiple valid paths use explicit nonnegative priority/cost and ordinal stable identity tie-breaking; no prefix-based ownership or implicit reverse link. Planned paths and versions are frozen and cannot change when input collections change.

The implemented comparison minimizes the sum of all selected Pack priorities and handover-link priorities, then compares the Pack identity sequence and link identity sequence segment-by-segment with ordinal string comparison. No business weight or production Pack coverage is installed. This consumes explicitly supplied metadata; it is not Pack-owned internal routing or proof that a physical path is available.

One transport has at most one active serial Leg. Dispatch admission requires the current aggregate version. Acceptance is not completion. An uncertain accept/result suspends the original Leg for query, never creates a replacement command. Only matching source Pack, Leg, version, command and container facts can advance execution. The domain validates identity and ordering; it does not authenticate a caller or assert physical freshness.

For cross-Pack execution, destination readiness alone does not activate the next Leg. A unique handover binds its two Legs, directed link/version and container. Source completion plus destination acceptance evidence for that same handover/version is required before execution custody transfers and the next Leg becomes dispatchable. Incomplete/Unknown handover retains unresolved custody and protection. Intermediate handovers never emit WMS inventory movement.

Cancellation records a request for an active or uncertain Leg. It cannot manufacture termination or clear Unknown. Confirmed safe termination stops unexecuted remaining Legs without erasing completed history. A valid completion racing cancellation is version checked and preserves physical completion; a stale conflicting fact is rejected for reconciliation. Physical transport completion and WMS synchronization are separate states: final completion creates pending synchronization, an explicit matching acknowledgement alone marks synchronized. No inventory quantity is stored or changed here.

The runtime handover identity must include its transport, container, exact two Legs and frozen link version, not just the reusable configuration link ID. Reusing the same container and link in another order cannot reuse the previous handover's acceptance. A confirmed transfer followed by cancellation before the next Leg is dispatched cancels that undispatched remainder locally; it does not wait forever for a Pack command that was never sent, erase source completion or discard known receiver custody.

Telemetry sequence ordering belongs to its source/execution stream, not a global counter across independent Packs. A later Leg's first sequence can be lower than its predecessor's final sequence. Late predecessor facts cannot overwrite a later Leg's observation. Domain validation establishes correlation and ordering only; current generation authentication and physical freshness remain the trusted adapter's responsibility.

## Implemented code and use

- [TransportPlanning](../../src/Modules/Orchestration/Domain/Transport/TransportPlanning.cs) owns the dependency-free immutable planning inputs/results and typed failures.
- [TransportOrder](../../src/Modules/Orchestration/Domain/Transport/TransportOrder.cs) owns serial dispatch admission, exact execution facts, transport-scoped runtime handover identity, cancellation, observation ordering and WMS synchronization marker.
- [Planning tests](../../tests/Modules/TransportTests.Planning.cs) and [execution tests](../../tests/Modules/TransportTests.Execution.cs) run in the existing Modules project. The solution and test project reference the new module; no Host registration is added.

Call the planner with an explicit coverage/link snapshot, create one owner aggregate, then use its current aggregate version for each transition. Dispatch returns the exact immutable execution identity required by normalized facts. Readiness/acceptance require the exact runtime handover identity exposed by that order, including its unique token and frozen two-Leg/link/container scope. A future durable owner must save and restore that original token; recreating an order is not a replay or recovery mechanism. Observed location is not a final posting command. Final completion leaves synchronization Pending until an explicit matching acknowledgement.

Duplicate evidence with identical contents does not advance the version again; conflicting reuse and stale commands fail explicitly without partial mutation. These are aggregate-local guarantees, not permanent database receipts. Source authentication, current permissions and physical evidence validity are not implied by constructing a public domain record.

## Tests and verification

Tests first exercise no-op/single-Pack/two-Pack planning, stable ties and directed-link rejection; then serial dispatch, strict fact correlation, duplicate/stale facts, two-sided handover in either evidence order, Unknown protection, cancellation/completion ordering and final pending synchronization. Public collections must not allow mutation of active domain state. Validation failures must not partially mutate an aggregate.

| Case | Requirement subset | Observable assertion |
|---|---|---|
| TC-T15-CORE-01 | BUS-TC-001/003/004/010 | Same-location creates no Leg; direct/cross-Pack paths freeze versions, use explicit priority then ordinal identity, reject reverse/malformed/duplicate configuration. |
| TC-T15-CORE-02 | BUS-TC-006/007/008/015 | Only current serial Leg dispatches; exact command/Pack/container/version required; duplicate evidence has no second transition; Unknown blocks replacement dispatch. |
| TC-T15-CORE-03 | BUS-TC-002/008/010 | Ready alone cannot activate; both evidence orders transfer custody exactly once; prior order's runtime handover identity cannot satisfy a new order. |
| TC-T15-CORE-04 | BUS-TC-008/009 | First-Leg failure blocks remainder; late source facts cannot overwrite newer observations or another Leg's source stream. |
| TC-T15-CORE-05 | BUS-TC-011/012 | Active cancellation is only a request; safe confirmed stop or undispatched remainder cancellation preserves completed history and custody. |
| TC-T15-CORE-06 | BUS-TC-013 | Final execution completion leaves WMS synchronization Pending until the matching acknowledgement; wrong/stale acknowledgement does not mutate state. |
| TC-T15-CORE-07 | BUS-TC-005/014 boundary | Input/collection mutation cannot alter the plan; aggregate versions reject stale writes. This is not database concurrency or cross-order container exclusion evidence. |

The existing xUnit Modules test project references the new dependency-free module and uses the solution's .NET 10/nullable/warnings-as-errors conventions. Focused behavioral RED/GREEN, architecture tests and Release solution build have been run; actual commands and results are in [200](200-t15-transport-domain-core-tests.md). No new external package, database connection, automatic migration, production endpoint, physical call, commit or push is part of this subset.

## Continuation decisions

1. Continue the approved T15 design with a domain-first subset instead of inventing automatic Jobs service subjects or Workflow management permissions. Those existing gates remain unchanged. The cost is that durable transport/adapters/UI still need subsequent delivery; the domain subset alone does not provide production readiness.
2. Minimize additive nonnegative supplied Pack/link priorities, then ordinal Pack/link identity paths. The approved plan requires an explicit stable choice but does not freeze operational weights. If operational preference differs, the future trusted planning adapter must use the confirmed comparison before dispatch is enabled; this subset installs no production weights or runtime capability.

## Remaining T15 work

Durable orders/Legs/Inbox/Outbox/operation receipts, cross-order container exclusion, transactional CAS/claim/recovery, current authorization, authenticated Pack facts, trusted WMS adapters and final posting delivery, HTTP/UI and real MySQL verification remain required. In-memory domain tests cannot prove cross-node exclusion, restart recovery, provider behavior or physical safety. T15 and its parent DTCs stay incomplete until those dependencies are implemented and verified.

No deployment behavior changes. Rollback removes the unused project/reference; there is no schema or data migration. Existing uncommitted announcement/cache/Jobs work is preserved.
