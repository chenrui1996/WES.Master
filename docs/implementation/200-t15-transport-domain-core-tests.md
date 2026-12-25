# T15 transport domain core verification

- Date: 2026-11-17.
- Status: domain-only subset implemented, reviewed and verified; full T15 remains incomplete.
- Requirements and case mapping: [199](199-t15-transport-domain-core.md).
- Environment: existing isolated worktree, .NET SDK 10.0.103, xUnit v2; dependency-free Orchestration module and existing Modules/Architecture runners.
- Evidence directory: `C:\Users\15009\.copilot\session-state\69b8ab4d-67f9-4d37-94d6-82c19353a24b\files\t15-verification`.

## Initial behavioral RED/GREEN

The first compilable direct-plan shell failed one actual assertion because the expected Leg was missing (`planning-red.log`). After the minimal planner implementation, that test passed (`planning-green.log`). These are behavioral results, not missing-type compilation errors.

The initial execution run contained nine tests: five failed expected assertions in serial execution, handover, Unknown and cancellation behavior while four existing planning tests passed (`execution-red.log`). Implementation then passed nine tests (`execution-first-green.log`); expanded initial coverage passed twelve (`focused-final.log`). An intermediate expanded test skipped an Accepted fact required before Started; its setup was corrected and is not reported as a product defect.

| Initial command | Actual result |
|---|---|
| `dotnet test tests\Modules\Wes.Modules.Tests.csproj --no-restore --filter FullyQualifiedName~Wes.Modules.Tests.Orchestration --logger "console;verbosity=normal"` | 12 passed, 0 failed/skipped; `focused-final.log`. |
| `dotnet test tests\Architecture\Wes.Architecture.Tests.csproj --no-restore --logger "console;verbosity=normal"` | 29 passed; `architecture.log`. |
| `dotnet build WES.slnx -c Release --no-restore` | 0 warnings, 0 errors; `release-build.log`. |

These are initial results before the review findings below, not final acceptance evidence.

## Direct task-scoped review

The implementation was read against the approved module/contracts and [199](199-t15-transport-domain-core.md). Six concrete correctness gaps were returned to the original implementer for focused behavioral RED/GREEN:

1. Cancellation after a confirmed handover but before dispatch of the next Leg left a Pending Leg stuck in CancellationRequested.
2. Destination evidence was correlated only to reusable link configuration/version/container, not a unique transport-scoped runtime handover identity.
3. Comparing independent Pack observation counters globally could suppress every observation from the next Pack after its sequence reset.
4. Duplicate Pack IDs threw from dictionary creation before the typed invalid-configuration check.
5. A length-prefixed key changed ordinal identity tie order for unequal-length Pack names.
6. Matched authoritative final completion after Accepted was rejected if the optional Started/progress fact was not delivered.

Initial twelve green tests did not cover these defects. The original implementer fixed all six in one scoped review wave; final direct reread confirmed the fixes against the requirements. No open Important finding remains in this domain subset. This is a task-scoped source/spec review, not independent full-product acceptance.

## Review-wave RED/GREEN and final covering results

`review-red.log` records **18 tests, 6 behavioral failures** for the six findings above; the existing twelve tests still passed. After implementation, `review-green.log` records **19 passed, 0 failed/skipped**, including an additional guard that an unaccepted Dispatching command cannot complete merely from an uncertain result. Accepted-to-Completed is now allowed without optional progress, while identity/version and terminal conflict checks remain strict.

The handover fix requires an immutable runtime identity with a unique token and bound order/container/two-Leg/link-version scope; stale prior-order identity rejects without mutation. Cancellation in the confirmed-handover/undispatched-next-Leg window preserves the completed source and known receiver custody. Telemetry ordering is Leg/Pack/generation scoped; destination sequence1 can follow source sequence101 and old-Leg facts cannot replace current location.

Unsuccessful review commands remain in evidence: `review-scaffold-compile.log` contains a temporary edit-syntax failure before behavioral RED; an initial architecture invocation used a wrong worktree path (`architecture-review-path-typo.log`). Neither counts as behavioral RED or successful validation. `review-green-first-fail.log` exposed one fix regression: a locationless Unknown update cleared the last same-stream location. The correction retains that location while advancing the same stream's observation sequence; final nineteen tests include the regression.

Final parent verification used the actual Release binaries after all fixes:

| Executed command | Actual result | Evidence |
|---|---|---|
| `dotnet test tests\Modules --configuration Release --no-build --no-restore --filter "FullyQualifiedName~Wes.Modules.Tests.Orchestration\|FullyQualifiedName~Wes.Modules.Tests.Wms.InboundOrderTests" --logger "trx;LogFileName=parent-domain-final.trx" --results-directory <evidence> --blame-hang-timeout 2m --blame-hang-dump-type none` | **25 passed, 0 failed/skipped**: 19 transport tests and 6 existing WMS inbound-domain tests | `parent-domain-final.log/.trx` |
| `dotnet test tests\Architecture --configuration Release --no-build --no-restore --logger "trx;LogFileName=parent-architecture-final.trx" --results-directory <evidence> --blame-hang-timeout 2m --blame-hang-dump-type none` | **29 passed, 0 failed/skipped** | `parent-architecture-final.log/.trx` |
| `dotnet build WES.slnx --configuration Release --no-restore --verbosity quiet` | **0 warnings, 0 errors** | `parent-release-final.log` |
| `dotnet format WES.slnx --verify-no-changes --no-restore --include <two new production and two test C# paths> --verbosity quiet` | Exit **0**, no rewriting | `parent-format-final.log`, `parent-format-final-exit.log` |

Results overlap: initial12/review19/parent25 are not summed as new coverage. The generated Modules lockfile adds only the new project reference; the new module has no package dependency. No provider or old endpoint default changes were introduced.

Updated reusable entries: existing GEN-005 and GEN-006 in the [pitfall knowledge base](../engineering-pitfalls/03-development-and-testing.md); no new entry ID. HARD-11/HARD-12 investigations remain open and are not claimed fixed by these domain-only tests.

Closure checked the actual final TRX counters independently: combined domain25/25, transport subset19, architecture29/29, zero failed/not-executed. The two new implementation/evidence documents contain twelve existing relative link targets and no missing target. `git diff --check` passes and no tracked paths were deleted. The existing named worktree and all uncommitted changes are retained without merging, committing, pushing or workspace cleanup.

## Scope and unrun validation

This subset has no database, endpoint, client, trusted feedback adapter, worker, Pack dispatch, WMS posting or external effect. No MySQL/provider migration, HTTP/browser, frontend or full Modules/Persistence suite is claimed. Existing dirty announcement/cache/Jobs work is preserved. No production connection, physical command, commit or push was made.

Domain tests do not prove durable replay, cross-node CAS/claims, cross-order container exclusion, crash recovery, authenticated generation/freshness, final WMS delivery or physical safety. Full T15 and DTC-BUS-001..004 remain incomplete. T12 management, automatic Quartz/service subjects and site approval gates are unchanged.
