import { mkdir } from "node:fs/promises"
import { join } from "node:path"
import { authenticatorCode } from "./authenticator.mjs"

export async function signInWithAuthenticator(page, identity) {
  await page.getByLabel("Email", { exact: true }).fill(identity.email)
  await page.getByLabel("Password", { exact: true }).fill(identity.password)
  await page.getByRole("button", { name: "Sign in", exact: true }).click()
  const enroll = page.getByRole("heading", { name: "Set up your authenticator" })
  const verify = page.getByRole("heading", { name: "Verify your sign-in" })
  await enroll.or(verify).waitFor()
  const enrolling = await enroll.isVisible()
  const button = (name) => page.getByRole("button", { name, exact: true })
  if (!enrolling) {
    await button("Use a recovery code").click()
    await page.getByLabel("Recovery code", { exact: true }).fill(identity.recoveryCodes.shift())
    await button("Verify code").click()
    return
  }
  await page.getByRole("img", { name: "LedgerLens authenticator setup QR code" }).waitFor()
  const key = await page.getByTestId("authenticator-key").textContent()
  await page.getByLabel("Authentication code", { exact: true }).fill(await authenticatorCode(key))
  await button("Verify code").click()
  const recovery = page.getByRole("region", { name: "Save your recovery codes" })
  await recovery.waitFor()
  identity.recoveryCodes = await recovery.getByRole("listitem").allTextContents()
  await button("I saved my recovery codes").click()
}

export async function navigateWorkspace(page, name) {
  const menu = page.getByRole("button", { name: "Menu", exact: true })
  if (await page.evaluate(() => window.matchMedia("(max-width: 740px)").matches)) await menu.click()
  await page.getByRole("navigation", { name: "Workspace", exact: true }).getByRole("button", { name, exact: true }).click()
}

export async function reviewScreenshot(page, name, options = {}) {
  const directory = process.env.LEDGERLENS_REVIEW_DIRECTORY
  if (!directory) return
  await mkdir(directory, { recursive: true })
  const emails = page.locator(".user-email")
  await emails.evaluateAll((nodes) => {
    for (const node of nodes) node.style.setProperty("display", "none", "important")
    if (nodes.some((node) => getComputedStyle(node).display !== "none")) throw new Error("Could not hide screenshot identities.")
  })
  try {
    const { region, ...pageOptions } = options
    const screenshot = { path: join(directory, name + ".png"), animations: "disabled" }
    if (region) await region.screenshot(screenshot)
    else await page.screenshot({ ...screenshot, fullPage: true, ...pageOptions })
  } finally {
    await emails.evaluateAll((nodes) => nodes.forEach((node) => node.style.removeProperty("display")))
  }
}
