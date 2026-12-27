# T15 durable transport owner

- Status: internal owner implemented and independently verified; [202](202-t15-durable-transport-owner-tests.md) records 44 real-MySQL owner tests, domain/WMS 25, architecture 29, Release 0 warnings/errors, formatting and pinned EF no-drift. Continuation of [199](199-t15-transport-domain-core.md); full T15 remains incomplete.
- Authority: REQ-BUS-001..012, FUNC-BUS-001..003, domain/persistence portions of DTC-BUS-001..004; [T15 work package](../superpowers/plans/2026-10-23-wes-development-work-packages.md), [owner contracts](../contracts/01-business-and-execution-contracts.md).
- No production/physical access or new management permission grant is authorized by this owner-local slice.

## Implementation boundary

Persist actual transport orders and their existing domain transitions in Orchestration's own real MySQL storage. Do not copy the state machine into EF entity setters or modify WMS/Pack private persistence. A small immutable initial plan plus typed transition journal may replay the existing domain rules on a fresh owner; save the original runtime handover tokens, never regenerate them on load. This is owner-local persistence, not a generic event-sourcing framework.

Each owner fixes a nonempty trusted tenant and explicit internal actor. These are integration context, not caller assertions or user authorization. There is no HTTP/UI/Host registration until current Platform authorization is implemented. No fake service identity, background worker, automatic migration or Pack adapter is introduced.

## Durable guarantees

- Create binds the original intent/execution reference, container, immutable plan and completion identity. Tenant plus original intent, tenant plus original execution and tenant plus completion identity are independently unique: changing an intent must not duplicate the original execution or defer an original completion collision until physical execution has finished. Same operation and exact semantic body return the original immutable receipt; changed actor/action/target/body/version conflicts.
- Every successful new command records an owner-local immutable operation receipt and audit with its order/journal changes in one transaction. Original-operation recovery does not return a newly fabricated current outcome. A separate read reconstructs current state.
- Expected aggregate version is checked after the owner lock. Two nodes cannot dispatch the same Pending Leg, apply different competing facts to the same version or create two active orders for a protected container.
- Container exclusion spans orders and revisions. Unknown, Failed, incomplete handover and Completed/PendingSync remain protected. Release only after final matching WMS synchronization or cancellation proven never dispatched; partial physical movement/unknown custody cannot be converted into a free container.
- Durable dispatch admission writes the exact original command identity to a pending Outbox in the same transaction, before any adapter may be called. No transport is sent by this slice. Final execution completion writes one original final-completion Outbox identity; intermediate handover writes no inventory completion. Replaying a receipt must not duplicate journal, audit or Outbox.
- Reads and all EF query filters are tenant-scoped. Histories/receipts/audits/initial plan/Outbox semantic payload are immutable. Unsafe dirty/ambient scopes reject. Cancellation and provider failure before commit leave no partial order/claim/journal/receipt/audit/Outbox.
- Unknown/malformed stored journal or missing required initial identities explicitly fails reconstruction; never replace it with an empty/healthy order.

The simplest initial concurrency protocol may use a tenant-local MySQL transactional mutex acquired before reading mutable owner state. It is not a throughput claim. Serialization cost and growing replay history remain performance work; no lease, TTL or restart clears protection.

## Verification

Write focused behavioral RED/GREEN against the authorized `wes_test` fixture only. Required cases cover original permanent replay/mismatch, separate tenants, competing same-intent/container creates, competing same-version dispatch, fresh-owner replay with identical runtime handover/command identities, Unknown and pending-sync exclusion, final synchronization/no-dispatch safe release, actual rollback/cancellation and immutable guards across SaveChanges overloads. Assert database effect counts and exact state, not just successful method returns.

| Owner verification case | Required observable result |
| --- | --- |
| DUR-01 Original admission and permanent recovery | Separate original-intent/execution uniqueness; replay after later progress returns the original receipt, with unchanged journal/audit/Outbox counts. |
| DUR-02 Operation binding and isolation | Changed actor/action/target/body/version rejects the reused operation; a different tenant cannot read or collide with the original tenant's objects. |
| DUR-03 Concurrent admissions | Overlapping fresh owners cannot create competing active orders for one protected container or duplicate an original intent/execution. |
| DUR-04 Concurrent transitions | Two distinct commands using one expected version yield at most one new transition and dispatch Outbox. Exact-operation replay has one original command identity. |
| DUR-05 Restart and handover identity | A fresh owner reconstructs identical plan, runtime handover token, command identity, versions, observations, custody and synchronization state. |
| DUR-06 Cross-order protection | Unknown, Failed, incomplete handover, partially moved cancellation and Completed/PendingSync cannot admit another order for that container. |
| DUR-07 Proven safe release | Never-dispatched cancellation and matching final WMS synchronization release protection; replay of an old operation cannot release a newer claim. |
| DUR-08 Atomic failure | Injected provider failure and cancellation before commit leave no partial order/claim/journal/receipt/audit/Outbox effects. |
| DUR-09 Owner integrity | Dirty/ambient scopes reject; every SaveChanges overload rejects historical mutation/deletion; malformed stored identities or journal fail explicitly on fresh reconstruction. |
| DUR-10 Complete durable cross-Pack flow | Two serial Legs retain their two distinct original dispatch Outbox messages across fresh owners, with no intermediate WMS completion and exactly one final completion. Reusing an otherwise clean context after another owner progresses must read the actual current version. |
| DUR-11 Exact database identity | Identity inputs cannot exploit provider PAD SPACE equality to alias ordinal-different identifiers; duplicate transport/completion identities reject before execution. |

These obligations are mapped to actual results and corrections in [202](202-t15-durable-transport-owner-tests.md). Concurrency evidence must establish actual overlap (for example with command interceptors/barriers); merely scheduling two tasks is not evidence that the intended lock/uniqueness race occurred. Outbox admission is not broker delivery, Pack acceptance, physical completion, or an inventory write.

Use the existing EF/MySQL versions and migration factory patterns, owner history `__WesOrchestrationMigrations`, and `bus_*` owner table prefix. Change manifests before restore. Generate/review incremental Up and Down SQL, apply Up only through the authorized test fixture, never execute Down, and verify model drift. Covering domain/real-provider/architecture tests, Release build and changed-source format must pass.

Independent actual test evidence is in [202](202-t15-durable-transport-owner-tests.md). Existing announcement/cache/manual-Jobs/domain work is preserved; no commits/pushes/merges.

## Remaining integration

This owner persists pending dispatch/completion messages but does not publish them. Trusted Pack accept/query/authenticated facts, WMS adapter verification/delivery, current user authorization, HTTP and the named transport/handover pages remain required. Actual WMS integration is the next [203](203-t15-wms-transport-integration.md) implementation slice, not a result of these fixtures. Do not declare complete T15, live equipment support, cross-module E2E or production safety from owner fixtures.
