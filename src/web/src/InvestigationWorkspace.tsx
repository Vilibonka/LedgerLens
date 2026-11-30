import { formatDate, formatTimestamp } from "./financialDate"
import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { CopyIdentifier, PageHeader, Pagination, SignedAmount, StatusBadge } from "./WorkspaceUi"
import { formatTry } from "./financialMoney"
import { ApiError, api, type Role } from "./sessionApi"

export type InvestigationView = "matching-review" | "discrepancies"

interface Case {
  id: string; bankAccountId: string; kind: string; status: string; version: number
  latestRunId: string; observedAt: string
}
interface Candidate {
  invoiceId: string; strategy: string; score: number; rationale: string
  supportingEvidence: string[]; contradictions: string[]; missingEvidence: string[]
  proposedMinor: string; invoiceRemainingMinor: string; paymentRemainingMinor: string; reviewReason: string
}
interface Combination {
  issuerKey: string; lines: { invoiceId: string; proposedMinor: string }[]
  totalMinor: string; paymentRemainingMinor: string
  supportingEvidence: string[]; contradictions: string[]; missingEvidence: string[]
}
interface Evidence {
  transactionId: string | null; invoiceId: string | null
  expectedMinor: string | null; actualMinor: string | null; differenceMinor: string | null; overdue: boolean | null
  confirmedEvidence: string[]; possibleCauses: string[]; missingEvidence: string[]; candidateCount: number; candidates: Candidate[]
  rejectedImport: { uploadSha256: string; row: number; claimedMinor: string } | null
  subsetSearch?: { status: string; explanation: string; combinations: Combination[] }
}
interface Source {
  id: string; reference: string | null; source: string; importBatchId: string; sourceLocation: string
}
interface Invoice extends Source { issuerKey: string; buyerKey: string | null; issueDate: string; dueDate?: string; outstandingMinor: string }
interface Payment extends Source { externalKey: string; counterpartyKey: string | null; bookingDate: string; amountMinor: string; availableMinor: string }
interface Sources { invoices: Invoice[]; payments: Payment[] }
interface Detail extends Row, Sources {
  runId: string; cutoff: string; financialRevision: string; observationVersion: string
  current: Sources; reviewedCandidateIds: string[]
}
interface Row { investigation: Case; evidence: Evidence }
interface Entry { amountMinor: string; invoiceAfter: string; paymentAfter: string; allocationId: string }
interface Decision {
  id: string; action: string; decidedAt: string; actorId: string; runId: string; reason: string; beforeStatus: string; afterStatus: string
  details: { candidateInvoiceId: string | null; postings: Entry[]; reversal: Entry | null }
}
interface Allocation { id: string; amountMinor: string; reversibleMinor: string; reversedMinor: string; runId: string }
interface Observation { runId: string; observedAt: string }
interface Posting { transactionId: string; invoiceId: string; amountMinor: string }
interface Action {
  action: "RequestEvidence" | "Resolve" | "Reopen" | "ConfirmCandidate" | "RejectCandidate" | "Allocate" | "Reverse"
  candidateInvoiceId?: string; postings?: Posting[]; allocationId?: string; amountMinor?: string
  postingLabels?: string[]
}
interface Account { id: string; displayName: string }

const classifications = [
  "MissingPayment", "Underpayment", "Overpayment", "SuspectedDuplicatePayment",
  "UnmatchedBankTransaction", "AmbiguousMatch", "ConflictingEvidence", "UnexplainedDifference", "AllocationReview",
  "MissingSettlement", "MissingOrIncorrectRule", "GrossMismatch", "IncorrectCommission", "IncorrectProcessingFee",
  "IncorrectTransactionFee", "RefundMismatch", "UnexpectedDeduction", "UnexplainedResidual", "UnderpaidSettlement",
  "OverpaidSettlement", "SettlementUnresolved", "SettlementBankEvidence",
]
const pageSize = 20
const label = (value: string) => value.replace(/([a-z])([A-Z])/g, "$1 $2")
const money = (value: string | null) => value === null ? "Unknown" : formatTry(value)

