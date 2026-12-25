import { api, isRecord } from "../identity/identity-api";
import { validNotificationId } from "./alarms";
import { announcementTime, hasAnnouncementFields } from "./announcements";

export const jobFields = ["Id", "JobId", "Key", "Enabled", "Version", "DefinitionVersion", "State", "ActorId", "QueuedAt",
  "StartedAt", "FinishedAt", "ResultCount", "Kind", "OperationId", "ExpectedVersion", "Reason"] as const;
export interface JobDefinition { id: string; key: string; enabled: boolean; version: number }
export interface JobExecution {
  id: string; jobId: string; definitionVersion: number; version: number;
  state: "Queued" | "Running" | "CancelRequested" | "Unknown" | "Completed" | "Cancelled" | "Failed";
  actorId: string; queuedAt: string; startedAt: string | null; finishedAt: string | null; resultCount: number | null; kind: "Manual";
}
export type JobKind = "create" | "revise" | "trigger" | "process" | "cancel" | "observe";
export type JobTarget = { kind: "create" } | { kind: "revise" | "trigger"; row: JobDefinition }
  | { kind: "process" | "cancel" | "observe"; row: JobExecution };
export interface JobAction { operationId: string; expectedVersion: number; reason: string; key?: string; enabled?: boolean }
export class JobResponseError extends Error { constructor() { super("任务响应无效，已丢弃；请重新读取。"); } }
export const mayReadJobs = () => hasAnnouncementFields("notifications.jobs.read", jobFields);
export const mayActJob = (kind: JobKind) => mayReadJobs() && hasAnnouncementFields(`notifications.jobs.${kind}`, jobFields);
const safeVersion = (value: unknown): value is number => typeof value === "number" && Number.isSafeInteger(value) && value >= 1;
function shape(value: unknown, keys: readonly string[]): Record<string, unknown> {
  if (!isRecord(value) || Object.keys(value).length !== keys.length || !keys.every(key => key in value)) throw new JobResponseError();
  return value;
}
export function parseJob(raw: unknown): JobDefinition {
  const row = shape(raw, ["id", "key", "enabled", "version"]);
  if (!validNotificationId(row.id) || typeof row.key !== "string" || !/^[a-z][a-z0-9.-]{0,63}$/.test(row.key) ||
    typeof row.enabled !== "boolean" || !safeVersion(row.version)) throw new JobResponseError();
  return { id: row.id, key: row.key, enabled: row.enabled, version: row.version };
}
export function parseExecution(raw: unknown): JobExecution {
  const row = shape(raw, ["id", "jobId", "definitionVersion", "version", "state", "actorId", "queuedAt", "startedAt", "finishedAt", "resultCount", "kind"]);
  const states = ["Queued", "Running", "CancelRequested", "Unknown", "Completed", "Cancelled", "Failed"];
  if (!validNotificationId(row.id) || !validNotificationId(row.jobId) || !validNotificationId(row.actorId) ||
    !safeVersion(row.version) || !safeVersion(row.definitionVersion) || row.kind !== "Manual" ||
    typeof row.state !== "string" || !states.includes(row.state) || !announcementTime(row.queuedAt) ||
    row.startedAt !== null && !announcementTime(row.startedAt) || row.finishedAt !== null && !announcementTime(row.finishedAt) ||
    row.resultCount !== null && !(typeof row.resultCount === "number" && Number.isSafeInteger(row.resultCount) && row.resultCount >= 0))
    throw new JobResponseError();
  const terminal = ["Completed", "Cancelled", "Failed"].includes(row.state);
  if (terminal !== (row.finishedAt !== null) || (row.state === "Completed") !== (row.resultCount !== null) ||
    (row.state === "Queued") !== (row.startedAt === null) ||
    row.startedAt !== null && announcementTime(row.startedAt)! < announcementTime(row.queuedAt)! ||
    row.finishedAt !== null && announcementTime(row.finishedAt)! < announcementTime(row.startedAt)!) throw new JobResponseError();
  return row as unknown as JobExecution;
}
async function request(path: string, options: RequestInit): Promise<unknown> {
  try { return await api(`/api/notifications/jobs${path}`, options); }
  catch (error) { if (error instanceof SyntaxError) throw new JobResponseError(); throw error; }
}
async function page<T extends { id: string }>(path: string, offset: number, parse: (row: unknown) => T, signal: AbortSignal): Promise<T[]> {
  if (!Number.isSafeInteger(offset) || offset < 0 || offset > 10000) throw new JobResponseError();
  const result = shape(await request(`${path}?offset=${offset}&limit=25`, { signal }), ["rows", "offset", "limit"]);
  if (result.offset !== offset || result.limit !== 25 || !Array.isArray(result.rows) || result.rows.length > 25) throw new JobResponseError();
  const rows = result.rows.map(parse);
  if (new Set(rows.map(row => row.id.toLowerCase())).size !== rows.length) throw new JobResponseError();
  return rows;
}
export const queryJobs = (offset: number, signal: AbortSignal) => page("", offset, parseJob, signal);
export const queryExecutions = (id: string, offset: number, signal: AbortSignal) => page(`/${id}/executions`, offset, parseExecution, signal);
export async function registeredJobs(signal: AbortSignal): Promise<string[]> {
  const keys = await request("/registered", { signal });
  if (!Array.isArray(keys) || !keys.every(key => typeof key === "string" && /^[a-z][a-z0-9.-]{0,63}$/.test(key)) || new Set(keys).size !== keys.length)
    throw new JobResponseError();
  return keys;
}
export async function writeJob(target: JobTarget, body: JobAction, signal: AbortSignal): Promise<JobDefinition | JobExecution> {
  const definition = target.kind === "create" || target.kind === "revise";
  const path = target.kind === "create" ? "" : target.kind === "revise" ? `/${target.row.id}` :
    target.kind === "trigger" ? `/${target.row.id}/trigger` : `/executions/${target.row.id}/${target.kind}`;
  const receipt = shape(await request(path, { method: target.kind === "revise" ? "PUT" : "POST",
    headers: { "Idempotency-Key": body.operationId }, body: JSON.stringify(body), signal }), ["decision", "value"]);
  if (receipt.decision !== "Applied" && receipt.decision !== "Replayed") throw new JobResponseError();
  const row = definition ? parseJob(receipt.value) : parseExecution(receipt.value);
  if (target.kind !== "create" && target.kind !== "trigger" && row.id.toLowerCase() !== target.row.id.toLowerCase() ||
    target.kind === "trigger" && (!("jobId" in row) || row.jobId.toLowerCase() !== target.row.id.toLowerCase()) ||
    receipt.decision === "Applied" && definition && row.version !== body.expectedVersion + 1) throw new JobResponseError();
  return row;
}
