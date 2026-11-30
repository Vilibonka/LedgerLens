import { setTimeout } from "node:timers/promises"
import { Secret, TOTP } from "otpauth"

export async function authenticatorCode(key) {
  const remaining = 30_000 - Date.now() % 30_000
  if (remaining < 6_000) await setTimeout(remaining + 100)
  return new TOTP({ secret: Secret.fromBase32(key) }).generate()
}

if (process.argv[2] === "--stdin") {
  const chunks = []
  for await (const chunk of process.stdin) chunks.push(chunk)
  process.stdout.write(await authenticatorCode(Buffer.concat(chunks).toString("utf8").trim()))
}
