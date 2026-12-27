import { flushPromises, mount, type VueWrapper } from "@vue/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import CachePage from "./CachePage.vue";
import { cacheDiagnosticFields, queryCacheDiagnostics } from "./cache-diagnostics";
import { forgetIdentity, sessionState, setAccessToken } from "../identity/identity-api";

const observedAt = "2026-11-02T00:00:00Z";
const rows = [
  { owner: "Host", kind: "Cache", state: "Disabled", observedAt },
  { owner: "Host", kind: "HotStore", state: "Unavailable", observedAt },
];
const response = (value: unknown = { rows }) => new Response(JSON.stringify(value));
let wrapper: VueWrapper | undefined;
async function read() { await wrapper!.get('[data-test="read-cache"]').trigger("click"); await flushPromises(); }
beforeEach(() => {
  setAccessToken("fixture", "2099-01-01T00:00:00Z");
  sessionState.subject = { tenantId: "t1", userId: "u1", sessionId: "s1", requiresPasswordChange: false,
    credentialVersion: null, grants: [{ permission: "notifications.cache.read", scope: 2, departments: [], fields: [...cacheDiagnosticFields] }] };
  vi.stubGlobal("fetch", vi.fn(async () => response()));
});
afterEach(() => { wrapper?.unmount(); wrapper = undefined; vi.unstubAllGlobals(); vi.restoreAllMocks(); forgetIdentity(); });

