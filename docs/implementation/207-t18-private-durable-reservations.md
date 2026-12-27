# T18 per-Pack durable reservation authority: isolated software slice

- Status: implementation starting after [verified virtual semantic execution](206-t16-virtual-semantic-execution-tests.md).
- Authority: approved T18, [ADR-0001](../adr/ADR-0001-route-reservation-authority.md), [MySQL-first ADR-0002](../adr/ADR-0002-mysql-first-implementation.md), [Route detailed design](../detailed-design/route.md), RULE-13/18/20 and the [existing pure kernel](07-route-kernel.md).
- This refines the already approved architecture, not a new central Route service. No production grant/dispatch, physical evidence, Host/default readiness, user endpoint or UI is authorized by this slice.

Parent review of the initial implementation is not acceptance. It requires removal of an unevidenced boolean/string Unknown-resolution path, complete policy/epoch/writer/alias-operation binding, narrower edge-capacity and version-local logical checks, complete protected-history validation, time/input boundaries and monotonic fencing guards. A bounded repair with retained behavioral RED/GREEN is in progress; initial agent-reported counts do not close RES-01..10.

## 1. Ownership and placement

Stacker and FourWay retain separate topology types, immutable map provenance, private ledger, lease and epoch. Extend their existing `src\Modules\Wcs\{Stacker,FourWay}\Route` projects with private persistence; preserve the pure algorithms and existing 228 tests. Do not introduce a shared mutable authority, shared topology, generic workflow engine or another owner's persistence dependency.

Use the existing EF/MySQL versions and conventions, separate `stk_route_*` / `fw_route_*` tables and `__WesStackerRouteMigrations` / `__WesFourWayRouteMigrations` histories. Internal owner APIs suffice; this is not a public user-authorized control surface. Fix nonempty trusted tenant/actor/writer/Pack identities at the owner boundary.

All time buffers, lease lengths, direction assumptions and freshness limits are explicit, immutable, named **virtual fixture** configuration. Missing/disabled/nonvirtual configuration rejects dependent mutations with zero grant effects. No virtual parameter becomes a production H assumption. Other Providers remain deferred, not passed.

## 2. Immutable candidate and full resource transaction

Consume a genuine validated topology and complete RoutePlan from that Pack's existing planner. Public record construction is not proof: recompute/validate the pinned candidate/input/map hashes and complete resource occurrences, segment/device bindings and capabilities before admitting a grant. Missing/reordered/forged resources or changed snapshot bodies reject. Recheck declared snapshot freshness against the owner's current fixture clock, not only the old planning time.

Freeze map version/hash/body, original candidate/input, task/Leg/vehicle/owner/request identity and all original occurrence windows. Require exactly one explicit bounded UTC half-open window per original resource occurrence and explicit nonnegative fixture buffer. Reject overflow, unpersistable precision/identifiers, invalid quantities/directions and unbounded JSON before writes; never silently trim, clamp or drop an occurrence.

One database transaction, serialized by the Pack lease/authority row, checks **all** resources then commits the whole grant/token, permanent operation receipt and audit. No per-segment grant transactions. Lock before reading mutable authority; clear only clean tracking and reload current state under the lock. Stable processing order must not depend on request order.

Capacity checks include logical/occurrence constraints and stable physicalConflictId domains across **all unreleased versions**, including Unknown. Use actual peak concurrent occupancy over buffered half-open intervals, not a count of every intersecting row. Deduplicate overlapping protection by the same vehicle/grant where one physical domain is referenced repeatedly; do not silently double its physical units. Direction incompatibility is a hard constraint independent of spare capacity. Use declared map semantics/explicit fixture bindings; missing physical direction evidence never becomes guessed production compatibility.

Persist immutable map identity so a version cannot be reused with a different body/hash. Default cross-version policy is DrainAffected. An explicit virtual CompatibleContinue case must supply exhaustive lineage and pass the existing Pack PhysicalConflictMap review against every protected map; this symbolic review is not physical activation approval. Then still check shared physical capacity across versions. Missing/renamed/split mappings must not manufacture independent capacity. No active deployment pointer or production activation pipeline is added.

## 3. Writer lease and fencing

Acquire/takeover must atomically advance a monotonically increasing database epoch. Renewal of the current unexpired writer does not create another writer; lease retries bind the entire original actor/body/request and cannot keep extending by replaying the same receipt. A competing live writer rejects. Exact expiry/takeover boundaries use the explicit fixture clock.

Every new grant/release/protection mutation checks the current writer, epoch and unexpired lease inside the same locked transaction. Stale epochs and missing database authority allow zero new effects. A receipt replay may return original historical token/epoch/result but must not claim that it is currently valid dispatch authorization.

