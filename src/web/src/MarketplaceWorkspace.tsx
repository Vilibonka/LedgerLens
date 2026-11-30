import { formatDate, formatTimestamp } from "./financialDate"
import { useEffect, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { CopyIdentifier, PageHeader, Pagination, SignedAmount } from "./WorkspaceUi"
import { formatRuleRate, formatTry } from "./financialMoney"
import { ApiError, api, type Role } from "./sessionApi"

type RecordKind = "Order" | "Settlement" | "Refund"
type Tab = RecordKind | "History" | "Balances"
interface Account { id: string; displayName: string }
interface Source { id: string; batchId: string; row: number; reference: string }
interface RecordRow {
  id: string; importBatchId: string; marketplace: string; merchant: string; kind: RecordKind; key: string
  orderKey: string | null; settlementKey: string | null; eventDate: string; bookingDate: string | null
  amountMinor: string; refundMode: "Cash" | "Settlement" | null; bankAccountId: string | null; decisionAction: string | null
  sourceReference: string; row: number
}
interface Rule {
  id: string; marketplace: string; kind: string; start: string; end: string | null; effectiveEnd: string | null
  rate: string | null; fixedMinor: string | null; rounding: string; basis: string; publishedAt: string | null; publishedBy: string | null
  supersedesId: string | null; supersededBy: string | null; replaced: boolean; reason: string
}
interface Run {
  id: string; marketplace: string; merchant: string; settlementKey: string; bankAccountId: string
  cutoff: string; completedAt: string; algorithmVersion: string; financialRevision: string; resultFingerprint: string
}
interface Component {
  reference: string; kind: string; eventDate: string; basisMinor: string; rate: number | null
  amountMinor: string; ruleId: string | null; rounding: string | null; hypothetical: boolean
}
interface Outcome {
  status: string; bankStatus: string; grossMinor: string | null; expectedMinor: string | null; actualMinor: string | null; differenceMinor: string | null
  components: Component[]; attribution: { category: string; sourceMinor: string | null; expectedMinor: string | null; impactMinor: string | null; evidence: string }[]
  missingEvidence: string[]
}
interface Detail {
  run: Run; policy: string; outcome: Outcome
  input: {
    businessCutoff: string; recordedCutoff: string; historicalRecordedCutoff: boolean; contradictoryEvidence: string[]
    report: { source: Source; date: string; bookingDate: string | null; grossMinor: string; commissionMinor: string;
      processingMinor: string; fixedMinor: string; refundMinor: string; otherMinor: string; netMinor: string } | null
    orders: { key: string; saleDate: string; grossMinor: string; source: Source }[]
    refunds: { key: string; orderKey: string; amountMinor: string; eventDate: string; mode: string; source: Source;
      cashConfirmedAt: string | null; cashDebit: Source | null }[]
    rules: { id: string; terms: { start: string }; effectiveEnd: string | null; publishedAt: string }[]
    deposits: { key: string; amountMinor: string; remainingMinor: string; bookingDate: string; source: Source }[]
  }
  decisions: { id: string; amountMinor: string; reason: string; decidedAt: string }[]
}
interface Scenario {
  recalculated: Outcome; expectedChangeMinor: string | null; assumptions: string[]
  changes: { alternativeRule: Detail["input"]["rules"][number] | null }
}
interface Balance { id: string; key: string; eventDate: string; originalMinor: string; remainingMinor: string }
interface MarketBalance {
  id: string; key: string; eventDate: string; marketplace: string; merchant: string; kind: "Settlement" | "Refund"
  reportedMinor: string; confirmedMinor: string; receivableMinor: string | null; confirmedAt: string | null
}

type Load<T> = { path: string; revision: number; value: T } | { path: string; revision: number; error: string }
const pageSize = 20
const labels: Record<Tab, string> = {
  Order: "Marketplace orders", Settlement: "Marketplace settlements", Refund: "Refund records",
  History: "Historical replay", Balances: "Historical balances",
}
const ruleKinds = ["Commission", "Processing", "TransactionFee", "Refund", "OtherDeduction"]
const label = (value: string) => value.replace(/([a-z])([A-Z])/g, "$1 $2")
const money = (minor: string | null) => minor === null ? "Unresolved" : formatTry(minor)
const value = (fields: FormData, key: string) => String(fields.get(key) ?? "").trim()
const knownTime = (raw: string) => raw ? new Date(raw).toISOString() : undefined

function message(error: unknown) {
  if (error instanceof ApiError) {
    const details = error.details
    if (details && typeof details === "object" && "title" in details && typeof details.title === "string") return details.title
    if (error.status === 403) return "Your current role cannot perform this operation."
    if (error.status === 404) return "This evidence is unavailable in the selected organization."
    if (error.status === 429) return "The workspace is busy. Retry shortly."
  }
  return "The operation could not be completed."
}

function useRead<T>(path: string, revision = 0) {
  const [data, setData] = useState<Load<T>>()
  useEffect(() => {
    if (!path) return
    const controller = new AbortController()
    void api<T>(path, { signal: controller.signal })
      .then((value) => { if (!controller.signal.aborted) setData({ path, revision, value }) })
      .catch((error: unknown) => { if (!controller.signal.aborted) setData({ path, revision, error: message(error) }) })
    return () => controller.abort()
  }, [path, revision])
  return data?.path === path && data.revision === revision ? data : undefined
}

async function post<T>(path: string, body?: object) {
  const { token } = await api<{ token: string }>("/auth/csrf")
  return api<T>(path, {
    method: "POST",
    headers: { "X-CSRF-TOKEN": token, ...(body && { "Content-Type": "application/json" }) },
    body: body && JSON.stringify(body),
  })
}

function SourceLink({ root, batch, text }: { root: string; batch: string; text: string }) {
  return <a href={`/api/v1${root}/imports/${batch}/original`}>{text}</a>
}



function Status({ busy, error, notice }: { busy?: boolean; error?: string; notice?: string }) {
  return <>{busy && <p role="status">Working…</p>}{error && <p role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}</>
}

export function FinancialRulesWorkspace({ organizationId, role }: { organizationId: string; role: Role }) {
  const root = `/organizations/${organizationId}/financial-rules`
  const [page, setPage] = useState(0)
  const [revision, refresh] = useState(0)
  const [busy, setBusy] = useState(false)
  const [kind, setKind] = useState("Commission")
  const [notice, setNotice] = useState("")
  const [error, setError] = useState("")
  const rules = useRead<Rule[]>(`${root}?limit=${pageSize + 1}&offset=${page * pageSize}`, revision)
  const fixed = kind === "TransactionFee" || kind === "OtherDeduction"

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const fields = new FormData(form)
    await perform(async () => {
      await post(`${root}/drafts`, { requestId: crypto.randomUUID(), marketplace: value(fields, "marketplace"), kind,
        start: value(fields, "start"), end: value(fields, "end") || null,
        rate: fixed ? null : value(fields, "amount"), fixedMinor: fixed ? value(fields, "amount") : null,
        rounding: value(fields, "rounding"), supersedesId: value(fields, "supersedes") || null, reason: value(fields, "reason") })
      form.reset()
      setKind("Commission")
      setPage(0)
      return "Rule draft saved."
    })
  }

  async function perform(operation: () => Promise<string>) {
    setBusy(true); setError(""); setNotice("")
    try { setNotice(await operation()); refresh((current) => current + 1) }
    catch (failure) { setError(message(failure)) }
    finally { setBusy(false) }
  }

  return <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace">
    <PageHeader title="Financial rules">Review effective dates, rule versions and publication history.</PageHeader>
    {role === "Administrator" && <form className="panel marketplace-form" onSubmit={(event) => void save(event)}>
      <h2>Create rule draft</h2>
      <div className="marketplace-fields">
        <label>Marketplace <input name="marketplace" required maxLength={48} /></label>
        <label>Rule type <select value={kind} onChange={(event) => setKind(event.target.value)}>
          {ruleKinds.map((item) => <option key={item} value={item}>{label(item)}</option>)}
        </select></label>
        <label>Effective start <input name="start" type="date" required /></label>
        <label>Effective end (exclusive) <input name="end" type="date" /></label>
        <label>{fixed ? "Fixed fee (kuruş)" : "Rate (0–1)"} <input name="amount" inputMode={fixed ? "numeric" : "decimal"} required maxLength={19} /></label>
        <label>Rounding <select name="rounding"><option>AwayFromZero</option><option>ToEven</option></select></label>
        <label>Supersedes version ID <input name="supersedes" maxLength={36} /></label>
        <label>Publication reason <input name="reason" required maxLength={1000} /></label>
      </div>
      <Button type="submit" disabled={busy}>Save rule draft</Button>
    </form>}
    <Status busy={busy} error={error} notice={notice} />
    <section className="panel marketplace-form">
      <h2>Rule version history</h2>
      {!rules ? <p role="status">Loading rule versions…</p> : "error" in rules ? <p role="alert">{rules.error}</p>
        : rules.value.length === 0 ? <p>No rule versions are visible.</p> : <>
          <div className="table-scroll" tabIndex={0}><table className="financial-table">
            <thead><tr><th scope="col">Scope and version</th><th scope="col">Effective interval</th><th scope="col">Terms</th><th scope="col">Publication</th></tr></thead>
            <tbody>{rules.value.slice(0, pageSize).map((rule) => <tr key={rule.id}>
              <td><strong>{rule.marketplace} · {label(rule.kind)}</strong><br /><CopyIdentifier value={rule.id} />
                {rule.supersedesId && <p>Supersedes <CopyIdentifier value={rule.supersedesId} /></p>}</td>
              <td>{formatDate(rule.start)} → {rule.effectiveEnd ? formatDate(rule.effectiveEnd) : "Open-ended"}{rule.replaced && <p>Replaced in the current catalogue</p>}</td>
              <td>{rule.rate === null ? money(rule.fixedMinor) : formatRuleRate(rule.rate)} · {label(rule.basis)} · {label(rule.rounding)}<p>{rule.reason}</p></td>
              <td>{rule.publishedAt ? <>{formatTimestamp(rule.publishedAt)}<br />{rule.publishedBy && <CopyIdentifier value={rule.publishedBy} />}</> : <>
                Draft {role === "Administrator" && <Button disabled={busy} aria-label={`Publish ${rule.kind} rule`} onClick={() => void perform(async () => {
                  await post(`${root}/drafts/${rule.id}/publish`)
                  return "Rule version published."
                })}>Publish</Button>}</>}</td>
            </tr>)}</tbody>
          </table></div>
          <Pagination page={page + 1} hasNext={rules.value.length > pageSize} setPage={(next) => setPage(next - 1)} />
        </>}
    </section>
  </main>
}

