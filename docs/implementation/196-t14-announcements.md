# T14 announcement basic software chain

- Status: implemented and verified basic software subset (2026-11-03), not complete T14 acceptance. Scope: FUNC-NTF-004, PAGE-NTF-005, DTC-NTF-006 and NTF-TC-012 basic software subset.
- Baselines: [module](../modules/notifications-and-jobs.md), [detailed design](../detailed-design/notifications-and-jobs.md), RULE-14/PAR-05 in [rules](../detailed-design/05-approved-rules-and-defaults.md).
- Continue the approved T14 plan after [195](195-t14-cache-diagnostics.md). Preserve previous uncommitted changes. No agents, commits/push, production connections or physical controls are inferred from this continuation.

## Contract

Notifications owns announcements, permanent exact operation receipts, immutable audit facts and a tenant-local transactional mutex. State: Draft -> Published -> Withdrawn. Only Draft content can be revised; published/withdrawn content and audience selectors remain historical. A new announcement starts a new draft rather than editing a publication. Withdraw records actor/reason/version without deleting history. No mandatory-read acknowledgement or urgent-delivery claim.

Draft input: nonempty title <=128 UTF-16 code units, plain-text content <=4000, explicit department UUIDs and user/role UUIDs, each distinct sorted list <=100; at least one department and at least one user or role required. Selectors mean exact current departments (not recursive descendants) intersect current enabled tenant users who are directly selected or currently belong to an enabled selected role. Foreign/missing/disabled selector identities reject save/publish. Empty effective audience rejects save/publish; changing directory state never expands to all users. Platform resolves its own directory through a new public application fact method, never Notifications SQL/private tables.

Audience is evaluated against current directory/role facts, not frozen user membership. Save/publish and precommit checks freshly resolve valid/nonempty audience. Client preview checks only local shape and freezes the request; it never claims current directory authorization. Viewer reads require current permission and current inclusion, with a second check before return; disabled tenant/user/department, membership loss, withdrawal and expiry exclude the announcement. Published historical management reads remain available with explicit management permission even when audience becomes empty.

UTC [startsAt,endsAt); startsAt required, endsAt omitted on save means startsAt+7 days. Store exact UTC ticks; public versions are positive JavaScript-safe integers. At publish, end must still be in the future. Explicit `pdaEnabled` defaults false; Web and PDA feeds are distinct, with PDA allowed only when explicitly selected. This adds the feed contract, not a PDA client or push adapter.

Management permission `notifications.announcements.manage.read` requires All scope and all fields:
`Id,CreatorId,Title,Content,DepartmentIds,UserIds,RoleIds,StartsAt,EndsAt,PdaEnabled,State,Version,UpdatedAt`.
Commands use separate `.create`, `.revise`, `.publish`, `.withdraw` permissions under `notifications.announcements`, with all management fields plus `OperationId,ExpectedVersion,Reason` and management-read intersection. No automatic grants. A create uses expectedVersion=0; all later actions require the last read version. Permanent replay binds actor, route/action, target, original expected version and exact canonical body. Same operation/different body conflicts; replay rechecks current permission and does not republish a withdrawn record.

Personal feed `notifications.announcements.read` requires `Id,Title,Content,StartsAt,EndsAt,Version`, using current actor-owned recipient provenance (Own/Department/All as normal Platform rules), plus actual current audience inclusion. The feed never returns selectors or other users' identities. Management is not a feed bypass and feed permission is not management authority.

All commands atomically save state+receipt+audit, then recheck authority and (for save/publish) audience before commit. Tenant mutex serializes first-create/receipt absence and publish/withdraw competition. Cancellation/provider failure rolls back; unexpected/provider errors are explicit, not empty success.

## HTTP and UI

Independent default-false `Wes:Announcements:Enabled`, requires enabled identity. No auto migration or worker; notifications alarm/cache switches remain independent. Authenticated HTTPS/no-store under `/api/notifications/announcements`:

- GET `/` management page `{rows,offset,limit}`, offset 0..10000, limit 25/50/100.
- GET `/{id}` full management record, including historical published/withdrawn state.
- GET `/feed?channel=Web|Pda&offset=0&limit=25` personal currently effective records; no offline active-feed cache.
- POST `/` create `{operationId,expectedVersion:0,reason,title,content,departmentIds,userIds,roleIds,startsAt,endsAt?,pdaEnabled}`.
- PUT `/{id}` revise same draft payload with positive expectedVersion.
- POST `/{id}/publish` and `/{id}/withdraw` `{operationId,expectedVersion,reason}`.

