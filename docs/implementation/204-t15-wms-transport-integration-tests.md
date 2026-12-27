# T15 WMS / Orchestration integration verification

- Date: 2026-11-17.
- Result: the explicit inbound integration slice in [203](203-t15-wms-transport-integration.md) is implemented and independently verified.
- Authority: REQ-BUS-001..012, FUNC-BUS-001..003, applicable DTC-BUS-001..004 software boundaries and the existing [WMS inbound transport contract](179-t09-durable-inbound-transport-design.md).
- This is not complete T15, equipment execution, all WMS transport paths or overall project acceptance.

## 1. Actual implemented boundary

[Public Orchestration contracts](../../src/Modules/Orchestration/Contracts/InboundTransportContracts.cs) provide the complete immutable original WMS intent, explicit planning configuration and typed admission/completion interface. WMS references only that dependency-free contracts project, not the other owner's persistence.

[The integration service](../../src/Modules/Orchestration/Infrastructure/Persistence/OrchestrationInboundTransportIntegration.cs) uses the existing [durable owner](../../src/Modules/Orchestration/Infrastructure/Persistence/TransportOwner.cs). Original event/intent/execution, every WMS envelope field, the frozen plan/runtime tokens, generated transport/completion/event/admission/synchronization identities, permanent receipt/audit and container claim are committed atomically. Exact recovery resolves the original stored admission BEFORE requiring planning configuration; no replan or create-then-save-association gap.

[The WMS adapter](../../src/Modules/Wms/WmsOrchestrationInboundTransportAdapter.cs) authenticates an immutable completion by consulting the actual owner and comparing the full original association/result. `"Orchestration"` alone does not establish trust. Fixed trusted tenant/service actors are explicit integration context, not current-user authorization.

[The explicit coordinator](../../src/Modules/Wms/WmsInboundTransportCoordinator.cs) drives the existing WMS worker. Only final durable completion can reach the original WMS inventory transaction; Applied or exact Replayed permits matching Orchestration synchronization. PendingSync retains the source reservation and Orchestration claim. Lost acceptance and a crash between WMS inventory commit and Orchestration acknowledgement recover original identities without another transport or stock movement.

Completion time is the original durable owner audit UTC time, not an independently measured device timestamp. Original final evidence/location and stable acknowledgement operation/version are retained across recovery.

## 2. Reviewed defects and regression results

The initial seven integration tests passed. Direct task-scoped review identified five missing boundaries; the same implementation task added real-provider regressions before repairs.

| Finding | Verified repair |
| --- | --- |
| One OR lookup could match two orders via different original identities | Bounded lookup detects multiple matches and returns Conflict; no exception or new order/claim/receipt/audit. |
| Missing/wrong final location could commit an unrecoverable terminal WMS-bound order | Validate the exact original destination BEFORE accepting the final Completed transition. Invalid leaves the eligible state/protection intact; correct trusted completion then succeeds. |
| ACK comparison omitted producer/schema validated by completion verification | ACK now requires fixed producer and schema as well as every original completion field; altered metadata cannot release the claim. |
| Changed trusted actor was classified as healthy stored-data corruption | Return an explicit original-operation binding Conflict without effects; actual missing/malformed stored association still fails explicitly. |
| WMS-specific admission bypassed the generic plan identifier guard | Reuse shared validation before staging any order/claim. Trailing-space/overlength selected Pack identities reject; valid configuration can retry the same original intent. |

The final-location constraint is **WMS-bound final completion only**. Generic orders and the domain retain optional observation telemetry. It does not infer a location or fabricate successful evidence when the field is missing.

Review RED: **9 cases, 7 failed, 2 passed** after compilation. The seven failures cover the five finding groups, including parameterized location/identifier variants. Full post-acknowledgement coordinator replay and generic optional telemetry already passed: they are added evidence, not newly repaired defects. Targeted GREEN is 9/9; the complete integration class is 16/16. Initial/review/final counts overlap.

## 3. Behavioral coverage

The [actual MySQL integration tests](../../tests/Persistence/InboundOrchestrationIntegrationTests.cs) map INT-01..07 to:

