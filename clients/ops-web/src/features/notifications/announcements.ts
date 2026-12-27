import { api, isRecord, sessionState } from "../identity/identity-api";
import { validNotificationId } from "./alarms";

export const announcementManagementFields = ["Id", "CreatorId", "Title", "Content", "DepartmentIds", "UserIds", "RoleIds",
  "StartsAt", "EndsAt", "PdaEnabled", "State", "Version", "UpdatedAt"] as const;
export const announcementFeedFields = ["Id", "Title", "Content", "StartsAt", "EndsAt", "Version"] as const;
export const announcementCommandFields = [...announcementManagementFields, "OperationId", "ExpectedVersion", "Reason"];
export interface AnnouncementFeedRow { id: string; title: string; content: string; startsAt: string; endsAt: string; version: number }
export interface AnnouncementRow extends AnnouncementFeedRow {
  creatorId: string; departmentIds: string[]; userIds: string[]; roleIds: string[];
  pdaEnabled: boolean; state: "Draft" | "Published" | "Withdrawn"; updatedAt: string;
}
export type AnnouncementTarget = { kind: "create" } | { kind: "revise" | "publish" | "withdraw"; row: AnnouncementRow };
export interface AnnouncementAction { operationId: string; expectedVersion: number; reason: string }
export interface AnnouncementDraft extends AnnouncementAction {
  title: string; content: string; departmentIds: string[]; userIds: string[]; roleIds: string[];
  startsAt: string; endsAt?: string; pdaEnabled: boolean;
}
export class AnnouncementResponseError extends Error {
  constructor() { super("公告响应无效，已丢弃；请重新读取。"); }
}
export function hasAnnouncementFields(permission: string, fields: readonly string[], management = true): boolean {
  const subject = sessionState.subject;
  if (!subject || subject.requiresPasswordChange) return false;
  const granted = new Set(subject.grants.filter(grant => grant.permission === permission && (!management || grant.scope === 2))
    .flatMap(grant => grant.fields));
  return fields.every(field => granted.has(field));
}
export const mayManageAnnouncements = () => hasAnnouncementFields("notifications.announcements.manage.read", announcementManagementFields);
export const mayReadAnnouncements = () => hasAnnouncementFields("notifications.announcements.read", announcementFeedFields, false);
export const mayChangeAnnouncement = (kind: AnnouncementTarget["kind"]) => mayManageAnnouncements()
  && hasAnnouncementFields(`notifications.announcements.${kind}`, announcementCommandFields);
export function announcementTime(value: unknown): string | null {
  if (typeof value !== "string") return null;
  const parts = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?(?:Z|\+00:00)$/.exec(value);
  if (!parts || !Number.isFinite(Date.parse(value)) || new Date(value).toISOString().slice(0, 19) !== parts[1]) return null;
  return `${parts[1]}.${(parts[2] ?? "").padEnd(7, "0")}Z`;
}
function shape(value: unknown, fields: readonly string[]): Record<string, unknown> {
  const keys = fields.map(field => field[0]!.toLowerCase() + field.slice(1));
  if (!isRecord(value) || Object.keys(value).length !== keys.length || !keys.every(key => key in value)) throw new AnnouncementResponseError();
  return value;
}
function text(value: unknown, max: number): value is string {
  return typeof value === "string" && value.trim().length > 0 && value.length <= max && !value.includes("\0");
}
export function announcementIds(value: unknown): value is string[] {
  return Array.isArray(value) && value.length <= 100 && value.every(validNotificationId)
    && new Set(value.map(id => id.toLowerCase())).size === value.length;
}
function feedRow(value: Record<string, unknown>): AnnouncementFeedRow {
  const start = announcementTime(value.startsAt); const end = announcementTime(value.endsAt);
  if (!validNotificationId(value.id) || !text(value.title, 128) || !text(value.content, 4000) || !start || !end || start >= end
    || typeof value.version !== "number" || !Number.isSafeInteger(value.version) || value.version < 1
    || typeof value.startsAt !== "string" || typeof value.endsAt !== "string") throw new AnnouncementResponseError();
  return { id: value.id, title: value.title, content: value.content, startsAt: value.startsAt, endsAt: value.endsAt, version: value.version };
}
function managementRow(raw: unknown): AnnouncementRow {
  const value = shape(raw, announcementManagementFields); const row = feedRow(value);
  if (!validNotificationId(value.creatorId) || !announcementIds(value.departmentIds) || !value.departmentIds.length
    || !announcementIds(value.userIds) || !announcementIds(value.roleIds) || !value.userIds.length && !value.roleIds.length
    || typeof value.pdaEnabled !== "boolean" || value.state !== "Draft" && value.state !== "Published" && value.state !== "Withdrawn"
    || !announcementTime(value.updatedAt) || typeof value.updatedAt !== "string") throw new AnnouncementResponseError();
  return { ...row, creatorId: value.creatorId, departmentIds: value.departmentIds, userIds: value.userIds, roleIds: value.roleIds,
    pdaEnabled: value.pdaEnabled, state: value.state, updatedAt: value.updatedAt };
}
async function request(path: string, options: RequestInit): Promise<unknown> {
  try { return await api(path, options); }
  catch (error) { if (error instanceof SyntaxError) throw new AnnouncementResponseError(); throw error; }
}
async function queryRows<T extends AnnouncementFeedRow>(management: boolean, offset: number, signal: AbortSignal, parse: (raw: unknown) => T): Promise<T[]> {
  if (!Number.isSafeInteger(offset) || offset < 0 || offset > 10000) throw new Error("公告分页范围无效。");
  const page = shape(await request(`/api/notifications/announcements${management ? "" : "/feed"}?offset=${offset}&limit=25${management ? "" : "&channel=Web"}`,
    { signal }), ["Rows", "Offset", "Limit"]);
  if (page.offset !== offset || page.limit !== 25 || !Array.isArray(page.rows) || page.rows.length > 25) throw new AnnouncementResponseError();
  const rows = page.rows.map(parse);
  if (new Set(rows.map(row => row.id.toLowerCase())).size !== rows.length) throw new AnnouncementResponseError();
  return rows;
}
export const queryAnnouncementManagement = (offset: number, signal: AbortSignal) => queryRows(true, offset, signal, managementRow);
export const queryAnnouncementFeed = (offset: number, signal: AbortSignal) =>
  queryRows(false, offset, signal, raw => feedRow(shape(raw, announcementFeedFields)));
export async function writeAnnouncement(target: AnnouncementTarget, body: AnnouncementAction | AnnouncementDraft, signal: AbortSignal): Promise<AnnouncementRow> {
  const base = "/api/notifications/announcements";
  const path = target.kind === "create" ? base : `${base}/${target.row.id}${target.kind === "revise" ? "" : `/${target.kind}`}`;
  const raw = shape(await request(path, { method: target.kind === "revise" ? "PUT" : "POST", signal,
    headers: { "Idempotency-Key": body.operationId }, body: JSON.stringify(body) }), ["Decision", "Value"]);
  if (raw.decision !== "Applied" && raw.decision !== "Replayed") throw new AnnouncementResponseError();
  const row = managementRow(raw.value);
  if (target.kind !== "create" && row.id.toLowerCase() !== target.row.id.toLowerCase()
    || raw.decision === "Applied" && (row.version !== body.expectedVersion + 1
      || row.state !== (target.kind === "publish" ? "Published" : target.kind === "withdraw" ? "Withdrawn" : "Draft")))
    throw new AnnouncementResponseError();
  return row;
}
