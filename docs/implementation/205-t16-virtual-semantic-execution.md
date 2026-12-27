# T16 isolated virtual semantic execution

- Status: isolated software slice independently verified in [206](206-t16-virtual-semantic-execution-tests.md), after [verified WMS integration](204-t15-wms-transport-integration-tests.md); full T16 remains open.
- Authority: REQ-DEV-001..010, FUNC-DEV-001..004, software portions of DTC-DEV-001..007, RULE-23/PAR-11, [DeviceComm](../modules/device-communication.md), [detailed design](../detailed-design/device-communication.md), [semantic identity contracts](../contracts/01-business-and-execution-contracts.md), and T16 in the [work packages](../superpowers/plans/2026-10-23-wes-development-work-packages.md).
- The explicit virtual realm is an isolated software fixture. No real protocol/endpoint, physical write, production registration or safety claim is authorized.

Parent review of the initial implementation identified pre-lock execution reads during concurrent advance/reconciliation, static target snapshots that could not observe later changes or execute edge conditions, incomplete post-dispatch deadline/cancellation evidence, malformed-input/history guards and swallowed errors. Two bounded repair rounds retained actual behavioral RED/GREEN. Final parent verification: MySQL169 (37 device +132 transport), module/domain30, architecture29, Route228, Release0/0, changed format and pinned EF no drift; see [206](206-t16-virtual-semantic-execution-tests.md).

Scoped repair re-review verified serialized/current-command-bound virtual observations and query IO, progression after multiple observations per sequence step, explicit original-command reconciliation after timeout, and an actual monitor-before-read phase boundary. A timeout alone never releases protection or permanently disables evidenced recovery. Recovery never dispatches a later step.

## 1. Owner and execution boundary

Implement DeviceIntegration as its own module, persistence owner and dependency-free public semantic contracts. Do not reference WMS/Orchestration/Pack private persistence or advance their tasks/stock. Reuse existing project/provider conventions; no generic workflow engine or event-store framework.

Public semantic command/feedback identities freeze operation/execution/step/command/device, capability/configuration version, source generation/sequence and original correlation references. Pack grant/epoch references, when carried, remain opaque references: DeviceIntegration does not issue Route grants or claim an unverified protocol fence. Replies distinguish unsupported, unverified/disabled, accepted, awaiting, completed, failed and unknown. Acceptance/ACK is not observed completion.

The internal owner fixes nonempty trusted tenant, actor and writer-instance context. These are service integration identities, not user permissions. Mandatory point/capability allowlists, mode/interlock restrictions and configured bounds apply before any virtual write. No user HTTP endpoints, Platform grants, Host defaults, automatic scheduling or production configuration are added.

## 2. Immutable configuration and bounded rules

Configuration freezes device/connection/point identities, read/write access, typed values/ranges, capability version, explicit virtual timing/IO limits and supported query/dedup/stop semantics. No borrowed Job timeout, assumed freshness, guessed PLC address or default-success capability. Missing required inputs reject the dependent action with zero effects. Virtual fixture parameters cannot be promoted or interpreted as verified physical parameters.

Publish immutable rule versions and retain the original version for every execution. Support the approved Monitor, MonitorThenRead, WriteThenAwait and finite Sequence forms using a small typed whitelist, not scripts/reflection/arbitrary code. Conditions use the approved typed comparison/edge operators and bounded all/any composition. Reject unknown operations, illegal point/type/value/access, more than **32 steps**, nested sequences/unbounded loops, missing per-step await or total timeout. Exactly 32 legal steps with complete explicit fixture inputs must be usable. Do not impose undocumented physical address semantics.

An explicit run/advance/query API suffices for this slice; no periodic hosted loop is implied. Concurrent triggers must not create overlapping active executions of the same protected scope, and periodic monitoring must not silently accumulate unbounded runs.

## 3. Durable before write; truthful virtual target

Persist original execution/rule snapshot/step/command identity and expected state BEFORE calling the semantic adapter. Durable admission, permanent semantic operation receipt and audit commit atomically. Replaying a receipt returns its original result, not a newly created execution or current-state substitute.

The virtual target must model a separate effect/ack boundary: its original command/effect/query evidence survives owner restart and a later owner-save failure. Do not keep target effects in the owner transaction and then call database rollback proof of physical rollback. A small owner-local virtual target ledger committed through an independent unit of work is acceptable; it must be clearly virtual, not a generic broker or real driver.

