import { formatTimestamp } from "./financialDate"
import { useState, type FormEvent } from "react"
import { Button } from "@/components/ui/button"
import { PageHeader } from "./WorkspaceUi"
import { formatTry } from "./financialMoney"
import { ApiError, api } from "./sessionApi"

type Format = "ubl-tr-xml" | "bank-csv-v1" | "marketplace-csv-v1"

interface PreviewRow {
  row: number
  status: "Accepted" | "Rejected" | "DuplicateRecord" | "DuplicateFile" | "Conflict"
  reference: string | null
  amountMinor: string | null
  code: string | null
  message: string | null
}

interface Preview {
  previewId: string | null
  expiresAt: string | null
  canConfirm: boolean
  identicalFile: boolean
  sha256: string
  accepted: number
  rejected: number
  duplicates: number
  conflicts: number
  rows: PreviewRow[]
}

interface Receipt {
  batchId: string
  inserted: number
  duplicates: number
  identicalFile: boolean
}

const rowLabels: Record<PreviewRow["status"], string> = {
  Accepted: "Accepted",
  Rejected: "Rejected",
  DuplicateRecord: "Duplicate record",
  DuplicateFile: "Identical file",
  Conflict: "Conflict",
}

const pageSize = 25


async function verificationHeaders(): Promise<Record<string, string>> {
  const { token } = await api<{ token: string }>("/auth/csrf")
  return { "X-CSRF-TOKEN": token }
}

function errorMessage(error: unknown) {
  if (error instanceof ApiError) {
    switch (error.status) {
    case 400: return "Check the selected format, bank source and session verification."
    case 401: return "Sign in again to continue."
    case 403: return "Your role cannot import data in this organization."
    case 404: return "This import preview or organization is unavailable."
    case 409: return "The source data changed. Review the preview again."
    case 410: return "The preview expired. Upload the file again to continue."
    case 413: return "The file exceeds the 5 MiB limit."
    case 415: return "The selected file format is unsupported."
    case 429: return "The active import limit was reached. Try again shortly."
    }
  }
  return "The import is unavailable. Try again."
}

