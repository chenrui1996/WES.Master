import { api, isRecord, sessionState } from "../identity/identity-api";

export const cacheDiagnosticFields = ["Owner", "Kind", "State", "ObservedAt"] as const;
export type CacheDiagnosticState = "Disabled" | "Available" | "Unavailable";
export interface CacheDiagnosticRow {
  owner: "Host"; kind: "Cache" | "HotStore"; state: CacheDiagnosticState; observedAt: string;
}
export class CacheDiagnosticResponseError extends Error {
  constructor() { super("缓存诊断响应无效，已丢弃；请重新读取。"); }
}
export function mayReadCacheDiagnostics(): boolean {
  const subject = sessionState.subject;
  if (!subject || subject.requiresPasswordChange) return false;
  const fields = new Set(subject.grants.filter(grant => grant.permission === "notifications.cache.read" && grant.scope === 2)
    .flatMap(grant => grant.fields));
  return cacheDiagnosticFields.every(field => fields.has(field));
}
export async function queryCacheDiagnostics(signal: AbortSignal): Promise<CacheDiagnosticRow[]> {
  let raw: unknown;
  try { raw = await api("/api/notifications/cache", { signal }); }
  catch (error) { if (error instanceof SyntaxError) throw new CacheDiagnosticResponseError(); throw error; }
  if (!isRecord(raw) || Object.keys(raw).length !== 1 || !Array.isArray(raw.rows) || raw.rows.length !== 2)
    throw new CacheDiagnosticResponseError();
  const rows = raw.rows.map((value: unknown): CacheDiagnosticRow => {
    if (!isRecord(value) || Object.keys(value).length !== 4
      || !["owner", "kind", "state", "observedAt"].every(key => key in value)
      || value.owner !== "Host" || value.kind !== "Cache" && value.kind !== "HotStore"
      || value.state !== "Disabled" && value.state !== "Available" && value.state !== "Unavailable"
      || typeof value.observedAt !== "string"
      || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value.observedAt))
      throw new CacheDiagnosticResponseError();
    const time = Date.parse(value.observedAt);
    if (!Number.isFinite(time) || new Date(time).toISOString().slice(0, 19) !== value.observedAt.slice(0, 19))
      throw new CacheDiagnosticResponseError();
    return { owner: value.owner, kind: value.kind, state: value.state, observedAt: value.observedAt };
  });
  if (rows[0]!.kind !== "Cache" || rows[1]!.kind !== "HotStore" || rows[0]!.observedAt !== rows[1]!.observedAt)
    throw new CacheDiagnosticResponseError();
  return rows;
}
