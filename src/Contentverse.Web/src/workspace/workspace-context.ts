import { createContext, useContext } from 'react'
import type { ApiClient } from '../lib/api-client'
import type { DeploymentMode, WorkspaceBootstrap, WorkspaceSelection } from '../types'

export interface WorkspaceContextValue {
  selection: WorkspaceSelection | null
  bootstrap?: WorkspaceBootstrap
  loading: boolean
  error: Error | null
  api: ApiClient
  deploymentMode: DeploymentMode
  setSelection: (selection: WorkspaceSelection) => void
  selectRoom: (roomId: string) => void
  clearSelection: () => void
  refresh: () => Promise<void>
}

export const WorkspaceContext = createContext<WorkspaceContextValue | null>(null)

export function useWorkspace(): WorkspaceContextValue {
  const value = useContext(WorkspaceContext)
  if (!value) throw new Error('useWorkspace must be used inside WorkspaceProvider.')
  return value
}
