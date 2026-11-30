import { formatDate, formatTimestamp } from "./financialDate"
import { useEffect, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { CopyIdentifier, PageHeader, Pagination, StatusBadge } from "./WorkspaceUi"
import { formatTry } from "./financialMoney"
import { ApiError, api } from "./sessionApi"

export type FinancialView = "imports" | "invoices" | "bank-transactions"

interface SourceRecord {
  id: string
  source: string
  importBatchId: string
  sourceLocation: string
  originalAmount: string
}

interface Invoice extends SourceRecord {
  invoiceNumber: string
  issueDate: string
  dueDate: string | null
  issuerKey: string
  buyerKey: string | null
  payableMinor: string
  lines?: { externalKey: string; amountMinor: string; originalAmount: string; sourceLocation: string }[]
}

interface Transaction extends SourceRecord {
  externalKey: string
  bankAccountId: string
  bookingDate: string
  amountMinor: string
  direction: "Incoming" | "Outgoing"
  reference: string | null
  counterpartyKey: string | null
  description: string | null
}

interface Batch {
  id: string
  source: string
  format: string
  sha256: string
  parserVersion: string
  recordedAt: string
  inserted: number
  duplicates: number
}

const pageSize = 25
const headings: Record<FinancialView, string> = { imports: "Import history", invoices: "Invoices", "bank-transactions": "Bank transactions" }

function loadMessage(error: unknown) {
  if (error instanceof ApiError && (error.status === 403 || error.status === 404)) return "This data is unavailable for your current organization or role."
  if (error instanceof ApiError && error.status === 401) return "Your session ended. Sign in again."
  return "The records could not be loaded."
}

export default function FinancialWorkspace({ organizationId, view, refreshAccess }: {
  organizationId: string
  view: FinancialView
  refreshAccess: () => void
}) {
  const [page, setPage] = useState(0)
  const [filter, setFilter] = useState({ search: "", direction: "" })
  const [records, setRecords] = useState<{ rows: (Invoice | Transaction | Batch)[] } | { error: string } | null>(null)
  const [selected, setSelected] = useState<string | null>(null)
  const [inspection, setInspection] = useState<{ value: Invoice | Transaction } | { error: string } | null>(null)
  const base = `/organizations/${organizationId}`

  useEffect(() => {
    const controller = new AbortController()
    const search = new URLSearchParams({ offset: String(page * pageSize), limit: String(pageSize + 1) })
    if (filter.search) search.set("q", filter.search)
    if (filter.direction) search.set("direction", filter.direction)
    void api<(Invoice | Transaction | Batch)[]>(`${base}/${view}?${search}`, { signal: controller.signal })
      .then((rows) => { if (!controller.signal.aborted) setRecords({ rows }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setRecords({ error: loadMessage(error) }) })
    return () => controller.abort()
  }, [base, view, page, filter])

  useEffect(() => {
    if (!selected) return
    const controller = new AbortController()
    void api<Invoice | Transaction>(`${base}/${view}/${selected}`, { signal: controller.signal })
      .then((value) => { if (!controller.signal.aborted) setInspection({ value }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setInspection({ error: loadMessage(error) }) })
    return () => controller.abort()
  }, [base, view, selected])

  function applyFilters(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    setRecords(null)
    setSelected(null)
    setInspection(null)
    setPage(0)
    setFilter({ search: String(fields.get("search") ?? "").trim(), direction: String(fields.get("direction") ?? "") })
  }

  function pageTo(next: number) {
    setRecords(null)
    setSelected(null)
    setInspection(null)
    setPage(next)
  }

  function inspect(id: string) {
    if (selected === id) return
    setInspection(null)
    setSelected(id)
  }

  const rows = records && "rows" in records ? records.rows : null
  const original = (batchId: string) => `/api/v1${base}/imports/${batchId}/original`
  return (
    <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace">
      <PageHeader title={headings[view]} />
      {view !== "imports" && <form className="financial-filters" onSubmit={applyFilters}>
        <label htmlFor="record-search">Search reference</label>
        <input id="record-search" name="search" type="search" maxLength={128} />
        {view === "bank-transactions" && <>
          <label htmlFor="flow-direction">Direction</label>
          <select id="flow-direction" name="direction"><option value="">All</option><option value="incoming">Incoming</option><option value="outgoing">Outgoing</option></select>
        </>}
        <Button type="submit">Apply filters</Button>
      </form>}
      {records === null && <p className="intro" role="status">Loading records…</p>}
      {records && "error" in records && <div className="session-message" role="alert"><p>{records.error}</p><Button onClick={refreshAccess}>Refresh access</Button></div>}
      {rows?.length === 0 && <p className="intro">No records found.</p>}
      {rows && rows.length > 0 && <section className="status-panel">
        <div className="table-scroll" tabIndex={0}>
          <table className="financial-table">
            {view === "imports" ? <>
              <thead><tr><th scope="col">Imported</th><th scope="col">Source / Format</th><th scope="col">Records</th><th scope="col">Evidence</th></tr></thead>
              <tbody>{(rows.slice(0, pageSize) as Batch[]).map((batch) => (
                <tr key={batch.id}>
                  <th scope="row">{formatTimestamp(batch.recordedAt)}</th>
                  <td>{batch.source}<small>{batch.parserVersion}</small></td>
                  <td>{batch.inserted} added · {batch.duplicates} duplicates</td>
                  <td><a href={original(batch.id)}>Download original</a><small className="digest">SHA-256 {batch.sha256}</small></td>
                </tr>
              ))}</tbody>
            </> : <>
              <thead><tr><th scope="col">Reference</th><th scope="col">Date</th><th scope="col">{view === "invoices" ? "Issuer" : "Direction"}</th><th scope="col" className="money">Amount</th><th scope="col">Source</th></tr></thead>
              <tbody>{(rows.slice(0, pageSize) as (Invoice | Transaction)[]).map((record) => (
                <tr key={record.id}>
                  <th scope="row">{"invoiceNumber" in record ? record.invoiceNumber : record.externalKey}</th>
                  <td>{formatDate("issueDate" in record ? record.issueDate : record.bookingDate)}</td>
                  <td>{"issuerKey" in record ? record.issuerKey : <StatusBadge>{record.direction}</StatusBadge>}</td>
                  <td className="money">{formatTry("payableMinor" in record ? record.payableMinor : record.amountMinor)}</td>
                  <td><Button onClick={() => inspect(record.id)}>Inspect</Button></td>
                </tr>
              ))}</tbody>
            </>}
          </table>
        </div>
        <Pagination page={page + 1} setPage={(next) => pageTo(next - 1)} hasNext={rows.length > pageSize} />
      </section>}
      {selected && inspection === null && <p className="intro" role="status">Loading source record…</p>}
      {inspection && "error" in inspection && <p className="import-alert error-text" role="alert">{inspection.error}</p>}
      {inspection && "value" in inspection && <section className="status-panel import-form">
        <h2>Source record</h2>
        <dl className="source-details">
          <dt>Source</dt><dd>{inspection.value.source}</dd>
          <dt>Location</dt><dd>{inspection.value.sourceLocation}</dd>
          <dt>Original amount</dt><dd>{inspection.value.originalAmount}</dd>
          {"invoiceNumber" in inspection.value ? <>
            <dt>Buyer</dt><dd>{inspection.value.buyerKey ?? "—"}</dd>
            <dt>Due date</dt><dd>{inspection.value.dueDate ? formatDate(inspection.value.dueDate) : "—"}</dd>
          </> : <>
            <dt>Account</dt><dd><CopyIdentifier value={inspection.value.bankAccountId} /></dd>
            <dt>Bank reference</dt><dd>{inspection.value.reference || "—"}</dd>
            <dt>Description</dt><dd>{inspection.value.description ?? "—"}</dd>
          </>}
          <dt>Import batch</dt><dd><CopyIdentifier value={inspection.value.importBatchId} /></dd>
        </dl>
        {"invoiceNumber" in inspection.value && !!inspection.value.lines?.length && <div className="table-scroll" tabIndex={0}>
          <table className="financial-table">
            <thead><tr><th scope="col">Invoice line</th><th scope="col" className="money">Amount</th><th scope="col">Original amount</th><th scope="col">Source location</th></tr></thead>
            <tbody>{inspection.value.lines.map((line) => (
              <tr key={line.externalKey}><th scope="row">{line.externalKey}</th><td className="money">{formatTry(line.amountMinor)}</td>
                <td>{line.originalAmount}</td><td>{line.sourceLocation}</td></tr>
            ))}</tbody>
          </table>
        </div>}
        <a href={original(inspection.value.importBatchId)}>Download original</a>
        <Button onClick={() => { setSelected(null); setInspection(null) }}>Close inspection</Button>
      </section>}
    </main>
  )
}
