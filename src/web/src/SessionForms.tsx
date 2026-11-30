import { useEffect, useState, type FormEvent } from "react"
import { toDataURL } from "qrcode"
import { Button } from "@/components/ui/button"
import { ApiError, api, postSession } from "./sessionApi"

type Challenge = { step: "verify" } | { step: "enroll" | "replace"; key: string; uri: string }
type RecoveryCodes = { recoveryCodes: string[] }

function errorMessage(error: unknown, invalid: string) {
  if (error instanceof ApiError) {
    if (error.status === 401) return invalid
    if (error.status === 429) return "Too many attempts. Wait a minute and try again."
  }
  return "The request could not be completed. Try again."
}

function Provisioning({ challenge }: { challenge: Extract<Challenge, { key: string }> }) {
  const [image, setImage] = useState<string>()
  useEffect(() => {
    let cancelled = false
    void toDataURL(challenge.uri, { width: 200 }).then((value) => {
      if (!cancelled) setImage(value)
    }).catch(() => undefined)
    return () => { cancelled = true }
  }, [challenge.uri])

  return <>
    <p>Scan this code in your authenticator app or enter the setup key manually.</p>
    {image && <img width={200} height={200} src={image} alt="LedgerLens authenticator setup QR code" />}
    <p>Setup key <code className="break-all" data-testid="authenticator-key">{challenge.key}</code></p>
  </>
}

function SaveRecovery({ codes, done }: { codes: string[]; done: () => void }) {
  return <section className="login-panel" aria-labelledby="recovery-heading">
    <h1 id="recovery-heading">Save your recovery codes</h1>
    <p>Keep these codes in a private place. Each code can be used once.</p>
    <ul className="grid grid-cols-2 gap-2">{codes.map((code) => <li key={code}><code>{code}</code></li>)}</ul>
    <Button onClick={done}>I saved my recovery codes</Button>
  </section>
}

function FactorInput({ recovery }: { recovery: boolean }) {
  return <>
    <label htmlFor="authentication-code">{recovery ? "Recovery code" : "Authentication code"}</label>
    <input id="authentication-code" name="code" autoComplete="one-time-code" spellCheck={false}
      inputMode={recovery ? "text" : "numeric"} maxLength={recovery ? 64 : 6} required />
  </>
}

function ChallengeForm({ challenge, onComplete, cancel }: {
  challenge: Challenge; onComplete: (codes?: string[]) => void; cancel: () => void
}) {
  const [recovery, setRecovery] = useState(false)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string>()
  const title = challenge.step === "verify" ? "Verify your sign-in"
    : challenge.step === "replace" ? "Verify the new authenticator" : "Set up your authenticator"

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setMessage(undefined)
    try {
      const result = await postSession<RecoveryCodes | undefined>("/auth/mfa/complete", {
        code: form.get("code"), recovery,
      })
      onComplete(result?.recoveryCodes)
    } catch (error) {
      setMessage(errorMessage(error, "The code was rejected or the challenge expired. Try a new code or start over."))
    } finally {
      setBusy(false)
    }
  }

  async function startOver() {
    setBusy(true)
    try {
      await postSession("/auth/mfa/cancel")
      cancel()
    } catch (error) {
      setMessage(errorMessage(error, "The challenge could not be cancelled."))
    } finally {
      setBusy(false)
    }
  }

  return <form className="login-panel" onSubmit={(event) => void submit(event)}>
    <h1>{title}</h1>
    {challenge.step !== "verify" && <Provisioning challenge={challenge} />}
    {challenge.step === "verify" && !recovery && <p>Use the current code. If it was accepted already, wait for the next one.</p>}
    <FactorInput key={String(recovery)} recovery={recovery} />
    {message && <p className="error-text" role="alert">{message}</p>}
    <Button type="submit" disabled={busy}>Verify code</Button>
    {challenge.step === "verify" && <Button type="button" disabled={busy}
      onClick={() => setRecovery(!recovery)}>{recovery ? "Use an authenticator" : "Use a recovery code"}</Button>}
    <Button type="button" disabled={busy} onClick={() => void startOver()}>Start over</Button>
  </form>
}