No client tenant/creator fields, strict duplicate/unknown JSON member rejection, UTF-8 JSON with <=32768 bytes, X-WES-Client and operation-key matching as existing Host patterns. Decisions: 400 invalid, 403 current denial, 404 missing, 409 version/idempotency/state conflict, 503 safe provider unavailable. Mutation success `{decision,value}`; neither Applied nor Published means push/read acknowledgement.

Named Vue page `/announcements` uses Platform UI availability plus either feed or management-read permission. Basic fixed projection cards, explicit paging and ID audience selectors (directory candidate pickers remain follow-up), literal text rendering/no HTML. Separate feed and management reads. Dangerous actions preview exact payload, freeze original operation in memory, and recover Unknown only with the same operation/body; no local queue or automatic retry. Scope changes clear private state and cancel late results. Offline clears the active feed (expired/withdrawn history cannot look current); management history is stale reference only, all writes disabled.

## Verification plan

Behavioral RED first, then real MySQL state/receipt/audit atomicity, finite text/list/time boundaries, seven-day default, expiry interval endpoints, explicit PDA, current union/intersection, cross-tenant selectors, empty audience, current revoked permissions, permanent replay/mismatch, concurrency and immutable history. Cover save-after-revocation rollback with real Platform authority. Strict HTTP/default configuration, full-field unions, restricted scope, unsafe JSON, no-store, exact projections and error shapes. Vue parser/state/Unknown tests and actual HTTPS/MySQL Chromium, strict builds and architecture.

No claim of Jobs, actual notification transport, all dense/candidate/PDA interaction variants, other Providers or complete T14 acceptance.

## Owner implementation and operational boundary

- [AnnouncementScope](../../src/Modules/Notifications/AnnouncementScope.cs) is an independent tenant owner; it rejects dirty tracking, local/ambient transactions and mismatched trusted subjects. Five new Notifications tables hold roots, normalized audience selectors, permanent operations, audits and tenant mutexes. No WMS or Platform private table is queried by Notifications/Host.
- [Platform public audience facts](../../src/Modules/Platform/PlatformScope.Audience.cs) resolve eligible current users, exact departments and enabled role memberships inside Platform. Selector existence/eligibility and nonempty intersection are checked at save/publication and after saving. Feed reads use only current actor facts, complete feed fields and a final recipient check.
- SQL filters audience, time, publication state and channel **before** paging. A final ReadCommitted state read removes a withdrawal committed during recipient revalidation. There is no distributed transaction or claim that multiple owners' facts are frozen forever. Already rendered content is a labelled observation, not a live subscription; local expiry hides content, and explicit reads observe current withdrawal/membership.
- Publication/withdrawal actor, reason, operation, version and UTC time are retained in immutable audit facts. The basic management projection shows retained announcement state/content/selectors, not a new audit-timeline API. A replay returns the target's **current retained management state**, not an old publication response; it never repeats the transition. Current authority is still required.
- Guid scalar predicates follow the reviewed MySQL workaround. Platform reuses its private `ScopeExpressions`; Notifications keeps a small owner-local equivalent because importing another module's internal helper would violate owner boundaries. No in-memory pre-pagination audience filtering is used.
- Longtext content/audience/receipt columns avoid MySQL row-size limits and escaped-text receipt truncation. Semantic input limits remain enforced. The new EF migration adds only the five announcement tables, their tenant-leading keys/indexes, selector FK and the Notifications history entry. Alarm schema/data are unchanged.

### Enable, diagnose and roll back

1. Keep `Wes:Announcements:Enabled=false` until the reviewed Notifications migration is explicitly approved/applied in the intended environment. Host never auto-migrates. This continuation applied Up only to the authorized `wes_test`; production/physical approval is absent.
2. Separately enable authenticated identity and the announcement switch. Platform UI availability controls navigation only; it is not an API permission. Grant reviewed management/action/feed fields explicitly through the existing provisioning/role process; there is no seeded administrator bypass.
3. Use current returned versions and unique operation UUIDs. Reject unknown JSON/query members and duplicate members; optional end defaults to seven days, optional PDA flag to false. Both wire byte limits (32768) and semantic text/list limits apply.
4. On 400/403/404/409, correct the cause and explicitly reread; do not blindly replace the version. On timeout/lost response/503, keep the exact original operation/body and explicitly recover it. The page never persists or queues writes.
5. Disable the independent announcement switch to remove routes. Retain roots, receipts and audit history. Generated Down SQL is reviewed **only**, not an operational rollback: it deletes announcement history and was not executed.

