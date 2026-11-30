export type Role = "Administrator" | "FinanceAnalyst" | "Reviewer" | "Auditor"

export interface Membership {
  id: string
  name: string
  slug: string
  role: Role
}

export interface CurrentUser {
  id: string
  email: string
}

export class ApiError extends Error {
  constructor(readonly status: number, readonly details: unknown = null) {
    super(`Request failed with status ${status}`)
  }
}

export async function api<T>(path: string, request?: RequestInit): Promise<T> {
  const response = await fetch(`/api/v1${path}`, request)
  if (!response.ok) {
    const details: unknown = await response.json().catch(() => null)
    throw new ApiError(response.status, details)
  }
  return (response.status === 204 ? undefined : await response.json()) as T
}

export async function postSession<T = void>(path: "/auth/login" | "/auth/logout" | `/auth/mfa/${string}`, body?: object) {
  const { token } = await api<{ token: string }>("/auth/csrf")
  return api<T>(path, {
    method: "POST",
    headers: { "X-CSRF-TOKEN": token, ...(body && { "Content-Type": "application/json" }) },
    body: body && JSON.stringify(body),
  })
}

export const roleLabels: Record<Role, string> = {
  Administrator: "Administrator",
  FinanceAnalyst: "Finance Analyst",
  Reviewer: "Reviewer",
  Auditor: "Auditor",
}
