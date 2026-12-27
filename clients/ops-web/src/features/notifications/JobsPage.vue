<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from "vue";
import QueryState from "../../components/QueryState.vue";
import { ApiError, sessionState } from "../identity/identity-api";
import JobActionPanel from "./JobActionPanel.vue";
import { JobResponseError, mayReadJobs, mayActJob, queryJobs, queryExecutions, registeredJobs, type JobDefinition, type JobExecution, type JobTarget } from "./jobs";
const definitions = shallowRef<JobDefinition[]>([]); const executions = shallowRef<JobExecution[]>([]); const keys = ref<string[]>([]);
const selected = shallowRef<JobDefinition | null>(null); const target = shallowRef<JobTarget | null>(null);
const online = ref(navigator.onLine); const busy = ref(false); const fresh = ref(false); const error = ref(""); const offset = ref(0);
const identity = computed(() => JSON.stringify(sessionState.subject)); const readable = computed(mayReadJobs);
const state = computed(() => busy.value ? definitions.value.length ? "stale" : "loading" : error.value ? "error" :
  definitions.value.length ? fresh.value ? "ready" : "stale" : "empty");
let controller = new AbortController(); let sequence = 0;
function invalidate() { sequence++; controller.abort(); controller = new AbortController(); busy.value = false; fresh.value = false; }
function clear() { invalidate(); definitions.value = []; executions.value = []; keys.value = []; selected.value = null; error.value = ""; }
watch(identity, () => { clear(); target.value = null; offset.value = 0; }, { flush: "sync" });
function connection() { online.value = navigator.onLine; if (!online.value) invalidate(); }
onMounted(() => { addEventListener("online", connection); addEventListener("offline", connection); });
onUnmounted(() => { invalidate(); removeEventListener("online", connection); removeEventListener("offline", connection); });
async function load() {
  if (!readable.value || !online.value || busy.value || target.value) return;
  invalidate(); busy.value = true; error.value = ""; const ticket = sequence; const fingerprint = identity.value;
  try {
    const signal = controller.signal;
    const rows = await queryJobs(offset.value, signal); const registered = await registeredJobs(signal);
    if (ticket !== sequence || fingerprint !== identity.value || signal.aborted) return;
    definitions.value = rows; keys.value = registered; fresh.value = true; executions.value = []; selected.value = null;
  } catch (failure) {
    if (ticket !== sequence) return;
    if (failure instanceof JobResponseError || failure instanceof ApiError && [401, 403, 404].includes(failure.status)) clear();
    error.value = failure instanceof Error ? failure.message : "读取未确认。";
  } finally { if (ticket === sequence) busy.value = false; }
}
async function history(row: JobDefinition, next = 0) {
  if (!fresh.value || !online.value || busy.value || target.value) return;
  busy.value = true; error.value = ""; const ticket = sequence; const signal = controller.signal;
  try {
    const rows = await queryExecutions(row.id, next, signal);
    if (ticket !== sequence || signal.aborted) return;
    executions.value = rows; selected.value = row; historyOffset.value = next;
  } catch (failure) {
    if (ticket !== sequence) return;
    executions.value = []; selected.value = null; invalidate();
    error.value = failure instanceof Error ? failure.message : "历史读取未确认。";
  } finally { if (ticket === sequence) busy.value = false; }
}
const historyOffset = ref(0);
async function page(delta: number) {
  const next = offset.value + delta * 25;
  if (!fresh.value || next < 0 || next > 10000) return;
  offset.value = next; definitions.value = []; await load();
}
function denied() { clear(); target.value = null; }
</script>
<template>
  <section aria-labelledby="jobs-title">
    <h1 id="jobs-title">注册任务与手动执行</h1>
    <p>Notifications owner · 当前会话手动发起，不是后台服务账号。无自动计划、Quartz、重试或物理控制。UTC历史不是实时进度。</p>
    <p v-if="!readable" role="alert">缺少当前完整十六字段 All 权限。</p>
    <p v-if="!online" role="status">离线：禁止写入、不排队，仅保留陈旧参考与原操作恢复上下文。</p>
    <button type="button" data-test="job-read" :disabled="!readable || !online || busy || !!target" @click="load">读取任务</button>
    <button v-if="mayActJob('create')" type="button" data-test="job-create" :disabled="!fresh || !keys.length || !online || busy || !!target"
      @click="target = { kind: 'create' }">新建注册任务定义</button>
    <p v-if="fresh && !keys.length" role="status">部署未注册任务，明确不可执行；不是成功空任务。</p>
    <QueryState label="任务定义" :state="state" :busy="busy" :error-message="error" stale-message="数据已陈旧，显式重读后操作。" @retry="load">
      <template #empty><p>{{ fresh ? '当前页无定义。' : '尚未读取，不把未查询当作没有任务。' }}</p></template>
      <article v-for="row in definitions" :key="row.id">
        <h2>{{ row.key }}</h2><p>{{ row.id }} · 版本 {{ row.version }} · {{ row.enabled ? '启用' : '停用' }}</p>
        <button type="button" :disabled="!fresh || !online || busy || !!target" data-test="job-history" @click="history(row)">读取执行历史</button>
        <button v-for="kind in (['revise', 'trigger'] as const)" :key="kind" type="button" :data-test="`job-${kind}`"
          :disabled="!mayActJob(kind) || !fresh || !online || busy || !!target || kind === 'trigger' && !row.enabled" @click="target = { kind, row }">{{ kind }}</button>
      </article>
    </QueryState>
    <button type="button" :disabled="offset === 0 || !fresh || busy || !!target || !online" @click="page(-1)">上一页定义</button>
    <button type="button" :disabled="definitions.length < 25 || offset >= 10000 || !fresh || busy || !!target || !online" @click="page(1)">下一页定义</button>
    <section v-if="selected" aria-label="执行历史">
      <h2>{{ selected.key }} · UTC执行历史（每页25）</h2>
      <p v-if="!executions.length">当前页无执行记录。</p>
      <article v-for="row in executions" :key="row.id" data-test="job-execution">
        <h3>{{ row.state }} · {{ row.id }}</h3>
        <p>Job {{ row.jobId }} · 定义版本 {{ row.definitionVersion }} · 执行版本 {{ row.version }} · {{ row.kind }} · 发起者 {{ row.actorId }}</p>
        <p>入队 {{ row.queuedAt }} · 开始 {{ row.startedAt ?? '未开始' }} · 观察完成 {{ row.finishedAt ?? '未观察停止' }} · 实际计数 {{ row.resultCount ?? '未披露' }}</p>
        <p v-if="row.state === 'Unknown'">Unknown保留跨定义版本保护，不能重跑或人工伪造完成；只能observe已观察的原handler停止。进程丢失的claim保持Unknown。</p>
        <button v-for="kind in (['process', 'cancel', 'observe'] as const)" :key="kind" type="button" :data-test="`job-${kind}`"
          :disabled="!mayActJob(kind) || !fresh || !online || busy || !!target || (kind === 'process' ? row.state !== 'Queued' : !['Running', 'CancelRequested', 'Unknown'].includes(row.state))"
          @click="target = { kind, row }">{{ kind }}</button>
      </article>
      <button type="button" :disabled="historyOffset === 0 || busy || !!target || !fresh || !online" @click="history(selected, historyOffset - 25)">上一页执行</button>
      <button type="button" :disabled="executions.length < 25 || historyOffset >= 10000 || busy || !!target || !fresh || !online" @click="history(selected, historyOffset + 25)">下一页执行</button>
    </section>
    <JobActionPanel :target="target" :keys="keys" :online="online" @attempted="invalidate" @closed="target = null" @denied="denied" />
  </section>
</template>
<style scoped>
section { overflow-wrap: anywhere; }
article { padding-block: .75rem; }
button { margin: .25rem; }
</style>