function errorMessage(error: unknown) {
  if (error instanceof ApiError) {
    const details = error.details
    if (details && typeof details === "object" && "title" in details && typeof details.title === "string")
      return details.title
    if (error.status === 401) return "Sign in again to access investigations."
    if (error.status === 403) return "Your current role cannot perform this action."
    if (error.status === 404) return "This investigation is unavailable in the selected organization."
    if (error.status === 429) return "The workspace is busy. Retry shortly."
  }
  return "The request could not be completed. Try again."
}

type Load<T> = { value: T } | { error: string } | null

function useLoad<T>(path: string, revision = 0) {
  const key = `${path}#${revision}`
  const [result, setResult] = useState<{ key: string; state: Load<T> }>()
  useEffect(() => {
    const controller = new AbortController()
    void api<T>(path, { signal: controller.signal })
      .then((value) => { if (!controller.signal.aborted) setResult({ key, state: { value } }) })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setResult({ key, state: { error: errorMessage(error) } })
      })
    return () => controller.abort()
  }, [key, path])
  return result?.key === key ? result.state : null
}

function EvidenceList({ title, items }: { title: string; items: string[] }) {
  return items.length > 0 && <div className="evidence-list"><h4>{title}</h4><ul>{items.map((item) => <li key={item}>{item}</li>)}</ul></div>
}

export default function InvestigationWorkspace({ organizationId, view, role, initialCaseId, openMarketplace }: {
  organizationId: string; view: InvestigationView; role: Role; initialCaseId?: string; openMarketplace: (runId: string) => void
}) {
  const scope = `/organizations/${organizationId}`
  const path = `${scope}/reconciliation/investigations`
  const [selected, setSelected] = useState(initialCaseId)
  const [kind, setKind] = useState("")
  const [status, setStatus] = useState("")
  const [account, setAccount] = useState("")
  const [page, setPage] = useState(0)
  const [revision, refresh] = useState(0)
  const accounts = useLoad<Account[]>(`${scope}/bank-accounts?limit=100`)
  const search = new URLSearchParams({ offset: String(page * pageSize), limit: String(pageSize + 1) })
  if (kind) search.set("kind", kind)
  if (status) search.set("status", status)
  if (account) search.set("accountId", account)
  if (view === "matching-review") search.set("candidates", "true")
  const rows = useLoad<Row[]>(`${path}?${search}`, revision)

  return <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace investigations">
    <PageHeader title={view === "matching-review" ? "Matching review" : "Discrepancies"} />
    {selected ? <InvestigationDetail openMarketplace={openMarketplace} key={selected} scope={scope} path={`${path}/${selected}`} role={role}
      close={() => { setSelected(undefined); refresh(revision + 1) }} /> : <>
      <div className="financial-filters">
        <label>Bank account <select value={account} onChange={(event) => { setAccount(event.target.value); setPage(0) }}>
          <option value="">All accounts</option>
          {accounts && "value" in accounts && accounts.value.map((item) => <option key={item.id} value={item.id}>{item.displayName}</option>)}
        </select></label>
        <label>Classification <select value={kind} onChange={(event) => { setKind(event.target.value); setPage(0) }}>
          <option value="">All classifications</option>{classifications.map((value) => <option key={value} value={value}>{label(value)}</option>)}
        </select></label>
        <label>Review status <select value={status} onChange={(event) => { setStatus(event.target.value); setPage(0) }}>
          <option value="">All statuses</option>{["Open", "EvidenceRequested", "Resolved"].map((value) => <option key={value} value={value}>{label(value)}</option>)}
        </select></label>
        <Button onClick={() => refresh(revision + 1)}>Refresh cases</Button>
      </div>
      {!rows ? <p role="status">Loading investigations…</p> : "error" in rows ? <p role="alert">{rows.error}</p>
        : <section className="panel">
          {rows.value.length === 0 ? <p className="table-pager" role="status">No investigations match these filters.</p> : <div className="table-scroll" tabIndex={0}>
            <table className="financial-table">
              <thead><tr><th scope="col">Classification</th><th scope="col">Account</th><th scope="col">Status</th><th scope="col" className="money">Expected</th>
                <th scope="col" className="money">Actual</th><th scope="col" className="money">Difference</th><th scope="col">Last observed</th></tr></thead>
              <tbody>{rows.value.slice(0, pageSize).map(({ investigation, evidence }) => <tr key={investigation.id}>
                <th scope="row"><Button className="investigation-link" onClick={() => setSelected(investigation.id)}>{label(investigation.kind)}</Button>
                  {evidence.candidateCount > 0 && <small>{evidence.candidateCount} invoice candidates</small>}
                  {!!evidence.subsetSearch?.combinations.length && <small>{evidence.subsetSearch.combinations.length} proposed combinations</small>}</th>
                <td>{(accounts && "value" in accounts
                  ? accounts.value.find((item) => item.id === investigation.bankAccountId)?.displayName
                  : undefined) ?? <CopyIdentifier value={investigation.bankAccountId} />}</td>
                <td>{label(investigation.status)}</td><td className="money">{money(evidence.expectedMinor)}</td>
                <td className="money">{money(evidence.actualMinor)}</td><td className="money"><SignedAmount minor={evidence.differenceMinor} fallback="Unknown" /></td>
                <td>{formatTimestamp(investigation.observedAt)}</td>
              </tr>)}</tbody>
            </table>
          </div>}
          <Pagination page={page + 1} setPage={(next) => setPage(next - 1)} hasNext={rows.value.length > pageSize} />
        </section>}
    </>}
  </main>
}