### Failure evidence and corrections

- The initial compiling schema test failed because announcement tables were absent (`announcement-schema-red.trx`), then became GREEN with the owner migration.
- Initial EF generation failed on duplicate MySQL collation annotations: the existing alarm convention loop also discovered new DbSets. Restricting that loop to its alarm entities isolates conventions without changing old alarm DDL.
- The first 26 owner cases failed in fixture disposal because this provider generated unsupported aliased `ExecuteDelete` SQL. Cleanup now follows existing parameterized tenant-specific SQL. Only the exact 26 failed-run tenants were cleaned; the temporary cleanup test was removed. This is a fixture failure, not 26 intended behavior REDs.
- Real HTTP exposed a multi-role Guid primitive-collection binding `NullReferenceException` (17 passed / 2 failed). The preserved direct-owner diagnostic identifies command binding; scalar predicates fix it without relaxing authorization. Empty/single/multiple roles and a 26-row pre-pagination test are covered.
- Six new component cases initially used detached button clicks without submitting the form; tests now dispatch the actual form submit event. The real browser verifies keyboard Enter submission. These fixture failures are not claimed as product RED evidence.
- The first architecture run passed 28 and failed one: Host referenced `System.Data.Common`. Host now catches only the public owner exception; provider handling remains inside Notifications, including authority-read failures. Architecture returned to 29/29.
- One expanded schema assertion confused MySQL `COLUMN_TYPE=bigint(20)` display width with semantic type. It now checks `DATA_TYPE=bigint`; longtext/binary collations are asserted from actual `information_schema`. This test correction does not change deployed column types.

## Verified results

- Final owner regression: **122/122**, including **37 announcement cases** plus existing alarm occurrence/console cases. Covers live Platform post-save revocation for all four actions, foreign selectors, multi-selector union/intersection, exact interval endpoints/PDA, persisted capacity/collation, concurrent create/CAS, selector revision, expiry, permanent replay, immutable history, cancellation/commit fault rollback, dirty/ambient contexts, final recipient loss and withdrawal during feed revalidation.
- Frontend: **54 files / 1415 tests**, strict `vue-tsc --noEmit` and Vite production build passed. Announcement cases cover strict projections, UTC precision, scope changes/late responses, expiry, stale history, offline clearing, exact Unknown recovery and definite rejection; navigation/router cover both independent read permissions and module gating.
- Actual isolated HTTPS/MySQL Chromium announcement workflow passed: draft creation, literal script text, lost publication response with exact-body/key recovery, effective feed, offline/reconnect clearing, withdrawal and retained history. Persisted state is Withdrawn with exactly three operations and three audits; replay created no duplicate. Responsive checks: 375/768/1440 widths and 200% root text size.
- Final combined HTTP: **103/103**, zero skipped, including **21 announcement cases** and the actual announcement/alarm/cache HTTPS/MySQL browser fixtures, plus existing related cache and ledger cases. Message-counts HTTP was separately verified **8/8** using its actual `MessageCountsHttp` names; the initially supplied `MessageSummary` selector matched zero names in the combined TRX. This is **not the whole Modules suite**.
- Final whole Release build: **0 warnings / 0 errors**. Architecture: **29/29**. Changed-C# whitespace format/verify and `git diff --check` passed; Notifications EF reports no pending model changes. Incremental Up/Down SQL was inspected for tenant-leading keys, selector FK, safe text/collations, indexes, correct `__WesNotificationsMigrations` and unchanged old alarm tables. Down was not executed.
- Persistent session evidence: `announcement-schema-red.trx`, `announcement-feed-diagnostic.trx`, `announcement-initial-fixture-cleanup-failures.log`, `announcement-fixture-cleanup.trx`, `announcement-schema-display-width-failure.trx`, `announcement-owner-final.trx`, `announcement-http-final.trx`, `announcement-message-counts-final.trx`, `announcement-browser.trx`, `announcement-architecture-final.trx`, `announcements-up.sql` and `announcements-down-review-only.sql` in the session verification directory. Earlier and combined results overlap and must not be summed.
- Self-review checked owner boundaries, permanent replay/current authority, immutable history, post-save atomicity, SQL-before-pagination and the real parent/child Unknown lifecycle. No separate independent review was performed. Knowledge-base updates: **INF-001, INF-004, INF-009, GEN-002, GEN-006**; no new entry IDs.

