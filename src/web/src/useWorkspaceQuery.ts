import { useEffect, useState } from "react"
import { ApiError, api } from "./sessionApi"

type Result<T> = { data: T; error?: never } | { data?: never; error: string }

export function useWorkspaceQuery<T>(path: string | undefined): { data?: T; error?: string; retry: () => void } {
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<{ path: string; attempt: number; result: Result<T> }>()
  useEffect(() => {
    if (!path) return
    const controller = new AbortController()
    void api<T>(path, { signal: controller.signal }).then(
      (data) => {
        if (!controller.signal.aborted) setState({ path, attempt, result: { data } })
      },
      (error: unknown) => {
        if (!controller.signal.aborted) setState({ path, attempt, result: { error: errorMessage(error) } })
      },
    )
    return () => controller.abort()
  }, [path, attempt])

  return {
    ...(state && state.path === path && state.attempt === attempt ? state.result : undefined),
    retry: () => setAttempt((current) => current + 1),
  }
}

export function errorMessage(error: unknown) {
  if (error instanceof ApiError) {
    if (error.status === 401) return "Your session expired. Sign in again."
    if (error.status === 403 || error.status === 404) return "This resource is unavailable in your organization."
    if (error.status === 429) return "Reporting is busy. Try again in a moment."
    const details = error.details
    if ((error.status === 400 || error.status === 422) && details && typeof details === "object" && "title" in details
      && typeof details.title === "string") return details.title
  }
  return "The request could not be completed. Try again."
}
