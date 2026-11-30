import assert from "node:assert/strict"
import { chromium } from "playwright"
import { signInWithAuthenticator } from "./workspace.browser.mjs"

const chunks = []
for await (const chunk of process.stdin) chunks.push(chunk)
const { origin, identity } = JSON.parse(Buffer.concat(chunks))
const browser = await chromium.launch()

try {
  const page = await browser.newPage({ baseURL: origin })
  const button = (name) => page.getByRole("button", { name, exact: true })
  await page.goto(origin)
  await signInWithAuthenticator(page, identity)
  await button("Account security").click()
  await page.getByLabel("Password", { exact: true }).fill(identity.password)
  await button("Use a recovery code").click()
  await page.getByLabel("Recovery code", { exact: true }).fill(identity.recoveryCodes.shift())
  await button("Regenerate recovery codes").click()
  const recovery = page.getByRole("region", { name: "Save your recovery codes" })
  await recovery.waitFor()
  const codes = await recovery.getByRole("listitem").allTextContents()
  assert.equal(codes.length, 10)
  await button("I saved my recovery codes").click()
  await button("Sign out").click()

  async function beginRecovery() {
    await page.getByLabel("Email", { exact: true }).fill(identity.email)
    await page.getByLabel("Password", { exact: true }).fill(identity.password)
    await button("Sign in").click()
    await page.getByRole("heading", { name: "Verify your sign-in", exact: true }).waitFor()
    assert.equal((await page.request.get("/api/v1/organizations")).status(), 401)
    await button("Use a recovery code").click()
  }

  async function verifyRecovery(index) {
    await page.getByLabel("Recovery code", { exact: true }).fill(codes[index])
    await button("Verify code").click()
  }

  await beginRecovery()
  await verifyRecovery(0)
  await button("Sign out").click()
  await beginRecovery()
  await verifyRecovery(0)
  await page.getByRole("alert").filter({ hasText: /code was rejected/ }).waitFor()
  await verifyRecovery(1)
  await button("Sign out").waitFor()
  console.log("Chromium verified QR enrollment, recovery regeneration, restricted pending access and recovery reuse rejection.")
} finally {
  await browser.close()
}
