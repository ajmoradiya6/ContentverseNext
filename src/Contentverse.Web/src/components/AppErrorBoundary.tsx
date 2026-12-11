import { Component } from 'react'
import type { ErrorInfo, ReactNode } from 'react'

const chunkReloadKey = 'contentverse.chunk-reload-at'
const chunkReloadWindowMs = 30_000

interface AppErrorBoundaryState {
  error?: Error
}

export class AppErrorBoundary extends Component<{ children: ReactNode }, AppErrorBoundaryState> {
  state: AppErrorBoundaryState = {}

  static getDerivedStateFromError(error: unknown): AppErrorBoundaryState {
    return { error: error instanceof Error ? error : new Error('An unexpected application error occurred.') }
  }

  componentDidCatch(error: unknown, info: ErrorInfo) {
    if (isStaleChunkError(error) && canReloadStaleChunk()) {
      window.sessionStorage.setItem(chunkReloadKey, String(Date.now()))
      window.location.reload()
      return
    }
    console.error('Contentverse UI error', error, info.componentStack)
  }

  render() {
    if (!this.state.error) return this.props.children
    return <main className="application-error" role="alert">
      <div className="application-error__card">
        <h1>Contentverse could not display this page</h1>
        <p>Your data was not changed. Reload the application to recover the workspace.</p>
        <button className="button button--primary" type="button" onClick={() => window.location.reload()}>
          Reload application
        </button>
        <details>
          <summary>Technical details</summary>
          <code>{this.state.error.message}</code>
        </details>
      </div>
    </main>
  }
}

export function markApplicationStable() {
  window.setTimeout(() => window.sessionStorage.removeItem(chunkReloadKey), 10_000)
}

function canReloadStaleChunk() {
  const lastReload = Number(window.sessionStorage.getItem(chunkReloadKey) || 0)
  return !Number.isFinite(lastReload) || Date.now() - lastReload > chunkReloadWindowMs
}

function isStaleChunkError(error: unknown) {
  const message = error instanceof Error ? `${error.name} ${error.message}` : String(error)
  return /ChunkLoadError|Loading chunk|Failed to fetch dynamically imported module|Importing a module script failed/i.test(message)
}