export default function MarketplaceWorkspace({ organizationId, role, initialRunId }: { organizationId: string; role: Role; initialRunId?: string }) {
  const root = `/organizations/${organizationId}`
  const base = `${root}/marketplace`
  const [tab, setTab] = useState<Tab>(initialRunId ? "History" : "Settlement")
  const [page, setPage] = useState(0)
  const [selected, setSelected] = useState<RecordRow>()
  const [runId, setRunId] = useState(initialRunId)
  const [revision, refresh] = useState(0)
  const accounts = useRead<Account[]>(`${root}/bank-accounts?limit=100`)
  const rows = useRead<RecordRow[]>(tab === "History" || tab === "Balances" ? ""
    : `${base}/records?kind=${tab}&limit=${pageSize + 1}&offset=${page * pageSize}`, revision)
  const runs = useRead<Run[]>(tab === "History" ? `${base}/calculations?limit=${pageSize + 1}&offset=${page * pageSize}` : "", revision)
  const accountOptions = accounts && "value" in accounts ? accounts.value : []

  function select(next: Tab) {
    setTab(next); setPage(0); setSelected(undefined); setRunId(undefined)
  }

  return <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace">
    <PageHeader title={labels[tab]} />
    <nav className="financial-filters" aria-label="Marketplace">
      {(Object.keys(labels) as Tab[]).map((item) => <Button key={item} aria-current={tab === item ? "page" : undefined}
        onClick={() => select(item)}>{labels[item]}</Button>)}
    </nav>
    {accounts && "error" in accounts && <p role="alert">{accounts.error}</p>}
    {tab === "Balances" && <HistoricalBalance base={base} accounts={accountOptions} />}
    {tab === "History" && <>
      {!runs ? <p role="status">Loading saved calculations…</p> : "error" in runs ? <p role="alert">{runs.error}</p>
        : runs.value.length === 0 ? <p>No calculations have been saved.</p> : <section className="panel marketplace-form">
          <div className="table-scroll" tabIndex={0}><table className="financial-table"><thead><tr><th scope="col">Settlement</th><th scope="col">Merchant</th><th scope="col">Cutoff</th><th scope="col">Captured</th><th scope="col">Evidence</th></tr></thead>
            <tbody>{runs.value.slice(0, pageSize).map((run) => <tr key={run.id}>
              <td>{run.marketplace} / {run.settlementKey}</td><td>{run.merchant}</td><td>{formatDate(run.cutoff)}</td>
              <td>{formatTimestamp(run.completedAt)}</td><td><Button onClick={() => setRunId(run.id)}>Inspect calculation</Button></td>
            </tr>)}</tbody></table></div>
          <Pagination page={page + 1} hasNext={runs.value.length > pageSize} setPage={(next) => setPage(next - 1)} />
        </section>}
    </>}
    {tab !== "History" && tab !== "Balances" && <>
      {!rows ? <p role="status">Loading marketplace records…</p> : "error" in rows ? <p role="alert">{rows.error}</p>
        : rows.value.length === 0 ? <p>No {labels[tab].toLowerCase()} have been imported.</p> : <section className="panel marketplace-form">
          <div className="table-scroll" tabIndex={0}><table className="financial-table"><thead><tr><th scope="col">Source record</th><th scope="col">Marketplace / merchant</th><th scope="col">Event date</th>
            <th scope="col" className="money">Reported amount</th><th scope="col">Evidence</th><th scope="col">Review</th></tr></thead>
            <tbody>{rows.value.slice(0, pageSize).map((record) => <tr key={record.id}>
              <td>{record.key}{record.orderKey && <p>Order {record.orderKey}</p>}{record.settlementKey && <p>Settlement {record.settlementKey}</p>}</td>
              <td>{record.marketplace} / {record.merchant}</td><td>{formatDate(record.eventDate)}</td>
              <td className="money">{formatTry(record.amountMinor)}</td>
              <td><SourceLink root={root} batch={record.importBatchId} text={`${record.sourceReference} (row ${record.row})`} /></td>
              <td>{record.decisionAction === "Deposit" ? "Bank deposit confirmed" : record.decisionAction === "CashRefund" ? "Cash outflow confirmed"
                : record.refundMode === "Settlement" ? "Settlement adjustment" : record.refundMode === "Cash" ? "Cash evidence pending" : ""}
                {(role === "FinanceAnalyst" && record.kind !== "Refund" ||
                  role === "Reviewer" && record.refundMode === "Cash" && !record.decisionAction)
                  && <Button onClick={() => setSelected(record)}>{record.kind === "Refund" ? "Review cash refund" : "Calculate settlement"}</Button>}</td>
            </tr>)}</tbody></table></div>
          <Pagination page={page + 1} hasNext={rows.value.length > pageSize} setPage={(next) => setPage(next - 1)} />
        </section>}
    </>}
    {selected && selected.kind !== "Refund" && <Capture key={selected.id} base={base} record={selected} accounts={accountOptions}
      onSaved={(id) => { select("History"); setRunId(id); refresh((current) => current + 1) }} />}
    {selected?.kind === "Refund" && <BankDecision key={selected.id} root={root} recordId={selected.id}
      onSaved={() => refresh((current) => current + 1)} reference={`REF/${selected.marketplace}/${selected.merchant}/${selected.key}`} />}
    {runId && <CalculationDetail key={runId} root={root} runId={runId} role={role} />}
  </main>
}