function InvestigationDetail({ path, scope, role, close, openMarketplace }: { path: string; scope: string; role: Role; close: () => void; openMarketplace: (runId: string) => void }) {
  const [observation, setObservation] = useState<string>()
  const [revision, setRevision] = useState(0)
  const [notice, setNotice] = useState("")
  const [action, setAction] = useState<Action>()
  const result = useLoad<Detail>(observation ? `${path}?runId=${observation}` : path, revision)

  function refresh(message = "") {
    setNotice(message)
    setRevision(revision + 1)
  }

  return <section className="investigation-detail" aria-label="Discrepancy investigation">
    <div className="financial-filters">
      <Button onClick={close}>Back to cases</Button>
      <Button onClick={() => { setObservation(undefined); refresh() }}>Refresh investigation</Button>
    </div>
    {notice && <p className="session-message" role="status">{notice}</p>}
    {!result ? <p role="status">Loading evidence…</p> : "error" in result ? <p role="alert">{result.error}</p> : (() => {
      const detail = result.value
      const { evidence, investigation } = detail
      const current = detail.runId === investigation.latestRunId
      const active = current && investigation.status !== "Resolved"
      const canDecide = active && role === "Reviewer"
      const focusInvoice = evidence.invoiceId
      const marketplace = detail.observationVersion.startsWith("marketplace-")
      const focusPayment = marketplace ? null : evidence.transactionId
      return <>
        <section className="panel investigation-panel">
          <h2>{label(investigation.kind)}</h2>
          <p><StatusBadge tone={investigation.status === "Resolved" ? "positive" : investigation.status === "EvidenceRequested" ? "attention" : "neutral"}>{label(investigation.status)}</StatusBadge> · Cutoff {formatDate(detail.cutoff)} · {detail.observationVersion}</p>
          {marketplace ? <Button onClick={() => openMarketplace(detail.runId)}>Open settlement calculation</Button>
            : <p className="field-note">Run <CopyIdentifier value={detail.runId} />. The cutoff filters sources. Opening balances reflect allocations at capture time.</p>}
          {!current && <p role="status">Historical observation. Open the current investigation to record a decision.</p>}
          <dl className="investigation-metrics">
            <div><dt>Expected</dt><dd>{money(evidence.expectedMinor)}</dd></div>
            <div><dt>Observed actual</dt><dd>{money(evidence.actualMinor)}</dd></div>
            <div><dt>{marketplace ? "Signed impact" : "Difference (actual minus expected)"}</dt><dd><SignedAmount minor={evidence.differenceMinor} fallback="Unknown" /></dd></div>
          </dl>
          {focusInvoice && !focusPayment && <p className="field-note">Due status at cutoff · {evidence.overdue === null ? "Due date unknown"
            : evidence.overdue ? "Overdue" : "Due date has not passed"}</p>}
          <EvidenceList title="Confirmed evidence" items={evidence.confirmedEvidence} />
          <EvidenceList title="Possible causes" items={evidence.possibleCauses} />
          <EvidenceList title="Missing evidence" items={evidence.missingEvidence} />
          {evidence.rejectedImport && <p className="field-note">
            Rejected upload, row {evidence.rejectedImport.row}, claimed {formatTry(evidence.rejectedImport.claimedMinor)}.
            SHA-256 {evidence.rejectedImport.uploadSha256}
          </p>}
          <div className="financial-filters">
            {active && investigation.status === "Open" && (role === "Reviewer" || role === "FinanceAnalyst")
              && <Button onClick={() => setAction({ action: "RequestEvidence" })}>Request evidence</Button>}
            {canDecide && <Button onClick={() => setAction({ action: "Resolve" })}>Resolve investigation</Button>}
            {current && role === "Reviewer" && investigation.status === "Resolved"
              && <Button onClick={() => setAction({ action: "Reopen" })}>Reopen investigation</Button>}
          </div>
        </section>
        <section className="panel investigation-panel">
          <h3>Source records</h3>
          <div className="table-scroll" tabIndex={0}><table className="financial-table">
            <thead><tr><th scope="col">Source</th><th scope="col">Identity and date</th><th scope="col">Evidence</th><th scope="col" className="money">At run capture</th><th scope="col" className="money">Current balance</th></tr></thead>
            <tbody>
              {detail.payments.map((payment) => <tr key={payment.id}>
                <th scope="row">{payment.externalKey}<small>Bank transaction</small></th>
                <td>{formatDate(payment.bookingDate)}<small>{payment.reference ?? "Reference absent"} · {payment.counterpartyKey ?? "Counterparty absent"}</small></td>
                <td><Original scope={scope} source={payment} /></td><td className="money">{formatTry(payment.availableMinor)}</td>
                <td className="money">{money(detail.current.payments.find((item) => item.id === payment.id)?.availableMinor ?? null)}</td>
              </tr>)}
              {detail.invoices.map((invoice) => <tr key={invoice.id}>
                <th scope="row">{invoice.reference}<small>Invoice</small></th>
                <td>{invoice.issuerKey}<small>Issued {formatDate(invoice.issueDate)} · Due {invoice.dueDate ? formatDate(invoice.dueDate) : "unknown"}</small></td>
                <td><Original scope={scope} source={invoice} /></td><td className="money">{formatTry(invoice.outstandingMinor)}</td>
                <td className="money">{money(detail.current.invoices.find((item) => item.id === invoice.id)?.outstandingMinor ?? null)}</td>
              </tr>)}
            </tbody>
          </table></div>
        </section>
        {evidence.candidates.length > 0 && <section className="panel investigation-panel">
          <h3>Alternative candidates</h3>
          <p className="field-note">Showing {evidence.candidates.length} of {evidence.candidateCount}. Scores are evidence rankings.</p>
          <div className="table-scroll" tabIndex={0}><table className="financial-table">
            <thead><tr><th scope="col">Invoice and strategy</th><th scope="col" className="money">Proposed</th><th scope="col" className="money">Invoice remaining</th>
              <th scope="col" className="money">Payment remaining</th><th scope="col">Review</th></tr></thead>
            <tbody>{evidence.candidates.map((candidate) => {
              const invoice = detail.invoices.find((item) => item.id === candidate.invoiceId)
              const reviewed = detail.reviewedCandidateIds.includes(candidate.invoiceId)
              return <tr key={candidate.invoiceId}>
                <th scope="row">{invoice?.reference ?? <CopyIdentifier value={candidate.invoiceId} />}<small>{invoice?.issuerKey}</small>
                  <span>{label(candidate.strategy)} · {candidate.score}</span>
                  <details className="recon-evidence"><summary>Candidate evidence</summary>
                    <p>{candidate.rationale}</p><p>{candidate.reviewReason}</p>
                    <EvidenceList title="Supports" items={candidate.supportingEvidence} />
                    <EvidenceList title="Contradictions" items={candidate.contradictions} />
                    <EvidenceList title="Missing evidence" items={candidate.missingEvidence} />
                  </details></th>
                <td className="money">{formatTry(candidate.proposedMinor)}</td>
                <td className="money">{formatTry(candidate.invoiceRemainingMinor)}</td>
                <td className="money">{formatTry(candidate.paymentRemainingMinor)}</td>
                <td>{reviewed ? "Decision recorded" : canDecide && <div className="investigation-actions">
                  <Button disabled={candidate.proposedMinor === "0"}
                    onClick={() => setAction({ action: "ConfirmCandidate", candidateInvoiceId: candidate.invoiceId })}>Confirm candidate</Button>
                  <Button onClick={() => setAction({ action: "RejectCandidate", candidateInvoiceId: candidate.invoiceId })}>Reject candidate</Button>
                </div>}</td>
              </tr>
            })}</tbody>
          </table></div>
        </section>}
        {evidence.subsetSearch && <section className="panel investigation-panel">
          <h3>Combined payment proposals</h3>
          <p className="field-note">Bounded subset-sum · {label(evidence.subsetSearch.status)}</p>
          <p>{evidence.subsetSearch.explanation}</p>
          {evidence.subsetSearch.combinations.length > 0 && <div className="proposal-grid">{evidence.subsetSearch.combinations.map((combination, index) => {
            const description = combination.lines.map((line) =>
              detail.invoices.find((invoice) => invoice.id === line.invoiceId)?.reference ?? line.invoiceId)
            return <details key={combination.lines.map((line) => line.invoiceId).join("/")} className="recon-evidence" open={index === 0}>
              <summary>Combination {index + 1} · {formatTry(combination.totalMinor)} proposed</summary>
              <p>Issuer {combination.issuerKey} · {formatTry(combination.paymentRemainingMinor)} bank balance after proposed allocation</p>
              <ul className="decision-list">{combination.lines.map((line, position) =>
                <li key={line.invoiceId}>{description[position]} · {formatTry(line.proposedMinor)}</li>)}</ul>
              <EvidenceList title="Supports" items={combination.supportingEvidence} />
              <EvidenceList title="Contradictions" items={combination.contradictions} />
              <EvidenceList title="Missing evidence" items={combination.missingEvidence} />
              {canDecide && evidence.transactionId && <Button onClick={() => setAction({
                action: "Allocate",
                postings: combination.lines.map((line) => ({
                  transactionId: evidence.transactionId!, invoiceId: line.invoiceId, amountMinor: line.proposedMinor,
                })),
                postingLabels: description,
              })}>Review combination allocation</Button>}
            </details>
          })}</div>}
        </section>}
        {canDecide && investigation.kind !== "AllocationReview" && (focusInvoice || focusPayment) && <AllocationEditor key={`${detail.runId}/${revision}`} path={path}
          invoiceId={focusInvoice} paymentId={focusPayment} choose={setAction} />}
        <InvestigationHistory path={path} revision={revision} canDecide={canDecide} choose={setAction} showObservation={setObservation} />
        {action && <DecisionDialog action={action} detail={detail} path={path} close={() => setAction(undefined)}
          committed={() => { setAction(undefined); refresh("Decision recorded. Balances and history have been refreshed.") }} />}
      </>
    })()}
  </section>
}

