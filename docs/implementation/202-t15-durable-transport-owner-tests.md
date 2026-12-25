# T15 durable transport owner verification

- Date: 2026-11-17.
- Result: the internal owner slice in [201](201-t15-durable-transport-owner.md) is verified; full T15 and the overall project remain incomplete.
- Requirements: REQ-BUS-001..012, FUNC-BUS-001..003, persistence portions of DTC-BUS-001..004. Domain-only evidence remains in [200](200-t15-transport-domain-core-tests.md).

## 1. Implemented scope

[TransportOwner](../../src/Modules/Orchestration/Infrastructure/Persistence/TransportOwner.cs) provides explicit create/read/dispatch/fact/ready/handover/cancel/synchronization operations with fixed trusted tenant and internal actor. These are not user authorization. [Persistence](../../src/Modules/Orchestration/Infrastructure/Persistence/TransportOwnerDbContext.cs) owns seven `bus_*` tables and separate `__WesOrchestrationMigrations` history.

The immutable initial plan retains the ORIGINAL runtime handover tokens. Typed journal replay uses the existing domain methods, not a second state machine. Tenant-leading unique identities reserve transport, original intent, original execution and completion; a permanent operation receipt binds actor/action/target/body/expected version and returns its ORIGINAL result after later progress. A separate read reconstructs current state.

Each successful new operation commits receipt/audit and its actual state/journal/Outbox effects atomically. A tenant-local transactional mutex serializes mutable admission before version validation. This is a correctness protocol, not a throughput claim. Container claims survive Unknown, Failed, incomplete handover, partial-movement cancellation and Completed/PendingSync. Only never-dispatched safe cancellation or matching final WMS synchronization releases the original claim.

Outbox uniqueness is per original Leg for dispatch, and a single completion slot for the final WMS message. A pending Outbox row does not prove message delivery, Pack acceptance, equipment completion or inventory movement.

## 2. Behavioral review and corrections

The first 20 owner tests passed but did not cover the complete durable two-Leg flow. Direct review found the following issues; one fix wave added executable regressions before repairs.

| Finding | Repair and regression |
| --- | --- |
| Order-wide dispatch uniqueness prevented the second Leg | Per-Leg sequence in the unique Outbox key; CHECK fixes final completion to slot zero. Fresh owners execute the whole two-Leg fixture, retain both original commands/token, and create no intermediate WMS completion. |
| A reused clean context retained an old aggregate version after another owner committed | Reject dirty/local/ambient scopes first, then clear unchanged tracking and load current state under the mutex. Two overlapping-lifetime contexts now admit the actual current-version fact. |
| Already-synchronized domain no-op still tried to delete its claim | Release only on a genuine synchronization version transition. Different-operation duplicate acknowledgement and original-operation replay leave a replacement order's claim intact. |
| Completion collision was deferred until final execution; duplicate transport reached the provider PK | Reserve completion at admission; return typed completion/transport conflicts before executing. |
| `utf8mb4_bin` PAD SPACE equality aliased ordinal-different identifiers | Reject trailing ASCII-space identifiers explicitly, including nested plan/fact identities; do not silently trim or change existing collation semantics. |
| Stored initial endpoints could disagree with Leg endpoints | Validate first/last Leg and handover connectivity; missing/null identities, collections, elements and original runtime tokens fail reconstruction explicitly. |
| Create-only failure assertions did not prove transition rollback | Add real dispatch SQL-save-before-commit failure AND cancellation. Original version/claim/receipt/audit remain; journal/Outbox stay absent; fresh-owner retry and receipt replay produce one effect. These tests passed before the fix wave: missing evidence, not a claimed repaired product defect. |

`review-red.trx`: **20 executed, 15 failed, 5 passed**, after successful compilation. Failures included the actual second-dispatch duplicate key, stale-context false corruption, duplicate synchronization claim lookup, identity conflicts, PAD SPACE inputs and corrupt initial plans. Final owner suite is **44 passed, 0 failed/skipped**. Counts overlap; do not add initial, review and final totals.

Initial guard-specific behavioral RED is separately preserved in `owner-guard-red.trx`. Compiler/expression-tree errors, missing provider imports and format failures are implementation/tooling failures, not behavioral RED.

## 3. Covering checks and independent results

Evidence directory: session `files\t15-durable-verification`. Parent independently rebuilt and reran the following against the final owner code, rather than accepting the implementer's report alone.

