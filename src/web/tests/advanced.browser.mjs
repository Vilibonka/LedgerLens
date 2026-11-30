import assert from "node:assert/strict"
import { join } from "node:path"
import { chromium } from "playwright"
import { signInWithAuthenticator, navigateWorkspace, reviewScreenshot } from "./workspace.browser.mjs"

const input = []
for await (const chunk of process.stdin) input.push(chunk)
const settings = JSON.parse(Buffer.concat(input))
const browser = await chromium.launch()
try {
  const page = await browser.newPage({ viewport: { width: 390, height: 880 } })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))
  const button = (name) => page.getByRole("button", { name, exact: true })
  const proposals = () => page.getByRole("heading", { name: "Combined payment proposals" }).locator("..")

  async function signIn(role) {
    await signInWithAuthenticator(page, settings[role])
    await page.getByRole("combobox", { name: "Organization", exact: true }).selectOption(settings.organization)
  }

  async function loadFile(name) {
    await page.getByLabel("Source file").setInputFiles(join(settings.directory, name))
    await button("Preview import").click()
    await page.getByText(/^1 accepted · 0 rejected/).waitFor()
    await button("Confirm import").click()
    await page.getByRole("heading", { name: "Import confirmed", exact: true }).waitFor()
  }

  async function openCase(view) {
    await navigateWorkspace(page, view)
    await button("Unmatched Bank Transaction").click()
    await proposals().waitFor()
  }

  await page.goto(settings.origin)
  await signIn("FinanceAnalyst")
  await navigateWorkspace(page, "Data imports")
  for (const number of [1, 2, 3, 4]) await loadFile(`advanced-${number}.xml`)
  await page.getByLabel("File format").selectOption("bank-csv-v1")
  await page.getByLabel("Registered bank source").fill(settings.golden.bankSource)
  await loadFile("advanced-bank.csv")

  await navigateWorkspace(page, "Reconciliation")
  await page.getByLabel("Bank account").selectOption(settings.account)
  await page.getByLabel("Business cutoff").fill(settings.golden.cutoff)
  const run = page.waitForResponse((response) => response.request().method() === "POST" && response.url().endsWith("/runs"))
  await button("Start run").click()
  assert.equal((await (await run).json()).allocations, 0)

  await openCase("Matching review")
  await proposals().getByText("Combination 1 · 100.00 TRY proposed", { exact: true }).waitFor()
  await proposals().getByText("ADV2026000000001 · 40.00 TRY", { exact: true }).waitFor()
  await proposals().getByText("ADV2026000000002 · 60.00 TRY", { exact: true }).waitFor()
  await page.getByLabel("Theme", { exact: true }).selectOption("dark")
  assert.equal(await page.locator("html").getAttribute("data-theme"), "dark")
  await proposals().getByText("Combination 2 · 100.00 TRY proposed", { exact: true }).focus()
  await page.keyboard.press("Enter")
  await proposals().getByText("ADV2026000000003 · 45.00 TRY", { exact: true }).waitFor()
  await proposals().getByText("ADV2026000000004 · 55.00 TRY", { exact: true }).waitFor()
  assert.equal(await button("Review combination allocation").count(), 0)
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
  if (process.env.LEDGERLENS_REVIEW_DIRECTORY) {
    await page.setViewportSize({ width: 1280, height: 950 })
    await proposals().locator("summary").last().blur()
    await reviewScreenshot(page, "12-grouped-matching", { region: proposals() })
    await page.setViewportSize({ width: 390, height: 880 })
  }

  await button("Sign out").click()
  await signIn("Reviewer")
  await openCase("Matching review")
  await button("Review combination allocation").click()
  const dialog = page.getByRole("dialog", { name: "Allocate" })
  await dialog.getByText("ADV2026000000001 · 40.00 TRY", { exact: true }).waitFor()
  const reason = "Independent synthetic remittance confirms the 40 and 60 TRY split."
  await dialog.getByLabel("Reason").fill(reason)
  const decision = page.waitForResponse((response) => response.request().method() === "POST" && response.url().endsWith("/decisions"))
  await dialog.getByRole("button", { name: "Record decision" }).click()
  const response = await decision
  assert.equal(response.status(), 200)
  assert.deepEqual((await response.json()).details.postings.map((posting) => posting.amountMinor), ["4000", "6000"])
  await page.getByText(reason, { exact: true }).waitFor()

  await button("Sign out").click()
  await signIn("Auditor")
  await openCase("Discrepancies")
  await page.getByText(reason, { exact: true }).waitFor()
  assert.equal(await button("Review combination allocation").count(), 0)
  const source = page.getByRole("row").filter({ hasText: "combined-evidence" })
  await source.getByRole("cell").last().getByText("0.00 TRY", { exact: true }).waitFor()
  assert.equal(errors.length, 0, errors.join("\n"))
  console.log("Verified advanced Chromium journey: two alternatives, candidate-only run, reasoned split, Auditor history and mobile layout.")
} finally {
  await browser.close()
}
