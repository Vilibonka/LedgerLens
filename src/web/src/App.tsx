import { useEffect, useState } from "react"
import { Button } from "@/components/ui/button"

type Probe = "healthy" | "unhealthy" | "unavailable"

interface WorkspaceHealth {
  api: Probe
  database: Probe
}

async function readProbe(path: string, signal: AbortSignal): Promise<Probe> {
  try {
    const response = await fetch(path, {
      signal: AbortSignal.any([signal, AbortSignal.timeout(7_000)]),
    })
    if (response.status !== 200 && response.status !== 503) return "unavailable"

    const result: unknown = await response.json()
    if (typeof result !== "object" || result === null || !("status" in result)) return "unavailable"

    if (response.ok && result.status === "Healthy") return "healthy"
    if (result.status === "Unhealthy" || result.status === "Degraded") return "unhealthy"
    return "unavailable"
  } catch {
    return "unavailable"
  }
}

function ServiceStatus({ title, description, status, label }: {
  title: string
  description: string
  status: Probe | undefined
  label: string
}) {
  return (
    <li className="service-row">
      <div>
        <h3>{title}</h3>
        <p>{description}</p>
      </div>
      <span className="service-status" data-state={status}>
        <span className="status-dot" aria-hidden="true" />
        {label}
      </span>
    </li>
  )
}

const apiLabels = { healthy: "Responsive", unhealthy: "Unhealthy", unavailable: "Unavailable" }
const databaseLabels = { healthy: "Connected", unhealthy: "Not ready", unavailable: "Unknown" }

export default function App() {
  const [health, setHealth] = useState<WorkspaceHealth | null>(null)
  const [refreshCount, setRefreshCount] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    const { signal } = controller
    void Promise.all([readProbe("/health/live", signal), readProbe("/health/ready", signal)])
      .then(([api, database]) => {
        if (!signal.aborted) setHealth({ api, database })
      })
    return () => controller.abort()
  }, [refreshCount])

  function refresh() {
    setHealth(null)
    setRefreshCount((count) => count + 1)
  }

  return (
    <>
      <header className="site-header">
        <div className="site-header-content">
          <div className="wordmark">
            <span className="brand-mark" aria-hidden="true">LL</span>
            LedgerLens
          </div>
          <span className="environment">Local workspace</span>
        </div>
      </header>

      <main className="workspace">
        <h1>Workspace status</h1>
        <p className="intro">
          Check that the LedgerLens API can respond and connect to PostgreSQL.
        </p>

        <section className="status-panel" aria-labelledby="services-heading">
          <div className="panel-heading">
            <h2 id="services-heading">Services</h2>
            <Button type="button" aria-disabled={!health} onClick={() => health && refresh()}>
              Refresh status
            </Button>
          </div>
          <ul className="service-list" aria-live="polite" aria-busy={!health}>
            <ServiceStatus
              title="API"
              description="Liveness"
              status={health?.api}
              label={health ? apiLabels[health.api] : "Checking"}
            />
            <ServiceStatus
              title="PostgreSQL"
              description="Readiness"
              status={health?.database}
              label={health ? databaseLabels[health.database] : "Checking"}
            />
          </ul>
        </section>
        <p className="milestone">Repository foundation · Financial workflows are planned for later milestones.</p>
      </main>
    </>
  )
}