function Original({ scope, source }: { scope: string; source: Source }) {
  return <><a href={`/api/v1${scope}/imports/${source.importBatchId}/original`}>Download original</a>
    <small>{source.source} · {source.sourceLocation}</small></>
}

function AllocationEditor({ path, invoiceId, paymentId, choose }: {
  path: string; invoiceId: string | null; paymentId: string | null; choose: (action: Action) => void
}) {
  const [anchor, setAnchor] = useState<"payment" | "invoice">(paymentId ? "payment" : "invoice")
  const [search, setSearch] = useState("")
  const [page, setPage] = useState(0)
  const [lines, setLines] = useState<{ key: string; opposite: string; description: string; amount: string }[]>([])
  const opposite = anchor === "payment" ? "invoice" : "payment"
  const query = new URLSearchParams({ type: opposite, search, offset: String(page * pageSize), limit: String(pageSize + 1) })
  const result = useLoad<Sources>(`${path}/sources?${query}`)
  const options = result && "value" in result ? (opposite === "invoice" ? result.value.invoices.map((value) => ({
    id: value.id, description: `${value.reference} · ${value.issuerKey} · ${formatTry(value.outstandingMinor)}`,
  })) : result.value.payments.map((value) => ({
    id: value.id, description: `${value.externalKey} · ${value.reference ?? "No reference"} · ${formatTry(value.availableMinor)}`,
  }))) : []
  const [issue, setIssue] = useState("")

  function submit(event: FormEvent) {
    event.preventDefault()
    const postings: Posting[] = []
    for (const line of lines) {
      const match = /^(\d{1,17})(?:\.(\d{1,2}))?$/.exec(line.amount.trim())
      const minor = match ? BigInt(match[1] + (match[2] ?? "").padEnd(2, "0")) : 0n
      if (!line.opposite || minor <= 0n || minor > 9223372036854775807n) {
        setIssue("Select a source and enter a positive TRY amount with up to two decimal places.")
        return
      }
      postings.push({ transactionId: anchor === "payment" ? paymentId! : line.opposite,
        invoiceId: anchor === "invoice" ? invoiceId! : line.opposite, amountMinor: minor.toString() })
    }
    if (new Set(lines.map((line) => line.opposite)).size !== lines.length) {
      setIssue("Use one row per source record.")
      return
    }
    setIssue("")
    choose({ action: "Allocate", postings, postingLabels: lines.map((line) => line.description.split(" · ").slice(0, 2).join(" · ")) })
  }

  return <form className="panel import-form" onSubmit={submit}>
    <h3>Manual allocation</h3>
    {invoiceId && paymentId && <label>Allocate against <select value={anchor} onChange={(event) => {
      setAnchor(event.target.value === "invoice" ? "invoice" : "payment"); setLines([]); setPage(0); setSearch("")
    }}><option value="payment">Bank transaction</option><option value="invoice">Invoice</option></select></label>}
    <label>Find {opposite === "invoice" ? "invoices" : "bank transactions"} <input value={search} maxLength={128}
      onChange={(event) => { setSearch(event.target.value); setPage(0) }} /></label>
    {!result && <p role="status">Loading sources…</p>}
    {result && "error" in result && <p role="alert">{result.error}</p>}
    {result && "value" in result && options.length === 0 && <p role="status">No sources on this page.</p>}
    <Pagination page={page + 1} setPage={(next) => setPage(next - 1)} hasNext={options.length > pageSize} />
    {lines.map((line, index) => <fieldset key={line.key} className="allocation-line">
      <legend>Allocation {index + 1}</legend>
      <label>{opposite === "invoice" ? "Invoice" : "Bank transaction"} <select required value={line.opposite}
        onChange={(event) => setLines(lines.map((item) => item.key === line.key ? { ...item, opposite: event.target.value,
          description: options.find((candidate) => candidate.id === event.target.value)?.description ?? "" } : item))}>
        <option value="">Select a source</option>
        {line.opposite && !options.slice(0, pageSize).some((value) => value.id === line.opposite)
          && <option value={line.opposite}>{line.description}</option>}
        {options.slice(0, pageSize).map((value) => <option key={value.id} value={value.id}>{value.description}</option>)}
      </select></label>
      <label>Amount (TRY) <input required inputMode="decimal" value={line.amount} maxLength={21}
        onChange={(event) => setLines(lines.map((item) => item.key === line.key ? { ...item, amount: event.target.value } : item))} /></label>
      <Button type="button" onClick={() => setLines(lines.filter((item) => item.key !== line.key))}>Remove row</Button>
    </fieldset>)}
    {issue && <p role="alert">{issue}</p>}
    <div className="investigation-actions">
      <Button type="button" disabled={lines.length >= 20}
        onClick={() => setLines([...lines, { key: crypto.randomUUID(), opposite: "", description: "", amount: "" }])}>Add allocation row</Button>
      <Button type="submit" disabled={lines.length === 0}>Review allocation</Button>
    </div>
  </form>
}

