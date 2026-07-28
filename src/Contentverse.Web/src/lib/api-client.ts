import type { RuntimeConfig, WorkspaceSelection } from '../types'

export class ApiError extends Error {
  readonly status: number
  readonly code?: string

  constructor(
    message: string,
    status: number,
    code?: string,
  ) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.code = code
  }
}

interface ErrorPayload {
  error?: string
  message?: string
}

export class ApiClient {
  private readonly config: RuntimeConfig
  private readonly getWorkspace: () => WorkspaceSelection | null
  private readonly getAccessToken: () => string | undefined

  constructor(
    config: RuntimeConfig,
    getWorkspace: () => WorkspaceSelection | null,
    getAccessToken: () => string | undefined,
  ) {
    this.config = config
    this.getWorkspace = getWorkspace
    this.getAccessToken = getAccessToken
  }

  async get<T>(path: string, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { signal })
  }

  async post<T>(path: string, body: BodyInit, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { method: 'POST', body, signal })
  }

  async postJson<T>(path: string, value: unknown, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, {
      method: 'POST',
      body: JSON.stringify(value),
      headers: { 'Content-Type': 'application/json' },
      signal,
    })
  }

  async putJson<T>(path: string, value: unknown, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, {
      method: 'PUT',
      body: JSON.stringify(value),
      headers: { 'Content-Type': 'application/json' },
      signal,
    })
  }

  async delete<T>(path: string, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { method: 'DELETE', signal })
  }

  async download(path: string): Promise<Blob> {
    const headers = new Headers()
    const workspace = this.getWorkspace()
    const accessToken = this.getAccessToken()
    if (workspace) {
      headers.set('X-Contentverse-Tenant-Id', workspace.tenantId)
      headers.set('X-Contentverse-Tenant-Name', workspace.tenantName || workspace.tenantId)
    }
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)
    const response = await fetch(`${this.config.apiBaseUrl}${path}`, { headers })
    if (!response.ok) throw new ApiError(`Download failed with status ${response.status}.`, response.status)
    return response.blob()
  }

  async request<T>(path: string, init: RequestInit = {}): Promise<T> {
    const headers = new Headers(init.headers)
    const workspace = this.getWorkspace()
    const accessToken = this.getAccessToken()

    if (workspace) {
      headers.set('X-Contentverse-Tenant-Id', workspace.tenantId)
      headers.set('X-Contentverse-Tenant-Name', workspace.tenantName || workspace.tenantId)
    }
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)

    const response = await fetch(`${this.config.apiBaseUrl}${path}`, {
      ...init,
      headers,
    })

    if (!response.ok) {
      let payload: ErrorPayload | undefined
      try {
        payload = (await response.json()) as ErrorPayload
      } catch {
        payload = undefined
      }
      throw new ApiError(
        payload?.message || payload?.error || `Request failed with status ${response.status}.`,
        response.status,
        payload?.error,
      )
    }

    if (response.status === 204) return undefined as T
    return (await response.json()) as T
  }
}
