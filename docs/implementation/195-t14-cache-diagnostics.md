# T14 read-only cache capability diagnostics

- Status: basic capability slice implemented and verified; 2026-11-02. Scope: FUNC-NTF-005, PAGE-NTF-006, DTC-NTF-007 basic capability subset.
- Baselines: [module](../modules/notifications-and-jobs.md), [page and tests](../detailed-design/notifications-and-jobs.md), [pitfalls](../engineering-pitfalls/README.md).
- Continue the approved T14 basic-function plan in the existing isolated worktree. No new agents, production connection, physical action, migration or automatic grant.

## Design and boundaries

Reuse ASP.NET health checks, not a second cache/provider abstraction. Only explicitly registered `Wes.Cache` and `Wes.HotStore` checks participate. An absent registration is `Disabled`, an actual Healthy result is `Available`, and Degraded/Unhealthy is `Unavailable`. These are Host capability observations, not inventory facts, durable occupancy, a safety grant or provider certification. The present production composition has neither cache check; both correctly report Disabled. No synthetic Healthy check is registered.

The read-only API is `GET /api/notifications/cache`, independently default-disabled by `Wes:CacheDiagnostics:Enabled`; enabling requires authenticated identity. Unknown/nested/non-boolean configuration fails startup without reflecting supplied values. It neither enables a cache nor changes the existing six-module Features catalogue.

Require current `notifications.cache.read`, All scope, and every explicit field `Owner,Kind,State,ObservedAt`. No automatic grant or borrowing alarm/message permissions. Verify authority before probing and again before returning; do not query another owner's private persistence. HTTPS and no-store apply to successes and authorization errors. Reject query parameters; this API cannot select arbitrary check names, URLs or keys.

Return `{ rows }`, exactly two ordered rows, each `{ owner: "Host", kind: "Cache" | "HotStore", state: "Disabled" | "Available" | "Unavailable", observedAt: UTC }`. Observation time is captured after the bounded checks, shared by both rows, not claimed as a transactional snapshot. Never return health descriptions, exceptions, data, connection strings or key values. A five-second diagnostic timeout fails explicitly with 503; client cancellation propagates. No writes, rebuild, flush, arbitrary key operations or reservation release.

The named Vue page at `/diagnostics/cache` uses the existing Platform UI visibility flag plus its own permission. It requires the complete All-scope projection, reads explicitly, validates the exact response, and renders all fields without optional hidden columns. Two fixed rows need no paging or owner filter; local state filtering is sufficient. There is no create CTA. Loading/error/unauthorized/stale/offline and empty-before-read are distinct. Permission/subject changes clear private observations and discard late responses; reconnect does not automatically retry. No business rows or pending writes are persisted locally.

Projection versions, rebuild progress and domain-specific age are not invented for providers that do not exist. Real cache/HotStore adapters and their domain projection/rebuild diagnostics remain later software work, not an external-only acceptance task.

## Verification

1. Reproduce HARD-10 before changing its stale `kind=3` invalid fixture. Cover valid 0..4, invalid -1/5/int overflow, exact filtering and no new ledger writes. Preserve approved count adjustment semantics.
2. HTTP with actual isolated MySQL/Platform: absent by default; exact Disabled response; only the two allowlisted probes; Available versus Degraded/Unhealthy; no health payload disclosure; each missing field, Own/Department scopes, unrelated permissions, revoke-after-probe, HTTPS, no-store, anonymous/revoked sessions and unsupported methods.
3. Component/client: exact fields, valid UTC, duplicate/missing/extra rows, invalid states/JSON, 401/403/404 clearing, 503 stale retention, authority change/late response cancellation, offline/reconnect, navigation guards.
4. Focused tests, strict frontend build, whole Release build and architecture checks. Results below are recorded only after execution; unavailable or unrun tests are not passing evidence.

## Results

- Before ledger baseline fix: 23 passed / 1 failed, actual MySQL HTTP. The failure is the expected stale invalid `kind=3` assertion.
- After baseline fix: all ledger HTTP and message-summary HTTP cases, 43 passed / 0 failed / 0 skipped. The prior intermittent login 500 did not reproduce; HARD-11 remains unresolved.
- Cache's first test attempt failed during login with 400 because the new client fixture omitted the required `X-WES-Client` header. This is a fixture failure, **not** a valid missing-feature RED and not the historical intermittent 500. After fixing the header and withholding route registration, the intended route assertion reproduced expected 200 / actual 404. Registering the route then passed.
- First complete cache HTTP run after the fixture fix: 15 passed. Added actual HTTPS Chromium: combined cache, ledger, message-summary and existing alarm HTTP regression passed **88/88**, including both real-browser fixtures. The existing Notifications assembly remains independently disabled in cache-only fixtures.
- Final expanded cache run: **18/18**, including actual HTTPS/MySQL Chromium, strict missing/null/nested configuration, all current fields/scopes, revoke-after-probe, five-second timeout measured within 4.5..10 seconds, actual probe cancellation on request cancellation, and provider exception suppression. The two new cases and stricter configuration were verified in this final run; results overlap the earlier 88 and are not additive coverage.
- Frontend focused route/page/navigation run: 99 passed before the final navigation case. Final full frontend: **53 files / 1358 tests passed**, with no failed/skipped unit cases. Strict `vue-tsc --noEmit` and Vite production build passed.
- Architecture: **29 passed**. Final whole Release build: **0 warnings / 0 errors**. Targeted formatter passed. No dependency additions, database model/schema/migration changes or EF migration commands.
- Real Chromium logs in to the actual ephemeral HTTPS Host with isolated MySQL/Platform permission, navigates through the real catalogue, reads the exact Disabled/Unavailable metadata, exercises keyboard activation and state filtering, verifies no mutation controls, and checks no horizontal overflow at 375/768/1440 pixels and 200% root text. Offline marks data stale; reconnect makes no automatic query. Provider health in this fixture is a registered controlled failing check, **not** a real Redis/HotStore adapter.
- Self-review checked explicit absent-registration handling (empty aggregate Healthy never becomes Available), All-field authority before/after probing, safe response shape, cooperative timeout/cancellation, complete client scope invalidation and no control/cache mutation references. No independent review is claimed.

## Operation, rollback and remaining work

The default deployment remains `Wes:CacheDiagnostics:Enabled=false`. To expose diagnostics, restart an identity-enabled deployment with this flag true and explicitly grant the four fields under `notifications.cache.read` with All scope through normal reviewed role management. The UI also needs the existing Platform visibility flag. No permission is seeded automatically. Turning the diagnostic flag off and restarting removes the API; no schema rollback or data deletion is needed. It does not turn providers on/off.

Future real cache/HotStore owners must explicitly register the named read-only health checks, bind their own finite timeouts/cancellation, and supply their domain projection/rebuild contracts separately. This slice does not implement Redis, cache fill/invalidation, owner rebuild, safety-dependent degradation or full DTC-NTF-007. Jobs, announcements, actual delivery channels and trusted source recovery remain T14 software work. No full Modules/Persistence/Route rerun or other Provider acceptance is inferred from this focused change; the full Modules historical failure remains recorded in [194](194-t14-alarm-console-tests.md).

Pitfalls updated: GEN-003 (invalid test data is also a consumer of finite enums) and GEN-006 (distinguish fixture failure, intended behavioral RED, focused GREEN and unresolved intermittency). No new reusable pitfall ID.
