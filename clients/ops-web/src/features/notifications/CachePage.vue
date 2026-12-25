<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from "vue";
import QueryState from "../../components/QueryState.vue";
import { ApiError, sessionState } from "../identity/identity-api";
import { CacheDiagnosticResponseError, mayReadCacheDiagnostics, queryCacheDiagnostics,
  type CacheDiagnosticRow, type CacheDiagnosticState } from "./cache-diagnostics";

const readable = computed(mayReadCacheDiagnostics);
const scope = computed(() => JSON.stringify(sessionState.subject));
const rows = shallowRef<CacheDiagnosticRow[]>([]);
const busy = ref(false); const fresh = ref(false); const error = ref(""); const online = ref(navigator.onLine);
const filter = ref<CacheDiagnosticState | "All">("All");
const visible = computed(() => rows.value.filter(row => filter.value === "All" || row.state === filter.value));
const state = computed(() => busy.value ? rows.value.length ? "stale" : "loading"
  : rows.value.length ? fresh.value ? "ready" : "stale" : error.value ? "error" : "empty");
const names: Record<CacheDiagnosticState, string> = { Disabled: "未启用", Available: "检查可用", Unavailable: "检查不可用" };
let controller = new AbortController(); let sequence = 0;
function cancel() { sequence++; controller.abort(); controller = new AbortController(); busy.value = false; fresh.value = false; }
watch(scope, () => { cancel(); rows.value = []; error.value = ""; filter.value = "All"; }, { flush: "sync" });
function connection() { online.value = navigator.onLine; if (!online.value) cancel(); }
onMounted(() => { addEventListener("online", connection); addEventListener("offline", connection); });
onUnmounted(() => { cancel(); removeEventListener("online", connection); removeEventListener("offline", connection); });
async function load() {
  if (!readable.value || !online.value || busy.value) return;
  cancel(); busy.value = true; error.value = "";
  const ticket = sequence; const signal = controller.signal; const fingerprint = scope.value;
  const current = () => sequence === ticket && fingerprint === scope.value && !signal.aborted;
  try {
    const result = await queryCacheDiagnostics(signal);
    if (current()) { rows.value = result; fresh.value = true; }
  } catch (failure) {
    if (!current()) return;
    if (failure instanceof CacheDiagnosticResponseError || failure instanceof ApiError && [401, 403, 404].includes(failure.status))
      rows.value = [];
    error.value = failure instanceof Error ? failure.message : "缓存诊断未确认，请显式重试。";
  } finally { if (ticket === sequence) busy.value = false; }
}
</script>

<template>
  <section class="cache-page" aria-labelledby="cache-title">
    <h1 id="cache-title">缓存与 HotStore 诊断</h1>
    <p class="notice">只读 Host 能力观察，不是库存账本、任务事实或安全授权。检查可用不代表允许控制设备或释放预约。
      未启用与检查不可用不同；本页不能改 key、清缓存或强清活跃预约。</p>
    <p>仅检查已注册的缓存能力；当前无真实缓存适配时显示未启用。不虚构投影版本、重建进度或业务数据年龄。</p>
    <p v-if="!readable" role="alert">缺少完整 All 范围缓存诊断读取权限。</p>
    <p v-if="!online" role="status">当前离线，已读诊断是陈旧参考；恢复连接后需手工重新读取。</p>
    <button type="button" data-test="read-cache" :disabled="!readable || !online || busy" @click="load">读取缓存能力</button>
    <label for="cache-state">状态筛选</label>
    <select id="cache-state" v-model="filter">
      <option value="All">全部</option>
      <option value="Disabled">未启用</option>
      <option value="Available">检查可用</option>
      <option value="Unavailable">检查不可用</option>
    </select>
    <p v-if="error && rows.length" role="alert" class="error">{{ error }}</p>
    <QueryState label="缓存诊断" :state="state" :busy="busy" :error-message="error"
      :stale-message="`陈旧诊断，仅供参考；上次观察 UTC：${rows[0]?.observedAt ?? '未确认'}`" @retry="load">
      <template #empty><p>尚未读取，不把未查询显示为未启用或健康。</p></template>
      <p v-if="rows.length && !visible.length" role="status">当前筛选没有匹配项；不代表所有缓存均健康。</p>
      <ul class="cache-rows" data-test="cache-rows" v-if="rows.length">
        <li v-for="row in visible" :key="row.kind">
          <h2>{{ row.kind }}</h2>
          <dl><dt>观察 Owner</dt><dd>{{ row.owner }}</dd>
            <dt>状态</dt><dd>{{ names[row.state] }} ({{ row.state }})</dd>
            <dt>观察结束 UTC</dt><dd>{{ row.observedAt }}</dd></dl>
        </li>
      </ul>
    </QueryState>
  </section>
</template>

<style scoped>
.cache-page { min-width: 0; overflow-wrap: anywhere; }
.cache-rows { list-style: none; padding: 0; display: grid; gap: var(--wes-space-3); }
.cache-rows > li { padding: var(--wes-space-4); border: 1px solid var(--wes-color-border-soft); border-radius: var(--wes-radius); }
dl { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: var(--wes-space-2); }
dd { margin: 0; }
label { margin-inline: var(--wes-space-3); }
@media (max-width: 30rem) { dl { grid-template-columns: minmax(0, 1fr); } }
</style>
