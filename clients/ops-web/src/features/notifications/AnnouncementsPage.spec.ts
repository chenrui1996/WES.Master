import { flushPromises, mount, type VueWrapper } from "@vue/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import AnnouncementsPage from "./AnnouncementsPage.vue";
import AnnouncementActionPanel from "./AnnouncementActionPanel.vue";
import { announcementCommandFields, announcementFeedFields, announcementManagementFields, announcementTime,
  mayManageAnnouncements, queryAnnouncementFeed, queryAnnouncementManagement, writeAnnouncement } from "./announcements";
import { forgetIdentity, sessionState, setAccessToken } from "../identity/identity-api";

const id = "11111111-1111-1111-1111-111111111111"; const user = "22222222-2222-2222-2222-222222222222";
const department = "33333333-3333-3333-3333-333333333333";
const feed = { id, title: "Literal <b>announcement</b>", content: "<script>alert(1)</script>",
  startsAt: "2020-01-01T00:00:00Z", endsAt: "2099-01-01T00:00:00Z", version: 1 };
const history = { ...feed, creatorId: user, departmentIds: [department], userIds: [user], roleIds: [],
  pdaEnabled: false, state: "Draft" as const, updatedAt: "2026-11-01T00:00:00Z" };
const response = (raw: unknown) => new Response(JSON.stringify(raw));
const page = (rows: unknown[], offset = 0) => ({ rows, offset, limit: 25 });
let wrapper: VueWrapper | undefined;
beforeEach(() => {
  setAccessToken("fixture", "2099-01-01T00:00:00Z");
  sessionState.subject = { tenantId: "t", userId: user, sessionId: "s", requiresPasswordChange: false, credentialVersion: null,
    grants: ["manage.read", "create", "revise", "publish", "withdraw"].map(kind => ({
      permission: `notifications.announcements.${kind}`, scope: 2, departments: [], fields: [...announcementCommandFields] })).concat([
      { permission: "notifications.announcements.read", scope: 0, departments: [], fields: [...announcementFeedFields] }]) };
  vi.stubGlobal("fetch", vi.fn(async () => response(page([feed]))));
});
afterEach(() => { wrapper?.unmount(); wrapper = undefined; vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); forgetIdentity(); });
async function click(test: string) {
  if (test === "announcement-preview") await wrapper!.get("form").trigger("submit");
  else await wrapper!.get(`[data-test="${test}"]`).trigger("click");
  await flushPromises();
}

