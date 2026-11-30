import { useEffect, useRef, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { formatDate } from "./financialDate"
import { formatTry } from "./financialMoney"
import { ApiError, api, type Role } from "./sessionApi"
import { errorMessage, useWorkspaceQuery } from "./useWorkspaceQuery"
import { useReportingAccounts } from "./useReportingAccounts"
import { CopyIdentifier, LoadState, PageHeader, Pagination, SignedAmount, StatusBadge, TableScroll } from "./WorkspaceUi"
import {
  definitions, discrepancyTypes, label, queryString, reportKinds,
  type Filters, type ReportKind,
} from "./reportingModel"

interface ReportRow {
  id: string; date: string; dueDate: string | null; bankAccountId: string | null; evidenceId: string | null
  reference: string; scope: string | null; status: string
  original: string | null; applied: string | null; remaining: string | null
  firstCount: number | null; secondCount: number | null
}

interface ReportData {
  page: number; pageSize: number; totalCount: number; unknownCountRows: number; rows: ReportRow[]
  totals: {
    original: string | null; applied: string | null; remaining: string | null
    knownOriginal: number; knownApplied: number; knownRemaining: number; firstCount: number; secondCount: number
  }
}

const integer = new Intl.NumberFormat("en")
const amount = (minor: string | null) => minor === null ? "Unavailable" : formatTry(minor)
const reportPageSize = 25

export function DateRange({ from, to, onChange }: Pick<Filters, "from" | "to"> & { onChange: (next: Filters) => void }) {
  return <>
    <label>From <input name="from" type="date" value={from ?? ""} max={to} onChange={(event) => onChange({ from: event.target.value })} /></label>
    <label>Through <input name="to" type="date" value={to ?? ""} min={from} onChange={(event) => onChange({ to: event.target.value })} /></label>
  </>
}

export function BankFilter({ accounts, value, onChange }: {
  accounts: ReturnType<typeof useReportingAccounts>; value?: string; onChange: (value: string) => void
}) {
  const knownSelection = accounts.data.some((account) => account.id === value)
  return <div className="bank-filter">
    <label>Bank account
      <select value={value ?? ""} onChange={(event) => onChange(event.target.value)}>
        <option value="">All bank accounts</option>
        {value && !knownSelection && <option value={value}>Selected account</option>}
        {accounts.data.map((account) => <option key={account.id} value={account.id}>{account.displayName}</option>)}
      </select>
    </label>
    {accounts.hasMore && <button type="button" className="text-action" disabled={accounts.loading}
      onClick={() => void accounts.loadMore()}>{accounts.loading ? "Loading accounts…" : "Load more accounts"}</button>}
    {accounts.error && <p className="error-text" role="alert">Bank account options are unavailable. <button type="button"
      className="text-action" onClick={() => void accounts.retry()}>Retry</button></p>}
  </div>
}

export default function ReportingWorkspace({ scope, role, kind, initialFilters, changeKind, openCase, openSettlement, openRun }: {
  scope: string; role: Role; kind: ReportKind; initialFilters: Filters; changeKind: (kind: ReportKind) => void
  openCase: (id: string) => void; openSettlement: (id: string) => void; openRun: (id: string) => void
}) {
  const definition = definitions[kind]
  const [draft, setDraft] = useState(initialFilters)
  const [filters, setFilters] = useState(initialFilters)
  const [page, setPage] = useState(1)
  const [exporting, setExporting] = useState(false)
  const [exportFeedback, setExportFeedback] = useState<{ error: boolean; message: string }>()
  const exportRequest = useRef<AbortController | undefined>(undefined)
  useEffect(() => () => exportRequest.current?.abort(), [])
  const endpoint = `${scope}/reporting/${kind}`
  const query = queryString(filters)
  const exportQuery = query.toString()
  query.set("page", String(page))
  query.set("pageSize", String(reportPageSize))
  const report = useWorkspaceQuery<ReportData>(`${endpoint}?${query}`)
  const accounts = useReportingAccounts(definition.bank ? scope : undefined)
  const canExport = role === "Reviewer" || role === "Auditor"
  const hasActions = kind === "openDiscrepancies" || kind === "settlements" || kind === "runs"
  const hasSource = kind === "invoices" || kind === "outstandingInvoices" || kind === "unallocatedBank"
  const patch = (next: Filters) => setDraft((current) => ({ ...current, ...next }))
  const hasEdits = queryString(draft).toString() !== exportQuery

  function apply(event: FormEvent) {
    event.preventDefault()
    setPage(1)
    setFilters(draft)
    setExportFeedback(undefined)
  }

  async function download() {
    const controller = new AbortController()
    exportRequest.current = controller
    setExporting(true)
    setExportFeedback(undefined)
    try {
      const { token } = await api<{ token: string }>("/auth/csrf", { signal: controller.signal })
      const response = await fetch(`/api/v1${endpoint}/export?${exportQuery}`, {
        method: "POST", headers: { "X-CSRF-TOKEN": token }, signal: controller.signal,
      })
      if (!response.ok) throw new ApiError(response.status, await response.json().catch(() => null))
      const blob = await response.blob()
      if (controller.signal.aborted) return
      const url = URL.createObjectURL(blob)
      const anchor = document.createElement("a")
      const filename = response.headers.get("content-disposition")?.match(/ledgerlens-[a-z]+-\d{4}-\d{2}-\d{2}\.csv/)
      anchor.href = url
      anchor.download = filename?.[0] ?? "ledgerlens-report.csv"
      document.body.append(anchor)
      anchor.click()
      anchor.remove()
      window.setTimeout(() => URL.revokeObjectURL(url), 5_000)
      setExportFeedback({ error: false, message: "CSV download started." })
    } catch (error) {
      if (!controller.signal.aborted) setExportFeedback({ error: true, message: errorMessage(error) })
    } finally {
      if (!controller.signal.aborted) setExporting(false)
    }
  }

  const data = report.data
  const accountName = (id: string | null) => id === null ? "Unassigned"
    : accounts.data.find((account) => account.id === id)?.displayName ?? <CopyIdentifier value={id} />

  return <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace">
    <PageHeader title="Reports" actions={canExport && <Button className="btn-primary" disabled={!data || !data.totalCount || exporting || hasEdits}
      onClick={() => void download()}>{exporting ? "Preparing CSV…" : "Export CSV"}</Button>}>
      Review financial records and export the applied report filters.
    </PageHeader>
    <section className="panel report-controls" aria-label="Report settings">
      <div className="report-type"><label htmlFor="report-kind">Report type</label><select id="report-kind" value={kind} onChange={(event) => changeKind(event.target.value as ReportKind)}>
        {reportKinds.map((option) => <option key={option} value={option}>{definitions[option].title}</option>)}
      </select></div>
      <form onSubmit={apply} className="report-filter-form" aria-label="Report filters">
        <fieldset><legend>{definition.date}</legend><div className="date-fields"><DateRange from={draft.from} to={draft.to} onChange={patch} /></div></fieldset>
        {definition.bank && <BankFilter accounts={accounts} value={draft.bankAccountId} onChange={(bankAccountId) => patch({ bankAccountId })} />}
        {definition.status && <label>Financial status <select value={draft.status ?? ""} onChange={(event) => patch({ status: event.target.value })}>
          <option value="">All statuses</option>
          {definition.status.map((status) => <option key={status} value={status}>{label(status)}</option>)}
        </select></label>}
        {kind === "settlements" && <label>Marketplace <input value={draft.marketplace ?? ""} maxLength={48}
          placeholder="All marketplaces" onChange={(event) => patch({ marketplace: event.target.value })} /></label>}
        {kind === "openDiscrepancies" && <label>Discrepancy type <select value={draft.discrepancyType ?? ""}
          onChange={(event) => patch({ discrepancyType: event.target.value })}>
          <option value="">All discrepancy types</option>
          {discrepancyTypes.map((type) => <option key={type} value={type}>{label(type)}</option>)}
        </select></label>}
        <label>Sort <select value={draft.sort ?? "newest"} onChange={(event) => patch({ sort: event.target.value })}>
          <option value="newest">Newest first</option><option value="oldest">Oldest first</option>
        </select></label>
        <div className="filter-actions">
          <Button type="submit" disabled={exporting}>Apply filters</Button>
          <Button type="button" disabled={exporting} onClick={() => { setDraft({}); setFilters({}); setPage(1); setExportFeedback(undefined) }}>Clear</Button>
        </div>
      </form>
      {hasEdits && <p className="field-note" role="status">Apply changes to update the rows and CSV scope.</p>}
    </section>
    {exportFeedback && <p className={exportFeedback.error ? "error-text report-feedback" : "report-feedback"} role={exportFeedback.error ? "alert" : "status"}>{exportFeedback.message}</p>}
    <section className="report-results" aria-labelledby="report-title">
      <div className="section-heading"><h2 id="report-title">{definition.title}</h2><p>{definition.description}</p></div>
      {!data ? <LoadState title="Loading report…" error={report.error} retry={report.retry} />
        : data.totalCount === 0 ? <p className="panel result-state" role="status">No records match these filters.</p>
        : <>
          <dl className="report-summary panel" aria-label="Totals across all filtered rows">
            <div><dt>Matching records</dt><dd>{integer.format(data.totalCount)}</dd></div>
            {definition.money && kind !== "openDiscrepancies" && [
              { title: definition.money[0], value: data.totals.original, known: data.totals.knownOriginal },
              { title: definition.money[1], value: data.totals.applied, known: data.totals.knownApplied },
              { title: definition.money[2], value: data.totals.remaining, known: data.totals.knownRemaining },
            ].map(({ title, value, known }) => <div key={title}>
              <dt>{title}</dt><dd>{amount(value)}</dd>{known !== data.totalCount && <small>{integer.format(known)} of {integer.format(data.totalCount)} known</small>}
            </div>)}
            {definition.counts?.map((title, index) => <div key={title}>
              <dt>{title}</dt><dd>{data.totalCount === data.unknownCountRows ? "Unavailable" : integer.format(index === 0 ? data.totals.firstCount : data.totals.secondCount)}</dd>
              {data.unknownCountRows > 0 && <small>{integer.format(data.unknownCountRows)} batches lack statistics</small>}
            </div>)}
          </dl>
          <div className="panel">
            <TableScroll label={`${definition.title} rows`}>
              <table className="financial-table report-table">
                <thead><tr>
                  <th scope="col">Record</th><th scope="col">{definition.date}</th>
                  {definition.extraDate && <th scope="col">{definition.extraDate}</th>}
                  {definition.bank && <th scope="col">Bank account</th>}
                  <th scope="col">Status</th>
                  {(definition.money ?? definition.counts)?.map((heading) => <th scope="col" className="money" key={heading}>{heading}</th>)}
                  {(hasActions || hasSource) && <th scope="col">Evidence</th>}
                </tr></thead>
                <tbody>
                  {data.rows.map((row) => <tr key={row.id}>
                    <th scope="row">{kind === "openDiscrepancies" ? label(row.reference) : row.reference}
                      {definition.secondary && row.scope && <small>{definition.secondary} · {row.scope}</small>}
                    </th>
                    <td><time dateTime={row.date}>{formatDate(row.date)}</time></td>
                    {definition.extraDate && <td>{row.dueDate ? formatDate(row.dueDate) : "Unavailable"}</td>}
                    {definition.bank && <td>{accountName(row.bankAccountId)}</td>}
                    <td><StatusBadge tone={["Paid", "Balanced", "Confirmed", "Completed"].includes(row.status) ? "positive"
                      : ["Unresolved", "Underpaid", "Overpaid", "EvidenceRequested", "StatisticsUnavailable"].includes(row.status) ? "attention" : "neutral"}>{label(row.status)}</StatusBadge></td>
                    {definition.money && [row.original, row.applied, row.remaining].map((value, index) => <td className="money" key={index}>{index === 2 && ["settlements", "openDiscrepancies"].includes(kind) ? <SignedAmount minor={value} /> : amount(value)}</td>)}
                    {definition.counts && [row.firstCount, row.secondCount].map((value, index) => <td className="money" key={index}>{value === null ? "Unavailable" : integer.format(value)}</td>)}
                    {hasSource && <td>{row.evidenceId && <a href={`/api/v1${scope}/imports/${row.evidenceId}/original`}>Source file</a>}</td>}
                    {hasActions && <td>
                      {kind === "openDiscrepancies" && <button className="text-action" onClick={() => openCase(row.id)}>Open case</button>}
                      {kind === "settlements" && (row.evidenceId
                        ? <button className="text-action" onClick={() => openSettlement(row.evidenceId!)}>Calculation</button> : "Unavailable")}
                      {kind === "runs" && <button className="text-action" onClick={() => {
                        if (row.reference.startsWith("marketplace-")) openSettlement(row.id)
                        else openRun(row.id)
                      }}>Open run</button>}
                    </td>}
                  </tr>)}
                </tbody>
              </table>
            </TableScroll>
            {data.rows.length === 0 && <p className="result-state" role="status">This page has no records. Return to an earlier page.</p>}
            <Pagination page={page} setPage={setPage} hasNext={page * data.pageSize < data.totalCount} />
          </div>
        </>}
    </section>
  </main>
}
