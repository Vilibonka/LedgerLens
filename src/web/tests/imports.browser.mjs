import { readFile } from "node:fs/promises"
import { join } from "node:path"
import { chromium } from "playwright"

const input = []
for await (const chunk of process.stdin) input.push(chunk)
const settings = JSON.parse(Buffer.concat(input))
const browser = await chromium.launch()

try {
  const page = await browser.newPage({ viewport: { width: 420, height: 900 }, acceptDownloads: true })
  const errors = []
  page.on("pageerror", (error) => errors.push(error.message))
  await page.goto(settings.origin)
  await page.getByLabel("Email").fill(settings.credentials.email)
  await page.getByLabel("Password").fill(settings.credentials.password)
  await page.getByRole("button", { name: "Sign in", exact: true }).click()
  await page.getByRole("button", { name: "Data imports" }).click()

  const xmlFile = join(settings.fixtures, "invoice-normal.xml")
  const xml = await readFile(xmlFile, "utf8")
  const invoiceNumber = xml.match(/<cbc:ID>([^<]+)<\/cbc:ID>/)[1]
  await page.getByLabel("Source file").setInputFiles(xmlFile)
  await page.getByRole("button", { name: "Preview import" }).click()
  await page.getByText(/1 accepted · 0 rejected/).waitFor()
  await page.getByRole("button", { name: "Confirm import" }).click()
  await page.getByRole("heading", { name: "Import confirmed" }).waitFor()
  await page.getByRole("button", { name: "Invoices", exact: true }).click()
  await page.getByLabel("Search reference").fill(invoiceNumber)
  await page.getByRole("button", { name: "Apply filters" }).click()
  await page.getByRole("row", { name: new RegExp(invoiceNumber) }).getByRole("button", { name: "Inspect" }).click()
  await page.getByRole("heading", { name: "Source record" }).waitFor()
  await page.getByText("/Invoice[1]/InvoiceLine[1]", { exact: true }).waitFor()
  const download = page.waitForEvent("download")
  await page.getByRole("link", { name: "Download original" }).click()
  const original = await download
  if (!original.suggestedFilename().endsWith(".xml")) throw new Error("The evidence download is not marked as XML.")

  await page.getByRole("button", { name: "Data imports" }).click()
  await page.getByLabel("File format").selectOption("bank-csv-v1")
  await page.getByLabel("Registered bank source").fill(settings.source)
  await page.getByLabel("Source file").setInputFiles(join(settings.fixtures, "bank-invalid.csv"))
  await page.getByRole("button", { name: "Preview import" }).click()
  await page.getByText(/0 accepted · 4 rejected/).waitFor()
  if (await page.getByRole("button", { name: "Confirm import" }).isEnabled()) throw new Error("An invalid preview is confirmable.")

  const bankFile = join(settings.fixtures, "bank-boundary.csv")
  const bank = await readFile(bankFile, "utf8")
  const outgoingId = bank.match(/^synthetic-try;([^;]+-min);/m)[1]
  await page.getByLabel("Source file").setInputFiles(bankFile)
  await page.getByRole("button", { name: "Preview import" }).click()
  await page.getByText(/2 accepted · 0 rejected/).waitFor()
  await page.getByText("92,233,720,368,547,758.07 TRY", { exact: true }).waitFor()
  await page.getByRole("button", { name: "Confirm import" }).click()
  await page.getByRole("button", { name: "View import history" }).click()
  await page.getByRole("heading", { name: "Import history" }).waitFor()
  await page.getByRole("link", { name: "Download original" }).first().waitFor()
  await page.getByRole("button", { name: "Bank transactions", exact: true }).click()
  await page.getByLabel("Direction").selectOption("outgoing")
  await page.getByRole("button", { name: "Apply filters" }).click()
  const negative = page.getByRole("row").filter({ has: page.getByRole("rowheader", { name: outgoingId, exact: true }) })
  await negative.getByText("Outgoing", { exact: true }).waitFor()
  await negative.getByText("−92,233,720,368,547,758.08 TRY", { exact: true }).waitFor()
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth)) {
    throw new Error("The financial view escapes the mobile viewport.")
  }
  if (errors.length) throw new Error(errors.join("\n"))
  console.log("Chromium verified upload, validation, confirmation, source download, history, filtering, and exact minor-unit display.")
} finally {
  await browser.close()
}
