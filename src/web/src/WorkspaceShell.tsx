import { useEffect, useState, type ReactNode } from "react"
import { roleLabels, type CurrentUser, type Membership } from "./sessionApi"

export type View = "dashboard" | "members" | "audit" | "imports" | "invoices" | "bank-transactions" | "matching-review"
  | "discrepancies" | "upload" | "reconciliation" | "marketplace" | "financial-rules" | "reports"

type Theme = "system" | "light" | "dark"
type NavItem = { key: View; name: string }

const navIcons: Partial<Record<View, string>> = { dashboard: "▥", reconciliation: "⇄", reports: "≡" }

const themeKey = "ledgerlens-theme"

export function Brand() {
  return <div className="wordmark"><span className="brand-mark" aria-hidden="true"><i /><i /><i /></span>LedgerLens</div>
}

export function ThemeSelector() {
  const [theme, setTheme] = useState<Theme>(() => {
    const stored = localStorage.getItem(themeKey)
    return stored === "light" || stored === "dark" ? stored : "system"
  })

  useEffect(() => {
    document.documentElement.dataset.theme = theme
    localStorage.setItem(themeKey, theme)
  }, [theme])

  return <div className="theme-control"><label htmlFor="workspace-theme">Theme</label>
    <select id="workspace-theme" value={theme} onChange={(event) => setTheme(event.target.value as Theme)}>
      <option value="system">System</option><option value="light">Light</option><option value="dark">Dark</option>
    </select>
  </div>
}

export default function WorkspaceShell({ user, memberships, selected, view, onOrganization, navigate, onLogout, onAccountSecurity, signingOut, children }: {
  user: CurrentUser; memberships: Membership[]; selected?: Membership; view: View
  onOrganization: (id: string) => void; navigate: (view: View) => void; onLogout: () => void; onAccountSecurity: () => void
  signingOut: boolean; children: ReactNode
}) {
  const [collapsed, setCollapsed] = useState(false)
  const [mobileOpen, setMobileOpen] = useState(false)
  const canRead = selected && selected.role !== "Administrator"
  const operational: NavItem[] = [
    ...(selected?.role === "FinanceAnalyst" ? [{ key: "upload", name: "Data imports" } satisfies NavItem] : []),
    { key: "imports", name: "Import history" }, { key: "invoices", name: "Invoices" },
    { key: "bank-transactions", name: "Bank transactions" }, { key: "marketplace", name: "Marketplace" },
  ]
  const groups: { name: string; items: NavItem[] }[] = [
    { name: "Overview", items: [{ key: "dashboard", name: "Dashboard" }] },
    { name: "Financial operations", items: canRead ? operational : [] },
    { name: "Reconciliation", items: canRead ? [
      { key: "reconciliation", name: "Reconciliation" }, { key: "matching-review", name: "Matching review" },
      { key: "discrepancies", name: "Discrepancies" },
    ] : [] },
    { name: "Financial intelligence", items: selected ? [{ key: "financial-rules", name: "Financial rules" }] : [] },
    { name: "Governance", items: [
      ...(canRead ? [{ key: "reports", name: "Reports" } satisfies NavItem] : []),
      ...(selected?.role === "Auditor" ? [{ key: "audit", name: "Audit activity" } satisfies NavItem] : []),
      ...(selected?.role === "Administrator" ? [{ key: "members", name: "Members" } satisfies NavItem] : []),
    ] },
  ]

  const activeGroup = groups.find((group) => group.items.some((item) => item.key === view))
  const showLocation = activeGroup && view !== "dashboard" && activeGroup.name !== activeGroup.items.find((item) => item.key === view)?.name
  const focusContent = () => requestAnimationFrame(() => document.getElementById("workspace-content")?.focus())

  return <div className="app-shell" data-collapsed={collapsed} data-mobile-open={mobileOpen}>
    <a href="#workspace-content" className="skip-link">Skip to content</a>
    <header className="site-header shell-header">
      <div className="shell-identity"><Brand />
        <button type="button" className="nav-toggle desktop-toggle" aria-controls="workspace-nav"
          aria-expanded={!collapsed} aria-label={collapsed ? "Show sidebar" : "Hide sidebar"}
          title={collapsed ? "Show sidebar" : "Hide sidebar"} onClick={() => setCollapsed(!collapsed)}>
          <span className="sidebar-icon" aria-hidden="true" />
        </button>
        <button type="button" className="nav-toggle mobile-toggle" aria-controls="workspace-nav"
          aria-expanded={mobileOpen} onClick={() => setMobileOpen(!mobileOpen)}>{mobileOpen ? "Close menu" : "Menu"}</button>
      </div>
      <div className="shell-context">
        {selected && <div className="organization-control"><label htmlFor="organization">Organization</label>
          <select id="organization" value={selected.id} onChange={(event) => { setMobileOpen(false); onOrganization(event.target.value) }}>
            {memberships.map((membership) => <option value={membership.id} key={membership.id}>{membership.name}</option>)}
          </select>
        </div>}
        <div className="shell-tools">
          <ThemeSelector />
          <div className="user-controls"><div><span className="user-email">{user.email}</span>{selected && <small>{roleLabels[selected.role]}</small>}</div>
            <button type="button" onClick={onAccountSecurity}>Account security</button>
            <button type="button" onClick={onLogout} disabled={signingOut}>{signingOut ? "Signing out…" : "Sign out"}</button>
          </div>
        </div>
      </div>
    </header>
    <aside className="sidebar">
      <nav id="workspace-nav" aria-label="Workspace">
        {groups.filter((group) => group.items.length).map((group) => <div className="nav-group" key={group.name}>
          <p>{group.name}</p>
          <ul>{group.items.map((item) => <li key={item.key}>
            <button type="button" aria-current={view === item.key ? "page" : undefined} onClick={() => {
              navigate(item.key)
              setMobileOpen(false)
              focusContent()
            }}>{navIcons[item.key] && <span className="nav-icon" aria-hidden="true">{navIcons[item.key]}</span>}{item.name}</button>
          </li>)}</ul>
        </div>)}
      </nav>
    </aside>
    <div className="shell-content">
      {showLocation && <div className="workspace-location">{activeGroup.name}</div>}
      {children}
    </div>
  </div>
}
