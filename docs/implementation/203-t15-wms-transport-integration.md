# T15 explicit WMS / Orchestration integration

- Status: implemented and independently verified; [204](204-t15-wms-transport-integration-tests.md) records real MySQL 132 (new integration 16 + owner 44 + existing WMS transport 72), domain 25, architecture 29, Release 0 warnings/errors, formatting and both owners' pinned EF no-drift. Follows the verified internal [durable owner](201-t15-durable-transport-owner.md); full T15 remains open.
- Authority: REQ-BUS-001..012, FUNC-BUS-001..003, [WMS transport boundary](179-t09-durable-inbound-transport-design.md), [business contracts](../contracts/01-business-and-execution-contracts.md), and T15 in the [work packages](../superpowers/plans/2026-10-23-wes-development-work-packages.md).
- This slice implements actual software-to-software admission, completion verification and inventory synchronization, not equipment execution.

## Boundary and contracts

Use an Orchestration-owned public contracts project for immutable versioned intent, acceptance and completion contracts and an explicit internal integration interface. WMS may reference that contracts project only, never Orchestration Infrastructure, DbContext, private entities or tables. Orchestration must not read or write WMS private persistence. Reuse the existing WMS `IInboundTransportAdapter` / `WmsInboundTransportWorker`; do not introduce a second inventory completion path.

An explicitly constructed WMS adapter maps the complete original WMS envelope to the public contract and authenticates a result by consulting the actual trusted Orchestration owner. Neither a producer string nor a caller-supplied completion object establishes trust. Fix nonempty trusted tenant and service actor in each owner. There are no new user permissions, HTTP routes, Host defaults, automatic workers, production configuration or physical calls.

Planning uses an explicitly supplied immutable capability/handover configuration; it is not guessed from identifiers and is not fake Pack readiness. The owner uses the existing planner and domain. Admission freezes its original plan and runtime handover tokens. An exact accepted-intent replay must recover the original acceptance even if planning configuration later changes or is unavailable; it must not plan again.

## Original admission

Bind every original WMS envelope field, including event/schema/tenant/intent/document/line/execution/warehouse/container/item/batch/source/target/quantity/unit/precision/policy/original actor/correlation/causation/time. Do not silently drop fields or use current projections as original-input recovery.

Store the immutable original association and any original generated transport/completion/event/recovery identities with the order in the same Orchestration transaction as the permanent operation receipt, audit and container claim. No create-then-save-association gap, external transaction bypass, private-table read by WMS or deterministic recreation of runtime handover tokens. Extend the existing owner narrowly; share its creation invariants and tenant mutex rather than adding another state machine.

Changing any original field under an existing event/intent/execution identity conflicts. Tenant/original identity/version/quantity/location validation must fail explicitly. A same-location WMS no-transport receipt remains on the existing WMS path, not a fabricated equipment completion.

## Final synchronization

Only the actual final durable Leg completion produces an eligible immutable completion. Bind it to the original intent/execution/transport/container/source/final location and original completion/event identity, persisted final evidence and original recorded completion time. Intermediate source completion or destination readiness/acceptance is not final completion.

For WMS-bound final-Leg Completed facts, the original exact destination must be supplied as observed-location evidence and checked BEFORE committing the transition. Missing/mismatched location rejects without making the order terminal, so a correct trusted completion can follow. Generic/domain optional-telemetry behavior is unchanged; do not infer missing evidence or turn a rejected fact into a successful completion.

Verification must compare the complete original request and the complete completion against the owner's durable association and original final result. Changed evidence/location/producer/time/identity, missing original association, cross-tenant inputs, unknown/failed/incomplete execution and arbitrary generic orders reject; database unavailability is not a verified outcome.

Provide an explicit in-process coordinator or equivalent typed entrypoint:

1. Dispatch the existing durable WMS intent through its existing worker and the trusted adapter.
2. Obtain the actual original eligible completion from Orchestration, then call the existing WMS worker to verify and apply it.
3. Only WMS `Applied` or exact original `Replayed` permits Orchestration's matching synchronization acknowledgement. `PendingSync`, unavailable, conflict and rejected retain protection.

These are separate owner transactions. Crash after Orchestration admission but before WMS association must recover the original acceptance; crash after WMS inventory commit but before Orchestration acknowledgement must recover the original WMS result, never move inventory twice. Keep original acknowledgement operation/result identities stable across recovery. No cross-owner distributed transaction or owner-private EF sharing.

Outbox admission and explicit in-process synchronization do not implement a broker publisher, Pack adapter or background delivery lifecycle. Keep those claims separate. No manual force-completion endpoint or default-success adapter is introduced.

## Verification obligations

Behavioral RED/GREEN uses real authorized `wes_test` owner fixtures, fresh tenants and original WMS stock/execution setup. Do not use EF InMemory or call an adapter fake and label it cross-owner integration.

| Case | Required result |
| --- | --- |
| INT-01 Original durable admission | Actual WMS intent associates with exactly one actual Orchestration order/claim; complete original fields remain bound. |
| INT-02 Admission recovery | Lost acceptance/restart, changed configuration and unavailable planning on retry recover original identities without duplicate effects; changed envelope rejects. |
| INT-03 Trust boundary | Wrong tenant/original field/transport/completion/producer/evidence/time/location or incomplete order cannot authenticate completion. |
| INT-04 Final-only inventory movement | A real two-Leg owner fixture creates two original commands; intermediate completion moves no WMS stock; final verification commits the original WMS transfer once. |
| INT-05 Pending synchronization | Missing/blocked legal target remains PendingSync with protections; repairing the WMS prerequisite synchronizes without another transport. |
| INT-06 Commit/recovery gap | Failure between WMS inventory commit and Orchestration acknowledgement leaves recoverable protection; retry preserves the original inventory posting and safely acknowledges once. |
| INT-07 Atomicity and isolation | Admission failure/cancellation leaves no partial original association/order; separate tenants and overlapping original admissions cannot alias identities. |

Domain facts in these fixtures are explicit trusted test inputs, not evidence that a Pack or physical device supplied them. Re-run the durable owner, covering existing WMS transport/provider tests, architecture, Release build, changed-source format and local pinned EF no-drift. Generate/review incremental Up/Down SQL, apply Up only through the authorized test fixture, never execute Down. Preserve all unrelated dirty work; no commit/push/merge.

## Still required

Trusted Pack accept/query/authenticated facts, virtual-device/Pack execution, user-authorized management/query pages, broker publication, other WMS business transport paths and physical/site acceptance remain separate work. This slice must not close all T15, all WMS transport scenarios or the full project.

Independent results and the five reviewed corrections are in [204](204-t15-wms-transport-integration-tests.md). The next dependency-ordered slice is [205 virtual semantic execution](205-t16-virtual-semantic-execution.md), not a physical capability inferred from these WMS fixtures.