### Source and test entry points

- [Strict HTTP/settings/public authority adapter](../../src/Host/Notifications/AnnouncementEndpoints.cs).
- [Named page](../../clients/ops-web/src/features/notifications/AnnouncementsPage.vue), [frozen action panel](../../clients/ops-web/src/features/notifications/AnnouncementActionPanel.vue) and [boundary parser](../../clients/ops-web/src/features/notifications/announcements.ts).
- [Owner tests](../../tests/Persistence/AnnouncementTests.cs), [live Platform tests](../../tests/Persistence/AnnouncementTests.LiveAuthority.cs), [HTTP tests](../../tests/Modules/NotificationsHttpTests.Announcements.cs) and [real browser assertions](../../clients/ops-web/tests/announcements.spec.ts).

## Continuation verification (2026-11-04)

The continuation preserved the existing uncommitted announcement/cache implementation and verified it without adding new product behavior or inferring approval for production operations.

| Verification | Actual result |
|---|---|
| Complete Persistence, Release, actual isolated MySQL | 1726 passed, 0 failed/skipped; 29 min 12 sec |
| Complete Modules, Release | 1425 passed, 0 failed/skipped; 35 min 39 sec, including actual HTTPS/MySQL announcement and alarm browsers |
| Focused announcement/alarm owners | 122 passed; included in the complete Persistence result, not additional coverage |
| Focused startup/counts/message-counts HTTP recheck | 15 passed; included in complete Modules, not additional coverage |
| Complete Route | 228 passed, 0 failed/skipped |
| Complete Architecture | 29 passed, 0 failed/skipped |
| Complete frontend | 54 files / 1415 passed |
| Strict frontend types and production build | passed |
| Complete solution Release build | 0 warnings / 0 errors |
| Notifications pending EF model changes | none |
| Patch whitespace | `git diff --check` passed |

Commands used existing restored dependencies: `dotnet test` for the named existing projects with `-c Release --no-restore --no-build`, `npm test -- --maxWorkers=1`, `npm run build`, `dotnet build WES.slnx -c Release --no-restore`, and `dotnet ef migrations has-pending-model-changes --project src\Modules\Notifications\Wes.Notifications.csproj --context NotificationsDbContext --configuration Release --no-build`. The final complete Modules invocation also used `--blame-hang-timeout 5m --blame-hang-dump-type none`; this guards individual tests, not the total suite duration. Persistent evidence: `persistence-baseline.trx`, `notifications-owner-baseline.trx`, `route-baseline.trx`, `architecture-baseline.trx`, `modules-reliability-focused.trx`, `modules-complete.trx` and `modules-complete.log` in this continuation's session verification directory. Parent inspection confirmed the TRX counters, not just console summaries.

The first delegated Modules run was interrupted after approximately 25 minutes without final totals, TRX or a persisted full console log. Its report identified two failures: keyed-schema startup returned `ObjectDisposedException` instead of the expected `InvalidOperationException`; an unavailable-schema counts case failed earlier while enabling its fixture location (expected200/actual503), before reaching the intended counts assertion. Those are reported observations, not independently preserved full-run evidence or proven product root causes. The parent combined recheck passed all 15 startup/counts/message-counts cases, then the complete 1425-case run passed with a persisted log/TRX. Silence from a summary-only runner was insufficient evidence to call the interrupted run hung; the final complete run took longer and had no hang timeout.

These results do not resolve HARD-11's historical intermittent login500 root cause, prove the two reported failures fixed, or deliver Jobs, T12 management, T13/T15, physical execution, or complete project acceptance. No speculative product fix was applied. The remaining investigation is tracked as HARD-12. Existing GEN-006 was updated for full-log preservation and per-test hang evidence; no new pitfall ID or verified product defect was invented.

## Remaining work after continuation

Jobs scheduling/recovery/classification and management are the next T14 basic slice. Real cache adapters/projections/rebuild and safety degradation, trusted device-source recovery, email/SignalR, dense/candidate/audit-timeline/PDA client variants and full parent DTC acceptance remain outstanding. T12 management gates, T13/T15 dependencies and HARD-11/HARD-12 root-cause work remain open. No new independent review, SQL Server/PostgreSQL compatibility, production or physical acceptance is claimed; the complete current Modules result is recorded above.