function InvestigationHistory({ path, revision, canDecide, choose, showObservation }: {
  path: string; revision: number; canDecide: boolean; choose: (action: Action) => void; showObservation: (runId: string) => void
}) {
  const [decisionPage, setDecisionPage] = useState(0)
  const [allocationPage, setAllocationPage] = useState(0)
  const [observationPage, setObservationPage] = useState(0)
  const query = (page: number) => `offset=${page * pageSize}&limit=${pageSize + 1}`
  const decisions = useLoad<Decision[]>(`${path}/decisions?${query(decisionPage)}`, revision)
  const allocations = useLoad<Allocation[]>(`${path}/allocations?${query(allocationPage)}`, revision)
  const observations = useLoad<Observation[]>(`${path}/observations?${query(observationPage)}`, revision)
  const [reversalAmount, setReversalAmount] = useState<Record<string, string>>({})

  return <>
    <section className="panel investigation-panel">
      <h3>Decision history</h3>
      {!decisions ? <p role="status">Loading decisions…</p> : "error" in decisions ? <p role="alert">{decisions.error}</p>
        : decisions.value.length === 0 ? <p>No decisions recorded.</p> : <ol className="decision-list">
          {decisions.value.slice(0, pageSize).map((item) => <li key={item.id}>
            <strong>{label(item.action)}</strong> · {formatTimestamp(item.decidedAt)}
            <p>{item.reason}</p><p className="field-note">Actor <CopyIdentifier value={item.actorId} /> · Run <CopyIdentifier value={item.runId} />
              {item.beforeStatus !== item.afterStatus && ` · ${label(item.beforeStatus)} → ${label(item.afterStatus)}`}</p>
            {item.details.candidateInvoiceId && <p className="field-note">Candidate invoice <CopyIdentifier value={item.details.candidateInvoiceId} /></p>}
            {[...item.details.postings, ...(item.details.reversal ? [item.details.reversal] : [])].map((entry) => <p key={entry.allocationId}>
              {formatTry(entry.amountMinor)} · Invoice remaining {formatTry(entry.invoiceAfter)} · Payment remaining {formatTry(entry.paymentAfter)}
            </p>)}
          </li>)}
        </ol>}
      <Pagination page={decisionPage + 1} setPage={(next) => setDecisionPage(next - 1)} hasNext={!!(decisions && "value" in decisions && decisions.value.length > pageSize)} />
    </section>
    <section className="panel investigation-panel">
      <h3>Allocation ledger</h3>
      {!allocations ? <p role="status">Loading allocations…</p> : "error" in allocations ? <p role="alert">{allocations.error}</p>
        : allocations.value.length === 0 ? <p>No allocations for these source records in this account.</p> : <ul className="decision-list">
          {allocations.value.slice(0, pageSize).map((item) => <li key={item.id}>
            <p>{formatTry(item.amountMinor)} allocated · {formatTry(item.reversedMinor)} reversed</p>
            <p className="field-note">Allocation <CopyIdentifier value={item.id} /> · Run <CopyIdentifier value={item.runId} /></p>
            {canDecide && item.reversibleMinor !== "0" && <form className="financial-filters" onSubmit={(event) => {
              event.preventDefault()
              choose({ action: "Reverse", allocationId: item.id, amountMinor: reversalAmount[item.id] ?? item.reversibleMinor })
            }}>
              <label>Reversal amount (kuruş) <input required inputMode="numeric" pattern="[0-9]{1,19}" maxLength={19}
                value={reversalAmount[item.id] ?? item.reversibleMinor}
                onChange={(event) => setReversalAmount({ ...reversalAmount, [item.id]: event.target.value })} /></label>
              <Button type="submit">Review reversal</Button>
            </form>}
          </li>)}
        </ul>}
      <Pagination page={allocationPage + 1} setPage={(next) => setAllocationPage(next - 1)} hasNext={!!(allocations && "value" in allocations && allocations.value.length > pageSize)} />
    </section>
    <section className="panel investigation-panel">
      <h3>Run observations</h3>
      {!observations ? <p role="status">Loading observations…</p> : "error" in observations ? <p role="alert">{observations.error}</p>
        : <ul className="decision-list">{observations.value.slice(0, pageSize).map((item) => <li key={item.runId}>
          <Button className="investigation-link" onClick={() => showObservation(item.runId)}>{formatTimestamp(item.observedAt)}</Button>
          <span className="field-note"> · <CopyIdentifier value={item.runId} /></span>
        </li>)}</ul>}
      <Pagination page={observationPage + 1} setPage={(next) => setObservationPage(next - 1)} hasNext={!!(observations && "value" in observations && observations.value.length > pageSize)} />
    </section>
  </>
}

