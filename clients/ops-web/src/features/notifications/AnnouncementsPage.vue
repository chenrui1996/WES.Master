<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from "vue";
import QueryState from "../../components/QueryState.vue";
import { ApiError, sessionState } from "../identity/identity-api";
import AnnouncementActionPanel from "./AnnouncementActionPanel.vue";
import { AnnouncementResponseError, announcementTime, mayChangeAnnouncement, mayManageAnnouncements, mayReadAnnouncements,
  queryAnnouncementFeed, queryAnnouncementManagement, type AnnouncementFeedRow, type AnnouncementRow, type AnnouncementTarget } from "./announcements";

const mode = ref<"feed" | "management">(mayReadAnnouncements() ? "feed" : "management");
const manageable = computed(mayManageAnnouncements); const feedReadable = computed(mayReadAnnouncements);
const readable = computed(() => mode.value === "feed" ? feedReadable.value : manageable.value);
const feed = shallowRef<AnnouncementFeedRow[]>([]); const history = shallowRef<AnnouncementRow[]>([]);
const target = shallowRef<AnnouncementTarget | null>(null);
const rows = computed(() => mode.value === "feed" ? feed.value : history.value);
const scope = computed(() => JSON.stringify(sessionState.subject));
const offset = ref(0); const loadedCount = ref(0); const readAt = ref("");
const online = ref(navigator.onLine); const busy = ref(false); const fresh = ref(false); const error = ref("");
const now = ref(new Date().toISOString());
const visibleFeed = computed(() => {
  const current = announcementTime(now.value)!;
  return feed.value.filter(row => announcementTime(row.startsAt)! <= current && announcementTime(row.endsAt)! > current);
});
const state = computed(() => busy.value ? rows.value.length ? "stale" : "loading"
  : rows.value.length ? fresh.value ? "ready" : "stale" : error.value ? "error" : "empty");
let controller = new AbortController(); let sequence = 0; let timer: ReturnType<typeof setInterval> | undefined;
function cancel() { sequence++; controller.abort(); controller = new AbortController(); busy.value = false; fresh.value = false; }
function clear() { cancel(); feed.value = []; history.value = []; loadedCount.value = 0; readAt.value = ""; error.value = ""; }
watch(scope, () => { clear(); target.value = null; offset.value = 0; }, { flush: "sync" });
watch(mode, () => { clear(); target.value = null; offset.value = 0; }, { flush: "sync" });
function connection() { online.value = navigator.onLine; if (!online.value) { cancel(); feed.value = []; } }
function tick() { now.value = new Date().toISOString(); }
onMounted(() => { addEventListener("online", connection); addEventListener("offline", connection); addEventListener("focus", tick); timer = setInterval(tick, 1000); });
onUnmounted(() => {
  cancel(); removeEventListener("online", connection); removeEventListener("offline", connection); removeEventListener("focus", tick);
  if (timer !== undefined) clearInterval(timer);
});
async function load() {
  if (!readable.value || !online.value || busy.value || target.value) return;
  cancel(); busy.value = true; error.value = ""; feed.value = [];
  const ticket = sequence; const signal = controller.signal; const fingerprint = scope.value; const selected = mode.value;
  const current = () => sequence === ticket && fingerprint === scope.value && !signal.aborted;
  try {
    if (selected === "feed") {
      const result = await queryAnnouncementFeed(offset.value, signal);
      if (current()) { feed.value = result; loadedCount.value = result.length; }
    } else {
      const result = await queryAnnouncementManagement(offset.value, signal);
      if (current()) { history.value = result; loadedCount.value = result.length; }
    }
    if (current()) { fresh.value = true; readAt.value = new Date().toISOString(); tick(); }
  } catch (failure) {
    if (!current()) return;
    if (failure instanceof AnnouncementResponseError || failure instanceof ApiError && [401, 403, 404].includes(failure.status)) history.value = [];
    error.value = failure instanceof Error ? failure.message : "公告读取未确认，请显式重试。";
  } finally { if (ticket === sequence) busy.value = false; }
}
async function page(delta: number) {
  if (!fresh.value || busy.value || target.value || !online.value) return;
  const next = offset.value + delta * 25;
  if (next < 0 || next > 10000) return;
  clear(); offset.value = next; await load();
}
function attempted() { cancel(); feed.value = []; }
function denied() { clear(); target.value = null; }
function select(kind: "revise" | "publish" | "withdraw", row: AnnouncementRow) {
  if (fresh.value && online.value && mayChangeAnnouncement(kind)) target.value = { kind, row };
}
</script>