function AccountSelect({ accounts, accountId }: { accounts: Account[]; accountId?: string | null }) {
  return <label>Bank account <select key={accounts.length} name="account" required defaultValue={accountId ?? ""}>
    <option value="">Select an account</option>
    {accounts.map((entry) => <option value={entry.id} key={entry.id}>{entry.displayName}</option>)}
  </select></label>
}

function Capture({ base, record, accounts, onSaved }: {
  base: string; record: RecordRow; accounts: Account[]; onSaved: (id: string) => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    setBusy(true); setError("")
    try {
      const run = await post<Run>(`${base}/calculations`, {
        requestId: crypto.randomUUID(), bankAccountId: value(fields, "account"), marketplace: record.marketplace, merchant: record.merchant,
        settlementKey: record.settlementKey ?? record.key, businessCutoff: value(fields, "business"), recordedCutoff: knownTime(value(fields, "recorded")),
      })
      onSaved(run.id)
    } catch (failure) { setError(message(failure)) }
    finally { setBusy(false) }
  }
  return <form className="panel marketplace-form" onSubmit={(event) => void submit(event)}>
    <h2>Calculate {record.settlementKey ?? record.key}</h2>
    <div className="marketplace-fields">
      <AccountSelect accounts={accounts} accountId={record.bankAccountId} />
      <label>Business cutoff <input name="business" type="date" defaultValue={record.bookingDate ?? record.eventDate} required /></label>
      <label>Recorded cutoff (local, optional) <input name="recorded" type="datetime-local" /></label>
    </div>
    <Button type="submit" disabled={busy}>Save calculation</Button>
    <Status busy={busy} error={error} />
  </form>
}

