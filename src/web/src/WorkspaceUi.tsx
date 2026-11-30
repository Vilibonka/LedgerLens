import { useState, type ReactNode } from "react"
import { Button } from "@/components/ui/button"
import { formatTry } from "./financialMoney"

export function PageHeader({ title, children, actions }: { title: string; children?: ReactNode; actions?: ReactNode }) {
  return <header className="page-heading">
    <div><h1>{title}</h1>{children && <p className="intro">{children}</p>}</div>
    {actions && <div className="page-actions">{actions}</div>}
  </header>
}

export function StatusBadge({ children, tone = "neutral" }: { children: ReactNode; tone?: "neutral" | "positive" | "attention" }) {
  return <span className="status-badge" data-tone={tone}>{children}</span>
}

export function CopyIdentifier({ value }: { value: string }) {
  const [result, setResult] = useState<{ value: string; copied: boolean }>()
  if (!/^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(value)) return <code>{value}</code>
  const feedback = result?.value === value ? result : undefined

  async function copy() {
    try {
      await navigator.clipboard.writeText(value)
      setResult({ value, copied: true })
    } catch {
      setResult({ value, copied: false })
    }
  }

  return <span className="copy-identifier">
    <code title={value}>{value.slice(0, 8)}…{value.slice(-4)}</code>{" "}
    <button className="text-action" type="button" aria-label={`Copy ID ${value}`} onClick={() => void copy()}>Copy</button>
    {feedback?.copied && <small role="status">Copied</small>}
    {feedback && !feedback.copied && <input aria-label="Full identifier" readOnly value={value} onFocus={(event) => event.currentTarget.select()} />}
  </span>
}

export function SignedAmount({ minor, fallback = "Unavailable" }: { minor: string | null; fallback?: string }) {
  if (minor === null) return fallback
  const sign = BigInt(minor)
  return <span className="signed-amount" data-sign={sign < 0n ? "negative" : sign > 0n ? "positive" : "zero"}>
    {sign > 0n && "+"}{formatTry(minor)}
  </span>
}

export function TableScroll({ label, children }: { label: string; children: ReactNode }) {
  return <div className="table-scroll" role="region" aria-label={label} tabIndex={0}>{children}</div>
}

export function Pagination({ page, setPage, hasNext }: { page: number; setPage: (page: number) => void; hasNext: boolean }) {
  if (page === 1 && !hasNext) return null
  return <div className="table-pager" role="group" aria-label="Pagination">
    <Button disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
    <span aria-live="polite">Page {page}</span>
    <Button disabled={!hasNext} onClick={() => setPage(page + 1)}>Next</Button>
  </div>
}

export function LoadState({ title, error, retry }: { title: string; error?: string; retry: () => void }) {
  return error
    ? <div className="panel result-state"><p className="error-text" role="alert">{error}</p><Button onClick={retry}>Try again</Button></div>
    : <div className="panel result-state" role="status"><span className="loading-skeleton" aria-hidden="true" />{title}</div>
}
