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

  absoluteUrl(path: string): string {
    return new URL(`${this.config.apiBaseUrl}${path}`, window.location.origin).toString()
  }

  async get<T>(path: string, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { signal })
  }

  async post<T>(path: string, body: BodyInit, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { method: 'POST', body, signal })
  }

  async put<T>(path: string, body: BodyInit, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { method: 'PUT', body, signal })
  }

  async putWithHeaders<T>(path: string, body: BodyInit, headers: Record<string, string>, signal?: AbortSignal): Promise<T> {
    return this.request<T>(path, { method: 'PUT', body, headers, signal })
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

  async download(path: string, signal?: AbortSignal): Promise<Blob> {
    return (await this.downloadResponse(path, signal)).blob()
  }

  async downloadThumbnail(path: string, signal?: AbortSignal): Promise<Blob | null> {
    const response = await this.downloadResponse(path, signal, 'low')
    return response.status === 202 ? null : response.blob()
  }

  private async downloadResponse(path: string, signal?: AbortSignal, priority?: RequestPriority): Promise<Response> {
    const headers = new Headers()
    const workspace = this.getWorkspace()
    const accessToken = this.getAccessToken()
    if (workspace) {
      headers.set('X-Contentverse-Tenant-Id', workspace.tenantId)
      headers.set('X-Contentverse-Tenant-Name', workspace.tenantName || workspace.tenantId)
    }
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)
    const response = await fetch(`${this.config.apiBaseUrl}${path}`, { headers, signal, priority })
    if (!response.ok) throw new ApiError(`Download failed with status ${response.status}.`, response.status)
    return response
  }

  async stream(
    path: string,
    onEvent: (event: string, data: string) => void,
    signal?: AbortSignal,
  ): Promise<void> {
    const headers = new Headers({ Accept: 'text/event-stream' })
    const workspace = this.getWorkspace()
    const accessToken = this.getAccessToken()
    if (workspace) {
      headers.set('X-Contentverse-Tenant-Id', workspace.tenantId)
      headers.set('X-Contentverse-Tenant-Name', workspace.tenantName || workspace.tenantId)
    }
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)

    const response = await fetch(`${this.config.apiBaseUrl}${path}`, { headers, signal })
    if (!response.ok || !response.body) {
      throw new ApiError(`Live notification stream failed with status ${response.status}.`, response.status)
    }

    const reader = response.body.getReader()
    const decoder = new TextDecoder()
    let buffer = ''
    while (true) {
      const result = await reader.read()
      if (result.done) break
      buffer += decoder.decode(result.value, { stream: true }).replaceAll('\r\n', '\n')
      let boundary = buffer.indexOf('\n\n')
      while (boundary >= 0) {
        const block = buffer.slice(0, boundary)
        buffer = buffer.slice(boundary + 2)
        let event = 'message'
        const data: string[] = []
        block.split('\n').forEach(line => {
          if (line.startsWith('event:')) event = line.slice(6).trim()
          if (line.startsWith('data:')) data.push(line.slice(5).trimStart())
        })
        if (data.length) onEvent(event, data.join('\n'))
        boundary = buffer.indexOf('\n\n')
      }
    }
  }

  async postDownload(path: string, value: unknown, extraHeaders: Record<string, string> = {}, signal?: AbortSignal): Promise<Blob> {
    const headers = new Headers(extraHeaders)
    if (!(value instanceof FormData)) headers.set('Content-Type', 'application/json')
    const workspace = this.getWorkspace()
    const accessToken = this.getAccessToken()
    if (workspace) {
      headers.set('X-Contentverse-Tenant-Id', workspace.tenantId)
      headers.set('X-Contentverse-Tenant-Name', workspace.tenantName || workspace.tenantId)
    }
    if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)
    const response = await fetch(`${this.config.apiBaseUrl}${path}`, {
      method: 'POST',
      headers,
      body: value instanceof FormData ? value : JSON.stringify(value),
      signal,
    })
    if (!response.ok) {
      let payload: ErrorPayload | undefined
      try { payload = (await response.json()) as ErrorPayload } catch { payload = undefined }
      throw new ApiError(
        payload?.message || payload?.error || `Export failed with status ${response.status}.`,
        response.status,
        payload?.error,
      )
    }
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