function DecisionDialog({ action, detail, path, close, committed }: {
  action: Action; detail: Detail; path: string; close: () => void; committed: () => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [requestId] = useState(() => crypto.randomUUID())
  const [reason, setReason] = useState("")
  const [busy, setBusy] = useState(false)
  const [submitted, setSubmitted] = useState(false)
  const [error, setError] = useState("")
  const candidate = detail.evidence.candidates.find((item) => item.invoiceId === action.candidateInvoiceId)
  useLayoutEffect(() => {
    const element = dialog.current
    if (!element) return
    const trigger = document.activeElement
    element.showModal()
    return () => {
      if (element.open) element.close()
      if (trigger instanceof HTMLElement && trigger.isConnected) trigger.focus()
    }
  }, [])

  async function decide(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    setSubmitted(true)
    setError("")
    try {
      const { token } = await api<{ token: string }>("/auth/csrf")
      const { action: operation, candidateInvoiceId, postings, allocationId, amountMinor } = action
      await api<Decision>(`${path}/decisions`, {
        method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
        body: JSON.stringify({ action: operation, candidateInvoiceId, postings, allocationId, amountMinor, requestId, reason, runId: detail.runId, caseVersion: detail.investigation.version,
          financialRevision: detail.financialRevision }),
      })
      committed()
    } catch (failure) {
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  return <dialog ref={dialog} className="panel review-dialog" aria-labelledby="decision-title" onCancel={(event) => {
    event.preventDefault()
    if (!busy) close()
  }}>
    <form className="import-form" onSubmit={(event) => void decide(event)}>
      <h2 id="decision-title">{label(action.action)}</h2>
      {action.action === "Reverse" && <p>Restore {formatTry(action.amountMinor!)} to the source balances. This creates a reversal record for the allocation.</p>}
      {action.action === "ConfirmCandidate" && candidate && <p>Post a candidate allocation of {formatTry(candidate.proposedMinor)}.</p>}
      {action.postings && <ul className="decision-list">{action.postings.map((item, index) => <li key={`${item.transactionId}/${item.invoiceId}`}>
        {action.postingLabels?.[index]} · {formatTry(item.amountMinor)}
      </li>)}</ul>}
      <label htmlFor="decision-reason">Reason</label>
      <textarea id="decision-reason" required maxLength={1000} rows={4} value={reason} readOnly={submitted}
        onChange={(event) => setReason(event.target.value)} />
      {error && <p role="alert">{error}</p>}
      <div className="investigation-actions">
        <Button type="button" disabled={busy} onClick={close}>Cancel</Button>
        <Button type="submit" disabled={busy || !reason.trim()}>{busy ? "Recording…" : submitted ? "Retry decision" : "Record decision"}</Button>
      </div>
    </form>
  </dialog>
}
