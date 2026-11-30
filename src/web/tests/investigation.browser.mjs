import assert from "node:assert/strict"
import { readFile, readdir } from "node:fs/promises"
import { join } from "node:path"
import { chromium } from "playwright"
import { navigateWorkspace } from "./workspace.browser.mjs"

const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const settings = JSON.parse(Buffer.concat(chunks))
const golden = settings.golden
const browser = await chromium.launch()

try {
  const page = await browser.newPage({ viewport: { width: 425, height: 920 } })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))

  async function signIn(role) {
    const account = settings[role]
    await page.getByLabel("Email").fill(account.email)
    await page.getByLabel("Password").fill(account.password)
    await button("Sign in").click()
    await page.getByRole("combobox", { name: "Organization", exact: true }).selectOption(settings.organization)
  }

  const button = (name) => page.getByRole("button", { name, exact: true })
  const exact = (text) => page.getByText(text, { exact: true })
  const row = (name) => page.getByRole("row").filter({ has: page.getByRole("rowheader", { name, exact: false }) })
  const sourceRecords = () => page.getByRole("heading", { name: "Source records" }).locator("..")
  const currentCell = (name) => sourceRecords().getByRole("row").filter({ hasText: name }).getByRole("cell").last()
  const history = () => page.getByRole("heading", { name: "Decision history" }).locator("..")

  async function importFile(file, count) {
    await page.getByLabel("Source file").setInputFiles(join(settings.directory, file))
    await button("Preview import").click()
    await page.getByText(new RegExp(`^${count} accepted · 0 rejected`)).waitFor()
    await button("Confirm import").click()
    await page.getByRole("heading", { name: "Import confirmed", exact: true }).waitFor()
  }

  async function openInvestigation(view, classification, expected) {
    await navigateWorkspace(page, view)
    await page.getByLabel("Classification").selectOption(classification.replaceAll(" ", ""))
    const match = page.getByRole("row").filter({ has: button(classification) })
    await (expected ? match.filter({ hasText: expected }) : match).getByRole("button", { name: classification }).click()
    await page.getByRole("heading", { name: classification, exact: true }).waitFor()
  }

  async function postDecision(selection, reason) {
    for (const [index, entry] of selection.entries()) {
      await button("Add allocation row").click()
      const fields = page.getByRole("group", { name: `Allocation ${index + 1}` })
      const select = fields.locator("select")
      await select.locator("option").filter({ hasText: entry.source }).waitFor({ state: "attached" })
      const choice = await select.locator("option").filter({ hasText: entry.source }).getAttribute("value")
      assert.ok(choice)
      await select.selectOption(choice)
      await fields.getByLabel("Amount (TRY)").fill(entry.amount)
    }
    await button("Review allocation").click()
    const dialog = page.getByRole("dialog", { name: "Allocate" })
    await dialog.waitFor()
    assert.equal(await page.evaluate(() => document.activeElement.id), "decision-reason")
    await page.keyboard.press("Escape")
    await dialog.waitFor({ state: "hidden" })
    assert.equal(await button("Review allocation").evaluate((control) => document.activeElement === control), true)
    await button("Review allocation").click()
    await dialog.getByLabel("Reason").fill(reason)
    const request = page.waitForRequest((value) => value.method() === "POST" && value.url().endsWith("/decisions"))
    await dialog.getByRole("button", { name: "Record decision" }).click()
    const sent = await request
    const response = await sent.response()
    assert.equal(response.status(), 200)
    await exact("Decision recorded. Balances and history have been refreshed.").waitFor()
    await history().getByText(reason, { exact: true }).waitFor()
    return { path: new URL(sent.url()).pathname, body: sent.postDataJSON(), id: (await response.json()).id }
  }

  async function repeatFromBrowser(intent) {
    return page.evaluate(async ({ path, body }) => {
      const csrf = await fetch("/api/v1/auth/csrf").then((value) => value.json())
      const response = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf.token },
        body: JSON.stringify(body) })
      return { status: response.status, result: await response.json().catch(() => null) }
    }, intent)
  }

  await page.goto(settings.origin)
  await signIn("FinanceAnalyst")
  await navigateWorkspace(page, "Data imports")
  const files = await readdir(settings.directory)
  for (const file of files.filter((name) => name.endsWith(".xml")).sort()) await importFile(file, 1)
  await page.getByLabel("File format").selectOption("bank-csv-v1")
  await page.getByLabel("Registered bank source").fill(golden.bankSource)
  await importFile("investigation-bank.csv", golden.bankRows)

  await navigateWorkspace(page, "Reconciliation")
  await page.getByLabel("Bank account").selectOption(settings.account)
  await page.getByLabel("Business cutoff").fill(golden.cutoff)
  const runResponse = page.waitForResponse((value) => value.request().method() === "POST" && value.url().endsWith("/runs"))
  await button("Start run").click()
  assert.equal((await (await runResponse).json()).allocations, golden.automaticallyAllocated)
  await page.getByRole("heading", { name: "Run details" }).waitFor()
  await row("automatic").getByText(golden.fullPayment, { exact: true }).first().waitFor()
  await row("partial").getByText(golden.partialPayment, { exact: true }).first().waitFor()
  await button("Invoice balances").click()
  await exact(golden.partialRemainder).waitFor()
  await button("Verify saved result").click()
  await exact("Reproduced the saved result.").waitFor()

  await openInvestigation("Matching review", "Ambiguous Match")
  await page.getByRole("heading", { name: "Alternative candidates" }).waitFor()
  assert.equal(await exact("Exact Reference · 100").count(), 2)
  await page.getByText("Candidate evidence", { exact: true }).first().click()
  await exact("Source references match exactly.").first().waitFor()
  assert.equal(await button("Confirm candidate").count(), 0)
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth))
    throw new Error("The investigation view escapes the mobile viewport.")

  await navigateWorkspace(page, "Reconciliation")
  await button("Inspect run").first().click()
  await exact("Request review of an automatic allocation").click()
  const automatic = page.getByLabel("Automatic allocation")
  const automaticOption = automatic.locator("option").filter({ hasText: "automatic ·" })
  await automaticOption.waitFor({ state: "attached" })
  await automatic.selectOption(await automaticOption.getAttribute("value"))
  await page.getByLabel("Review reason").fill("The payer requested confirmation of a portion of the original credit.")
  await button("Open allocation review").click()
  await page.getByRole("heading", { name: "Allocation Review", exact: true }).waitFor()

  await button("Sign out").click()
  await signIn("Reviewer")
  await openInvestigation("Matching review", "Ambiguous Match")
  const split = await postDecision(golden.splitRows, "Synthetic remittance assigns 60 TRY and 40 TRY to the two issuers.")
  await currentCell("combined").getByText(golden.remaining, { exact: true }).waitFor()
  const duplicate = await repeatFromBrowser(split)
  assert.equal(duplicate.status, 200)
  assert.equal(duplicate.result.id, split.id)
  assert.equal(await history().getByText("Allocate", { exact: true }).count(), 1)

  await openInvestigation("Discrepancies", "Missing Payment", golden.installmentExpected)
  const installment = await postDecision(golden.installmentRows, "Two synthetic bank credits settle the outstanding invoice.")
  await currentCell("INV2026000000004").getByText(golden.remaining, { exact: true }).waitFor()
  const installmentLedger = await page.evaluate(async (path) => fetch(path).then((response) => response.json()),
    installment.path.replace("/decisions", "/allocations"))
  assert.deepEqual(installmentLedger.map((entry) => entry.amountMinor).sort(), ["3000", "4000"])

  await button("Back to cases").click()
  await openInvestigation("Discrepancies", "Allocation Review")
  await page.getByLabel("Reversal amount (kuruş)").fill("2000")
  await button("Review reversal").click()
  const reversal = page.getByRole("dialog", { name: "Reverse" })
  await reversal.getByLabel("Reason").fill("Independent synthetic remittance confirms a 20 TRY correction.")
  await reversal.getByRole("button", { name: "Record decision" }).click()
  await history().getByText("Independent synthetic remittance confirms a 20 TRY correction.", { exact: true }).waitFor()
  await currentCell("automatic").getByText("20.00 TRY", { exact: true }).waitFor()

  await button("Sign out").click()
  await signIn("Auditor")
  await openInvestigation("Matching review", "Ambiguous Match")
  await history().getByText("Synthetic remittance assigns 60 TRY and 40 TRY to the two issuers.", { exact: true }).waitFor()
  const download = page.waitForEvent("download")
  await sourceRecords().getByRole("link", { name: "Download original", exact: true }).first().click()
  assert.deepEqual(await readFile(await (await download).path()), await readFile(join(settings.directory, "investigation-bank.csv")))
  assert.equal(await button("Review allocation").count(), 0)
  assert.equal(await button("Resolve investigation").count(), 0)
  const denied = await repeatFromBrowser(split)
  assert.equal(denied.status, 403)
  await navigateWorkspace(page, "Audit activity")
  await exact("investigation.Allocate").first().waitFor()
  assert.deepEqual(errors, [])
  console.log("Chromium verified analyst imports and matching, candidate comparison, one-to-many and many-to-one reviewer allocations, a partial reversal, retries, and auditor provenance.")
} finally {
  await browser.close()
}
