import { useEffect, useMemo, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useAuth } from '../auth/auth-context'
import { ApiClient, ApiError } from '../lib/api-client'
import type { DeploymentMode, RuntimeConfig, WorkspaceBootstrap, WorkspaceSelection } from '../types'
import { WorkspaceContext } from './workspace-context'
import type { WorkspaceContextValue } from './workspace-context'

const legacyStorageKey = 'contentverse.workspace.v1'

function getStorageKey(deploymentMode: DeploymentMode | undefined): string {
  return `contentverse.workspace.${(deploymentMode || 'Unknown').toLowerCase()}.v1`
}

function readSelection(storageKey: string): WorkspaceSelection | null {
  try {
    const value = window.localStorage.getItem(storageKey)
    return value ? (JSON.parse(value) as WorkspaceSelection) : null
  } catch {
    return null
  }
}

function selectionFromUrl(fallback: WorkspaceSelection | null): WorkspaceSelection | null {
  const params = new URLSearchParams(window.location.search)
  const tenantId = params.get('tenantId') || fallback?.tenantId
  if (!tenantId) return fallback
  return {
    tenantId,
    tenantName: params.get('tenantName') || fallback?.tenantName || tenantId,
    roomId: params.get('roomId') || fallback?.roomId,
  }
}

export function WorkspaceProvider({ config, children }: { config: RuntimeConfig; children: ReactNode }) {
  const auth = useAuth()
  const storageKey = getStorageKey(config.deploymentMode)
  const [selection, setSelectionState] = useState<WorkspaceSelection | null>(() => {
    const scoped = readSelection(storageKey)
    if (scoped) return selectionFromUrl(scoped)
    const fallback = config.deploymentMode === 'OnPremises'
      ? readSelection(legacyStorageKey)
      : null
    return selectionFromUrl(fallback)
  })

  useEffect(() => {
    if (
      config.deploymentMode !== 'OnPremises'
      || selection
      || !auth.user
      || !config.oidc.tenantIdClaim
    ) return
    const claim = auth.user.profile[config.oidc.tenantIdClaim]
    if (typeof claim !== 'string' || !claim.trim()) return
    setSelectionState({ tenantId: claim, tenantName: claim })
  }, [auth.user, config.deploymentMode, config.oidc.tenantIdClaim, selection])

  useEffect(() => {
    if (selection) window.localStorage.setItem(storageKey, JSON.stringify(selection))
    else window.localStorage.removeItem(storageKey)
    window.localStorage.removeItem(legacyStorageKey)
  }, [selection, storageKey])

  const selectionRef = useRef(selection)
  const accessTokenRef = useRef(auth.accessToken)
  selectionRef.current = selection
  accessTokenRef.current = auth.accessToken

  const api = useMemo(() => new ApiClient(
    config,
    () => selectionRef.current,
    () => accessTokenRef.current,
  ), [config])

  const query = useQuery({
    queryKey: ['workspace-bootstrap', config.deploymentMode, selection?.tenantId],
    queryFn: ({ signal }) => api.get<WorkspaceBootstrap>('/api/workspace/bootstrap', signal),
    enabled: Boolean(selection?.tenantId && !auth.loading && (!auth.enabled || auth.user)),
    retry: false,
  })

  useEffect(() => {
    if (!selection || !query.data) return
    if (!query.data.rooms.length) {
      if (selection.roomId) setSelectionState(current => current ? { ...current, roomId: undefined } : current)
      return
    }
    const roomIsAvailable = selection.roomId === 'all'
      ? query.data.rooms.length > 1
      : query.data.rooms.some(room => room.roomId === selection.roomId)
    if (roomIsAvailable) return
    setSelectionState(current => current ? { ...current, roomId: query.data.rooms[0].roomId } : current)
  }, [query.data, selection])

  useEffect(() => {
    if (
      config.deploymentMode !== 'Saas'
      || !selection
      || !(query.error instanceof ApiError)
      || !['DeploymentModeMismatch', 'TenantNotFound'].includes(query.error.code || '')
    ) return
    setSelectionState(null)
  }, [config.deploymentMode, query.error, selection])

  const value = useMemo<WorkspaceContextValue>(() => ({
    selection,
    bootstrap: query.data,
    loading: query.isLoading,
    error: query.error,
    api,
    deploymentMode: config.deploymentMode || 'Unknown',
    setSelection: setSelectionState,
    selectRoom: roomId => setSelectionState(current => current ? { ...current, roomId } : current),
    clearSelection: () => setSelectionState(null),
    refresh: async () => { await query.refetch() },
  }), [api, config.deploymentMode, query, selection])

  return <WorkspaceContext.Provider value={value}>{children}</WorkspaceContext.Provider>
}
