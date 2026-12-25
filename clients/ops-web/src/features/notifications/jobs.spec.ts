import { describe, expect, it } from "vitest";
import { parseJob, parseExecution, jobFields } from "./jobs";

const id = "11111111-1111-4111-8111-111111111111";
describe("strict Jobs projections", () => {
  it("freezes exactly sixteen authority fields", () => { expect(jobFields).toHaveLength(16); expect(new Set(jobFields).size).toBe(16); });
  it("rejects unknown, missing and unsafe definition fields", () => {
    const row = { id, key: "notifications.counts", enabled: true, version: 1 };
    expect(parseJob(row)).toEqual(row);
    for (const invalid of [{ ...row, secret: "not accepted" }, { ...row, version: 0 }, { ...row, id: "" }, { ...row, enabled: "true" }])
      expect(() => parseJob(invalid)).toThrow();
  });
  it("does not infer completion from requested cancellation or Unknown", () => {
    const row = { id, jobId: id, definitionVersion: 1, version: 3, state: "Unknown", actorId: id,
      queuedAt: "2026-11-04T00:00:00Z", startedAt: "2026-11-04T00:00:00Z", finishedAt: null, resultCount: null, kind: "Manual" };
    expect(parseExecution(row).state).toBe("Unknown");
    for (const invalid of [{ ...row, finishedAt: row.startedAt }, { ...row, resultCount: 1 }, { ...row, kind: "Service" },
      { ...row, state: "Completed" }, { ...row, version: Number.MAX_SAFE_INTEGER + 1 }])
      expect(() => parseExecution(invalid)).toThrow();
  });
});