export default function ImportWorkspace({ organizationId, openHistory }: { organizationId: string; openHistory: () => void }) {
  const [format, setFormat] = useState<Format>("ubl-tr-xml")
  const [preview, setPreview] = useState<Preview | null>(null)
  const [receipt, setReceipt] = useState<Receipt | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [page, setPage] = useState(0)
  const path = `/organizations/${organizationId}/imports/previews`

  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const fields = new FormData(event.currentTarget)
    const file = fields.get("file")
    if (!(file instanceof File) || file.size === 0) {
      setError("Choose a nonempty file.")
      return
    }
    if (file.size > 5 * 1024 * 1024) {
      setError("The file exceeds the 5 MiB limit.")
      return
    }
    const search = new URLSearchParams({ format })
    if (format === "bank-csv-v1") search.set("source", String(fields.get("source") ?? "").trim())
    setError(null)
    setPreview(null)
    setReceipt(null)
    setBusy(true)
    try {
      const headers = await verificationHeaders()
      setPreview(await api<Preview>(`${path}?${search}`, {
        method: "POST",
        headers: { ...headers, "Content-Type": format === "ubl-tr-xml" ? "application/xml" : "text/csv" },
        body: file,
      }))
      setPage(0)
    } catch (failure) {
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  async function confirm() {
    if (busy || !preview?.previewId || !preview.canConfirm) return
    setBusy(true)
    setError(null)
    try {
      const headers = await verificationHeaders()
      setReceipt(await api<Receipt>(`${path}/${preview.previewId}/confirm`, { method: "POST", headers }))
      setPreview(null)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 409 && failure.details
        && typeof failure.details === "object" && "rows" in failure.details) {
        setPreview(failure.details as Preview)
        setPage(0)
      }
      setError(errorMessage(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <main id="workspace-content" tabIndex={-1} className="workspace finance-workspace">
      <PageHeader title="Data imports">Validate a source file before adding financial records.</PageHeader>
      <form className="status-panel import-form" onSubmit={(event) => void upload(event)}>
        <label htmlFor="import-format">File format</label>
        <select id="import-format" value={format} disabled={busy} onChange={(event) => {
          setFormat(event.target.value as Format)
          setPreview(null)
          setError(null)
        }}>
          <option value="ubl-tr-xml">UBL-TR invoice XML</option>
          <option value="bank-csv-v1">Bank statement CSV v1</option>
          <option value="marketplace-csv-v1">Synthetic marketplace CSV v1</option>
        </select>
        <p className="field-note">{format === "ubl-tr-xml"
          ? "One UBL 2.1 / TR1.2 TEMELFATURA SATIS invoice in TRY. Use up to 5 MiB."
          : format === "marketplace-csv-v1"
            ? "Synthetic Order, Settlement and Refund records in UTF-8. Use up to 10,000 rows and 5 MiB, TRY decimal commas and ISO dates."
            : "UTF-8, semicolon-delimited, up to 10,000 rows and 5 MiB. Use TRY, decimal commas and ISO or dd.MM.yyyy dates."}</p>
        {format === "bank-csv-v1" && <>
          <p className="field-note csv-header">AccountId;TransactionId;BookingDate;Amount;Currency;Reference;[CounterpartyId];[Description]</p>
          <label htmlFor="import-source">Registered bank source</label>
          <input id="import-source" name="source" required maxLength={64} disabled={busy} />
        </>}
        <label htmlFor="import-file">Source file</label>
        <input key={format} id="import-file" name="file" type="file" accept={format === "ubl-tr-xml" ? ".xml,application/xml,text/xml" : ".csv,text/csv"}
          required disabled={busy} />
        <Button type="submit" disabled={busy}>{busy && !preview ? "Validating…" : "Preview import"}</Button>
      </form>

      {error && <p className="import-alert error-text" role="alert">{error}</p>}
      {receipt && <section className="status-panel import-form" role="status">
        <h2>{receipt.identicalFile ? "Existing import reused" : "Import confirmed"}</h2>
        <p>{receipt.inserted} added · {receipt.duplicates} duplicates</p>
        <Button onClick={openHistory}>View import history</Button>
      </section>}
      {preview && (
        <section className="status-panel import-preview" aria-labelledby="preview-heading">
          <div className="panel-heading">
            <div>
              <h2 id="preview-heading">Import preview</h2>
              <p className="field-note" role="status">{preview.accepted} accepted · {preview.rejected} rejected · {preview.duplicates} duplicates · {preview.conflicts} conflicts</p>
              {preview.expiresAt && <p className="field-note">Expires {formatTimestamp(preview.expiresAt)}</p>}
            </div>
            <Button disabled={busy || !preview.canConfirm || !preview.previewId} onClick={() => void confirm()}>
              {busy ? "Confirming…" : "Confirm import"}
            </Button>
          </div>
          {preview.identicalFile && <p className="preview-note">This file already has an import batch.</p>}
          {!preview.canConfirm && <p className="preview-note error-text">Resolve the rejected rows or conflicts and upload the corrected file.</p>}
          <div className="table-scroll" tabIndex={0}>
            <table className="financial-table">
              <thead><tr><th scope="col">Row</th><th scope="col">Result</th><th scope="col">Reference</th><th scope="col" className="money">Amount</th><th scope="col">Validation</th></tr></thead>
              <tbody>{preview.rows.slice(page * pageSize, (page + 1) * pageSize).map((row) => (
                <tr key={row.row}>
                  <th scope="row">{row.row}</th><td>{rowLabels[row.status]}</td><td>{row.reference ?? "—"}</td>
                  <td className="money">{row.amountMinor ? formatTry(row.amountMinor) : "—"}</td><td>{row.message ?? "—"}</td>
                </tr>
              ))}</tbody>
            </table>
          </div>
          <div className="table-pager">
            <Button disabled={page === 0} onClick={() => setPage(page - 1)}>Previous</Button>
            <span>Page {page + 1}</span>
            <Button disabled={(page + 1) * pageSize >= preview.rows.length} onClick={() => setPage(page + 1)}>Next</Button>
          </div>
        </section>
      )}
    </main>
  )
}
