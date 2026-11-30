import assert from "node:assert/strict"
import { readFile, readdir } from "node:fs/promises"
import { join } from "node:path"
import { chromium } from "playwright"
import { signInWithAuthenticator, navigateWorkspace } from "./workspace.browser.mjs"

const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const settings = JSON.parse(Buffer.concat(chunks))
const browser = await chromium.launch()

try {
  const page = await browser.newPage({ viewport: { width: 425, height: 920 } })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))

  async function signIn(account) {
    await signInWithAuthenticator(page, account)
    await page.getByRole("combobox", { name: "Organization", exact: true }).selectOption(settings.organization)
  }

  async function importFile(file, count) {
    await page.getByLabel("Source file").setInputFiles(join(settings.directory, file))
    await page.getByRole("button", { name: "Preview import" }).click()
    await page.getByText(new RegExp(`^${count} accepted · 0 rejected`)).waitFor()
    await page.getByRole("button", { name: "Confirm import" }).click()
    await page.getByRole("heading", { name: "Import confirmed", exact: true }).waitFor()
  }

  function row(reference) {
    return page.getByRole("row").filter({ has: page.getByRole("rowheader", { name: reference, exact: false }) })
  }

  await page.goto(settings.origin)
  await signIn(settings.finance)
  await navigateWorkspace(page, "Data imports")
  const files = await readdir(settings.directory)
  for (const file of files.filter((name) => name.endsWith(".xml")).sort())
    await importFile(file, 1)
  await page.getByLabel("File format").selectOption("bank-csv-v1")
  await page.getByLabel("Registered bank source").fill(settings.source)
  await importFile("reconciliation-bank.csv", 16)

  await navigateWorkspace(page, "Reconciliation")
  await page.getByLabel("Bank account").selectOption(settings.account)
  await page.getByLabel("Business cutoff").fill(settings.cutoff)
  await page.getByRole("button", { name: "Start run", exact: true }).click()
  await page.getByRole("heading", { name: "Run details" }).waitFor()
  await row("full-600").getByText("Partially matched", { exact: true }).waitFor()
  await row("full-400").getByText("Fully matched", { exact: true }).waitFor()
  await row("shared").getByText("Unresolved", { exact: true }).waitFor()
  await row("equal-unrelated").getByText("Unmatched", { exact: true }).waitFor()
  await page.getByText(/cutoff 30 Nov 2026/).waitFor()
  const copy = page.getByRole("button", { name: /^Copy ID / }).first()
  const identifier = (await copy.getAttribute("aria-label")).slice("Copy ID ".length)
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"], { origin: settings.origin })
  await copy.click()
  await page.getByRole("status").filter({ hasText: "Copied" }).waitFor()
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), identifier)
  await row("full-600").getByText("600.00 TRY", { exact: true }).waitFor()
  await row("full-400").getByText("400.00 TRY", { exact: true }).waitFor()
  await row("partial-500").getByText("500.00 TRY", { exact: true }).waitFor()
  await row("shared").getByText("Several invoices share this exact reference", { exact: true }).waitFor()
  await row("shared").locator("summary").click()
  await row("shared").getByText("2 date-eligible candidates", { exact: true }).waitFor()
  await row("excess").getByText("Payment exceeds the invoice balance", { exact: true }).waitFor()
  await row("equal-unrelated").getByText("Payment reference is missing", { exact: true }).waitFor()

  await page.getByRole("button", { name: "Invoice balances" }).click()
  const partialXml = await readFile(join(settings.directory, "reconciliation-partial.xml"), "utf8")
  const partialReference = partialXml.match(/<cbc:ID>([^<]+)<\/cbc:ID>/)[1]
  await row(partialReference).getByText("300.00 TRY", { exact: true }).waitFor()
  await page.getByRole("button", { name: "Verify saved result" }).click()
  await page.getByText("Reproduced the saved result.", { exact: true }).waitFor()
  await page.getByRole("button", { name: "Start run", exact: true }).click()
  await row("full-600").getByText("Payment was already allocated", { exact: true }).waitFor()
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth))
    throw new Error("The reconciliation view escapes the mobile viewport.")

  await page.getByRole("button", { name: "Sign out", exact: true }).click()
  await signIn(settings.auditor)
  await navigateWorkspace(page, "Reconciliation")
  await page.getByRole("button", { name: "Inspect run" }).first().waitFor()
  if (await page.getByRole("button", { name: "Start run", exact: true }).count())
    throw new Error("Auditor can see a financial write control.")
  await navigateWorkspace(page, "Audit activity")
  await page.getByText("reconciliation.completed", { exact: true }).first().waitFor()
  if (errors.length) throw new Error(errors.join("\n"))
  console.log("Chromium verified financial imports, allocation, unresolved evidence, persistent balances, repeat/reproduction, and auditor access.")
} finally {
  await browser.close()
}