it("reads only explicitly, distinguishes disabled from unavailable and offers no mutations", async () => {
  wrapper = mount(CachePage);
  expect(fetch).not.toHaveBeenCalled();
  expect(wrapper.text()).toContain("尚未读取");
  await read();
  expect(fetch).toHaveBeenCalledWith("/api/notifications/cache", expect.objectContaining({ cache: "no-store" }));
  const list = wrapper.get('[data-test="cache-rows"]');
  expect(list.findAll("li")).toHaveLength(2);
  expect(list.text()).toContain("Disabled");
  expect(list.text()).toContain("Unavailable");
  expect(wrapper.text()).toContain("不能改 key");
  expect(wrapper.findAll("button")).toHaveLength(1);
  await wrapper.get("#cache-state").setValue("Available");
  expect(list.findAll("li")).toHaveLength(0);
  expect(wrapper.text()).toContain("当前筛选没有匹配项");
  expect(fetch).toHaveBeenCalledTimes(1);
});
it.each(cacheDiagnosticFields)("requires independent full All field %s", async missing => {
  sessionState.subject!.grants[0]!.fields = cacheDiagnosticFields.filter(field => field !== missing);
  sessionState.subject!.grants.push({ permission: "notifications.cache.read", scope: 0, departments: [], fields: [missing] });
  wrapper = mount(CachePage); await read(); expect(fetch).not.toHaveBeenCalled();
});
it.each([0, 1])("rejects restricted scope %i", async scope => {
  sessionState.subject!.grants[0]!.scope = scope;
  wrapper = mount(CachePage); await read(); expect(fetch).not.toHaveBeenCalled();
});
it.each(["notifications.alarms.read", "platform.messages.read"])("does not borrow %s", async permission => {
  sessionState.subject!.grants[0]!.permission = permission;
  wrapper = mount(CachePage); await read(); expect(fetch).not.toHaveBeenCalled();
});
it("does not read while a password change is required", async () => {
  sessionState.subject!.requiresPasswordChange = true;
  wrapper = mount(CachePage); await read(); expect(fetch).not.toHaveBeenCalled();
});
it.each([
  null, {}, { rows: [] }, { rows: [rows[0]] }, { rows: [...rows, rows[0]] },
  { rows, payload: "private" }, { rows: [rows[0], rows[0]] }, { rows: [rows[1], rows[0]] },
  { rows: [{ ...rows[0], owner: "Wms" }, rows[1]] },
  { rows: [{ ...rows[0], state: "Healthy" }, rows[1]] },
  { rows: [{ ...rows[0], state: null }, rows[1]] },
  { rows: [{ ...rows[0], kind: "Other" }, rows[1]] },
  { rows: [{ ...rows[0], key: "secret" }, rows[1]] },
  { rows: [{ ...rows[0], observedAt: "2026-02-30T00:00:00Z" }, rows[1]] },
  { rows: [{ ...rows[0], observedAt: "2026-11-02T00:00:00+08:00" }, rows[1]] },
  { rows: [{ ...rows[0], observedAt: "2026-11-02" }, rows[1]] },
  { rows: [rows[0], { ...rows[1], observedAt: "2026-11-02T00:00:01Z" }] },
])("rejects malformed or incomplete observations and clears retained data %#", async invalid => {
  wrapper = mount(CachePage); await read();
  vi.mocked(fetch).mockResolvedValueOnce(response(invalid)); await read();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(false);
  expect(wrapper.text()).toContain("无效");
});
it.each(["owner", "kind", "state", "observedAt"])("rejects missing row field %s", async field => {
  const value = Object.fromEntries(Object.entries(rows[0]!).filter(([key]) => key !== field));
  vi.mocked(fetch).mockResolvedValueOnce(response({ rows: [value, rows[1]] }));
  await expect(queryCacheDiagnostics(new AbortController().signal)).rejects.toThrow("无效");
});
it.each([401, 403, 404])("clears retained observations on authorization/unavailable-route status %i", async status => {
  wrapper = mount(CachePage); await read();
  vi.mocked(fetch).mockResolvedValueOnce(new Response(JSON.stringify({ code: "Denied", correlationId: "c1" }), { status }));
  await read();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(false);
});
it("retains clearly stale observations on 503 rather than inventing disabled rows", async () => {
  wrapper = mount(CachePage); await read();
  vi.mocked(fetch).mockResolvedValueOnce(new Response(JSON.stringify({ code: "Unavailable", correlationId: "c1" }), { status: 503 }));
  await read();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(true);
  expect(wrapper.text()).toContain("陈旧");
  expect(wrapper.text()).toContain("c1");
});
it("clears prior data on malformed JSON", async () => {
  wrapper = mount(CachePage); await read();
  vi.mocked(fetch).mockResolvedValueOnce(new Response("{")); await read();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(false);
  expect(wrapper.text()).toContain("无效");
});
it("clears on permission change and discards an in-flight response from the old scope", async () => {
  wrapper = mount(CachePage); await read();
  let finish!: (value: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  await wrapper.get('[data-test="read-cache"]').trigger("click"); await flushPromises();
  const options = vi.mocked(fetch).mock.calls.at(-1)![1]!;
  sessionState.subject!.grants = []; await flushPromises();
  expect(options.signal!.aborted).toBe(true);
  finish(response()); await flushPromises();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(false);
});
it("clears on tenant/subject change even with identical grants", async () => {
  wrapper = mount(CachePage); await read();
  sessionState.subject!.tenantId = "t2"; await flushPromises();
  expect(wrapper.find('[data-test="cache-rows"]').exists()).toBe(false);
  expect(fetch).toHaveBeenCalledTimes(1);
});
it("does not automatically refresh on offline recovery", async () => {
  wrapper = mount(CachePage); await read();
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
  dispatchEvent(new Event("offline")); await flushPromises(); await read();
  expect(wrapper.text()).toContain("陈旧");
  expect(fetch).toHaveBeenCalledTimes(1);
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(true);
  dispatchEvent(new Event("online")); await flushPromises();
  expect(fetch).toHaveBeenCalledTimes(1);
});
it("aborts pending reads on unmount", async () => {
  let signal: AbortSignal | undefined;
  vi.mocked(fetch).mockImplementationOnce((_url, options) => {
    signal = options?.signal ?? undefined;
    return new Promise(() => {});
  });
  wrapper = mount(CachePage); await wrapper.get('[data-test="read-cache"]').trigger("click");
  wrapper.unmount(); wrapper = undefined;
  expect(signal?.aborted).toBe(true);
});
it("shows Available only for actual validated healthy observations", async () => {
  vi.mocked(fetch).mockResolvedValueOnce(response({ rows: rows.map(row => ({ ...row, state: "Available" })) }));
  wrapper = mount(CachePage); await read();
  expect(wrapper.get('[data-test="cache-rows"]').text()).toContain("Available");
});
