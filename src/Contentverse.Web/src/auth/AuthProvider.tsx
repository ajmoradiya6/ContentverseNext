import { useEffect, useMemo, useState } from 'react'
import type { ReactNode } from 'react'
import { UserManager, WebStorageStateStore } from 'oidc-client-ts'
import type { User } from 'oidc-client-ts'
import type { RuntimeConfig } from '../types'
import { AuthContext } from './auth-context'
import type { AuthContextValue } from './auth-context'

interface PendingCallback {
  url: string
  promise: Promise<User>
}

let pendingCallback: PendingCallback | undefined
let pendingSignoutCallback: { url: string; promise: Promise<unknown> } | undefined
const explicitLogoutKey = 'contentverse.auth.explicit-logout.v1'

export function AuthProvider({ config, children }: { config: RuntimeConfig; children: ReactNode }) {
  const [user, setUser] = useState<User | null>(null)
  const [loading, setLoading] = useState(config.oidc.enabled)
  const [error, setError] = useState<string>()
  const [signedOut, setSignedOut] = useState(
    window.sessionStorage.getItem(explicitLogoutKey) === 'true',
  )
  const manager = useMemo(() => {
    if (!config.oidc.enabled) return null
    return new UserManager({
      authority: config.oidc.authority,
      client_id: config.oidc.clientId,
      redirect_uri: config.oidc.redirectUri,
      post_logout_redirect_uri: config.oidc.postLogoutRedirectUri,
      response_type: 'code',
      scope: config.oidc.scope,
      userStore: new WebStorageStateStore({ store: window.sessionStorage }),
      automaticSilentRenew: true,
      monitorSession: true,
    })
  }, [config])

  useEffect(() => {
    if (!manager) {
      setLoading(false)
      return
    }

    let active = true
    const load = async () => {
      const callbackPath = new URL(config.oidc.redirectUri).pathname
      const isCallback = window.location.pathname === callbackPath
      const callbackUrl = window.location.href
      const explicitLogout = window.sessionStorage.getItem(explicitLogoutKey) === 'true'
      const isSignoutCallback = !isCallback
        && explicitLogout
        && new URLSearchParams(window.location.search).has('state')
      try {
        if (isSignoutCallback) {
          await resolveSignoutCallback(manager, callbackUrl)
          if (!active) return
          setUser(null)
          setSignedOut(true)
          window.history.replaceState({}, document.title, '/')
          clearSignoutCallback(callbackUrl)
          await redirectToLoginAfterLogout(manager)
          return
        }
        const resolved = isCallback
          ? await resolveSigninCallback(manager, callbackUrl)
          : await manager.getUser()
        if (!active) return
        if (!isCallback && explicitLogout) {
          await manager.removeUser()
          if (!active) return
          setUser(null)
          setSignedOut(true)
          await redirectToLoginAfterLogout(manager)
          return
        }
        setError(undefined)
        if (resolved && !resolved.expired) {
          window.sessionStorage.removeItem(explicitLogoutKey)
          setSignedOut(false)
        }
        setUser(resolved && !resolved.expired ? resolved : null)
        if (isCallback) {
          window.history.replaceState({}, document.title, resolveReturnUrl(resolved?.state))
          clearSigninCallback(callbackUrl)
        }
      } catch (cause) {
        if (!active) return
        if (isSignoutCallback) {
          console.error('OIDC logout callback failed.', cause)
          setUser(null)
          setSignedOut(true)
          window.history.replaceState({}, document.title, '/')
          clearSignoutCallback(callbackUrl)
          return
        }
        console.error('OIDC authentication callback failed.', cause)
        setUser(null)
        setError('Sign-in could not be completed. Please try again.')
        if (isCallback) {
          window.history.replaceState({}, document.title, '/sign-in')
          clearSigninCallback(callbackUrl)
        }
      } finally {
        if (active) setLoading(false)
      }
    }
    const onLoaded = (loadedUser: User) => {
      window.sessionStorage.removeItem(explicitLogoutKey)
      setSignedOut(false)
      setUser(loadedUser)
    }
    const onUnloaded = () => setUser(null)
    manager.events.addUserLoaded(onLoaded)
    manager.events.addUserUnloaded(onUnloaded)
    void load()
    return () => {
      active = false
      manager.events.removeUserLoaded(onLoaded)
      manager.events.removeUserUnloaded(onUnloaded)
    }
  }, [config.oidc.redirectUri, manager])

  const value = useMemo<AuthContextValue>(() => ({
    enabled: config.oidc.enabled,
    loading,
    user,
    accessToken: user?.access_token,
    error,
    signedOut,
    signIn: async (returnUrl?: string) => {
      window.sessionStorage.removeItem(explicitLogoutKey)
      setSignedOut(false)
      setError(undefined)
      await manager?.signinRedirect({ state: { returnUrl: sanitizeInternalPath(returnUrl) } })
    },
    signOut: async () => {
      window.sessionStorage.setItem(explicitLogoutKey, 'true')
      setSignedOut(true)
      try {
        await manager?.signoutRedirect()
      } catch (cause) {
        window.sessionStorage.removeItem(explicitLogoutKey)
        setSignedOut(false)
        throw cause
      }
    },
  }), [config.oidc.enabled, error, loading, manager, signedOut, user])

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

function resolveSigninCallback(manager: UserManager, callbackUrl: string): Promise<User> {
  if (!pendingCallback || pendingCallback.url !== callbackUrl) {
    pendingCallback = {
      url: callbackUrl,
      promise: manager.signinRedirectCallback(),
    }
  }
  return pendingCallback.promise
}

function clearSigninCallback(callbackUrl: string) {
  if (pendingCallback?.url === callbackUrl) pendingCallback = undefined
}

function resolveSignoutCallback(manager: UserManager, callbackUrl: string): Promise<unknown> {
  if (!pendingSignoutCallback || pendingSignoutCallback.url !== callbackUrl) {
    pendingSignoutCallback = {
      url: callbackUrl,
      promise: manager.signoutRedirectCallback(),
    }
  }
  return pendingSignoutCallback.promise
}

function clearSignoutCallback(callbackUrl: string) {
  if (pendingSignoutCallback?.url === callbackUrl) pendingSignoutCallback = undefined
}

async function redirectToLoginAfterLogout(manager: UserManager) {
  window.sessionStorage.removeItem(explicitLogoutKey)
  try {
    await manager.signinRedirect({
      prompt: 'login',
      state: { returnUrl: '/documents' },
    })
  } catch (cause) {
    window.sessionStorage.setItem(explicitLogoutKey, 'true')
    throw cause
  }
}

function resolveReturnUrl(state: unknown): string {
  if (!state || typeof state !== 'object' || !('returnUrl' in state)) return '/documents'
  const returnUrl = (state as { returnUrl?: unknown }).returnUrl
  return sanitizeInternalPath(typeof returnUrl === 'string' ? returnUrl : undefined)
}

function sanitizeInternalPath(value?: string): string {
  if (
    !value
    || !value.startsWith('/')
    || value.startsWith('//')
    || value.startsWith('/auth/callback')
    || value === '/sign-in'
  ) {
    return '/documents'
  }
  return value
}