<template>
  <section class="announcements-page" aria-labelledby="announcements-title">
    <h1 id="announcements-title">公告与发布历史</h1>
    <p class="notice">公告不是强制已读证明、推送回执或设备授权。个人视图按服务器读取时的当前受众过滤；
      不自动轮询，目录变更与撤回需手工重新读取。本地过期内容自动隐藏，离线清除个人内容。</p>
    <div role="group" aria-label="公告视图">
      <button type="button" :aria-pressed="mode === 'feed'" :disabled="!feedReadable || !!target || busy" data-test="announcement-feed-mode" @click="mode = 'feed'">个人有效公告</button>
      <button type="button" :aria-pressed="mode === 'management'" :disabled="!manageable || !!target || busy" data-test="announcement-management-mode" @click="mode = 'management'">管理与历史</button>
    </div>
    <p v-if="!readable" role="alert">缺少当前视图的完整字段权限；管理还需 All 范围。</p>
    <p v-if="!online" role="status">当前离线；个人内容已清除，历史仅陈旧参考，禁止写入。</p>
    <button type="button" data-test="announcement-read" :disabled="!readable || !online || busy || !!target" @click="load">读取公告</button>
    <button v-if="mode === 'management' && mayChangeAnnouncement('create')" type="button" data-test="announcement-create"
      :disabled="!online || busy || !!target" @click="target = { kind: 'create' }">新建草稿</button>
    <p v-if="readAt">读取时间 UTC：{{ readAt }} · 偏移 {{ offset }} · 每页 25 条；不是实时推送。</p>
    <p v-if="error && rows.length" role="alert">{{ error }}</p>
    <QueryState label="公告" :state="state" :busy="busy" :error-message="error" stale-message="历史数据陈旧，请手工重新读取后再操作。" @retry="load">
      <template #empty><p>{{ fresh ? '当前页无符合条件的公告。' : '尚未读取，不把未查询显示为没有公告。' }}</p></template>
      <template v-if="mode === 'feed'">
        <p v-if="feed.length && !visibleFeed.length" role="status">本页内容已过期或尚未生效，请重新读取。</p>
        <article v-for="row in visibleFeed" :key="row.id" data-test="announcement-feed-row">
          <h2>{{ row.title }}</h2><p class="plain-content">{{ row.content }}</p>
          <p>有效 UTC：{{ row.startsAt }} 至 {{ row.endsAt }}（不含结束） · 版本 {{ row.version }}</p>
        </article>
      </template>
      <template v-else>
        <article v-for="row in history" :key="row.id" data-test="announcement-history-row">
          <h2>{{ row.title }} · {{ row.state }}</h2><p class="plain-content">{{ row.content }}</p>
          <dl><dt>公告 UUID</dt><dd>{{ row.id }}</dd><dt>创建者 UUID</dt><dd>{{ row.creatorId }}</dd>
            <dt>版本 / 最后更新 UTC</dt><dd>{{ row.version }} / {{ row.updatedAt }}</dd>
            <dt>有效 UTC</dt><dd>{{ row.startsAt }} 至 {{ row.endsAt }}（不含结束）</dd>
            <dt>部门 UUID</dt><dd>{{ row.departmentIds.join(', ') }}</dd><dt>用户 UUID</dt><dd>{{ row.userIds.join(', ') || '无' }}</dd>
            <dt>角色 UUID</dt><dd>{{ row.roleIds.join(', ') || '无' }}</dd><dt>PDA feed</dt><dd>{{ row.pdaEnabled ? '显式允许' : '不允许' }}</dd></dl>
          <template v-for="kind in (['revise', 'publish', 'withdraw'] as const)" :key="kind">
            <button v-if="mayChangeAnnouncement(kind) && (kind === 'withdraw' ? row.state === 'Published' : row.state === 'Draft')"
              type="button" :data-test="`announcement-${kind}`" :disabled="!fresh || !online || busy || !!target" @click="select(kind, row)">
              {{ { revise: '修订草稿', publish: '发布', withdraw: '撤回' }[kind] }}</button>
          </template>
        </article>
      </template>
    </QueryState>
    <nav aria-label="公告分页">
      <button type="button" :disabled="!fresh || !online || busy || !!target || offset === 0" @click="page(-1)">上一页</button>
      <button type="button" :disabled="!fresh || !online || busy || !!target || offset >= 10000 || loadedCount < 25" @click="page(1)">下一页</button>
    </nav>
    <AnnouncementActionPanel v-if="target" :target="target" @close="target = null" @attempted="attempted" @changed="attempted" @denied="denied" />
  </section>
</template>

<style scoped>
.announcements-page { min-width: 0; overflow-wrap: anywhere; }
article { margin-block: var(--wes-space-3); padding: var(--wes-space-4); border: 1px solid var(--wes-color-border-soft); border-radius: var(--wes-radius); }
.plain-content { white-space: pre-wrap; }
button { min-height: 2.75rem; }
dl { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: var(--wes-space-2); }
dd { margin: 0; }
@media (max-width: 30rem) { dl { grid-template-columns: minmax(0, 1fr); } }
</style>
