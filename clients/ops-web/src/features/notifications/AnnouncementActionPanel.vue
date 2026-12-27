<script setup lang="ts">
import { computed, onMounted, onUnmounted, reactive, ref, shallowRef, useId, watch } from "vue";
import { ApiError, sessionState } from "../identity/identity-api";
import { announcementIds, announcementTime, mayChangeAnnouncement, writeAnnouncement,
  type AnnouncementAction, type AnnouncementDraft, type AnnouncementTarget } from "./announcements";

const props = defineProps<{ target: AnnouncementTarget }>();
const emit = defineEmits<{ attempted: []; changed: []; denied: []; close: [] }>();
const inputId = useId();
const phase = ref<"draft" | "preview" | "submitting" | "unknown" | "confirmed" | "rejected" | "invalidated">("draft");
const source = props.target.kind === "create" ? null : props.target.row;
const form = reactive({ title: source?.title ?? "", content: source?.content ?? "", departments: source?.departmentIds.join(",") ?? "",
  users: source?.userIds.join(",") ?? "", roles: source?.roleIds.join(",") ?? "", startsAt: source?.startsAt ?? "",
  endsAt: source?.endsAt ?? "", pdaEnabled: source?.pdaEnabled ?? false, reason: "" });
const command = shallowRef<AnnouncementAction | AnnouncementDraft | null>(null);
const online = ref(navigator.onLine); const error = ref("");
const draftAction = computed(() => props.target.kind === "create" || props.target.kind === "revise");
const allowed = computed(() => mayChangeAnnouncement(props.target.kind) && (props.target.kind === "create"
  || (props.target.kind === "withdraw" ? props.target.row.state === "Published" : props.target.row.state === "Draft")));
const title = computed(() => ({ create: "创建公告草稿", revise: "修订公告草稿", publish: "发布公告", withdraw: "撤回公告" })[props.target.kind]);
const fingerprint = computed(() => JSON.stringify([sessionState.subject, props.target]));
let controller = new AbortController(); let sequence = 0;
function cancel() { sequence++; controller.abort(); controller = new AbortController(); }
watch(fingerprint, () => {
  cancel(); command.value = null; Object.assign(form, { title: "", content: "", departments: "", users: "", roles: "", startsAt: "", endsAt: "", reason: "", pdaEnabled: false });
  phase.value = "invalidated"; error.value = "";
}, { flush: "sync" });
function connection() {
  online.value = navigator.onLine;
  if (!online.value && phase.value === "submitting") { cancel(); phase.value = "unknown"; error.value = "连接中断，结果不明；仅恢复原操作。"; }
}
onMounted(() => { addEventListener("online", connection); addEventListener("offline", connection); });
onUnmounted(() => { cancel(); removeEventListener("online", connection); removeEventListener("offline", connection); });
function ids(text: string) { return text.trim() ? text.split(",").map(value => value.trim().toLowerCase()).sort() : []; }
function preview() {
  if (phase.value !== "draft" || !allowed.value || !online.value) return;
  if (!form.reason.trim() || form.reason.length > 512 || form.reason.includes("\0")) { error.value = "请输入非空理由，最多 512 字。"; return; }
  const action: AnnouncementAction = { operationId: crypto.randomUUID(), expectedVersion: props.target.kind === "create" ? 0 : props.target.row.version, reason: form.reason };
  if (draftAction.value) {
    const departments = ids(form.departments); const users = ids(form.users); const roles = ids(form.roles);
    const start = announcementTime(form.startsAt); const end = form.endsAt ? announcementTime(form.endsAt) : null;
    if (!form.title.trim() || form.title.length > 128 || !form.content.trim() || form.content.length > 4000
      || form.title.includes("\0") || form.content.includes("\0") || !announcementIds(departments) || !departments.length
      || !announcementIds(users) || !announcementIds(roles) || !users.length && !roles.length || !start
      || form.endsAt && !end || end && start >= end || !form.endsAt && Date.parse(form.startsAt) > Date.parse("9999-12-24T23:59:59Z")) {
      error.value = "请核对标题、正文、受众 UUID（每类最多 100 个）和 UTC 有效区间；空结束时间默认七天。"; return;
    }
    const body: AnnouncementDraft = { ...action, title: form.title, content: form.content, departmentIds: departments,
      userIds: users, roleIds: roles, startsAt: form.startsAt, pdaEnabled: form.pdaEnabled };
    if (form.endsAt) body.endsAt = form.endsAt;
    if (new TextEncoder().encode(JSON.stringify(body)).length > 32768) { error.value = "公告请求超过 32768 字节，请减少内容或受众。"; return; }
    command.value = body;
  } else command.value = action;
  error.value = ""; phase.value = "preview";
}
async function submit() {
  if (!allowed.value || !online.value || !command.value || !["preview", "unknown"].includes(phase.value)) return;
  const frozen = command.value; const target = props.target; cancel();
  const ticket = sequence; const signal = controller.signal; const scope = fingerprint.value;
  const current = () => ticket === sequence && scope === fingerprint.value && !signal.aborted;
  phase.value = "submitting"; error.value = ""; emit("attempted");
  try {
    await writeAnnouncement(target, frozen, signal);
    if (current()) { phase.value = "confirmed"; emit("changed"); }
  } catch (failure) {
    if (!current()) return;
    phase.value = failure instanceof ApiError && [400, 401, 403, 404, 409].includes(failure.status) ? "rejected" : "unknown";
    error.value = failure instanceof Error ? failure.message : "操作结果不明，请核对原键。";
    if (failure instanceof ApiError && [401, 403].includes(failure.status)) emit("denied");
  }
}
</script>