function HistoricalBalance({ base, accounts }: { base: string; accounts: Account[] }) {
  const [query, setQuery] = useState("")
  const [revision, refresh] = useState(0)
  const rows = useRead<{ invoices: Balance[]; payments: Balance[]; marketplace: MarketBalance[]; recordedCutoff: string }>(query, revision)
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const params = new URLSearchParams({ bankAccountId: value(fields, "account"), businessCutoff: value(fields, "business") })
    const recorded = knownTime(value(fields, "recorded"))
    if (recorded) params.set("recordedCutoff", recorded)
    setQuery(`${base}/historical-balances?${params}`)
    refresh((current) => current + 1)
  }

  return <section className="panel marketplace-form">
    <form onSubmit={submit}>
      <div className="marketplace-fields">
        <AccountSelect accounts={accounts} />
        <label>Business cutoff <input name="business" type="date" required /></label>
        <label>Recorded cutoff (local, optional) <input name="recorded" type="datetime-local" /></label>
      </div>
      <Button type="submit">Reconstruct balances</Button>
    </form>
    {query && (!rows ? <p role="status">Reconstructing balances…</p> : "error" in rows ? <p role="alert">{rows.error}</p> : <>
      <p>Recorded through {formatTimestamp(rows.value.recordedCutoff)}</p>
      {([["Organization invoices", rows.value.invoices], ["Account payments", rows.value.payments]] as const).map(([title, values]) => <section key={title}>
        <h2>{title}</h2>
        {values.length === 0 ? <p>No records meet these cutoffs.</p> : <div className="table-scroll" tabIndex={0}><table className="financial-table">
          <thead><tr><th scope="col">Reference</th><th scope="col">Event date</th><th scope="col" className="money">Original</th><th scope="col" className="money">Remaining</th></tr></thead>
          <tbody>{values.map((row) => <tr key={row.id}><td>{row.key}</td><td>{formatDate(row.eventDate)}</td>
            <td className="money">{formatTry(row.originalMinor)}</td><td className="money">{formatTry(row.remainingMinor)}</td></tr>)}</tbody>
        </table></div>}
      </section>)}
      <section>
        <h2>Marketplace settlement and cash history</h2>
        {rows.value.marketplace.length === 0 ? <p>No marketplace records meet these cutoffs.</p> : <div className="table-scroll" tabIndex={0}><table className="financial-table">
          <thead><tr><th scope="col">Reference</th><th scope="col">Event date</th><th scope="col" className="money">Reported</th>
            <th scope="col" className="money">Confirmed by bank</th><th scope="col" className="money">Receivable</th></tr></thead>
          <tbody>{rows.value.marketplace.map((row) => <tr key={row.id}>
            <td>{row.marketplace} / {row.merchant} / {row.key} · {row.kind === "Refund" ? "Cash refund" : "Settlement"}</td>
            <td>{formatDate(row.eventDate)}</td><td className="money">{formatTry(row.reportedMinor)}</td>
            <td className="money">{row.confirmedAt ? formatTry(row.confirmedMinor) : "No bank decision"}</td>
            <td className="money">{row.receivableMinor === null ? "—" : formatTry(row.receivableMinor)}</td>
          </tr>)}</tbody>
        </table></div>}
      </section>
    </>)}
  </section>
}