- Complete original envelope mutations, atomic generated identity association, original receipt recovery with unavailable planning, changed actor and mixed original identities.
- Deterministically overlapping real owners admitting one original execution, with one order/claim/receipt/audit.
- Real two-Leg owner execution with two original dispatches, no intermediate WMS stock transfer and one final WMS transfer.
- Cross-tenant/identity/location/producer/schema/time/evidence rejection and no completion authentication for incomplete execution.
- Missing target dimension: retain PendingSync and original reservation/claim; register the legal target and repair the original inbox event without another transport.
- WMS committed before Orchestration acknowledgement: fresh owners recover the original inventory posting/event/ack operation; repeat the entire coordinator AFTER successful acknowledgement with no second transfer.
- Actual save-before-commit failure/cancellation during original association: no partial order/claim/receipt/audit/journal/Outbox; valid retry creates one identity.
- Invalid final location rejected before terminal commit, followed by successful correction; generic optional observation remains usable.

Leg facts are explicit trusted **test inputs**. These cases prove the real software owners and WMS ledger behavior, not Pack/source authentication or physical movement.

## 4. Independent acceptance checks

Parent directly read the implementation, fixes and additive migration SQL, rebuilt the final source and ran:

| Check | Result / evidence |
| --- | --- |
| Real MySQL combined persistence selection | **132/132**, 0 failed/skipped: owner 44 + new integration 16 + existing WMS transport 72. `parent-integration-owner-wms.log/.trx` |
| Transport/WMS inbound domain | **25/25**, `parent-domain-final.log/.trx` |
| Architecture | **29/29**, `parent-architecture-final.log/.trx` |
| Whole solution Release | **0 warnings / 0 errors**, `parent-release.log` |
| Changed Orchestration/adapter/coordinator/test format verification | Exit **0**, `parent-format.log` |
| Local EF tool | **10.0.7**, `parent-ef-version.log` |
| Both Orchestration and WMS model drift | **No changes**, `parent-orchestration-drift.log`, `parent-wms-drift.log` |
| Independent unchanged Route baseline | **228/228**, `parent-route-baseline.log/.trx`; not part of the 132 |

Evidence directory: session `files\t15-integration-verification`. The earlier [202](202-t15-durable-transport-owner-tests.md) frontend baseline is 56 files/1438 tests plus strict build; this integration does not modify frontend/Host and does not claim another browser run. Full Persistence/Modules and HTTP/browser suites were not rerun here.

The combined independent command:

```powershell
dotnet test tests\Persistence\Wes.Persistence.Tests.csproj --configuration Release --no-build --no-restore --filter "FullyQualifiedName~TransportOwnerTests|FullyQualifiedName~InboundOrchestrationIntegrationTests|FullyQualifiedName~WmsMasterDataTests.InboundTransport"
```

Actual test commands saved TRX and used a two-minute per-test blame-hang timeout without dumps. All provider access uses the authorized `wes_test` fixture, fresh tenant IDs and scoped cleanup; no credentials are displayed.

## 5. Migration and unsuccessful attempts

Incremental `AddOriginalWmsInboundTransportAssociation` adds six nullable immutable association fields and tenant-scoped unique event/intent indexes on the existing order table. Original generic orders remain generic; there is no invented association/backfill. Up and Down were generated and read (`association-up.sql`, `association-down.sql`). Only fixture Up was applied; **no Down, live migration or production access**.

Down drops original associations and is destructive; its generation is not a safe production downgrade or data-recovery claim. WMS schema did not change.

Preserved intermediate failures: missing test import, wrong test working directory, WMS fixture authorization/unit/tracking/cleanup setup errors, the original admission SaveChanges receipt guard, and format failures. Parallel test-project builds caused CS2012 contention on shared Host output; affected suites were rerun serially. A wrong domain selector and wrong EF startup assembly were corrected rather than counted as coverage/no-drift. The retained zero-quantity WMS reservation row is expected history, not a row that completion must delete.

## 6. Continuation and exclusions

Existing pitfalls updated: **GEN-005, GEN-006**; no new entry ID. All prior dirty work is preserved; no commit/push/merge.

There is no broker publisher/background delivery lifecycle, Orchestration Inbox, trusted Pack adapter, equipment control, new user permission/HTTP/transport page, outbound/TransferOrder transport integration, performance claim or site sign-off. Explicit in-process recovery is not these capabilities. T15 and the complete development plan remain open.

Continue dependency-first with [205: isolated virtual semantic execution](205-t16-virtual-semantic-execution.md); it is in implementation, not verified by these results.
