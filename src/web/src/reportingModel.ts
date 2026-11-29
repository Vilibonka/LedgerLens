export type ReportKind = "invoices" | "outstandingInvoices" | "unallocatedBank" | "openDiscrepancies" | "settlements" | "runs" | "imports"

export const reportKinds: ReportKind[] = ["invoices", "outstandingInvoices", "unallocatedBank", "openDiscrepancies", "settlements", "runs", "imports"]

interface Definition {
  title: string
  date: string
  description: string
  status?: string[]
  bank?: true
  money?: readonly [string, string, string]
  counts?: readonly [string, string]
  secondary?: string
  extraDate?: string
}

export const definitions: Record<ReportKind, Definition> = {
  invoices: { title: "Invoice reconciliation", date: "Issue date", description: "Current invoice balances for the selected issue dates.",
    status: ["Open", "Partial", "Paid"], money: ["Payable", "Net allocated", "Outstanding"], secondary: "Issuer", extraDate: "Due date" },
  outstandingInvoices: { title: "Outstanding invoices", date: "Issue date", description: "Invoices with a positive balance after allocations and reversals.",
    status: ["Open", "Partial"], money: ["Payable", "Net allocated", "Outstanding"], secondary: "Issuer", extraDate: "Due date" },
  unallocatedBank: { title: "Unallocated bank funds", date: "Booking date", description: "Eligible credits with funds available across invoice and settlement reconciliation.",
    bank: true, status: ["Unallocated", "Partial"], money: ["Received", "Net reconciled", "Available"], secondary: "Bank reference" },
  openDiscrepancies: { title: "Open discrepancies", date: "First opened (UTC)", description: "Latest evidence for each unresolved case. Related cases may describe the same amount.",
    bank: true, status: ["Open", "EvidenceRequested"], money: ["Expected", "Observed", "Signed difference"] },
  settlements: { title: "Marketplace settlement differences", date: "Settlement date", description: "Reported source payouts and the latest saved live comparison for each settlement.",
    bank: true, status: ["NotCalculated", "Unresolved", "Balanced", "Underpaid", "Overpaid"], money: ["Reported", "Expected", "Signed difference"], secondary: "Marketplace / merchant" },
  runs: { title: "Reconciliation activity", date: "Completed (UTC)", description: "Persisted runs, including historical captures. Counts describe run output; refer to balances for current postings.",
    bank: true, counts: ["Run allocations", "Run findings"], extraDate: "Business cutoff" },
  imports: { title: "Import validation", date: "Recorded (UTC)", description: "Confirmed batches with retained validation statistics. Reused files and rejected previews do not add a batch.",
    status: ["Confirmed", "StatisticsUnavailable"], counts: ["Inserted rows", "Duplicate rows"], secondary: "Parser version" },
}

export const discrepancyTypes = [
  "MissingPayment", "Underpayment", "Overpayment", "SuspectedDuplicatePayment", "UnmatchedBankTransaction",
  "AmbiguousMatch", "ConflictingEvidence", "UnexplainedDifference", "AllocationReview",
  "MissingSettlement", "MissingOrIncorrectRule", "GrossMismatch", "IncorrectCommission", "IncorrectProcessingFee",
  "IncorrectTransactionFee", "RefundMismatch", "UnexpectedDeduction", "UnexplainedResidual", "UnderpaidSettlement",
  "OverpaidSettlement", "SettlementUnresolved", "SettlementBankEvidence",
]

export interface Filters {
  from?: string
  to?: string
  bankAccountId?: string
  marketplace?: string
  status?: string
  discrepancyType?: string
  sort?: string
}

interface BankAccount { id: string; displayName: string }

export function queryString(filters: Filters) {
  const params = new URLSearchParams()
  for (const [name, value] of Object.entries(filters)) if (value) params.set(name, value)
  return params
}

export type Accounts = BankAccount[]
export const label = (value: string) => value.replace(/([a-z0-9])([A-Z])/g, "$1 $2")