function CalculationDetail({ root, runId, role }: { root: string; runId: string; role: Role }) {
  const base = `${root}/marketplace/calculations/${runId}`
  const [revision, refresh] = useState(0)
  const detail = useRead<Detail>(base, revision)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  const [replay, setReplay] = useState("")
  async function reproduce() {
    setBusy(true); setError(""); setReplay("")
    try {
      const result = await api<{ matchesStored: boolean; resultFingerprint: string }>(`${base}/reproduce`)
      setReplay(result.matchesStored ? `Replay verified. SHA-256 ${result.resultFingerprint}` : "The replay did not match stored evidence.")
    } catch (failure) { setError(message(failure)) }
    finally { setBusy(false) }
  }

  if (!detail) return <p role="status">Loading settlement calculation…</p>
  if ("error" in detail) return <p role="alert">{detail.error}</p>
  const { run, outcome, input, decisions, policy } = detail.value
  return <section className="panel marketplace-form" aria-label="Settlement calculation breakdown">
    <h2>Settlement calculation breakdown</h2>
    <p>{run.marketplace} / {run.merchant} / {run.settlementKey} · {policy}</p>
    <p>Business cutoff {formatDate(input.businessCutoff)} · Recorded through {formatTimestamp(input.recordedCutoff)}</p>
    {input.historicalRecordedCutoff && <p>Historical capture for evidence review.</p>}
    <Totals outcome={outcome} />
    <h3>Confirmed source values</h3>
    {input.report ? <><p><SourceLink root={root} batch={input.report.source.batchId} text={input.report.source.reference} /> ·
      Settlement {formatDate(input.report.date)}{input.report.bookingDate && ` · Booking ${formatDate(input.report.bookingDate)}`}</p>
      <dl className="source-details">
        {([["Gross sales", input.report.grossMinor], ["Commission", input.report.commissionMinor], ["Processing fee", input.report.processingMinor],
          ["Transaction fee", input.report.fixedMinor], ["Refunds", input.report.refundMinor], ["Other deductions", input.report.otherMinor]] as const)
          .map(([name, amount]) => <div key={name}><dt>{name}</dt><dd>{formatTry(amount)}</dd></div>)}
      </dl></> : <p>No settlement report was visible.</p>}
    <details>
      <summary>Orders, refunds and bank source evidence</summary>
      <ul>
        {input.orders.map((row) => <li key={row.source.id}>Order {row.key} · {formatDate(row.saleDate)} · {formatTry(row.grossMinor)} ·
          {" "}<SourceLink root={root} batch={row.source.batchId} text={row.source.reference} /></li>)}
        {input.refunds.map((row) => <li key={row.source.id}>{row.mode} refund {row.key} · {formatDate(row.eventDate)} · {formatTry(row.amountMinor)} ·
          {" "}<SourceLink root={root} batch={row.source.batchId} text={row.source.reference} />
          {row.mode === "Cash" && (row.cashDebit
            ? <> · <SourceLink root={root} batch={row.cashDebit.batchId} text="Confirmed bank debit" /></>
            : " · Cash evidence pending at capture")}</li>)}
        {input.deposits.map((row) => <li key={row.source.id}>Bank {row.key} · {formatDate(row.bookingDate)} · {formatTry(row.amountMinor)} ·
          Available at capture {formatTry(row.remainingMinor)} · <SourceLink root={root} batch={row.source.batchId} text="Bank original" /></li>)}
      </ul>
    </details>
    <h3>Expected components and applied rules</h3>
    <Components outcome={outcome} rules={input.rules} />
    {outcome.attribution.length > 0 && <><h3>Discrepancy attribution</h3><div className="table-scroll" tabIndex={0}><table className="financial-table">
      <thead><tr><th scope="col">Component</th><th scope="col" className="money">Source</th><th scope="col" className="money">Expected</th><th scope="col" className="money">Impact on net</th><th scope="col">Evidence needed</th></tr></thead>
      <tbody>{outcome.attribution.map((row) => <tr key={row.category}><td>{label(row.category)}</td><td className="money">{money(row.sourceMinor)}</td>
        <td className="money">{money(row.expectedMinor)}</td><td className="money"><SignedAmount minor={row.impactMinor} fallback="Unresolved" /></td><td>{row.evidence}</td></tr>)}</tbody>
    </table></div></>}
    <Evidence items={[...input.contradictoryEvidence, ...outcome.missingEvidence]} />
    <h3>Bank reconciliation</h3>
    <p>{label(outcome.bankStatus)} at capture</p>
    {decisions.map((item) => <p key={item.id}>Confirmed {formatTry(item.amountMinor)} · {formatTimestamp(item.decidedAt)} · {item.reason}</p>)}
    {role === "Reviewer" && !input.historicalRecordedCutoff && decisions.length === 0 && outcome.bankStatus === "EligibleDeposit" && outcome.expectedMinor !== null && input.report && input.deposits[0] &&
      <BankDecision root={root} recordId={input.report.source.id} run={run} bankId={input.deposits[0].source.id}
        onSaved={() => refresh((current) => current + 1)} />}
    <h3>Replay and verification</h3>
    <p>Saved SHA-256 <code>{run.resultFingerprint}</code></p>
    <Button disabled={busy} onClick={() => void reproduce()}>Verify historical replay</Button>
    <Status busy={busy} error={error} notice={replay} />
    <ScenarioForm base={base} detail={detail.value} />
  </section>
}

