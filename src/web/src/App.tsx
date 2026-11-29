import { useEffect, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import FinancialWorkspace, { type FinancialView } from "./FinancialWorkspace"
import InvestigationWorkspace, { type InvestigationView } from "./InvestigationWorkspace"
import MarketplaceWorkspace, { FinancialRulesWorkspace } from "./MarketplaceWorkspace"
import ImportWorkspace from "./ImportWorkspace"
import ReconciliationWorkspace from "./ReconciliationWorkspace"
import OrganizationDetails, { type OrganizationView } from "./OrganizationView"
import { ApiError, api, postSession, roleLabels, type CurrentUser, type Membership } from "./sessionApi"
import WorkspaceStatus from "./WorkspaceStatus"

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
  const [marketplaceRun, setMarketplaceRun] = useState<string>()
  const [view, setView] = useState<"workspace" | OrganizationView | FinancialView | InvestigationView | "upload" | "reconciliation" | "marketplace" | "financial-rules">("workspace")
  const [investigationId, setInvestigationId] = useState<string>()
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

  async function logout() {
    setSigningOut(true)
    setSignOutError(false)
    try {
      await postSession("/auth/logout")
      setSession({ kind: "anonymous" })
      setView("workspace")
      setOrganizationId(null)
      setInvestigationId(undefined)
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) {
        setSession({ kind: "anonymous" })
      } else {
        setSignOutError(true)
      }
    } finally {
      setSigningOut(false)
    }
  }

  const selected = session.kind === "authenticated"
    ? session.memberships.find((membership) => membership.id === organizationId) ?? session.memberships[0]
    : undefined
  const detailView = view === "members" && selected?.role === "Administrator"
    ? "members"
    : view === "audit" && selected?.role === "Auditor" ? "audit" : null

  const canReadFinancial = Boolean(selected && selected.role !== "Administrator")
  const financialView = canReadFinancial && (view === "imports" || view === "invoices" || view === "bank-transactions")
    ? view : null
  const reconciliationView = canReadFinancial && view === "reconciliation"
  const investigationView = canReadFinancial && (view === "matching-review" || view === "discrepancies") ? view : null
  const canUpload = view === "upload" && selected?.role === "FinanceAnalyst"

  return (
    <>
      <header className="site-header">
        <div className="site-header-content">
          <div className="wordmark">
            <span className="brand-mark" aria-hidden="true">LL</span>
            LedgerLens
          </div>
          {session.kind === "authenticated"
            ? <div className="user-controls">
                <span>{session.user.email}</span>
                <button type="button" onClick={() => void logout()} disabled={signingOut}>
                  {signingOut ? "Signing out…" : "Sign out"}
                </button>
              </div>
            : <button className="environment" type="button" onClick={() => setPublicStatus(!publicStatus)}>
                {publicStatus ? "Sign in" : "Service status"}
              </button>}
        </div>
      </header>
      {session.kind === "loading" && !publicStatus && <main className="workspace" role="status">Checking your session…</main>}
      {session.kind === "error" && !publicStatus && (
        <main className="workspace">
          <div className="session-message" role="alert">
            <p>The session could not be verified.</p>
            <Button onClick={() => void refreshAccess()}>Try again</Button>
          </div>
        </main>
      )}
      {session.kind !== "authenticated" && publicStatus && <WorkspaceStatus />}
      {session.kind === "anonymous" && !publicStatus && <Login onLogin={refreshAccess} />}
      {session.kind === "authenticated" && (
        <>
          {signOutError && <p className="session-error" role="alert">Sign-out failed. Try again.</p>}
          <div className="context-bar">
            {selected && (
              <div className="organization-control">
                <label htmlFor="organization">Organization</label>
                <select id="organization" value={selected.id} onChange={(event) => {
                  setOrganizationId(event.target.value)
                  setView("workspace")
                  setInvestigationId(undefined)
                }}>
                  {session.memberships.map((membership) => (
                    <option value={membership.id} key={membership.id}>{membership.name}</option>
                  ))}
                </select>
                <span>{roleLabels[selected.role]}</span>
              </div>
            )}
            <nav aria-label="Workspace">
              <button type="button" aria-current={detailView === null && !financialView && !canUpload && !reconciliationView && !investigationView && view !== "marketplace" && view !== "financial-rules" ? "page" : undefined}
                onClick={() => setView("workspace")}>Workspace</button>
              {selected?.role === "FinanceAnalyst" &&
                <button type="button" aria-current={canUpload ? "page" : undefined} onClick={() => setView("upload")}>Data imports</button>}
              {selected && <button type="button" aria-current={view === "financial-rules" ? "page" : undefined}
                onClick={() => setView("financial-rules")}>Financial rules</button>}
              {canReadFinancial && <>
                <button type="button" aria-current={view === "marketplace" ? "page" : undefined}
                  onClick={() => { setMarketplaceRun(undefined); setView("marketplace") }}>Marketplace</button>
                <button type="button" aria-current={reconciliationView ? "page" : undefined} onClick={() => setView("reconciliation")}>Reconciliation</button>
                <button type="button" aria-current={investigationView === "matching-review" ? "page" : undefined}
                  onClick={() => { setInvestigationId(undefined); setView("matching-review") }}>Matching review</button>
                <button type="button" aria-current={investigationView === "discrepancies" ? "page" : undefined}
                  onClick={() => { setInvestigationId(undefined); setView("discrepancies") }}>Discrepancies</button>
                <button type="button" aria-current={financialView === "imports" ? "page" : undefined} onClick={() => setView("imports")}>Import history</button>
                <button type="button" aria-current={financialView === "invoices" ? "page" : undefined} onClick={() => setView("invoices")}>Invoices</button>
                <button type="button" aria-current={financialView === "bank-transactions" ? "page" : undefined} onClick={() => setView("bank-transactions")}>Bank transactions</button>
              </>}
              {selected?.role === "Administrator" &&
                <button type="button" aria-current={detailView === "members" ? "page" : undefined}
                  onClick={() => setView("members")}>Members</button>}
              {selected?.role === "Auditor" &&
                <button type="button" aria-current={detailView === "audit" ? "page" : undefined}
                  onClick={() => setView("audit")}>Audit activity</button>}
            </nav>
          </div>
          {!selected && <p className="session-error" role="status">No organization access has been assigned.</p>}
          {selected && view === "financial-rules"
            ? <FinancialRulesWorkspace key={selected.id} organizationId={selected.id} role={selected.role} />
            : selected && canReadFinancial && view === "marketplace"
              ? <MarketplaceWorkspace key={`${selected.id}/${marketplaceRun ?? ""}`} organizationId={selected.id}
                  role={selected.role} initialRunId={marketplaceRun} />
              : selected && detailView
            ? <OrganizationDetails key={`${selected.id}/${detailView}`} organizationId={selected.id}
                view={detailView} refreshAccess={() => void refreshAccess()} />
            : selected && canUpload
              ? <ImportWorkspace key={selected.id} organizationId={selected.id} openHistory={() => setView("imports")} />
              : selected && financialView
                ? <FinancialWorkspace key={`${selected.id}/${financialView}`} organizationId={selected.id}
                    view={financialView} refreshAccess={() => void refreshAccess()} />
                : selected && reconciliationView
                  ? <ReconciliationWorkspace key={selected.id} organizationId={selected.id} canStart={selected.role === "FinanceAnalyst"}
                      openInvestigation={(caseId) => { setInvestigationId(caseId); setView("discrepancies") }} />
                  : selected && investigationView
                    ? <InvestigationWorkspace key={`${selected.id}/${investigationView}/${investigationId ?? ""}`} organizationId={selected.id}
                        view={investigationView} role={selected.role} initialCaseId={investigationId}
                        openMarketplace={(runId) => { setMarketplaceRun(runId); setView("marketplace") }} />
                    : <WorkspaceStatus />}
        </>
      )}
    </>
  )
}