Loss of reply after the target effect, failure to persist the reply, caller cancellation and timeout cannot automatically issue a second write or skip await. Query/reconcile the original command and advance only from its correctly correlated, current-generation evidence. Retain Unknown/protection when query/stop is unverified or unavailable. An actual negative/not-found query may only permit behavior justified by the explicitly verified virtual capability; never apply that conclusion to a real device.

Feedback cannot update a different device/command/step/execution, use an old connection generation to satisfy a current await, or overwrite newer point telemetry with an older sequence. Connection generation increases on reconnect. Keep original late facts distinguishable from current point state; do not turn missing/unknown values into zero/healthy.

## 4. Writer and recovery protection

Use actual MySQL ownership/CAS and a persisted writer fence for the initial single-writer guarantee, not a process-local lock. A second writer must be rejected before adapter write/open. This database fence is not evidence that a real PLC understands fencing. Do not borrow the Route epoch as a verified protocol fence.

Do not expire writer/active-command protection by TTL while a result is unknown. Explicit release/takeover requires original-command reconciliation and the virtual target's actual evidence; no blind reset or hidden redispatch after restart. Serialize the declared connection IO limit and preserve frozen execution/configuration identities during recovery.

Cancellation is a request until the configured virtual target proves the required termination; absent verified stop, retain Unknown/protection. Definition update, elapsed deadline or client disconnect must not release an unresolved command.

## 5. Persistence and validation

Use existing EF/MySQL versions, owner prefix `dev_*`, history `__WesDeviceIntegrationMigrations`, tenant-leading keys, binary GUIDs and actual provider collation annotations. Guard immutable definitions/snapshots/command semantics/receipts/audits through every SaveChanges overload. Reject dirty/local/ambient units of work before clearing unchanged tracking; after another owner commits, load current state under the appropriate lock.

Use the existing authorized `wes_test` fixture only; never display connection secrets. Add manifests before restore. Use local manifest-pinned EF 10.0.7, generate/review incremental Up/Down SQL, apply Up only in the fixture, never execute Down, and check model drift.

| Case | Required software evidence |
| --- | --- |
| DEV-CORE-01 | Typed capabilities/values and point whitelist; read-only/denied/disabled/unverified/missing configuration reject before target effects. |
| DEV-CORE-02 | 32 legal steps accepted; 33, nested sequence, unbounded/unknown operation, missing await/total limits and illegal type/range rejected without execution effects. |
| DEV-CORE-03 | Immutable rule v1 continues after v2 publication; original operation recovery and changed actor/body/version binding; no overlapping protected trigger. |
| DEV-CORE-04 | Target observes a committed original command before writing; normal write then actual current-generation await, not ACK-only completion. |
| DEV-CORE-05 | Target applied/ACK lost, duplicate/out-of-order feedback, owner-save failure and cancellation: original query recovery, effect at most once, no automatic resend or step skip. |
| DEV-CORE-06 | Old generation/wrong identity/old sequence cannot complete current await or overwrite current telemetry; a fresh owner reconstructs original identities/evidence. |
| DEV-CORE-07 | Deterministically overlapping real MySQL writers/triggers yield one eligible owner; unresolved Unknown blocks release/new writes until explicit evidenced recovery. |
| DEV-CORE-08 | Exact injected virtual deadlines/IO bounds, no-stop/unavailable-query behavior, tenant isolation, failure rollback before effects and immutable/dirty/ambient guards. |

Use behavioral RED/GREEN and actual persisted counts, deterministic barriers and controlled time/faults. Keep virtual target effects and owner facts separately observable. Existing domain/owner/WMS integration and architecture tests must remain green; run targeted covering suites, Release, changed-source format and EF no-drift. A pure/domain test cannot substitute for provider concurrency or effect-before-ack recovery.

## 6. Not accepted by this slice

Real Modbus/Step7 addresses/drivers, production source authentication/network fencing, actual device clocks/freshness/physical stop, user-authorized configuration/diagnostic pages, SignalR/channels, hosted scans, Pack/Route/Orchestration integration and field acceptance remain separate work. There is no default real adapter or production Promote path. Do not mark full DTC/VAL-08, physical Single Writer, complete T16 or the whole project passed from virtual fixtures.
