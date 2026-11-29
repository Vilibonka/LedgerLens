import { mkdir } from "node:fs/promises"
import { join } from "node:path"

export async function navigateWorkspace(page, name) {
  const menu = page.getByRole("button", { name: "Menu", exact: true })
  if (await page.evaluate(() => window.matchMedia("(max-width: 740px)").matches)) await menu.click()
  await page.getByRole("navigation", { name: "Workspace", exact: true }).getByRole("button", { name, exact: true }).click()
}

export async function reviewScreenshot(page, name, options = {}) {
  const directory = process.env.LEDGERLENS_REVIEW_DIRECTORY
  if (!directory) return
  await mkdir(directory, { recursive: true })
  await page.screenshot({
    path: join(directory, name + ".png"), fullPage: true, animations: "disabled",
    style: ".user-email { display: none; }", ...options,
  })
}