function Totals({ outcome }: { outcome: Outcome }) {
  return <dl className="investigation-metrics">
    <div><dt>Expected settlement</dt><dd>{money(outcome.expectedMinor)}</dd></div>
    <div><dt>Reported settlement</dt><dd>{money(outcome.actualMinor)}</dd></div>
    <div><dt>Signed discrepancy</dt><dd><SignedAmount minor={outcome.differenceMinor} fallback="Unresolved" /></dd></div>
  </dl>
}

function Evidence({ items }: { items: string[] }) {
  return items.length > 0 && <><h3>Unresolved evidence</h3><ul>{items.map((entry) => <li key={entry}>{entry}</li>)}</ul></>
}

function Components({ outcome, rules }: { outcome: Outcome; rules: Detail["input"]["rules"] }) {
  return outcome.components.length > 0 ? <div className="table-scroll" tabIndex={0}><table className="financial-table">
    <thead><tr><th scope="col">Component</th><th scope="col">Source key</th><th scope="col">Basis</th><th scope="col">Rate / rounding</th><th scope="col" className="money">Amount</th><th scope="col">Rule version</th></tr></thead>
    <tbody>{outcome.components.map((component) => {
      const rule = rules.find((entry) => entry.id === component.ruleId)
      return <tr key={`${component.kind}/${component.reference}/${component.hypothetical}`}>
        <td>{label(component.kind)}{component.hypothetical && " (hypothetical)"}</td><td>{component.reference} · {formatDate(component.eventDate)}</td>
        <td>{component.kind === "TransactionFee" ? `${component.basisMinor} order` : formatTry(component.basisMinor)}</td>
        <td>{component.rate === null ? "Fixed" : `${formatRuleRate(component.rate)} / ${label(component.rounding ?? "")}`}</td>
        <td className="money">{formatTry(component.amountMinor)}</td>
        <td>{component.ruleId && <CopyIdentifier value={component.ruleId} />}{rule && <p>{formatDate(rule.terms.start)} → {rule.effectiveEnd ? formatDate(rule.effectiveEnd) : "Open-ended"}</p>}</td>
      </tr>
    })}</tbody>
  </table></div> : <p>No components could be calculated.</p>
}

