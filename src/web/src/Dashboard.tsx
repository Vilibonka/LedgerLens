import { formatTimestamp } from "./financialDate"
import { useState, type FormEvent, type ReactNode } from "react"
import { Button } from "@/components/ui/button"
import { formatTry } from "./financialMoney"
import { BankFilter, DateRange } from "./ReportingWorkspace"
import { queryString, type Filters, type ReportKind } from "./reportingModel"
import { useWorkspaceQuery } from "./useWorkspaceQuery"
import { useReportingAccounts } from "./useReportingAccounts"
import { LoadState, PageHeader, StatusBadge, TableScroll } from "./WorkspaceUi"

interface Month { month: string; receivedMinor: string; reconciledMinor: string }
interface Age { bucket: number; count: number }
interface Overview {
  asOf: string; chartStart: string; chartEnd: string
  invoiceMinor: string; outstandingMinor: string; eligibleBankMinor: string; netReconciledMinor: string
  unallocatedBankMinor: string; reconciliationRate: string | null
  activity: Month[]; invoiceAging: (Age & { amountMinor: string })[]; discrepancyAging: Age[]
  openDiscrepancyCount: number; openInvoiceExposureMinor: string; marketplaceSettlementCount: number; comparableSettlementCount: number; marketplaceGapMinor: string | null
  importBatches: number; unavailableImportBatches: number; insertedImportRows: number; duplicateImportRows: number
}

const integer = new Intl.NumberFormat("en")
const monthLabel = new Intl.DateTimeFormat("en", { month: "short", year: "numeric", timeZone: "UTC" })
const invoiceAges = ["Due today or later", "1–30 days overdue", "31–60 days overdue", "61+ days overdue", "Due date unknown"]
const caseAges = ["0–7 days", "8–30 days", "31+ days"]

export default function Dashboard({ scope, openReport }: { scope: string; openReport: (kind: ReportKind, filters?: Filters) => void }) {
  const [draft, setDraft] = useState<Filters>({})
  const [filters, setFilters] = useState<Filters>({})
  const overview = useWorkspaceQuery<Overview>(`${scope}/reporting/overview?${queryString(filters)}`)
  const accounts = useReportingAccounts(scope)
  const patch = (next: Filters) => setDraft((current) => ({ ...current, ...next }))
  const data = overview.data

  function apply(event: FormEvent) {
    event.preventDefault()
    setFilters(draft)
  }

  return <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace dashboard">
    <PageHeader title="Financial overview" actions={<Button onClick={() => openReport("invoices")}>View reports</Button>}>
      Current reconciliation balances and operational exceptions.
    </PageHeader>
    <section aria-labelledby="bank-heading" className="dashboard-section">
      <div className="section-heading dashboard-heading">
        <div><h2 id="bank-heading">Bank reconciliation</h2><p>Booking dates select bank credits. Values reflect current allocations.</p></div>
        {data && <StatusBadge><time dateTime={data.asOf}>{formatTimestamp(data.asOf)}</time></StatusBadge>}
      </div>
      <form className="report-filter-form panel dashboard-filter" aria-label="Bank booking filters" onSubmit={apply}>
        <BankFilter accounts={accounts} value={draft.bankAccountId} onChange={(bankAccountId) => patch({ bankAccountId })} />
        <fieldset><legend>Booking date</legend><div className="date-fields"><DateRange from={draft.from} to={draft.to} onChange={patch} /></div></fieldset>
        <div className="filter-actions">
          <Button type="submit">Apply filters</Button>
          <Button type="button" onClick={() => { setDraft({}); setFilters({}) }}>Clear</Button>
        </div>
      </form>
      {!data ? <LoadState title="Loading financial overview…" error={overview.error} retry={overview.retry} /> : <>
        <dl className="metric-grid">
          <Metric title="Eligible bank inflows" value={formatTry(data.eligibleBankMinor)} note="Positive TRY credits in scope" />
          <Metric title="Net reconciled" value={formatTry(data.netReconciledMinor)} note="Confirmed invoice and settlement postings" />
          <Metric title="Unallocated bank funds" value={formatTry(data.unallocatedBankMinor)} note="Available capacity across both workflows" />
          <Metric title="Reconciliation rate" value={data.reconciliationRate === null ? "Unavailable" : `${data.reconciliationRate}%`}
            note={data.reconciliationRate === null ? "No eligible credits in scope" : "Net reconciled ÷ eligible inflows"} featured />
        </dl>
        <div className="dashboard-grid">
          <Activity data={data} from={filters.from} />
          <section className="panel chart-panel" aria-labelledby="case-aging">
            <div className="chart-heading"><div><h3 id="case-aging">Open discrepancy aging</h3><p>Calendar days since first opened · all accounts</p></div>
              <button className="text-action" onClick={() => openReport("openDiscrepancies")}>View cases</button></div>
            <p className="chart-total"><strong>{integer.format(data.openDiscrepancyCount)}</strong> unresolved cases</p>
            {data.openDiscrepancyCount === 0 ? <p className="chart-empty">No open discrepancies.</p>
              : <ul className="age-list">{data.discrepancyAging.map(({ bucket, count }) => <li key={bucket}>
                <span>{caseAges[bucket]}</span><div className="bar-track" aria-hidden="true"><span className="bar" style={{ width: `${100 * count / data.openDiscrepancyCount}%` }} /></div>
                <strong>{integer.format(count)}</strong>
              </li>)}</ul>}
            <dl className="case-exposure"><dt>Outstanding on open invoice cases</dt><dd>{formatTry(data.openInvoiceExposureMinor)}</dd></dl>
          </section>
        </div>
        <button className="text-action dashboard-link" onClick={() => openReport("unallocatedBank", filters)}>View unallocated bank credits</button>
      </>}
    </section>
    {data && <section className="dashboard-section" aria-labelledby="operations-heading">
      <div className="section-heading"><h2 id="operations-heading">Organization balances and controls</h2><p>Includes all dates and accounts.</p></div>
      <dl className="metric-grid operation-metrics">
        <Metric title="Total invoice amount" value={formatTry(data.invoiceMinor)} note="Original TRY payable amounts" />
        <Metric title="Outstanding invoices" value={formatTry(data.outstandingMinor)} note="Remaining after net invoice postings" />
        <Metric title="Marketplace settlement exposure" value={data.marketplaceGapMinor === null ? "Unavailable" : formatTry(data.marketplaceGapMinor)}
          note={`Absolute payout gaps · ${integer.format(data.comparableSettlementCount)} of ${integer.format(data.marketplaceSettlementCount)} compared`}>
          <button className="text-action" onClick={() => openReport("settlements")}>View comparisons</button>
        </Metric>
        <Metric title="Confirmed import batches" value={integer.format(data.importBatches)}
          note={data.unavailableImportBatches ? `${integer.format(data.unavailableImportBatches)} lack row statistics` : "Retained validation statistics"} />
      </dl>
      <div className="dashboard-grid">
        <section className="panel chart-panel" aria-labelledby="invoice-aging">
          <div className="chart-heading"><div><h3 id="invoice-aging">Outstanding invoice aging</h3><p>Based on today’s UTC date and the source due date.</p></div>
            <button className="text-action" onClick={() => openReport("outstandingInvoices")}>View invoices</button></div>
          {data.outstandingMinor === "0" ? <p className="chart-empty">No outstanding invoice balances.</p>
            : <ul className="invoice-ages">{data.invoiceAging.map(({ bucket, count, amountMinor }) => <li key={bucket}>
              <span>{invoiceAges[bucket]} <small>{integer.format(count)} invoices</small></span><strong>{formatTry(amountMinor)}</strong>
            </li>)}</ul>}
        </section>
        <section className="panel chart-panel" aria-labelledby="import-stats">
          <div className="chart-heading"><div><h3 id="import-stats">Import validation</h3><p>Rows from confirmed batches with retained statistics.</p></div>
            <button className="text-action" onClick={() => openReport("imports")}>View imports</button></div>
          {data.importBatches === data.unavailableImportBatches ? <p className="chart-empty">No retained row statistics.</p>
            : <dl className="invoice-ages">
              <div><dt>Inserted rows</dt><dd>{integer.format(data.insertedImportRows)}</dd></div>
              <div><dt>Duplicate rows</dt><dd>{integer.format(data.duplicateImportRows)}</dd></div>
            </dl>}
        </section>
      </div>
    </section>}
  </main>
}

