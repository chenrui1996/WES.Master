import { expect, test } from "@playwright/test";

test("manual Jobs actual HTTPS owner, original enqueue recovery and explicit processing", async ({ page }) => {
  test.skip(process.env.WES_E2E_JOBS_FIXTURE !== "1", "Requires isolated Jobs/MySQL HTTPS fixture.");
  const tenant = process.env.WES_E2E_TENANT;
  if (!tenant) throw new Error("Missing isolated fixture.");
  const errors: string[] = []; page.on("pageerror", error => errors.push(error.message));
  await page.goto("/login");
  await page.getByLabel("租户标识").fill(tenant);
  await page.getByLabel("账号", { exact: true }).fill("fixture");
  await page.getByLabel("密码", { exact: true }).fill("WES reference fixture password");
  await page.getByRole("button", { name: "登录", exact: true }).click();
  await expect(page.getByRole("heading", { name: "会话与安全", exact: true })).toBeVisible();
  await page.getByTestId("navigation-toggle").click();
  await page.getByRole("navigation", { name: "管理导航" }).getByRole("link", { name: "手动任务与执行历史", exact: true }).click();
  await page.getByTestId("job-read").click(); await page.getByTestId("job-create").click();
  await page.getByTestId("job-reason").fill("Create explicit registered diagnostic");
  await page.getByTestId("job-preview").click();
  for (const width of [375, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
  }
  await page.setViewportSize({ width: 375, height: 900 });
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  const creation = page.waitForResponse(response => new URL(response.url()).pathname === "/api/notifications/jobs" && response.request().method() === "POST");
  await page.getByTestId("job-confirm").focus(); await page.keyboard.press("Enter");
  const created = await creation; expect(created.status()).toBe(200); const id = (await created.json()).value.id as string;
  await page.getByTestId("job-close").click(); await page.getByTestId("job-read").click(); await page.getByTestId("job-trigger").click();
  await page.getByTestId("job-reason").fill("Original explicit manual enqueue"); await page.getByTestId("job-preview").click();
  const path = `/api/notifications/jobs/${id}/trigger`;
  let original = ""; let calls = 0;
  await page.route(`**${path}`, async route => {
    const body = route.request().postData() ?? "";
    if (++calls === 1) { original = body; const result = await route.fetch(); expect(result.status()).toBe(200); await route.abort("connectionfailed"); }
    else { expect(body).toBe(original); await route.continue(); }
  });
  await page.getByTestId("job-confirm").click(); await expect(page.getByTestId("job-confirm")).toHaveText("恢复原操作");
  await page.context().setOffline(true); await expect(page.getByTestId("job-confirm")).toBeDisabled();
  await page.context().setOffline(false); await expect(page.getByTestId("job-confirm")).toBeEnabled();
  await page.getByTestId("job-confirm").click(); await expect(page.getByRole("status").filter({ hasText: "操作已确认" })).toBeVisible();
  expect(calls).toBe(2); await page.unroute(`**${path}`);
  await page.getByTestId("job-close").click(); await page.getByTestId("job-read").click(); await page.getByTestId("job-history").click();
  await expect(page.getByTestId("job-execution")).toContainText("Queued");
  await page.getByTestId("job-process").click(); await page.getByTestId("job-reason").fill("Current manual session processes once");
  await page.getByTestId("job-preview").click(); await page.getByTestId("job-confirm").click();
  await expect(page.getByRole("status").filter({ hasText: "操作已确认：Completed" })).toBeVisible();
  await page.getByTestId("job-close").click(); await page.getByTestId("job-read").click(); await page.getByTestId("job-history").click();
  await expect(page.getByTestId("job-execution")).toContainText("Completed");
  await expect(page.getByTestId("job-execution")).toContainText("实际计数 0");
  await expect(page.getByTestId("job-process")).toBeDisabled(); expect(errors).toEqual([]);
});
