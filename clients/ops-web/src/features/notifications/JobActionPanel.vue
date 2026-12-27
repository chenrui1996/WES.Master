<script setup lang="ts">
import { computed, onUnmounted, ref, shallowRef, watch } from "vue";
import { ApiError, sessionState } from "../identity/identity-api";
import { mayActJob, writeJob, type JobAction, type JobTarget } from "./jobs";
const props = defineProps<{ target: JobTarget | null; keys: string[]; online: boolean }>();
const emit = defineEmits<{ attempted: []; closed: []; denied: [] }>();
const reason = ref(""); const key = ref(""); const enabled = ref(true);
const original = shallowRef<{ target: JobTarget; body: JobAction } | null>(null);
const phase = ref<"editing" | "preview" | "sending" | "unknown" | "done" | "rejected">("editing");
const message = ref(""); let controller = new AbortController(); let sequence = 0;
const identity = computed(() => JSON.stringify(sessionState.subject));
const allowed = computed(() => props.target !== null && mayActJob(props.target.kind));
function reset() {
  sequence++; controller.abort(); controller = new AbortController(); original.value = null; phase.value = "editing"; reason.value = "";
  key.value = props.target && "row" in props.target && "key" in props.target.row ? props.target.row.key : props.keys[0] ?? "";
  enabled.value = props.target && "row" in props.target && "enabled" in props.target.row ? props.target.row.enabled : true; message.value = "";
}
watch(() => props.target, reset, { immediate: true });
watch(identity, () => { reset(); emit("denied"); }, { flush: "sync" });
onUnmounted(() => { sequence++; controller.abort(); });
function preview() {
  if (!props.target || !allowed.value || !props.online || !reason.value.trim() || reason.value.length > 512 || reason.value.includes("\0")) return;
  const target = structuredClone(props.target);
  const body: JobAction = { operationId: crypto.randomUUID(), expectedVersion: "row" in target ? target.row.version : 0, reason: reason.value };
  if (target.kind === "create" || target.kind === "revise") {
    if (!props.keys.includes(key.value)) return;
    body.key = key.value; body.enabled = enabled.value;
  }
  original.value = { target, body }; phase.value = "preview";
}
async function send() {
  if (!original.value || !allowed.value || !props.online || !["preview", "unknown"].includes(phase.value)) return;
  phase.value = "sending"; emit("attempted");
  const ticket = sequence; const frozen = original.value; const fingerprint = identity.value;
  try {
    const row = await writeJob(frozen.target, frozen.body, controller.signal);
    if (ticket !== sequence || fingerprint !== identity.value) return;
    phase.value = "done"; message.value = `操作已确认：${"state" in row ? row.state : "定义已保存"} · ${row.id}。重新读取当前状态。`;
  } catch (failure) {
    if (ticket !== sequence || fingerprint !== identity.value) return;
    if (failure instanceof ApiError && [401, 403].includes(failure.status)) { reset(); emit("denied"); return; }
    if (failure instanceof ApiError && [400, 404, 409].includes(failure.status)) {
      phase.value = "rejected"; message.value = "原操作已拒绝；关闭后重新读取，不自动创建新操作。";
    } else { phase.value = "unknown"; message.value = "原操作结果未确认。只恢复原键、原版本、原理由；不自动重试或排队。"; }
  }
}
</script>
<template>
  <section v-if="target" aria-label="任务操作" data-test="job-action-panel">
    <h2>{{ target.kind }} · 明确当前会话手动操作</h2>
    <template v-if="phase === 'editing'">
      <label v-if="target.kind === 'create' || target.kind === 'revise'">注册任务
        <select v-model="key" :disabled="target.kind === 'revise'" data-test="job-key"><option v-for="value in keys" :key="value">{{ value }}</option></select>
      </label>
      <label v-if="target.kind === 'create' || target.kind === 'revise'"><input v-model="enabled" type="checkbox">启用定义（不是自动计划）</label>
      <label>理由<textarea v-model="reason" maxlength="512" data-test="job-reason" /></label>
      <button type="button" data-test="job-preview" :disabled="!allowed || !online" @click="preview">预览原操作</button>
    </template>
    <template v-if="original">
      <pre data-test="job-original">{{ JSON.stringify(original, null, 2) }}</pre>
      <p>触发仅入队；process只认领一次并最多等待五秒。取消不是完成，Unknown保留任务保护；observe仅采纳真正观察到的停止。</p>
      <button v-if="phase === 'preview' || phase === 'unknown'" type="button" :disabled="!online || !allowed" data-test="job-confirm" @click="send">
        {{ phase === 'unknown' ? '恢复原操作' : '确认原操作' }}
      </button>
    </template>
    <p v-if="message" role="status">{{ message }}</p>
    <button type="button" :disabled="phase === 'sending' || phase === 'unknown'" data-test="job-close" @click="emit('closed')">关闭</button>
  </section>
</template>
<style scoped>
section { overflow-wrap: anywhere; }
pre { white-space: pre-wrap; overflow-wrap: anywhere; }
label { display: block; margin-block: .75rem; }
textarea, select { max-width: 100%; }
</style>