Takeover preserves all old grants. Unreconciled old work makes the new epoch RecoveryRequired; no new grant/control-ready shortcut. An explicit recovery check may finish only when durable protection is actually resolved. There is no physical command query in T18; do not add a boolean `reconciled=true` bypass. Epoch fencing does not undo a command that might already have crossed a future adapter boundary.

## 4. Protection and owner-scoped release

Successful requests have one original token, permanently bound owner/task/vehicle/Leg/map/request and receipt/audit. Same request/body returns that result; changed actor/body/owner/version conflicts. Repeated release is idempotent and never touches a replacement grant.

For this isolated slice, release may safely cancel only an explicitly never-dispatched Reserved grant belonging to the matching owner, under the current writer epoch. Persist a conservative Unknown/protection operation for explicit virtual uncertain-occupancy evidence; it cannot clear protection. Unknown/entered/possibly dispatched grants cannot be released by a fabricated exit boolean, elapsed window, expired lease or missing cache. Actual authenticated command/exit reconciliation belongs to T19. Do not build an arbitrary force-release endpoint.

Windows guide reservations; elapsed time alone never erases unresolved physical protection. Test Unknown beyond window/lease expiry and restart. Never-dispatched historical reservations may use nonoverlapping future windows; do not confuse that scheduling case with Unknown occupancy, which blocks conflicting use until evidenced recovery.

## 5. Persistence, faults and evidence

Guard original maps/grants/occurrences/operation receipts/audits through all SaveChanges overloads. Reject dirty/local/ambient units before clearing tracking; fixed tenant keys, binary GUIDs, actual MySQL collation/PAD SPACE-safe identifiers and UTC precision follow existing owners. No broad catches, swallowed failures, success-shaped fallback or blind retry after an ambiguous commit.

Only the existing authorized `wes_test` fixture is permitted; never inspect/display connection secrets or touch another database. Add manifests before restore. Use local EF10.0.7, generate/review both incremental Up/Down scripts, fixture Up only, no Down and no shared service/process disruption. Report actual isolation/lock behavior. A known rolled-back failure may be retried with the exact original operation; an ambiguous commit must recover its original receipt first.

| Case | Required assertions for BOTH private Pack owners |
| --- | --- |
| RES-01 | Missing/nonvirtual config, malformed/tampered/incomplete candidate/windows/identities reject before grants; original map/version cannot be rebound |
| RES-02 | AB/BA distinct edges share R1 cap1; X1 crossing conflict; half-open [10,20)/[20,30) accepts buffer0 and rejects buffer1 overlap |
| RES-03 | Capacity2 actual peak sweep accepts legal disjoint overlaps and rejects overcapacity; declared incompatible directions reject despite spare capacity; repeated same-grant physical references do not consume phantom units |
| RES-04 | R1+R2 second-resource conflict/failure leaves no partial grant/receipt/audit; failure after SQL save before commit rolls back, exact-operation retry succeeds once |
| RES-05 | Deterministically overlapping actual MySQL writers/grants yield one eligible writer/conflicting grant; current state is reread under authority lock |
| RES-06 | Controlled expiry atomically advances epoch; old epoch cannot grant/release; takeover RecoveryRequired preserves old rows; only actual resolved durable protection permits recovery gate completion |
| RES-07 | Same request/body original token replay; changed actor/body/owner/version conflict; wrong owner cannot release; repeated release cannot release a replacement token |
| RES-08 | MV1/MV2 logical rename sharing physical ID cannot double grant; missing/incompatible lineage fails closed; old tasks retain original map/hash |
| RES-09 | Unknown survives window/lease expiry/restart, blocks conflicts; absent/false cache is never authority; no time-based deletion |
| RES-10 | Tenant/Pack isolation, dirty/ambient/immutable guards, actual provider lock failure and retry/receipt recovery, no partial effects or silent error |

Use focused behavioral RED before implementation and retain logs/TRX. Full32/virtual execution need not be reimplemented here. Verify both private owners against actual MySQL, existing Route228, device/transport169, module/domain30, architecture29, Release0/0, changed format and both EF models. Run builds serially. No performance threshold, exhaustive deadlock matrix or physical safety pass without its actual evidence.

## 6. Still separate

T19 dispatch/query/feedback/exit reconciliation/fairness, T20..24 Pack processes, T26 deployment activation, authorized PAGE-ROUTE-003/API, live clocks/buffers/geometry/fencing and actual equipment remain separate. This slice cannot close full T18, parent DTC/RVT, three-Provider compatibility, physical no-collision or the project.