function ScenarioForm({ base, detail }: { base: string; detail: Detail }) {
  const [scenario, setScenario] = useState<Scenario>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  const input = detail.input
  async function evaluate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    setBusy(true); setError(""); setScenario(undefined)
    try {
      setScenario(await post<Scenario>(`${base}/scenario`, {
        commissionRate: value(fields, "commission") || null, processingRate: value(fields, "processing") || null,
        alternativeRuleId: value(fields, "rule") || null, refundOrder: value(fields, "order") || null,
        refundMinor: value(fields, "refund") || null, refundDate: value(fields, "date") || null, excludeOther: fields.has("exclude"),
      }))
    } catch (failure) { setError(message(failure)) }
    finally { setBusy(false) }
  }
  return <section aria-label="Counterfactual investigation">
    <h3>Counterfactual investigation</h3>
    <form className="marketplace-form" onSubmit={(event) => void evaluate(event)}>
      <div className="marketplace-fields">
        <label>Hypothetical commission rate <input name="commission" inputMode="decimal" maxLength={10} placeholder="0.125 for 12.5%" /></label>
        <label>Hypothetical processing rate <input name="processing" inputMode="decimal" maxLength={10} placeholder="0.125 for 12.5%" /></label>
        <label>Alternative rule version ID <input name="rule" maxLength={36} /></label>
        <label>Hypothetical refund order <select name="order"><option value="">Select an order</option>
          {input.orders.map((order) => <option key={order.key}>{order.key}</option>)}</select></label>
        <label>Hypothetical refund (kuruş) <input name="refund" inputMode="numeric" maxLength={19} /></label>
        <label>Hypothetical refund date <input name="date" type="date" /></label>
        <label><input name="exclude" type="checkbox" /> Exclude other deduction</label>
      </div>
      <Button type="submit" disabled={busy}>Evaluate hypothetical scenario</Button>
    </form>
    <Status busy={busy} error={error} />
    {scenario && <section className="panel marketplace-form scenario-panel" aria-label="Hypothetical result">
      <h3>Hypothetical result</h3>
      <p className="scenario-notice">Read-only scenario. Values describe the selected assumptions.</p>
      <Totals outcome={scenario.recalculated} />
      <p>Change from original expected settlement <strong>{money(scenario.expectedChangeMinor)}</strong></p>
      <Components outcome={scenario.recalculated} rules={scenario.changes.alternativeRule
        ? [scenario.changes.alternativeRule, ...input.rules] : input.rules} />
      <Evidence items={scenario.recalculated.missingEvidence} />
      {scenario.assumptions.map((assumption) => <p key={assumption}>{assumption}</p>)}
    </section>}
  </section>
}