<template>
  <section class="announcement-action" :aria-labelledby="`${inputId}-title`" :aria-busy="phase === 'submitting'">
    <h2 :id="`${inputId}-title`">{{ title }} · 二次确认</h2>
    <p class="notice">公告仅为软件内容发布，不代表强制已读、推送送达或设备操作授权。
      未确认结果只恢复原键；关闭、刷新或导航会丢失内存上下文，请先记录操作 UUID。</p>
    <p v-if="!online" role="status">当前离线，禁止写入，不排队、不自动提交。</p>
    <p v-if="phase === 'invalidated'" role="alert">主体、权限或目标已改变，请关闭后重新读取。</p>
    <p v-else-if="!allowed" role="alert">当前权限或状态不允许此操作。</p>
    <form v-else-if="phase === 'draft'" @submit.prevent="preview">
      <fieldset :disabled="!online">
        <legend>{{ title }}输入</legend>
        <template v-if="draftAction">
          <label :for="`${inputId}-name`">标题（最多 128 字）</label><input :id="`${inputId}-name`" v-model="form.title" maxlength="128" data-test="announcement-title" />
          <label :for="`${inputId}-content`">纯文本正文（最多 4000 字）</label><textarea :id="`${inputId}-content`" v-model="form.content" maxlength="4000" data-test="announcement-content" />
          <p>精确部门 ∩（指定用户 ∪ 当前角色成员）；使用已核对的 UUID，逗号分隔。候选选择器尚未实现。</p>
          <label :for="`${inputId}-departments`">部门 UUID（必填）</label><textarea :id="`${inputId}-departments`" v-model="form.departments" data-test="announcement-departments" />
          <label :for="`${inputId}-users`">用户 UUID</label><textarea :id="`${inputId}-users`" v-model="form.users" data-test="announcement-users" />
          <label :for="`${inputId}-roles`">角色 UUID</label><textarea :id="`${inputId}-roles`" v-model="form.roles" data-test="announcement-roles" />
          <label :for="`${inputId}-start`">开始 UTC（ISO 8601，含 Z）</label><input :id="`${inputId}-start`" v-model="form.startsAt" placeholder="2026-11-02T00:00:00Z" data-test="announcement-start" />
          <label :for="`${inputId}-end`">结束 UTC（空为开始后七天）</label><input :id="`${inputId}-end`" v-model="form.endsAt" data-test="announcement-end" />
          <label :for="`${inputId}-pda`"><input :id="`${inputId}-pda`" v-model="form.pdaEnabled" type="checkbox" />同时允许 PDA feed（不代表已有 PDA 页面）</label>
        </template>
        <label :for="`${inputId}-reason`">操作理由</label><textarea :id="`${inputId}-reason`" v-model="form.reason" maxlength="512" data-test="announcement-reason" />
        <button type="submit" data-test="announcement-preview">预览原操作</button>
      </fieldset>
    </form>
    <template v-if="command">
      <p>操作 UUID：<code data-test="announcement-operation">{{ command.operationId }}</code> · 预期版本 {{ command.expectedVersion }}</p>
      <pre data-test="announcement-payload">{{ JSON.stringify(command, null, 2) }}</pre>
    </template>
    <p v-if="phase === 'unknown'" role="alert">结果不明：不创建新键，不修改原请求，不自动重试。恢复只确认原操作的当前历史状态。</p>
    <p v-if="phase === 'confirmed'" role="status">服务端已确认；请关闭面板并手工重新读取。重放不会再次发布已撤回公告。</p>
    <p v-if="phase === 'rejected'" role="alert">请求已拒绝；请关闭后重新读取，不盲目替换版本。</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <button v-if="phase === 'preview' || phase === 'unknown'" type="button" data-test="announcement-submit"
      :disabled="!allowed || !online" @click="submit">{{ phase === 'unknown' ? '恢复原操作' : '确认提交' }}</button>
    <button type="button" :disabled="phase === 'submitting'" @click="emit('close')">关闭公告操作</button>
  </section>
</template>

<style scoped>
.announcement-action { min-width: 0; overflow-wrap: anywhere; padding: var(--wes-space-4); border: 1px solid var(--wes-color-border-soft); border-radius: var(--wes-radius); }
fieldset { display: grid; gap: var(--wes-space-2); min-width: 0; }
input, textarea { max-width: 100%; min-width: 0; min-height: 2.75rem; }
button { min-height: 2.75rem; }
pre { white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
