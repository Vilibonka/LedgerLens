import { useEffect, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import FinancialWorkspace from "./FinancialWorkspace"
import InvestigationWorkspace from "./InvestigationWorkspace"
import MarketplaceWorkspace, { FinancialRulesWorkspace } from "./MarketplaceWorkspace"
import ImportWorkspace from "./ImportWorkspace"
import ReconciliationWorkspace from "./ReconciliationWorkspace"
import OrganizationDetails from "./OrganizationView"
import { ApiError, api, postSession, type CurrentUser, type Membership } from "./sessionApi"
import WorkspaceStatus from "./WorkspaceStatus"
import Dashboard from "./Dashboard"
import ReportingWorkspace from "./ReportingWorkspace"
import WorkspaceShell, { Brand, ThemeSelector, type View } from "./WorkspaceShell"
import { PageHeader } from "./WorkspaceUi"
import type { Filters, ReportKind } from "./reportingModel"

type Session =
  | { kind: "loading" | "anonymous" | "error" }
  | { kind: "authenticated"; user: CurrentUser; memberships: Membership[] }

async function getSession(signal?: AbortSignal): Promise<Session> {
  try {
    const user = await api<CurrentUser>("/auth/me", { signal })
    const memberships = await api<Membership[]>("/organizations", { signal })
    return { kind: "authenticated", user, memberships }
  } catch (error) {
    return { kind: error instanceof ApiError && error.status === 401 ? "anonymous" : "error" }
  }
}

function Login({ onLogin }: { onLogin: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const data = new FormData(event.currentTarget)
    setBusy(true)
    setMessage(null)
    try {
      await postSession("/auth/login", { email: data.get("email"), password: data.get("password") })
      await onLogin()
    } catch (error) {
      setMessage(error instanceof ApiError && error.status === 401 ? "Invalid email or password."
        : error instanceof ApiError && error.status === 429 ? "Too many attempts. Wait a minute and try again."
        : "Sign-in is unavailable. Try again.")
    } finally {
      setBusy(false)
    }
  }

  return (
    <main className="workspace login-workspace">
      <form className="login-panel" onSubmit={(event) => void submit(event)}>
        <h1>Sign in</h1>
        <p className="intro">Access your LedgerLens organization.</p>
        <label htmlFor="email">Email</label>
        <input id="email" name="email" type="email" autoComplete="username" required maxLength={256} />
        <label htmlFor="password">Password</label>
        <input id="password" name="password" type="password" autoComplete="current-password" required maxLength={256} />
        {message && <p className="error-text" role="alert">{message}</p>}
        <Button type="submit" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</Button>
      </form>
    </main>
  )
}

export default function App() {
  const [session, setSession] = useState<Session>({ kind: "loading" })
  const [organizationId, setOrganizationId] = useState<string | null>(null)
  const [view, setView] = useState<View>("dashboard")
  const [reference, setReference] = useState<string>()
  const [report, setReport] = useState<{ kind: ReportKind; filters: Filters }>({ kind: "invoices", filters: {} })
  const [publicStatus, setPublicStatus] = useState(false)
  const [signingOut, setSigningOut] = useState(false)
  const [signOutError, setSignOutError] = useState(false)

  useEffect(() => {
    const controller = new AbortController()
    void getSession(controller.signal).then((current) => {
      if (!controller.signal.aborted) setSession(current)
    })
    return () => controller.abort()
  }, [])

  async function refreshAccess() {
    setSession({ kind: "loading" })
    setSession(await getSession())
  }

  function navigate(next: View, id?: string) {
    setReference(id)
    setView(next)
  }

  function resetWorkspace() {
    navigate("dashboard")
    setReport({ kind: "invoices", filters: {} })
  }

  function openReport(kind: ReportKind, filters: Filters = {}) {
    setReport({ kind, filters })
    navigate("reports")
  }

  async function logout() {
    setSigningOut(true)
    setSignOutError(false)
    try {
      await postSession("/auth/logout")
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 401)) {
        setSignOutError(true)
        return
      }
    } finally {
      setSigningOut(false)
    }
    setSession({ kind: "anonymous" })
    setOrganizationId(null)
    resetWorkspace()
  }

  if (session.kind !== "authenticated") return <>
    <header className="site-header"><div className="site-header-content">
      <Brand />
      <div className="public-tools">
        <ThemeSelector />
        <button className="environment" type="button" onClick={() => setPublicStatus(!publicStatus)}>
          {publicStatus ? "Sign in" : "Service status"}
        </button>
      </div>
    </div></header>
    {publicStatus ? <WorkspaceStatus /> : session.kind === "loading" ?
      <main className="workspace" role="status">Checking your session…</main>
      : session.kind === "anonymous" ? <Login onLogin={refreshAccess} />
      : <main className="workspace"><div className="session-message" role="alert">
        <p>The session could not be verified.</p><Button onClick={() => void refreshAccess()}>Try again</Button>
      </div></main>}
  </>

  const selected = session.memberships.find((membership) => membership.id === organizationId) ?? session.memberships[0]
  const canRead = selected && selected.role !== "Administrator"
  const active = selected && (view === "financial-rules" || view === "members" && selected.role === "Administrator"
    || view === "audit" && selected.role === "Auditor" || view === "upload" && selected.role === "FinanceAnalyst"
    || canRead && view !== "members" && view !== "audit" && view !== "upload") ? view : "dashboard"

  function workspace() {
    if (!selected) return <main className="workspace" id="workspace-content" tabIndex={-1}>
      <PageHeader title="Dashboard">No organization access has been assigned.</PageHeader>
    </main>
    const scope = `/organizations/${selected.id}`
    switch (active) {
      case "dashboard": return canRead ? <Dashboard scope={scope} openReport={openReport} />
        : <main className="workspace finance-workspace" id="workspace-content" tabIndex={-1}>
          <PageHeader title="Organization overview">Manage membership and publish financial rules for {selected.name}.</PageHeader>
          <div className="panel result-state">
            <Button onClick={() => navigate("members")}>Manage members</Button>
            <Button onClick={() => navigate("financial-rules")}>Manage financial rules</Button>
          </div>
        </main>
      case "reports": return <ReportingWorkspace key={report.kind} scope={scope} role={selected.role} kind={report.kind} initialFilters={report.filters}
        changeKind={(kind) => {
          openReport(kind)
          requestAnimationFrame(() => document.getElementById("report-kind")?.focus())
        }} openCase={(id) => navigate("discrepancies", id)} openSettlement={(id) => navigate("marketplace", id)}
        openRun={(id) => navigate("reconciliation", id)} />
      case "financial-rules": return <FinancialRulesWorkspace organizationId={selected.id} role={selected.role} />
      case "marketplace": return <MarketplaceWorkspace key={reference} organizationId={selected.id} role={selected.role} initialRunId={reference} />
      case "members": case "audit": return <OrganizationDetails key={active} view={active} organizationId={selected.id} refreshAccess={() => void refreshAccess()} />
      case "upload": return <ImportWorkspace organizationId={selected.id} openHistory={() => navigate("imports")} />
      case "imports": case "invoices": case "bank-transactions":
        return <FinancialWorkspace key={active} organizationId={selected.id} view={active} refreshAccess={() => void refreshAccess()} />
      case "reconciliation": return <ReconciliationWorkspace key={reference} organizationId={selected.id} canStart={selected.role === "FinanceAnalyst"}
        initialRunId={reference} openInvestigation={(id) => navigate("discrepancies", id)} />
      case "matching-review": case "discrepancies":
        return <InvestigationWorkspace key={`${active}/${reference ?? ""}`} view={active} organizationId={selected.id}
          role={selected.role} initialCaseId={reference} openMarketplace={(id) => navigate("marketplace", id)} />
    }
  }

  return <WorkspaceShell user={session.user} memberships={session.memberships} selected={selected} view={active} navigate={navigate}
    onOrganization={(id) => { setOrganizationId(id); resetWorkspace() }} onLogout={() => void logout()} signingOut={signingOut}>
    {signOutError && <p className="session-error" role="alert">Sign-out failed. Try again.</p>}
    <div key={selected?.id}>{workspace()}</div>
  </WorkspaceShell>
}