function BankDecision({ root, recordId, run, bankId, reference, onSaved }: {
  root: string; recordId: string; run?: Run; bankId?: string; reference?: string; onSaved: () => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  const [notice, setNotice] = useState("")
  const balances = useRead<{ financialRevision: string }>(run ? "" : `${root}/marketplace/financial-revision`)
  const transactions = useRead<{ id: string; externalKey: string; reference: string; amountMinor: string }[]>(
    reference ? `${root}/bank-transactions?direction=outgoing&q=${encodeURIComponent(reference)}` : "")
  const revision = run?.financialRevision ?? (balances && "value" in balances ? balances.value.financialRevision : undefined)
  const candidates = transactions && "value" in transactions ? transactions.value.filter((row) => row.reference === reference) : []

  async function confirm(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    setBusy(true); setError(""); setNotice("")
    try {
      await post(`${root}/marketplace/bank-decisions`, { requestId: crypto.randomUUID(), recordId,
        bankTransactionId: bankId ?? value(fields, "bank"), runId: run?.id, financialRevision: revision, reason: value(fields, "reason") })
      setNotice(run ? "Bank deposit confirmed." : "Cash outflow confirmed.")
      onSaved()
    } catch (failure) { setError(message(failure)) }
    finally { setBusy(false) }
  }

  return <form className="panel marketplace-form" onSubmit={(event) => void confirm(event)}>
    {!run && <><h3>Cash refund evidence</h3>
      {transactions && "error" in transactions ? <p role="alert">{transactions.error}</p> : candidates.length === 0
        ? <p role="status">{transactions ? "No matching bank debit is visible." : "Loading bank debit evidence…"}</p>
        : <label>Bank debit <select name="bank" required><option value="">Select a debit</option>
          {candidates.map((candidate) => <option key={candidate.id} value={candidate.id}>
            {candidate.externalKey} · {formatTry(candidate.amountMinor)}</option>)}</select></label>}</>}
    <label>Decision reason <input name="reason" required maxLength={1000} /></label>
    <Button type="submit" disabled={busy || !!notice || !revision || (!run && candidates.length === 0)}>
      {run ? "Confirm bank deposit" : "Confirm cash refund"}
    </Button>
    <Status busy={busy} error={error} notice={notice} />
  </form>
}
