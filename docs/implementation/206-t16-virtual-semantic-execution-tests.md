# T16 isolated virtual semantic execution: verification

- Status: the software slice in [205](205-t16-virtual-semantic-execution.md) independently verified; full T16 and physical readiness remain open.
- Existing isolated worktree retained; no commit, push, merge, production connection, physical driver, Host registration or user endpoint.
- Evidence: this session's `files\t16-virtual-verification`, including parent-run logs/TRX and retained repair RED artifacts.

## 1. Independent final verification

| Parent command / selection | Actual result |
| --- | --- |
| `dotnet build WES.slnx --configuration Release --no-restore --verbosity quiet` | 0 warnings, 0 errors |
| Release persistence: DeviceIntegrationTests, TransportOwnerTests, InboundOrchestrationIntegrationTests, WmsMasterDataTests.InboundTransport | 169 passed, 0 failed/skipped; 5m39s |
| Release modules: DeviceRuleTests, DeviceSemanticTests and existing transport/inbound domain selector | 30 passed: 5 device + 25 existing domain |
| Release architecture | 29 passed |
| Release existing Route kernel | 228 passed |
| Changed DeviceIntegration source/tests `dotnet format --verify-no-changes --no-restore` | exit 0 |
| Manifest-local `dotnet tool run dotnet-ef --version` | 10.0.7 |
| DeviceIntegrationDbContext `migrations has-pending-model-changes --configuration Release --no-build` | no drift |

Persistence is **37 device + 44 transport owner + 16 inbound integration + 72 existing WMS transport = 169**. These overlap earlier evidence; do not add them as independent new tests. The agent's last WMS rerun stalled and was stopped, not reported as passing; the parent subsequently completed the entire exact 169-case selection above. No full solution test suite, browser rerun or performance acceptance is claimed. No frontend was changed.

Parent evidence: `parent-release-final.log`, `parent-device-owner-wms.log/.trx`, `parent-device-domain.log/.trx`, `parent-architecture.log/.trx`, `parent-route.log/.trx`, `parent-format.log`, `parent-ef-version.log`, `parent-device-drift.log`.

## 2. Behavioral repair evidence

Initial green tests were insufficient. Direct review found actual execution gaps and required two bounded repair rounds:

| Retained pre-fix TRX | Executed / failed / already passed | Behavior |
| --- | --- | --- |
| `repair-input-red` | 1 / 1 / 0 | malformed configuration/definition caused exceptions |
| `repair-core-red-compiled` | 9 / 7 / 2 | concurrent advance, cancellation after effect, deadlines, overflow, history deletion, error propagation and truthful before-effect diagnostics |
| `repair-virtual-red` | 4 / 4 / 0 | Rising/Falling/Changed through owner and actual 32-step execution/readback |
| `round2-red-device-provider` | 7 / 7 / 0 | serialized observations/query, multiple samples per step, post-timeout recovery and monitor-before-read |
| `round2-red-device-rules` | 1 / 1 / 0 | null point identifiers must return typed rejection |

Counts describe these runs, not distinct bugs. Original unretained historical RED claims are not reconstructed or counted. Parent inspected the actual retained counters, repaired source and corresponding provider assertions; final parent tests above ran on the repaired tree.

## 3. Verified obligations

| 205 obligation | Actual assertions |
| --- | --- |
| DEV-CORE-01/02 | Typed allowlists/ranges/access/capabilities and malformed inputs reject; 32 original steps execute across fresh owners in order, 33/nested/missing bounds reject; no implicit real capability |
| DEV-CORE-03 | Immutable rule/configuration snapshots and original actor/body receipts; changed binding conflicts; persisted active scope rejects overlapping triggers |
| DEV-CORE-04 | Original commands committed before target calls; write ACK alone stays Awaiting; condition requires a separate correlated observation; MonitorThenRead freezes monitor then read, never reads before trigger, and reads current value after restart |
| DEV-CORE-05 | Independent target effect survives lost reply, owner-save failure and actual cancellation; original query, one effect per command, no automatic resend; concurrent advance cannot downgrade terminal state |
| DEV-CORE-06 | Original identity/configuration/generation binding, monotonic observations/current telemetry; stale/wrong observations cannot substitute; multiple samples do not invalidate the next original command |
| DEV-CORE-07 | Actual MySQL writer/active-scope locks; Apply/Query/virtual input serialized on persisted device fence; delayed input for replaced command rejects; no TTL cleanup |
| DEV-CORE-08 | Controlled exact total/per-step boundaries and per-dispatch anchor; timeout preserves Unknown; explicit Recover only queries original command and resolves from satisfying evidence, never dispatches later steps; false/missing evidence retains protection; atomic admission failure and dirty/ambient/tenant/history guards |

The virtual target owns independent committed point state, immutable receipts/effects and command-correlated observations. It does not roll back its effect when the owner fails. `ExpectedSequence` is an immutable minimum; actual same-execution feedback supplies the high-water. New virtual observations must exceed the persisted target/owner high-water and match the current protected command.

Expired ordinary Advance never grants release. Explicit recovery may verify a one-command completion after deadline and reports that diagnostic; a recovered sequence with later undispatched commands remains protected/Unknown. No reset, fresh command or guessed success is substituted.

## 4. Persistence and migration review

Parent directly reviewed initial and additive Up/Down SQL. History: `__WesDeviceIntegrationMigrations`; tenant-leading binary GUID keys and actual MySQL collations:

1. `20261117054431_InitialDeviceSemanticExecution`: original 11 `dev_*` tables.
2. `20261117070945_T16VirtualObservationState`: `dev_target_points`, `dev_target_observations`.
3. `20261117071704_T16StepDeadlineAnchor`: nullable, write-once `dev_commands.DispatchedAtUtc`.

The already-applied initial migration was retained; extensions are additive. Only the authorized `wes_test` fixture applied Up. **No Down was executed.** Down drops durable facts/point state or deadline anchors and is not an approved live rollback. MySQL DDL is not claimed transactionally reversible.

## 5. Boundaries still open

This is explicit internal software execution with named virtual fixture inputs, not equipment-authenticated telemetry or physical rollback/termination proof. Trusted fixed service identities are not current-user authorization. Real protocol fencing, reconnect/time/freshness assumptions, production parameter promotion, actual safe stop, physical drivers, pages/diagnostics, hosted scans and Pack/Route/Orchestration wiring remain unverified/unimplemented here.

The next dependency is per-Pack durable reservation/epoch work in T18, using the existing [Route authority](../adr/ADR-0001-route-reservation-authority.md), [MySQL-first decision](../adr/ADR-0002-mysql-first-implementation.md) and [Route detailed design](../detailed-design/route.md). This evidence does not close parent DTC/VAL-08, full T16 or the project.
