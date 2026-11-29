import { useEffect, useRef, useState } from "react"
import { api } from "./sessionApi"
import { type Accounts } from "./reportingModel"
import { useWorkspaceQuery } from "./useWorkspaceQuery"

const size = 100

export function useReportingAccounts(scope?: string) {
  const path = scope ? `${scope}/bank-accounts?limit=${size}` : undefined
  const first = useWorkspaceQuery<Accounts>(path)
  const [additional, setAdditional] = useState<Accounts>([])
  const [lastPageSize, setLastPageSize] = useState(size)
  const [loading, setLoading] = useState(false)
  const [moreError, setMoreError] = useState(false)
  const request = useRef<AbortController | undefined>(undefined)
  useEffect(() => () => request.current?.abort(), [])

  async function loadMore() {
    if (!path || !first.data || loading) return
    const controller = new AbortController()
    request.current = controller
    setLoading(true)
    setMoreError(false)
    try {
      const offset = first.data.length + additional.length
      const results = await api<Accounts>(`${path}&offset=${offset}`, { signal: controller.signal })
      if (controller.signal.aborted) return
      setAdditional((previous) => [...previous, ...results])
      setLastPageSize(results.length)
    } catch {
      if (!controller.signal.aborted) setMoreError(true)
    } finally {
      if (!controller.signal.aborted) setLoading(false)
    }
  }

  return {
    data: [...new Map([...(first.data ?? []), ...additional].map((account) => [account.id, account])).values()],
    hasMore: first.data?.length === size && lastPageSize === size,
    loading, loadMore,
    error: Boolean(first.error || moreError),
    retry: first.error ? first.retry : loadMore,
  }
}