it("reads personal literal content explicitly, never renders markup, and exposes no selector metadata", async () => {
  wrapper = mount(AnnouncementsPage); expect(fetch).not.toHaveBeenCalled(); await click("announcement-read");
  expect(wrapper.get('[data-test="announcement-feed-row"]').text()).toContain("<script>");
  expect(wrapper.find("script").exists()).toBe(false); expect(wrapper.find("b").exists()).toBe(false);
  expect(wrapper.text()).not.toContain(department);
  expect(fetch).toHaveBeenCalledWith("/api/notifications/announcements/feed?offset=0&limit=25&channel=Web",
    expect.objectContaining({ cache: "no-store" }));
});
it.each(announcementManagementFields)("requires complete All management field %s", field => {
  sessionState.subject!.grants.forEach(grant => { if (grant.permission.endsWith("manage.read")) grant.fields = grant.fields.filter(value => value !== field); });
  expect(mayManageAnnouncements()).toBe(false);
});
it.each([0, 1])("never combines restricted field scope %i into management authority", scope => {
  sessionState.subject!.grants.forEach(grant => grant.scope = scope);
  expect(mayManageAnnouncements()).toBe(false);
});
it("clears personal feed offline and never reads on reconnect", async () => {
  wrapper = mount(AnnouncementsPage); await click("announcement-read");
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(false); dispatchEvent(new Event("offline")); await flushPromises();
  expect(wrapper.find('[data-test="announcement-feed-row"]').exists()).toBe(false);
  vi.spyOn(navigator, "onLine", "get").mockReturnValue(true); dispatchEvent(new Event("online")); await flushPromises();
  expect(fetch).toHaveBeenCalledTimes(1);
});
it("clears and aborts late private responses after scope changes", async () => {
  let finish!: (value: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  wrapper = mount(AnnouncementsPage); await click("announcement-read");
  const signal = vi.mocked(fetch).mock.calls[0]![1]!.signal!;
  sessionState.subject!.tenantId = "other"; await flushPromises(); expect(signal.aborted).toBe(true);
  finish(response(page([feed]))); await flushPromises();
  expect(wrapper.find('[data-test="announcement-feed-row"]').exists()).toBe(false);
});
it("hides expired personal content without waiting for another server read", async () => {
  vi.useFakeTimers(); vi.setSystemTime(new Date("2098-12-31T23:59:59Z"));
  wrapper = mount(AnnouncementsPage); await click("announcement-read");
  expect(wrapper.find('[data-test="announcement-feed-row"]').exists()).toBe(true);
  vi.advanceTimersByTime(1000); await flushPromises();
  expect(wrapper.find('[data-test="announcement-feed-row"]').exists()).toBe(false);
});
it.each([401, 403, 404, 503])("does not keep personal contents looking current on error %i", async status => {
  wrapper = mount(AnnouncementsPage); await click("announcement-read");
  vi.mocked(fetch).mockResolvedValueOnce(new Response("{}", { status })); await click("announcement-read");
  expect(wrapper.find('[data-test="announcement-feed-row"]').exists()).toBe(false);
});
it("retains management history only as stale and disables writes after an uncertain read", async () => {
  wrapper = mount(AnnouncementsPage); await click("announcement-management-mode");
  vi.mocked(fetch).mockResolvedValueOnce(response(page([history]))); await click("announcement-read");
  expect(wrapper.get('[data-test="announcement-history-row"]').text()).toContain(department);
  vi.mocked(fetch).mockResolvedValueOnce(new Response("{}", { status: 503 })); await click("announcement-read");
  expect(wrapper.text()).toContain("陈旧");
  expect(wrapper.get('[data-test="announcement-publish"]').attributes("disabled")).toBeDefined();
});
it("paginates only after authorized reads and validates the returned offset", async () => {
  wrapper = mount(AnnouncementsPage);
  const many = Array.from({ length: 25 }, (_, index) => ({ ...feed, id: `${index.toString(16).padStart(8, "0")}-1111-1111-1111-111111111111` }));
  vi.mocked(fetch).mockResolvedValueOnce(response(page(many))); await click("announcement-read");
  vi.mocked(fetch).mockResolvedValueOnce(response(page([], 25)));
  await wrapper.findAll("button").find(button => button.text() === "下一页")!.trigger("click"); await flushPromises();
  expect(fetch).toHaveBeenLastCalledWith(expect.stringContaining("offset=25"), expect.anything());
});
it.each([
  null, {}, { rows: [], offset: 1, limit: 25 }, page([feed, feed]), { ...page([feed]), extra: true },
  page([{ ...feed, version: 9007199254740992 }]), page([{ ...feed, content: null }]),
  page([{ ...feed, startsAt: "2026-02-30T00:00:00Z" }]), page([{ ...feed, endsAt: feed.startsAt }]),
  page([{ ...feed, departmentIds: [department] }]), page([{ ...feed, title: " " }]),
])("rejects malformed personal projection %#", async raw => {
  vi.mocked(fetch).mockResolvedValueOnce(response(raw));
  await expect(queryAnnouncementFeed(0, new AbortController().signal)).rejects.toThrow("无效");
});
it.each([
  { ...history, userIds: [user, user] }, { ...history, departmentIds: [] }, { ...history, pdaEnabled: null },
  { ...history, state: "Unknown" }, { ...history, updatedAt: "not-time" }, { ...history, creatorId: "" },
])("rejects invalid management record %#", async raw => {
  vi.mocked(fetch).mockResolvedValueOnce(response(page([raw])));
  await expect(queryAnnouncementManagement(0, new AbortController().signal)).rejects.toThrow("无效");
});
it("preserves seven-digit UTC interval ordering", () => {
  expect(announcementTime("2026-11-01T00:00:00.0000001Z")! < announcementTime("2026-11-01T00:00:00.0000002+00:00")!).toBe(true);
  expect(announcementTime("2026-11-01T00:00:00+08:00")).toBeNull();
});
it("freezes an exact operation through lost response and confirms an explicit replay", async () => {
  wrapper = mount(AnnouncementActionPanel, { props: { target: { kind: "publish", row: history } } });
  await wrapper.get('[data-test="announcement-reason"]').setValue("Reviewed publication"); await click("announcement-preview");
  const key = wrapper.get('[data-test="announcement-operation"]').text();
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError("response lost")); await click("announcement-submit");
  expect(wrapper.text()).toContain("结果不明"); const first = vi.mocked(fetch).mock.calls[0]!;
  expect(fetch).toHaveBeenCalledTimes(1);
  vi.mocked(fetch).mockResolvedValueOnce(response({ decision: "Replayed", value: { ...history, version: 3, state: "Withdrawn" } }));
  await click("announcement-submit"); const second = vi.mocked(fetch).mock.calls[1]!;
  expect(first[1]!.body).toBe(second[1]!.body);
  expect(new Headers(second[1]!.headers).get("Idempotency-Key")).toBe(key);
  expect(wrapper.emitted("changed")).toHaveLength(1);
});
it("rejects a mismatched applied target/version/state rather than claiming success", async () => {
  vi.mocked(fetch).mockResolvedValueOnce(response({ decision: "Applied", value: history }));
  await expect(writeAnnouncement({ kind: "publish", row: history },
    { operationId: id, expectedVersion: 1, reason: "Publish" }, new AbortController().signal)).rejects.toThrow("无效");
});
it.each([400, 403, 404, 409])("never offers automatic or new-key recovery for definite rejection %i", async status => {
  wrapper = mount(AnnouncementActionPanel, { props: { target: { kind: "publish", row: history } } });
  await wrapper.get('[data-test="announcement-reason"]').setValue("Reviewed"); await click("announcement-preview");
  vi.mocked(fetch).mockResolvedValueOnce(new Response("{}", { status })); await click("announcement-submit");
  expect(wrapper.text()).toContain("请求已拒绝");
  expect(wrapper.find('[data-test="announcement-submit"]').exists()).toBe(false);
});
it("invalidates private pending commands on any subject change", async () => {
  wrapper = mount(AnnouncementActionPanel, { props: { target: { kind: "publish", row: history } } });
  await wrapper.get('[data-test="announcement-reason"]').setValue("Reviewed"); await click("announcement-preview");
  sessionState.subject!.sessionId = "other"; await flushPromises();
  expect(wrapper.find('[data-test="announcement-operation"]').exists()).toBe(false);
  expect(wrapper.text()).toContain("已改变");
});
it("validates and freezes draft defaults without sending before confirmation", async () => {
  wrapper = mount(AnnouncementActionPanel, { props: { target: { kind: "create" } } });
  for (const [test, value] of Object.entries({ title: "Draft", content: "Literal <b>content</b>", departments: department,
    users: user, start: "2026-11-01T00:00:00Z", reason: "Reviewed draft" }))
    await wrapper.get(`[data-test="announcement-${test}"]`).setValue(value);
  await click("announcement-preview"); expect(fetch).not.toHaveBeenCalled();
  const body = JSON.parse(wrapper.get('[data-test="announcement-payload"]').text());
  expect(body.expectedVersion).toBe(0); expect(body.pdaEnabled).toBe(false); expect(body).not.toHaveProperty("endsAt");
  expect(wrapper.find("b").exists()).toBe(false);
});
