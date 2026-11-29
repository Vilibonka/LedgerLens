import type { ReactNode } from "react"
import { Button } from "@/components/ui/button"

export function PageHeader({ title, children, actions }: { title: string; children?: ReactNode; actions?: ReactNode }) {
  return <header className="page-heading">
    <div><h1>{title}</h1>{children && <p className="intro">{children}</p>}</div>
    {actions && <div className="page-actions">{actions}</div>}
  </header>
}

export function StatusBadge({ children, tone = "neutral" }: { children: ReactNode; tone?: "neutral" | "positive" | "attention" }) {
  return <span className="status-badge" data-tone={tone}>{children}</span>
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