function Metric({ title, value, note, featured = false, children }: {
  title: string; value: string; note: string; featured?: boolean; children?: ReactNode
}) {
  return <div className="panel metric" data-featured={featured}><dt>{title}</dt><dd><span className="metric-value">{value}</span><small>{note}</small>{children}</dd></div>
}

function Activity({ data, from }: { data: Overview; from?: string }) {
  const max = data.activity.reduce((peak, row) => BigInt(row.receivedMinor) > peak ? BigInt(row.receivedMinor) : peak, 0n)
  const width = (minor: string) => max === 0n ? "0%" : `${Number(BigInt(minor) * 10_000n / max) / 100}%`
  const first = from && from > data.chartStart ? from : data.chartStart
  return <section className="panel chart-panel" aria-labelledby="monthly-credits">
    <div className="chart-heading"><div><h3 id="monthly-credits">Received vs. reconciled</h3>
      <p>By booking month · TRY · {first <= data.chartEnd ? `${first} to ${data.chartEnd}` : "No overlapping chart dates"}</p></div></div>
    {data.activity.length === 0 ? <p className="chart-empty">No eligible credits in the chart window.</p> : <>
      <ul className="chart-legend" aria-hidden="true"><li><i />Received</li><li><i data-series="reconciled" />Reconciled</li></ul>
      <div className="credit-chart" aria-hidden="true">
        {data.activity.map((row) => <div className="credit-month" key={row.month}>
          <span>{monthLabel.format(new Date(row.month))}</span>
          <div className="credit-bars" title={`Received ${formatTry(row.receivedMinor)} · Reconciled ${formatTry(row.reconciledMinor)}`}>
            <div className="bar-track"><span className="bar" style={{ width: width(row.receivedMinor) }} /></div>
            <div className="bar-track"><span className="bar" data-series="reconciled" style={{ width: width(row.reconciledMinor) }} /></div>
          </div>
        </div>)}
        <div className="chart-scale"><span>0 TRY</span><span>{formatTry(max.toString())}</span></div>
      </div>
      <details className="chart-data">
        <summary>View exact monthly amounts</summary>
        <TableScroll label="Monthly eligible credits and net reconciled amounts">
          <table className="financial-table"><thead><tr><th scope="col">Booking month</th><th scope="col" className="money">Received</th><th scope="col" className="money">Net reconciled</th></tr></thead>
            <tbody>{data.activity.map((row) => <tr key={row.month}><th scope="row">{monthLabel.format(new Date(row.month))}</th>
              <td className="money">{formatTry(row.receivedMinor)}</td><td className="money">{formatTry(row.reconciledMinor)}</td></tr>)}</tbody>
          </table>
        </TableScroll>
      </details>
    </>}
  </section>
}
