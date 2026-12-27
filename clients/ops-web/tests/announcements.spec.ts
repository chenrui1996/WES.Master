import { expect, test } from "@playwright/test";

test("announcement draft, exact publication recovery, effective feed and retained withdrawal", async ({ page }) => {
  test.skip(process.env.WES_E2E_ANNOUNCEMENT_FIXTURE !== "1", "Requires the isolated announcement/MySQL HTTPS fixture.");
  test.setTimeout(180000);
  const tenant = process.env.WES_E2E_TENANT; const department = process.env.WES_E2E_ANNOUNCEMENT_DEPARTMENT;
  const user = process.env.WES_E2E_ANNOUNCEMENT_USER;
  if (!tenant || !department || !user) throw new Error("Missing isolated announcement fixture.");
  const errors: string[] = []; page.on("pageerror", error => errors.push(error.message));
  await page.goto("/login");
  await page.getByLabel("租户标识").fill(tenant);
  await page.getByLabel("账号", { exact: true }).fill("fixture");
  await page.getByLabel("密码", { exact: true }).fill("WES reference fixture password");
  await page.getByRole("button", { name: "登录", exact: true }).click();
  await expect(page.getByRole("heading", { name: "会话与安全", exact: true })).toBeVisible();
  await page.getByTestId("navigation-toggle").click();
  await page.getByRole("navigation", { name: "管理导航" }).getByRole("link", { name: "公告与发布历史", exact: true }).click();
  await page.getByTestId("announcement-management-mode").click(); await page.getByTestId("announcement-create").click();
  await page.getByTestId("announcement-title").fill("Browser announcement <b>literal</b>");
  await page.getByTestId("announcement-content").fill("<script>not executable</script>\nReviewed announcement.");
  await page.getByTestId("announcement-departments").fill(department); await page.getByTestId("announcement-users").fill(user);
  await page.getByTestId("announcement-start").fill("2026-11-01T11:00:00Z");
  await page.getByTestId("announcement-reason").fill("Create isolated browser draft");
  await page.getByTestId("announcement-preview").click();
  for (const width of [375, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
  }
  await page.setViewportSize({ width: 375, height: 900 });
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  const creation = page.waitForResponse(response => new URL(response.url()).pathname === "/api/notifications/announcements"
    && response.request().method() === "POST");
  await page.getByTestId("announcement-submit").focus(); await page.keyboard.press("Enter");
  const created = await creation; expect(created.status()).toBe(200);
  const receipt = await created.json(); const id: string = receipt.value.id;
  expect(receipt.value.state).toBe("Draft"); expect(receipt.value.pdaEnabled).toBe(false);
  await page.getByRole("button", { name: "关闭公告操作", exact: true }).click(); await page.getByTestId("announcement-read").click();
  await expect(page.getByTestId("announcement-history-row")).toContainText("Draft");
  expect(await page.locator("b").count()).toBe(0);
  await page.getByTestId("announcement-publish").click();
  await page.getByTestId("announcement-reason").fill("Publish isolated reviewed draft"); await page.getByTestId("announcement-preview").click();
  const path = `/api/notifications/announcements/${id}/publish`;
  let original = ""; let calls = 0;
  await page.route(`**${path}`, async route => {
    const body = route.request().postData() ?? "";
    if (++calls === 1) {
      original = body; const result = await route.fetch(); expect(result.status()).toBe(200);
      await route.abort("connectionfailed");
    } else { expect(body).toBe(original); await route.continue(); }
  });
  await page.getByTestId("announcement-submit").click();
  await expect(page.getByTestId("announcement-submit")).toHaveText("恢复原操作");
  await page.getByTestId("announcement-submit").click();
  await expect(page.getByRole("status").filter({ hasText: "服务端已确认" })).toBeVisible(); expect(calls).toBe(2);
  await page.unroute(`**${path}`);
  await page.getByRole("button", { name: "关闭公告操作", exact: true }).click();
  await page.getByTestId("announcement-feed-mode").click(); await page.getByTestId("announcement-read").click();
  await expect(page.getByTestId("announcement-feed-row")).toContainText("<script>not executable</script>");
  expect(await page.locator("script").filter({ hasText: "not executable" }).count()).toBe(0);
  await page.context().setOffline(true); await expect(page.getByTestId("announcement-feed-row")).toHaveCount(0);
  await page.context().setOffline(false); await expect(page.getByTestId("announcement-feed-row")).toHaveCount(0);
  await page.getByTestId("announcement-management-mode").click(); await page.getByTestId("announcement-read").click();
  await page.getByTestId("announcement-withdraw").click();
  await page.getByTestId("announcement-reason").fill("Withdraw without deleting history"); await page.getByTestId("announcement-preview").click();
  await page.getByTestId("announcement-submit").click();
  await expect(page.getByRole("status").filter({ hasText: "服务端已确认" })).toBeVisible();
  await page.getByRole("button", { name: "关闭公告操作", exact: true }).click(); await page.getByTestId("announcement-read").click();
  await expect(page.getByTestId("announcement-history-row")).toContainText("Withdrawn");
  await page.getByTestId("announcement-feed-mode").click(); await page.getByTestId("announcement-read").click();
  await expect(page.getByTestId("announcement-feed-row")).toHaveCount(0); expect(errors).toEqual([]);
});
