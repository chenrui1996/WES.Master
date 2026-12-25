import { flushPromises, mount, type VueWrapper } from "@vue/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import JobsPage from "./JobsPage.vue";
import JobActionPanel from "./JobActionPanel.vue";
import { jobFields, mayReadJobs } from "./jobs";
import { forgetIdentity, sessionState, setAccessToken } from "../identity/identity-api";
const id = "11111111-1111-4111-8111-111111111111";
const row = { id, key: "notifications.counts", enabled: true, version: 1 };
const response = (raw: unknown) => new Response(JSON.stringify(raw));
let wrapper: VueWrapper | undefined;
beforeEach(() => {
  setAccessToken("fixture", "2099-01-01T00:00:00Z");
  sessionState.subject = { tenantId: "t", userId: id, sessionId: "s", requiresPasswordChange: false, credentialVersion: null,
    grants: ["read", "create", "revise", "trigger", "process", "cancel", "observe"].map(kind => ({
      permission: `notifications.jobs.${kind}`, scope: 2, departments: [], fields: [...jobFields] })) };
  vi.stubGlobal("fetch", vi.fn(async (url: string) => url.includes("registered")
    ? response(["notifications.counts"]) : response({ rows: [row], offset: 0, limit: 25 })));
});
afterEach(() => { wrapper?.unmount(); wrapper = undefined; vi.unstubAllGlobals(); vi.restoreAllMocks(); forgetIdentity(); });
async function click(test: string) { await wrapper!.get(`[data-test="${test}"]`).trigger("click"); await flushPromises(); }
it.each(jobFields)("requires complete All field %s", field => {
  sessionState.subject!.grants[0]!.fields = jobFields.filter(value => value !== field); expect(mayReadJobs()).toBe(false);
});
it("reads only explicitly and keeps actual child original Unknown across parent read invalidation and offline", async () => {
  wrapper = mount(JobsPage); expect(fetch).not.toHaveBeenCalled(); await click("job-read"); await click("job-create");
  await wrapper.get('[data-test="job-reason"]').setValue("Original manual reason");
  await click("job-preview");
  const original = wrapper.get('[data-test="job-original"]').text();
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError("Lost response"));
  await click("job-confirm");
  expect(wrapper.findComponent(JobActionPanel).exists()).toBe(true);
  expect(wrapper.get('[data-test="job-original"]').text()).toBe(original);
  expect(wrapper.get('[data-test="job-read"]').attributes("disabled")).toBeDefined();
  const first = vi.mocked(fetch).mock.calls[2]![1]!;
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(false); dispatchEvent(new Event("offline")); await flushPromises();
  expect(wrapper.get('[data-test="job-confirm"]').attributes("disabled")).toBeDefined();
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(true); dispatchEvent(new Event("online")); await flushPromises();
  expect(fetch).toHaveBeenCalledTimes(3);
  vi.mocked(fetch).mockResolvedValueOnce(response({ decision: "Replayed", value: row }));
  await click("job-confirm");
  const replay = vi.mocked(fetch).mock.calls[3]![1]!;
  expect(replay.body).toBe(first.body); expect(replay.headers).toEqual(first.headers);
  expect(wrapper.text()).toContain("操作已确认");
});
it("clears the actual child private original on initiating identity change", async () => {
  wrapper = mount(JobsPage); await click("job-read"); await click("job-create");
  await wrapper.get('[data-test="job-reason"]').setValue("Original");
  await click("job-preview"); expect(wrapper.find('[data-test="job-original"]').exists()).toBe(true);
  sessionState.subject!.sessionId = "different"; await flushPromises();
  expect(wrapper.find('[data-test="job-original"]').exists()).toBe(false);
});
it("shows unregistered explicitly unavailable, not a successful runnable empty job", async () => {
  vi.mocked(fetch).mockResolvedValueOnce(response({ rows: [], offset: 0, limit: 25 })).mockResolvedValueOnce(response([]));
  wrapper = mount(JobsPage); await click("job-read");
  expect(wrapper.text()).toContain("部署未注册任务"); expect(wrapper.get('[data-test="job-create"]').attributes("disabled")).toBeDefined();
});
it("aborts late read responses on identity changes", async () => {
  let finish!: (response: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  wrapper = mount(JobsPage); await click("job-read");
  sessionState.subject!.tenantId = "other"; await flushPromises();
  finish(response({ rows: [row], offset: 0, limit: 25 })); await flushPromises();
  expect(wrapper.text()).not.toContain(row.key);
});
