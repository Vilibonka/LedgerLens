import { formatTimestamp } from "./financialDate"
import { useEffect, useState } from "react"
import { Button } from "@/components/ui/button"
import { CopyIdentifier, PageHeader, Pagination, StatusBadge, TableScroll } from "./WorkspaceUi"
import { ApiError, api, roleLabels, type Role } from "./sessionApi"

export type OrganizationView = "members" | "audit"

interface Member {
  userId: string
  email: string
  role: Role
}

interface AuditEvent {
  id: string
  occurredAt: string
  action: string
  resourceId: string | null
}

type Result =
  | { kind: "loading" }
  | { kind: "error"; status: number | null }
  | { kind: "members"; records: Member[] }
  | { kind: "audit"; records: AuditEvent[] }

const pageSize = 25

export default function OrganizationDetails({ organizationId, view, refreshAccess }: {
  organizationId: string
  view: OrganizationView
  refreshAccess: () => void
}) {
  const [result, setResult] = useState<Result>({ kind: "loading" })
  const [page, setPage] = useState(1)

  useEffect(() => {
    const controller = new AbortController()
    const path = `/organizations/${organizationId}/${view}?limit=${pageSize + 1}&offset=${(page - 1) * pageSize}`
    const request = { signal: controller.signal }
    async function load() {
      try {
        const data: Result = view === "members"
          ? { kind: "members", records: await api<Member[]>(path, request) }
          : { kind: "audit", records: await api<AuditEvent[]>(path, request) }
        if (!controller.signal.aborted) setResult(data)
      } catch (error) {
        if (!controller.signal.aborted)
          setResult({ kind: "error", status: error instanceof ApiError ? error.status : null })
      }
    }
    void load()
    return () => controller.abort()
  }, [organizationId, view, page])

  return (
    <main id="workspace-content" tabIndex={-1} className="workspace">
      <PageHeader title={view === "members" ? "Members" : "Audit activity"} />
      {result.kind === "loading" && <p className="intro" role="status">Loading records…</p>}
      {result.kind === "error" && (
        <div className="session-message" role="alert">
          <p>{result.status === 403 ? "Your role cannot access this page."
            : result.status === 404 ? "This organization is unavailable to you."
            : result.status === 401 ? "Your session has ended."
            : "The records could not be loaded."}</p>
          <Button onClick={refreshAccess}>Refresh access</Button>
        </div>
      )}
      {(result.kind === "members" || result.kind === "audit") && <section className="panel">
        {result.records.length === 0 ? <p className="result-state" role="status">No records on this page.</p>
          : result.kind === "members" ? <TableScroll label="Organization members"><table className="financial-table">
            <thead><tr><th scope="col">Email</th><th scope="col">Organization role</th></tr></thead>
            <tbody>{result.records.slice(0, pageSize).map((record) => <tr key={record.userId}>
              <th scope="row">{record.email}</th><td><StatusBadge>{roleLabels[record.role]}</StatusBadge></td>
            </tr>)}</tbody>
          </table></TableScroll> : <TableScroll label="Organization audit events"><table className="financial-table">
            <thead><tr><th scope="col">Event</th><th scope="col">Resource</th><th scope="col">Recorded</th></tr></thead>
            <tbody>{result.records.slice(0, pageSize).map((record) => <tr key={record.id}>
              <th scope="row">{record.action}</th><td>{record.resourceId ? <CopyIdentifier value={record.resourceId} /> : "—"}</td>
              <td><time dateTime={record.occurredAt}>{formatTimestamp(record.occurredAt)}</time></td>
            </tr>)}</tbody>
          </table></TableScroll>}
        {(page > 1 || result.records.length > pageSize) && <Pagination page={page} hasNext={result.records.length > pageSize}
          setPage={(next) => { setResult({ kind: "loading" }); setPage(next) }} />}
      </section>}
    </main>
  )
}
