import assert from "node:assert/strict"
import { join } from "node:path"
import { randomUUID } from "node:crypto"
import { chromium } from "playwright"
import { signInWithAuthenticator, navigateWorkspace, reviewScreenshot } from "./workspace.browser.mjs"

const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const settings = JSON.parse(Buffer.concat(chunks))
const { golden, organization, account } = settings
const browser = await chromium.launch()
const root = `/api/v1/organizations/${organization}`

try {
  const page = await browser.newPage({ baseURL: settings.origin, viewport: { width: 440, height: 920 } })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))
  const button = (name) => page.getByRole("button", { name, exact: true })
  const exact = (text) => page.getByText(text, { exact: true })
  const detail = () => page.getByRole("region", { name: "Settlement calculation breakdown" })
  const group = (name) => page.getByRole("row").filter({ has: page.getByRole("cell", { name, exact: true }) })

  async function screenshot(name, heading) {
    if (!process.env.LEDGERLENS_REVIEW_DIRECTORY) return
    const viewport = page.viewportSize()
    await page.setViewportSize({ width: 1280, height: 960 })
    await heading.evaluate((element) => element.scrollIntoView({ block: "start" }))
    await reviewScreenshot(page, name, { fullPage: false })
    await page.setViewportSize(viewport)
  }

  async function signIn(role) {
    await signInWithAuthenticator(page, settings[role])
    await page.getByRole("combobox", { name: "Organization", exact: true }).selectOption(organization)
  }

  async function signOut() {
    await button("Sign out").click()
    await page.getByLabel("Email").waitFor()
  }

  async function read(path, expected = 200) {
    const response = await page.request.get(root + path)
    assert.equal(response.status(), expected, await response.text())
    return response.json()
  }

  async function post(path, data, expected = 201) {
    const csrf = await page.request.get("/api/v1/auth/csrf").then((value) => value.json())
    const response = await page.request.post(root + path, { data, headers: { "X-CSRF-TOKEN": csrf.token } })
    assert.equal(response.status(), expected, await response.text())
    return response.json()
  }

  async function publish(terms, supersedes) {
    const form = page.getByRole("heading", { name: "Create rule draft" }).locator("..")
    await form.getByLabel("Marketplace", { exact: true }).fill(golden.marketplace)
    await form.getByLabel("Rule type").selectOption(terms.kind)
    await form.getByLabel("Effective start", { exact: true }).fill(terms.start)
    await form.getByLabel(terms.fixedMinor === undefined ? "Rate (0–1)" : "Fixed fee (kuruş)", { exact: true })
      .fill(terms.rate ?? terms.fixedMinor)
    await form.getByLabel("Publication reason").fill("Approved synthetic marketplace contract.")
    if (supersedes) await form.getByLabel("Supersedes version ID").fill(supersedes)
    const created = page.waitForResponse((response) => response.url().endsWith("/financial-rules/drafts") && response.request().method() === "POST")
    await button("Save rule draft").click()
    const response = await created
    assert.equal(response.status(), 201, await response.text())
    const draft = await response.json()
    await page.getByRole("button", { name: `Publish ${terms.kind} rule`, exact: true }).click()
    await exact("Rule version published.").waitFor()
    return draft.id
  }

  async function upload(file, expectedPreview) {
    await page.getByLabel("Source file").setInputFiles(join(settings.directory, file))
    await button("Preview import").click()
    await page.getByText(expectedPreview).waitFor()
    await button("Confirm import").click()
    await page.getByRole("heading", { name: "Import confirmed", exact: true }).waitFor()
  }

  const balancesUrl = `/marketplace/historical-balances?bankAccountId=${account}&businessCutoff=${golden.cutoff}`
  await page.goto(settings.origin)
  await signIn("Administrator")
  await navigateWorkspace(page, "Financial rules")
  let originalCommission
  for (const terms of golden.initialRules) {
    const id = await publish(terms)
    if (terms.kind === "Commission") originalCommission = id
  }
  await signOut()

  await signIn("FinanceAnalyst")
  await navigateWorkspace(page, "Data imports")
  await page.getByLabel("File format").selectOption("marketplace-csv-v1")
  await upload("marketplace.csv", /^14 accepted · 0 rejected/)
  await upload("marketplace-duplicate-refund.csv", /^0 accepted · 0 rejected · 1 duplicate/)
  await page.getByLabel("File format").selectOption("bank-csv-v1")
  await page.getByLabel("Registered bank source").fill(golden.bankSource)
  await upload("marketplace-bank.csv", /^3 accepted · 0 rejected/)

  await navigateWorkspace(page, "Marketplace")
  await group("historical").getByRole("button", { name: "Calculate settlement" }).click()
  await page.getByLabel("Bank account").selectOption(account)
  await page.getByLabel("Business cutoff", { exact: true }).fill(golden.cutoff)
  const completed = page.waitForResponse((response) => response.url().endsWith("/marketplace/calculations") && response.request().method() === "POST")
  await button("Save calculation").click()
  const calculation = await completed
  assert.equal(calculation.status(), 201, await calculation.text())
  const run = await calculation.json()
  const runPath = `/marketplace/calculations/${run.id}`
  await detail().getByText("8,700.00 TRY", { exact: true }).waitFor()
  await detail().getByText("8,100.00 TRY", { exact: true }).waitFor()
  await detail().getByText("−600.00 TRY", { exact: true }).waitFor()
  await detail().getByRole("cell", { name: "Incorrect Commission", exact: false }).waitFor()
  await detail().getByRole("button", { name: "Copy ID " + originalCommission, exact: true }).first().waitFor()
  const original = await read(runPath)
  assert.equal(original.outcome.expectedMinor, golden.payouts.historical.expectedMinor)
  assert.equal(original.outcome.differenceMinor, golden.payouts.historical.differenceMinor)
  assert.equal(original.outcome.attribution.find((row) => row.category === "IncorrectCommission").impactMinor, golden.payouts.historical.commissionImpactMinor)
  assert.equal(original.outcome.attribution.find((row) => row.category === "UnexplainedResidual").impactMinor, golden.payouts.historical.residualMinor)

  await navigateWorkspace(page, "Discrepancies")
  await page.getByLabel("Classification").selectOption("UnderpaidSettlement")
  await page.getByRole("button", { name: /Underpaid Settlement/i }).click()
  await button("Open settlement calculation").click()
  await detail().waitFor()
  await signOut()

  await signIn("Reviewer")
  await navigateWorkspace(page, "Marketplace")
  await button("Historical replay").click()
  await button("Inspect calculation").click()
  await page.getByLabel("Decision reason").fill("Verified exact scoped payout reference and merchant.")
  await button("Confirm bank deposit").click()
  await detail().getByText(/Confirmed 8,100.00 TRY/).waitFor()
  await button("Refund records").click()
  const cashRow = page.getByRole("row").filter({ has: page.getByRole("cell", { name: /^cash-refund/ }) })
  await cashRow.getByRole("button", { name: "Review cash refund" }).click()
  const debit = page.getByLabel("Bank debit")
  await debit.locator("option").filter({ hasText: "cash-debit" }).waitFor({ state: "attached" })
  await debit.selectOption({ label: "cash-debit · −150.00 TRY" })
  await page.getByLabel("Decision reason").fill("Verified distinct original bank debit.")
  await button("Confirm cash refund").click()
  await cashRow.getByText("Cash outflow confirmed", { exact: true }).waitFor()
  await signOut()

  await signIn("Administrator")
  await navigateWorkspace(page, "Financial rules")
  await publish(golden.laterCommission, originalCommission)
  await signOut()

  await signIn("FinanceAnalyst")
  for (const key of ["boundary", "partial", "full", "later-adjustment"]) {
    const saved = await post("/marketplace/calculations", { requestId: randomUUID(), bankAccountId: account,
      marketplace: golden.marketplace, merchant: golden.merchant, settlementKey: key, businessCutoff: golden.cutoff })
    const { outcome } = await read(`/marketplace/calculations/${saved.id}`)
    assert.equal(outcome.expectedMinor, golden.payouts[key].expectedMinor, key)
    assert.equal(outcome.actualMinor, golden.payouts[key].reportedMinor, key)
    if (key === "boundary") assert.equal(outcome.bankStatus, "ConflictingEvidence")
  }
  await signOut()

  await signIn("Auditor")
  await navigateWorkspace(page, "Marketplace")
  await button("Historical replay").click()
  await group(`${golden.marketplace} / historical`).getByRole("button", { name: "Inspect calculation" }).click()
  const before = await read(balancesUrl)
  assert.equal(before.payments.find((row) => row.key === "market-deposit").remainingMinor, golden.historicalRemainingAfterDeposit)
  await button("Verify historical replay").click()
  await exact(`Replay verified. SHA-256 ${run.resultFingerprint}`).waitFor()
  await detail().getByRole("cell", { name: "12% / Away From Zero", exact: true }).first().waitFor()
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false)
  await screenshot("08-historical-settlement", detail())
  await page.getByLabel("Hypothetical commission rate").fill(golden.alternativeCommission)
  const hypothesis = page.waitForResponse((response) => response.url().endsWith("/scenario") && response.request().method() === "POST")
  await button("Evaluate hypothetical scenario").click()
  const evaluated = await hypothesis
  assert.equal(evaluated.status(), 200, await evaluated.text())
  const rerun = await evaluated.json()
  assert.equal(rerun.recalculated.expectedMinor, golden.alternativeExpectedMinor)
  assert.equal(rerun.recalculated.differenceMinor, golden.alternativeDifferenceMinor)
  const hypothetical = page.getByRole("region", { name: "Hypothetical result" })
  await hypothetical.waitFor()
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false)
  await screenshot("09-counterfactual", hypothetical)
  const after = await read(balancesUrl)
  assert.deepEqual(after.payments, before.payments)
  assert.deepEqual(after.invoices, before.invoices)
  assert.deepEqual(after.marketplace, before.marketplace)
  assert.equal(after.marketplace.find((row) => row.key === "cash-refund").confirmedMinor, golden.cashRefundMinor)
  const historical = await read(runPath)
  assert.deepEqual(historical.input, original.input)
  assert.deepEqual(historical.outcome, original.outcome)
  assert.equal(historical.decisions.length, 1)
  const source = await page.request.get(`${root}/imports/${historical.input.report.source.batchId}/original`)
  assert.equal(source.status(), 200)
  assert.match(source.headers()["content-disposition"], /^attachment/)
  await navigateWorkspace(page, "Financial rules")
  await page.getByRole("heading", { name: "Rule version history" }).waitFor()
  assert.equal(await button("Save rule draft").count(), 0)
  await page.getByRole("table").waitFor()
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false)
  await screenshot("10-financial-rule-versions", page.getByRole("heading", { name: "Financial rules", exact: true }))
  await navigateWorkspace(page, "Audit activity")
  await page.getByText("marketplace.cash-refund-confirmed", { exact: true }).waitFor()
  assert.deepEqual(errors, [])
  console.log("M6 Chromium: published rules, source imports, five golden payouts, investigation, deposit and refund, replay, counterfactual, auditor provenance and unchanged balances.")
} finally {
  await browser.close()
}