| Check | Independent result / evidence |
| --- | --- |
| Actual authorized MySQL owner tests | **44/44**, `parent-owner-final.log/.trx`; [base tests](../../tests/Persistence/TransportOwnerTests.cs) and [review regressions](../../tests/Persistence/TransportOwnerTests.Review.cs) |
| Transport domain + existing WMS inbound domain | **25/25** (transport 19 + WMS 6), `parent-domain-final.log/.trx` |
| Architecture | **29/29**, `parent-architecture-final.log/.trx` |
| Whole solution Release, no restore | **0 warnings / 0 errors**, `parent-release.log` |
| Changed Orchestration/test sources format verification | Exit **0**, `parent-format.log` |
| LOCAL manifest-pinned EF | **10.0.7**, `parent-ef-version.log`; **no pending model changes**, `parent-model-drift.log` |
| Existing operations frontend baseline | **56 files / 1438 tests**, strict typecheck/production build passed; `frontend-baseline.log`, `frontend-baseline-build.log`. No frontend source change in this slice. |
| Diff whitespace / tracked deletions | `git diff --check` exit **0**, no tracked deletions at this owner acceptance |

Commands from the worktree root:

```powershell
dotnet build WES.slnx --configuration Release --no-restore --verbosity quiet
dotnet test tests\Persistence\Wes.Persistence.Tests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~TransportOwnerTests"
dotnet test tests\Modules\Wes.Modules.Tests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~Wes.Modules.Tests.Orchestration|FullyQualifiedName~Wes.Modules.Tests.Wms.InboundOrderTests"
dotnet test tests\Architecture --configuration Release --no-build --no-restore
dotnet format WES.slnx --verify-no-changes --no-restore --include src\Modules\Orchestration tests\Persistence\TransportOwnerTests.cs tests\Persistence\TransportOwnerTests.Review.cs --verbosity quiet
dotnet tool run dotnet-ef migrations has-pending-model-changes --project src\Modules\Orchestration --context TransportOwnerDbContext --configuration Release --no-build
```

Actual test invocations additionally saved TRX and used a two-minute per-test blame-hang timeout without dumps. The MySQL fixture restricts the target to authorized `wes_test`, uses fresh tenant GUIDs and tenant-specific cleanup, and does not display credentials. Barrier/interceptor-backed competing owners cover original execution/container admission, dispatch and competing facts; these are not Task.WhenAll-only race claims. Read-after-restart, receipt/effect counts, isolation, unknown/pending-sync protection, safe release, all SaveChanges overloads and explicit malformed persistence are covered.

The full Persistence/Modules suites and actual HTTP/browser suites were NOT rerun for this owner-only slice. Historical full-suite counts are not current slice results.

## 4. Migration review and unsuccessful attempts

All three incremental Up AND Down pairs were generated and read: initial owner tables, operation links, and completion reservation/per-Leg dispatch. Evidence: `review-migration-{1,2,3}-{up,down}.sql`. Only Up was applied through the authorized test fixture; **no Down was executed** and no production connection/migration occurred.

The first review GREEN attempt failed for all then-current 40 cases at migration setup: the generated DROP removed an index still needed by an FK. It was not 40 behavioral regressions. Create the replacement index before dropping the old one in both directions. The truncated index containing `~` also needs quoted Down SQL. Final generated scripts were reread; actual Up and pinned-tool no-drift passed.

The reverse migration deliberately fails if two per-Leg messages would violate the old order-wide uniqueness; it must not delete durable messages to make downgrade succeed. Completion reservation likewise fails on existing duplicate completions instead of silently repairing them. MySQL DDL is not claimed to be transactionally reversible.

Earlier migration/tool runs used global EF 8.0.28. Final generation, all six SQL scripts and independent no-drift use the already available LOCAL pinned 10.0.7; the tool manifest was not changed and no unnecessary restore was performed.

## 5. Acceptance boundary and continuation

Updated existing pitfalls: **INF-005, INF-009, GEN-005, GEN-006**; no new entry ID. Preserved all prior dirty announcement/cache/manual-Jobs/domain work. No commit, push, merge, deployment, physical call or cleanup of another scope.

This acceptance has no Inbox, publisher, trusted Pack query/feedback adapter, actual WMS association/delivery, user authorization, HTTP or transport/handover pages. Its trusted Leg facts are explicit test inputs, not evidence supplied by equipment. It does not close parent DTC-BUS/RVT, all T15, HARD-11/12, T12 permissions, other Providers, performance or site/production gates.

Continue immediately with [203: actual WMS / Orchestration integration](203-t15-wms-transport-integration.md); that slice is in implementation, not verified by the results above.
