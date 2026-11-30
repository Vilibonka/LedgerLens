import { formatDate, formatTimestamp } from "./financialDate"
import { useEffect, useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { CopyIdentifier, PageHeader, StatusBadge } from "./WorkspaceUi"
import { formatTry } from "./financialMoney"
import { ApiError, api } from "./sessionApi"

interface Account { id: string; displayName: string; source: string; externalKey: string }
interface Run {
  id: string
  bankAccountId: string
  cutoff: string
  completedAt: string
  status: string
  allocations: number
  unresolved: number
  algorithmVersion: string
  financialRevision: string
  resultFingerprint: string
}
interface CommonInput { id: string; importBatchId: string; source: string; sourceLocation: string }
interface BankInput extends CommonInput {
  externalKey: string
  bookingDate: string
  reference: string | null
  counterpartyKey: string | null
  amountMinor: string
}
interface InvoiceInput extends CommonInput { reference: string; issuerKey: string; buyerKey: string | null; issueDate: string }
interface PaymentDecision {
  transactionId: string
  invoiceId: string | null
  status: "Matched" | "Partial" | "Unmatched" | "Unresolved" | "Excluded"
  reason: string
  candidateCount: number
  candidateIds: string[]
  availableBefore: string
  allocatedMinor: string
  availableAfter: string
  invoiceBefore: string | null
  invoiceAfter: string | null
}
interface InvoiceBalance { invoiceId: string; outstandingBefore: string; allocatedMinor: string; outstandingAfter: string }
interface Details {
  run: Run
  snapshot: { transactions: BankInput[]; invoices: InvoiceInput[] }
  outcome: { transactions: PaymentDecision[]; invoices: InvoiceBalance[] }
}
interface StartRequest { requestId: string; bankAccountId: string; cutoff: string }

const reasons: Record<string, string> = {
  ExactReference: "Unique exact reference and consistent evidence",
  Outgoing: "Outgoing transaction",
  AlreadyAllocated: "Payment was already allocated",
  MissingReference: "Payment reference is missing",
  NoInvoice: "No invoice has this exact reference",
  InvoiceAfterPayment: "Invoice was issued after the payment",
  AmbiguousReference: "Several invoices share this exact reference",
  UnsupportedInvoiceContext: "The invoice lacks supported issuer or buyer evidence",
  CounterpartyConflict: "The counterparty differs from the invoice buyer",
  SuspectedRepeat: "Distinct transactions share repeat-payment evidence",
  InvoiceAlreadyPaid: "The invoice has no outstanding balance",
  ExcessPayment: "Payment exceeds the invoice balance",
  PreviousAllocation: "Remaining funds from a previously allocated payment require review",
  ImportConflict: "A rejected source upload conflicts with the accepted record",
}

const paymentStatus = {
  Matched: ["Fully matched", "positive"],
  Partial: ["Partially matched", "attention"],
  Unmatched: ["Unmatched", "neutral"],
  Unresolved: ["Unresolved", "attention"],
  Excluded: ["Excluded", "neutral"],
} as const

const rowsPerPage = 25
const accountPage = 100

function message(error: unknown) {
  if (error instanceof ApiError) {
    switch (error.status) {
      case 400: return "Select an account and a valid business cutoff."
      case 401: return "Sign in again to continue."
      case 403: return "Your current role cannot perform this operation."
      case 404: return "The organization, account, or run is unavailable."
      case 409: {
        const details = error.details
        if (details && typeof details === "object" && "title" in details && typeof details.title === "string")
          return details.title
        return "Financial state changed. Retry using the same inputs."
      }
      case 422: return "The scope exceeds 2,000 invoices or payments. Choose a narrower cutoff or account."
      case 429: return "Reconciliation is busy. Try again shortly."
    }
  }
  return "Reconciliation is unavailable. Try again."
}

export default function ReconciliationWorkspace({ organizationId, canStart, initialRunId, openInvestigation }: {
  organizationId: string; canStart: boolean; initialRunId?: string; openInvestigation: (caseId: string) => void
}) {
  const scope = `/organizations/${organizationId}`
  const endpoint = scope + "/reconciliation/runs"
  const [accounts, setAccounts] = useState<Account[] | null>(null)
  const [accountDirectoryEnded, setAccountDirectoryEnded] = useState(false)
  const [runs, setRuns] = useState<Run[] | null>(null)
  const [historyPage, setHistoryPage] = useState(0)
  const [historyRevision, setHistoryRevision] = useState(0)
  const [selected, setSelected] = useState<string | null>(initialRunId ?? null)
  const [details, setDetails] = useState<Details | null>(null)
  const [resultPage, setResultPage] = useState(0)
  const [view, setView] = useState<"payments" | "invoices">("payments")
  const [busy, setBusy] = useState(false)
  const [pending, setPending] = useState<StartRequest | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [replay, setReplay] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    void api<Account[]>(`${scope}/bank-accounts?limit=${accountPage}`, { signal: controller.signal }).then((rows) => {
      if (!controller.signal.aborted) {
        setAccounts(rows)
        setAccountDirectoryEnded(rows.length < accountPage)
      }
    }).catch((failure: unknown) => { if (!controller.signal.aborted) setError(message(failure)) })
    return () => controller.abort()
  }, [scope])

  useEffect(() => {
    const controller = new AbortController()
    void api<Run[]>(`${endpoint}?offset=${historyPage * rowsPerPage}&limit=${rowsPerPage + 1}`, { signal: controller.signal })
      .then((rows) => { if (!controller.signal.aborted) setRuns(rows) })
      .catch((failure: unknown) => { if (!controller.signal.aborted) setError(message(failure)) })
    return () => controller.abort()
  }, [endpoint, historyPage, historyRevision])

  useEffect(() => {
    if (!selected) return
    const controller = new AbortController()
    void api<Details>(`${endpoint}/${selected}`, { signal: controller.signal })
      .then((run) => { if (!controller.signal.aborted) setDetails(run) })
      .catch((failure: unknown) => { if (!controller.signal.aborted) setError(message(failure)) })
    return () => controller.abort()
  }, [endpoint, selected])

  async function loadAccounts() {
    if (!accounts || accountDirectoryEnded || busy) return
    setBusy(true)
    try {
      const rest = await api<Account[]>(`${scope}/bank-accounts?limit=${accountPage}&offset=${accounts.length}`)
      setAccounts([...accounts, ...rest])
      setAccountDirectoryEnded(rest.length < accountPage)
    } catch (failure) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  function inspect(id: string) {
    if (id === selected) return
    setDetails(null)
    setSelected(id)
    setView("payments")
    setResultPage(0)
    setReplay(null)
  }

  async function start(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    const bankAccountId = String(form.get("account") ?? "")
    const cutoff = String(form.get("cutoff") ?? "")
    const request = pending?.bankAccountId === bankAccountId && pending.cutoff === cutoff
      ? pending : { requestId: crypto.randomUUID(), bankAccountId, cutoff }
    setPending(request)
    setError(null)
    setBusy(true)
    try {
      const { token } = await api<{ token: string }>("/auth/csrf")
      const run = await api<Run>(endpoint, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
        body: JSON.stringify(request),
      })
      setPending(null)
      setRuns(null)
      setHistoryPage(0)
      setHistoryRevision((value) => value + 1)
      inspect(run.id)
    } catch (failure) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  async function reproduce() {
    if (!details || busy) return
    setBusy(true)
    setReplay(null)
    setError(null)
    try {
      const result = await api<{ matchesStored: boolean }>(`${endpoint}/${details.run.id}/reproduce`)
      setReplay(result.matchesStored ? "Reproduced the saved result." : "The reproduced result differs from the saved result.")
    } catch (failure) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  const invoiceById = new Map(details?.snapshot.invoices.map((value) => [value.id, value]))
  const paymentById = new Map(details?.snapshot.transactions.map((value) => [value.id, value]))
  const position = resultPage * rowsPerPage
  const quantity = details ? (view === "payments" ? details.outcome.transactions : details.outcome.invoices).length : 0
  const original = (batch: string) => `/api/v1${scope}/imports/${batch}/original`

  return (
    <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace reconciliation">
      <PageHeader title="Reconciliation" />
      <p className="intro">Apply eligible bank payments using exact invoice references.</p>
      {canStart && <form className="status-panel import-form" onSubmit={(event) => void start(event)}>
        <label htmlFor="recon-account">Bank account</label>
        <select id="recon-account" name="account" required defaultValue="" disabled={busy}>
          <option value="" disabled>{accounts ? "Select an account" : "Loading accounts…"}</option>
          {accounts?.map((account) => (
            <option value={account.id} key={account.id}>{account.displayName} · {account.source}/{account.externalKey}</option>
          ))}
        </select>
        {accounts && !accountDirectoryEnded && <Button type="button" disabled={busy} onClick={() => void loadAccounts()}>Load more accounts</Button>}
        <label htmlFor="recon-cutoff">Business cutoff</label>
        <input id="recon-cutoff" name="cutoff" type="date" required disabled={busy} />
        <p className="field-note">Includes invoices and transactions through this date. Excess or uncertain payments stay open.</p>
        <Button type="submit" disabled={busy || !accounts?.length}>{busy ? "Working…" : "Start run"}</Button>
        {accounts?.length === 0 && <p className="field-note">This organization has no registered bank accounts.</p>}
      </form>}
      {error && <p className="import-alert error-text" role="alert">{error}</p>}
      <section className="status-panel" aria-labelledby="run-history">
        <div className="panel-heading"><h2 id="run-history">Run history</h2></div>
        {runs === null && <p className="preview-note" role="status">Loading runs…</p>}
        {runs?.length === 0 && <p className="preview-note">No reconciliation runs saved.</p>}
        {!!runs?.length && <div className="table-scroll" tabIndex={0}>
          <table className="financial-table">
            <thead><tr><th scope="col">Completed</th><th scope="col">Bank account</th><th scope="col">Cutoff</th><th scope="col">Status</th><th scope="col">Allocated</th><th scope="col">Unresolved</th><th scope="col">Details</th></tr></thead>
            <tbody>{runs.slice(0, rowsPerPage).map((run) => (
              <tr key={run.id}>
                <th scope="row">{formatTimestamp(run.completedAt)}</th>
                <td>{accounts?.find((value) => value.id === run.bankAccountId)?.displayName ?? <CopyIdentifier value={run.bankAccountId} />}</td>
                <td>{formatDate(run.cutoff)}</td><td><StatusBadge tone={run.status === "Completed" ? "positive" : "neutral"}>{run.status}</StatusBadge></td><td>{run.allocations}</td><td>{run.unresolved}</td>
                <td><Button onClick={() => inspect(run.id)}>Inspect run</Button></td>
              </tr>
            ))}</tbody>
          </table>
        </div>}
        {!!runs?.length && <div className="table-pager">
          <Button disabled={historyPage === 0} onClick={() => { setRuns(null); setHistoryPage(historyPage - 1) }}>Previous runs</Button>
          <Button disabled={runs.length <= rowsPerPage} onClick={() => { setRuns(null); setHistoryPage(historyPage + 1) }}>Next runs</Button>
        </div>}
      </section>
      {selected && !details && !error && <p className="intro" role="status">Loading run details…</p>}
      {details && <section className="status-panel" aria-labelledby="run-details">
        <div className="panel-heading">
          <div><h2 id="run-details">Run details</h2><p className="field-note">{details.run.algorithmVersion} · revision {details.run.financialRevision} · cutoff {formatDate(details.run.cutoff)}</p></div>
          <Button onClick={() => void reproduce()} disabled={busy}>Verify saved result</Button>
        </div>
        <p className="preview-note">The cutoff filters source dates. Starting balances reflect allocations at capture time.</p>
        <p className="preview-note">Run ID <CopyIdentifier value={details.run.id} /></p>
        <p className="preview-note digest">SHA-256 {details.run.resultFingerprint}</p>
        {replay && <p className="preview-note" role="status">{replay}</p>}
        <div className="table-pager" aria-label="Result view">
          <Button aria-pressed={view === "payments"} onClick={() => { setView("payments"); setResultPage(0) }}>Payments</Button>
          <Button aria-pressed={view === "invoices"} onClick={() => { setView("invoices"); setResultPage(0) }}>Invoice balances</Button>
        </div>
        {view === "payments" && <details className="recon-evidence payment-status-guide">
          <summary>What the payment statuses mean</summary>
          <ul>
            <li><strong>Fully matched</strong> · The payment closed the invoice balance.</li>
            <li><strong>Partially matched</strong> · The payment was applied and the invoice still has a balance.</li>
            <li><strong>Unmatched</strong> · The payment has no usable exact reference.</li>
            <li><strong>Unresolved</strong> · Evidence or remaining capacity requires review before allocation.</li>
          </ul>
        </details>}
        {canStart && details.run.allocations > 0 &&
          <OpenAllocationReview key={details.run.id} endpoint={`${endpoint}/${details.run.id}/automatic-allocations`} open={openInvestigation} />}
        {quantity === 0 && <p className="preview-note">No records in this snapshot.</p>}
        {quantity > 0 && <div className="table-scroll" tabIndex={0}>
          {view === "payments"
            ? <table className="financial-table">
                <thead><tr><th scope="col">Payment</th><th scope="col">Invoice</th><th scope="col">Decision</th><th scope="col" className="money">Allocated</th><th scope="col" className="money">Payment remaining</th><th scope="col">Calculation evidence</th></tr></thead>
                <tbody>{details.outcome.transactions.slice(position, position + rowsPerPage).map((decision) => {
                  const payment = paymentById.get(decision.transactionId)
                  const invoice = decision.invoiceId ? invoiceById.get(decision.invoiceId) : undefined
                  return (
                    <tr key={decision.transactionId}>
                      <th scope="row">{payment?.externalKey}<small>{payment && formatDate(payment.bookingDate)}</small></th>
                      <td>{invoice?.reference ?? "—"}</td>
                      <td><StatusBadge tone={paymentStatus[decision.status][1]}>{paymentStatus[decision.status][0]}</StatusBadge><small>{reasons[decision.reason] ?? decision.reason}</small></td>
                      <td className="money">{formatTry(decision.allocatedMinor)}</td>
                      <td className="money">{formatTry(decision.availableAfter)}</td>
                      <td><details className="recon-evidence"><summary>Evidence</summary>
                        {payment && <>
                          <p>Booked {formatTry(payment.amountMinor)} · available {formatTry(decision.availableBefore)}</p>
                          <p>Bank reference {payment.reference || "—"} · counterparty {payment.counterpartyKey || "—"}</p>
                          <p>Source {payment.source} {payment.sourceLocation} · <a href={original(payment.importBatchId)}>Original bank file</a></p>
                        </>}
                        {decision.invoiceBefore !== null && decision.invoiceAfter !== null &&
                          <p>Invoice {formatTry(decision.invoiceBefore)} → {formatTry(decision.invoiceAfter)}</p>}
                        {decision.candidateCount > 0 && <p>{decision.candidateCount} date-eligible candidate{decision.candidateCount === 1 ? "" : "s"}</p>}
                        <ul>{decision.candidateIds.map((id) => {
                          const candidate = invoiceById.get(id)
                          return candidate && <li key={id}>{candidate.reference} · {candidate.issuerKey} · {candidate.buyerKey ?? "—"} · {formatDate(candidate.issueDate)} · <a href={original(candidate.importBatchId)}>Original invoice</a></li>
                        })}</ul>
                        {decision.candidateCount > decision.candidateIds.length && <p>Showing the first {decision.candidateIds.length} candidates.</p>}
                      </details></td>
                    </tr>
                  )
                })}</tbody>
              </table>
            : <table className="financial-table">
                <thead><tr><th scope="col">Invoice</th><th scope="col">Issuer</th><th scope="col" className="money">Starting balance</th><th scope="col" className="money">Allocated</th><th scope="col" className="money">Outstanding</th><th scope="col">Source</th></tr></thead>
                <tbody>{details.outcome.invoices.slice(position, position + rowsPerPage).map((balance) => {
                  const invoice = invoiceById.get(balance.invoiceId)
                  return <tr key={balance.invoiceId}>
                    <th scope="row">{invoice?.reference}</th><td>{invoice?.issuerKey}</td>
                    <td className="money">{formatTry(balance.outstandingBefore)}</td><td className="money">{formatTry(balance.allocatedMinor)}</td>
                    <td className="money">{formatTry(balance.outstandingAfter)}</td>
                    <td>{invoice && <a href={original(invoice.importBatchId)}>Original invoice</a>}</td>
                  </tr>
                })}</tbody>
              </table>}
        </div>}
        {quantity > 0 && <div className="table-pager">
          <Button disabled={resultPage === 0} onClick={() => setResultPage(resultPage - 1)}>Previous results</Button>
          <span>Page {resultPage + 1}</span>
          <Button disabled={position + rowsPerPage >= quantity} onClick={() => setResultPage(resultPage + 1)}>Next results</Button>
        </div>}
      </section>}
    </main>
  )
}

interface AutomaticAllocation { id: string; invoiceNumber: string; issuerKey: string; externalKey: string; amountMinor: string }

function OpenAllocationReview({ endpoint, open }: { endpoint: string; open: (id: string) => void }) {
  const [allocations, setAllocations] = useState<AutomaticAllocation[]>()
  const [selected, setSelected] = useState("")
  const [reason, setReason] = useState("")
  const [offset, setOffset] = useState(0)
  const [pending, setPending] = useState<{ allocation: string; reason: string; requestId: string }>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")

  async function load(position: number) {
    setBusy(true)
    setError("")
    try {
      setAllocations(await api<AutomaticAllocation[]>(`${endpoint}?offset=${position}&limit=26`))
      setOffset(position)
      setSelected("")
      setPending(undefined)
    } catch (failure) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  async function request(event: FormEvent) {
    event.preventDefault()
    if (!selected || !reason.trim() || busy) return
    const intent = pending ?? { allocation: selected, reason: reason.trim(), requestId: crypto.randomUUID() }
    setPending(intent)
    setBusy(true)
    setError("")
    try {
      const { token } = await api<{ token: string }>("/auth/csrf")
      const response = await api<{ caseId: string }>(`${endpoint}/${intent.allocation}/review`, {
        method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
        body: JSON.stringify({ requestId: intent.requestId, reason: intent.reason }),
      })
      open(response.caseId)
    } catch (failure) {
      setError(message(failure))
    } finally {
      setBusy(false)
    }
  }

  return <details className="allocation-review" onToggle={(event) => {
    if (event.currentTarget.open && !allocations && !busy && !error) void load(0)
  }}>
    <summary>Request review of an automatic allocation</summary>
    {!allocations && busy && <p role="status">Loading automatic allocations…</p>}
    {error && <p role="alert">{error}</p>}
    {!allocations && error && <Button disabled={busy} onClick={() => void load(0)}>Retry loading allocations</Button>}
    {allocations && <form className="import-form" onSubmit={(event) => void request(event)}>
      <label>Automatic allocation <select required value={selected} disabled={busy} onChange={(event) => {
        setSelected(event.target.value); setPending(undefined)
      }}>
        <option value="">Select a posting</option>
        {allocations.slice(0, 25).map((value) => <option key={value.id} value={value.id}>
          {value.externalKey} · {value.invoiceNumber} · {value.issuerKey} · {formatTry(value.amountMinor)}
        </option>)}
      </select></label>
      <div className="investigation-actions">
        <Button type="button" disabled={offset === 0 || busy} onClick={() => void load(offset - 25)}>Previous allocations</Button>
        <Button type="button" disabled={allocations.length <= 25 || busy} onClick={() => void load(offset + 25)}>Next allocations</Button>
      </div>
      <label>Review reason <input required maxLength={1000} value={reason} disabled={busy}
        onChange={(event) => { setReason(event.target.value); setPending(undefined) }} /></label>
      <Button type="submit" disabled={!selected || !reason.trim() || busy}>Open allocation review</Button>
    </form>}
  </details>
}