export function Login({ onLogin }: { onLogin: () => Promise<void> }) {
  const [challenge, setChallenge] = useState<Challenge>()
  const [codes, setCodes] = useState<string[]>()
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string>()

  useEffect(() => {
    const controller = new AbortController()
    void api<Challenge>("/auth/mfa/status", { signal: controller.signal }).then(setChallenge).catch(() => undefined)
    return () => controller.abort()
  }, [])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setMessage(undefined)
    try {
      await postSession("/auth/login", { email: form.get("email"), password: form.get("password") })
      setChallenge(await api<Challenge>("/auth/mfa/status"))
    } catch (error) {
      setMessage(errorMessage(error, "Invalid email or password."))
    } finally {
      setBusy(false)
    }
  }

  return <main className="workspace login-workspace">
    {codes ? <SaveRecovery codes={codes} done={() => void onLogin()} /> : challenge
      ? <ChallengeForm challenge={challenge} cancel={() => setChallenge(undefined)} onComplete={(recoveryCodes) => {
        if (recoveryCodes) { setChallenge(undefined); setCodes(recoveryCodes) }
        else void onLogin()
      }} />
      : <form className="login-panel" onSubmit={(event) => void submit(event)}>
        <h1>Sign in</h1>
        <p className="intro">Access your LedgerLens organization.</p>
        <label htmlFor="email">Email</label>
        <input id="email" name="email" type="email" autoComplete="username" required maxLength={256} />
        <label htmlFor="password">Password</label>
        <input id="password" name="password" type="password" autoComplete="current-password" required maxLength={256} />
        {message && <p className="error-text" role="alert">{message}</p>}
        <Button type="submit" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</Button>
      </form>}
  </main>
}

export function AccountSecurity({ close }: { close: () => void }) {
  const [challenge, setChallenge] = useState<Challenge>()
  const [codes, setCodes] = useState<string[]>()
  const [recovery, setRecovery] = useState(false)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string>()

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const submitter = (event.nativeEvent as SubmitEvent).submitter
    const form = new FormData(event.currentTarget, submitter)
    const body = { password: form.get("password"), code: form.get("code"), recovery }
    setBusy(true)
    setMessage(undefined)
    try {
      if (form.get("action") === "replace") {
        await postSession("/auth/mfa/replacement", body)
        setChallenge(await api<Challenge>("/auth/mfa/status"))
      } else {
        const result = await postSession<RecoveryCodes>("/auth/mfa/recovery", body)
        setCodes(result.recoveryCodes)
      }
    } catch (error) {
      setMessage(errorMessage(error, "Your password or code was rejected."))
    } finally {
      setBusy(false)
    }
  }

  return <main className="workspace login-workspace" id="workspace-content" tabIndex={-1}>
    {codes ? <SaveRecovery codes={codes} done={close} /> : challenge
      ? <ChallengeForm challenge={challenge} cancel={close} onComplete={(newCodes) => {
        setChallenge(undefined)
        setCodes(newCodes)
      }} />
      : <form className="login-panel" onSubmit={(event) => void submit(event)}>
        <h1>Account security</h1>
        <p>Confirm your password and an unused code. Regenerating codes or replacing an authenticator signs out your other sessions.</p>
        <label htmlFor="management-password">Password</label>
        <input id="management-password" name="password" type="password" autoComplete="current-password" required maxLength={256} />
        <FactorInput key={String(recovery)} recovery={recovery} />
        {message && <p className="error-text" role="alert">{message}</p>}
        <Button type="submit" name="action" value="replace" disabled={busy}>Replace authenticator</Button>
        <Button type="submit" name="action" value="regenerate" disabled={busy}>Regenerate recovery codes</Button>
        <Button type="button" disabled={busy}
          onClick={() => setRecovery(!recovery)}>{recovery ? "Use an authenticator" : "Use a recovery code"}</Button>
        <Button type="button" disabled={busy} onClick={close}>Back to workspace</Button>
      </form>}
  </main>
}
