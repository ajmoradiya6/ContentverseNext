import type { RuntimeConfig } from '../types'

const fallbackConfig: RuntimeConfig = {
  apiBaseUrl: '',
  oidc: {
    enabled: false,
    authority: '',
    clientId: '',
    scope: 'openid profile email',
    redirectUri: `${window.location.origin}/auth/callback`,
    postLogoutRedirectUri: window.location.origin,
  },
}

export async function loadRuntimeConfig(): Promise<RuntimeConfig> {
  try {
    const response = await fetch('/app-config.json', { cache: 'no-store' })
    if (!response.ok) return fallbackConfig
    const value = (await response.json()) as Partial<RuntimeConfig>
    return {
      ...fallbackConfig,
      ...value,
      oidc: { ...fallbackConfig.oidc, ...value.oidc },
    }
  } catch {
    return fallbackConfig
  }
}
