import { useEffect, useState } from "react"
import { Button } from "@/components/ui/button"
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

export default function OrganizationDetails({ organizationId, view, refreshAccess }: {
  organizationId: string
  view: OrganizationView
  refreshAccess: () => void
}) {
  const [result, setResult] = useState<Result>({ kind: "loading" })

  useEffect(() => {
    const controller = new AbortController()
    const path = `/organizations/${organizationId}/${view}`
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
  }, [organizationId, view])

  return (
    <main className="workspace">
      <h1>{view === "members" ? "Members" : "Audit activity"}</h1>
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
      {result.kind === "members" && (
        <ul className="status-panel records">
          {result.records.map((record) => (
            <li className="service-row" key={record.userId}>
              <span>{record.email}</span><span className="service-status">{roleLabels[record.role]}</span>
            </li>
          ))}
        </ul>
      )}
      {result.kind === "audit" && (result.records.length === 0
        ? <p className="intro">No organization activity has been recorded.</p>
        : <ul className="status-panel records">
            {result.records.map((record) => (
              <li className="service-row" key={record.id}>
                <div><h3>{record.action}</h3>{record.resourceId && <p>{record.resourceId}</p>}</div>
                <time dateTime={record.occurredAt}>{new Date(record.occurredAt).toLocaleString()}</time>
              </li>
            ))}
          </ul>
      )}
    </main>
  )
}
