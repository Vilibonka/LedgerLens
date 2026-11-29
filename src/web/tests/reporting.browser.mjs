import assert from "node:assert/strict"
import { readFile } from "node:fs/promises"
import { chromium } from "playwright"
import { navigateWorkspace, reviewScreenshot } from "./workspace.browser.mjs"

const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const { origin, organization, other, account, finance, auditor, golden } = JSON.parse(Buffer.concat(chunks))
const root = `/api/v1/organizations/${organization}/reporting`
const browser = await chromium.launch()
const money = (minor) => {
  const digits = minor.padStart(3, "0")
  return `${digits.slice(0, -2).replace(/\B(?=(\d{3})+(?!\d))/g, ",")}.${digits.slice(-2)} TRY`
}

try {
  const page = await browser.newPage({ baseURL: origin, viewport: { width: 1440, height: 1000 }, colorScheme: "light" })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))
  const button = (name) => page.getByRole("button", { name, exact: true })
  const exact = (text) => page.getByText(text, { exact: true })
  const selector = page.getByLabel("Report type", { exact: true })
  const theme = page.getByLabel("Theme", { exact: true })
  const bankFilter = page.getByRole("form", { name: "Bank booking filters" })

  async function login(identity) {
    await page.getByLabel("Email", { exact: true }).fill(identity.email)
    await page.getByLabel("Password", { exact: true }).fill(identity.password)
    await button("Sign in").click()
    await page.getByLabel("Organization", { exact: true }).selectOption(organization)
  }

  async function report(kind) {
    await selector.selectOption(kind)
    await page.getByRole("table").waitFor()
  }

  async function metric(title, value) {
    await page.locator("dl > div").filter({ has: exact(title) }).getByText(value, { exact: true }).waitFor()
  }

  async function contrast() {
    const ratios = await page.evaluate(() => {
      const metric = document.querySelector(".metric")
      const sidebar = document.querySelector(".sidebar")
      const active = document.querySelector(".sidebar [aria-current='page']")
      const colors = (node, property) => getComputedStyle(node)[property].match(/\d+(?:\.\d+)?/g).slice(0, 3).map(Number)
      const luminance = (rgb) => rgb.reduce((sum, value, channel) => {
        const fraction = value / 255
        return sum + (fraction <= 0.04045 ? fraction / 12.92 : ((fraction + 0.055) / 1.055) ** 2.4) * [0.2126, 0.7152, 0.0722][channel]
      }, 0)
      return [[metric.querySelector("dt"), metric], [metric.querySelector("dd"), metric],
        [active, active], [sidebar.querySelector(".nav-group p"), sidebar]].map(([text, background]) => {
        const levels = [luminance(colors(text, "color")), luminance(colors(background, "backgroundColor"))].sort((a, b) => b - a)
        return (levels[0] + 0.05) / (levels[1] + 0.05)
      })
    })
    assert.ok(ratios.every((ratio) => ratio >= 4.5), ratios.join(", "))
  }

  async function noPageOverflow() {
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true)
  }

  await page.goto("/")
  await login(auditor)
  await metric("Eligible bank inflows", money(golden.eligibleBankMinor))
  await metric("Net reconciled", money(golden.netReconciledMinor))
  await metric("Unallocated bank funds", money(golden.unallocatedBankMinor))
  await metric("Reconciliation rate", golden.reconciliationRate + "%")
  await metric("Total invoice amount", money(golden.invoiceMinor))
  await metric("Outstanding invoices", money(golden.outstandingMinor))
  await metric("Marketplace settlement exposure", money(golden.marketplaceGapMinor))
  await metric("Confirmed import batches", String(golden.importBatches))
  await metric("Inserted rows", String(golden.insertedImportRows))
  await metric("Duplicate rows", String(golden.duplicateImportRows))

  await contrast()
  await reviewScreenshot(page, "01-dashboard-light")
  const skip = page.getByRole("link", { name: "Skip to content" })
  await skip.focus()
  assert.ok(await skip.evaluate((element) => document.activeElement === element
    && element.getBoundingClientRect().top >= 0 && getComputedStyle(element).borderTopWidth === "2px"))
  await page.keyboard.press("Enter")
  assert.equal(await page.evaluate(() => document.activeElement.id), "workspace-content")
  await button("Hide sidebar").click()
  assert.equal(await page.getByRole("navigation", { name: "Workspace", exact: true }).isVisible(), false)
  await button("Show sidebar").click()
  await page.keyboard.press("Tab")
  assert.ok(await page.getByLabel("Organization", { exact: true }).evaluate((element) =>
    document.activeElement === element && getComputedStyle(element).outlineStyle === "solid"))
  await exact("View exact monthly amounts").focus()
  await page.keyboard.press("Enter")
  await page.getByRole("region", { name: "Monthly eligible credits and net reconciled amounts" }).getByRole("table").waitFor()
  await theme.selectOption("dark")
  await page.reload()
  await metric("Reconciliation rate", golden.reconciliationRate + "%")
  assert.equal(await theme.inputValue(), "dark")
  assert.equal(await page.locator("html").getAttribute("data-theme"), "dark")
  await contrast()
  await reviewScreenshot(page, "02-dashboard-dark")
  await theme.selectOption("light")

  await bankFilter.getByLabel("Bank account").selectOption(account)
  await bankFilter.getByLabel("From").fill(golden.filteredBookingDate)
  await bankFilter.getByLabel("Through").fill(golden.filteredBookingDate)
  await bankFilter.getByRole("button", { name: "Apply filters" }).click()
  await metric("Eligible bank inflows", money(golden.filteredBankMinor))
  await metric("Net reconciled", money(golden.filteredNetMinor))
  await metric("Reconciliation rate", golden.filteredRate + "%")
  await button("View unallocated bank credits").click()
  const row = page.getByRole("row").filter({ hasText: golden.filteredReference })
  await row.getByRole("cell", { name: money(golden.filteredUnallocatedMinor), exact: true }).last().waitFor()
  await row.getByText("Bank reference · " + golden.filteredScope).waitFor()
  assert.equal(await row.locator("b").count(), 0)
  const downloadEvent = page.waitForEvent("download")
  await button("Export CSV").click()
  const download = await downloadEvent
  assert.match(download.suggestedFilename(), /^ledgerlens-unallocatedbank-\d{4}-\d{2}-\d{2}\.csv$/)
  const csv = await readFile(await download.path(), "utf8")
  assert.match(csv, /"Text: =200\+1","<b>Source note<\/b>",/)
  assert.match(csv, /,TRY,20000,0,20000\r\n$/)
  assert.equal(csv.split("\r\n").filter(Boolean).length, 2)

  await report("invoices")
  await metric("Matching records", String(golden.invoiceRows))
  await reviewScreenshot(page, "03-reports", { fullPage: false })
  await button("Next").click()
  await exact("Page 2").waitFor()
  assert.equal(await page.locator("tbody tr").count(), 1)
  await metric("Payable", money(golden.invoiceMinor))
  await page.getByLabel("Financial status").selectOption("Partial")
  assert.equal(await button("Export CSV").isDisabled(), true)
  await button("Apply filters").click()
  await metric("Matching records", "1")
  await metric("Outstanding", "300.00 TRY")
  await report("settlements")
  await page.getByLabel("Marketplace", { exact: true }).fill("synthetic-market")
  await page.getByLabel("Financial status").selectOption("Underpaid")
  await button("Apply filters").click()
  await metric("Matching records", "1")
  await metric("Signed difference", "−600.00 TRY")
  assert.equal(await page.getByRole("cell", { name: "Underpaid", exact: true }).locator(".status-badge")
    .evaluate((badge) => getComputedStyle(badge).whiteSpace), "nowrap")
  await reviewScreenshot(page, "11-settlement-report", { fullPage: false })
  await report("openDiscrepancies")
  await page.getByLabel("Discrepancy type").selectOption("Underpayment")
  await button("Apply filters").click()
  await button("Open case").click()
  const investigation = page.getByRole("region", { name: "Discrepancy investigation" })
  await investigation.getByRole("heading", { name: "Source records" }).waitFor()
  assert.equal(await button("Resolve investigation").count(), 0)
  await reviewScreenshot(page, "04-discrepancy-investigation")

  await navigateWorkspace(page, "Reconciliation")
  await page.getByRole("table").waitFor()
  await button("Inspect run").click()
  await page.getByRole("heading", { name: "Run details", exact: true }).waitFor()
  await reviewScreenshot(page, "05-reconciliation-workspace")

  await navigateWorkspace(page, "Reports")
  await page.route((url) => url.pathname === root + "/overview", (route) => route.fulfill({
    status: 500, contentType: "application/json", body: "{}",
  }), { times: 1 })
  await navigateWorkspace(page, "Dashboard")
  await page.getByRole("alert").filter({ hasText: "The request could not be completed. Try again." }).waitFor()
  await button("Try again").click()
  await metric("Eligible bank inflows", money(golden.eligibleBankMinor))

  await page.setViewportSize({ width: 820, height: 1080 })
  await noPageOverflow()
  await reviewScreenshot(page, "06-dashboard-tablet")
  await page.setViewportSize({ width: 390, height: 844 })
  await noPageOverflow()
  assert.equal(await page.getByRole("navigation", { name: "Workspace", exact: true }).isVisible(), false)
  await reviewScreenshot(page, "07-dashboard-mobile")
  await navigateWorkspace(page, "Reports")
  await report("invoices")
  await noPageOverflow()
  assert.equal(await page.getByRole("region", { name: "Invoice reconciliation rows" }).evaluate((node) => node.scrollWidth > node.clientWidth), true)

  let release
  const paused = new Promise((resolve) => { release = resolve })
  const oldRequest = page.waitForRequest((request) => new URL(request.url()).pathname === root + "/overview")
  await page.route((url) => url.pathname === root + "/overview", async (route) => {
    await paused
    await route.continue().catch(() => undefined)
  }, { times: 1 })
  await navigateWorkspace(page, "Dashboard")
  await oldRequest
  await page.getByRole("status").filter({ hasText: "Loading financial overview…" }).waitFor()
  await page.getByLabel("Organization", { exact: true }).selectOption(other)
  await metric("Eligible bank inflows", "0.00 TRY")
  await metric("Reconciliation rate", "Unavailable")
  release()
  assert.equal(await exact(money(golden.eligibleBankMinor)).count(), 0)
  await navigateWorkspace(page, "Reports")
  await exact("No records match these filters.").waitFor()
  assert.equal(await button("Export CSV").isDisabled(), true)
  assert.equal((await page.request.get(`/api/v1/organizations/${other}/reporting/overview`)).status(), 200)
  await button("Sign out").click()
  await page.getByLabel("Email", { exact: true }).waitFor()
  assert.equal(await page.getByRole("heading", { name: "Reports", exact: true }).count(), 0)

  await login(finance)
  await navigateWorkspace(page, "Reports")
  await page.getByRole("table").waitFor()
  assert.equal(await button("Export CSV").count(), 0)
  const csrf = await page.request.get("/api/v1/auth/csrf").then((response) => response.json())
  assert.equal((await page.request.post(root + "/invoices/export", { headers: { "X-CSRF-TOKEN": csrf.token } })).status(), 403)
  assert.equal((await page.request.get(`/api/v1/organizations/${other}/reporting/overview`)).status(), 404)
  assert.deepEqual(errors, [])
  console.log("M7 Chromium: PostgreSQL dashboard, date and account filters, exact CSV, pagination, investigation, roles, stale tenant response, theme, keyboard, contrast and three viewport sizes.")
} finally {
  await browser.close()
}
