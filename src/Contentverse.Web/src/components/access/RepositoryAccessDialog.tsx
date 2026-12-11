import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CircleAlert, FileText, FolderKey, GitBranch, LockKeyhole, Plus, RotateCcw, ShieldCheck, Trash2, UsersRound, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type {
  RepositoryAccessAssignmentRecord, RepositoryAccessResolution, RepositoryFolderOption, RepositoryPrincipalRecord, RepositoryRoleRecord,
} from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'

interface RepositoryAccessDialogProps {
  open: boolean
  roomId: string
  folderId?: string
  administrativeEntry?: boolean
  onClose: () => void
  onSaved?: () => void | Promise<void>
}

type DraftAssignment = Pick<RepositoryAccessAssignmentRecord, 'subjectType' | 'subjectId' | 'subjectName' | 'repositoryRoleId' | 'effect'>

export function RepositoryAccessDialog({ open, roomId, folderId, administrativeEntry = false, onClose, onSaved }: RepositoryAccessDialogProps) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [administrativeFolderId, setAdministrativeFolderId] = useState(folderId || '')
  const [editing, setEditing] = useState(false)
  const [assignments, setAssignments] = useState<DraftAssignment[]>([])
  const [principalId, setPrincipalId] = useState('')
  const [roleId, setRoleId] = useState('')
  const [validation, setValidation] = useState<string>()
  const [confirmReset, setConfirmReset] = useState(false)
  const targetFolderId = administrativeEntry ? administrativeFolderId || undefined : folderId
  const query = new URLSearchParams({ roomId })
  if (targetFolderId) query.set('folderId', targetFolderId)
  const administrativeFolders = useQuery({
    queryKey: ['repository-administrative-folders', roomId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(
      `/api/admin/repository-permissions/folders?roomId=${roomId}`, signal),
    enabled: open && administrativeEntry,
  })
  const access = useQuery({
    queryKey: ['repository-access', roomId, targetFolderId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryAccessResolution>(`/api/repository/access/?${query}`, signal),
    enabled: open,
  })
  const roles = useQuery({ queryKey: ['repository-roles'], queryFn: ({ signal }) => workspace.api.get<RepositoryRoleRecord[]>('/api/admin/repository-permissions/roles', signal), enabled: open })
  const principals = useQuery({ queryKey: ['repository-principals'], queryFn: ({ signal }) => workspace.api.get<RepositoryPrincipalRecord[]>('/api/admin/repository-permissions/principals', signal), enabled: open })
  const activeRoles = (roles.data || []).filter(value => value.isActive)
  const availablePrincipals = useMemo(() => (principals.data || []).filter(value => !assignments.some(assignment => assignment.subjectType === value.subjectType && assignment.subjectId === value.subjectId)), [assignments, principals.data])

  useEffect(() => {
    if (open && administrativeEntry) setAdministrativeFolderId(folderId || '')
  }, [administrativeEntry, folderId, open, roomId])

  useEffect(() => {
    if (!open || !access.data) return
    setAssignments(access.data.assignments.map(value => ({
      subjectType: value.subjectType, subjectId: value.subjectId, subjectName: value.subjectName,
      repositoryRoleId: value.repositoryRoleId, effect: value.effect,
    })))
    setEditing(access.data.accessMode === 'Restricted')
    setPrincipalId('')
    setRoleId(activeRoles.find(value => value.roleCode === 'viewer')?.repositoryRoleId || activeRoles[0]?.repositoryRoleId || '')
    setValidation(undefined)
    setConfirmReset(false)
  }, [access.data, open, targetFolderId])

  const save = useMutation({
    mutationFn: () => workspace.api.putJson<RepositoryAccessResolution>('/api/repository/access/', {
      roomId, folderId: targetFolderId, expectedVersion: access.data?.hasLocalOverride ? access.data.localVersion : 0,
      accessMode: 'Restricted',
      assignments: assignments.map(value => ({
        subjectType: value.subjectType, subjectId: value.subjectId,
        repositoryRoleId: value.effect === 'Allow' ? value.repositoryRoleId : undefined,
        effect: value.effect,
      })),
    }),
    onSuccess: async value => {
      queryClient.setQueryData(['repository-access', roomId, targetFolderId], value)
      await queryClient.invalidateQueries({ queryKey: ['repository-access'] })
      await onSaved?.()
      onClose()
    },
  })
  const reset = useMutation({
    mutationFn: () => {
      const resetQuery = new URLSearchParams({
        roomId, folderId: targetFolderId!, expectedVersion: String(access.data?.localVersion || 0),
      })
      return workspace.api.delete<RepositoryAccessResolution>(`/api/repository/access/?${resetQuery}`)
    },
    onSuccess: async value => {
      queryClient.setQueryData(['repository-access', roomId, targetFolderId], value)
      await queryClient.invalidateQueries({ queryKey: ['repository-access'] })
      await onSaved?.()
      onClose()
    },
  })

  const add = () => {
    const principal = availablePrincipals.find(value => `${value.subjectType}:${value.subjectId}` === principalId)
    if (!principal) { setValidation('Choose a group or user.'); return }
    if (!roleId) { setValidation('Choose an access level.'); return }
    setAssignments(values => [...values, {
      subjectType: principal.subjectType, subjectId: principal.subjectId, subjectName: principal.displayName,
      repositoryRoleId: roleId, effect: 'Allow',
    }])
    setPrincipalId('')
    setValidation(undefined)
  }
  const beginCustomization = () => {
    if (!access.data) return
    setAssignments(access.data.assignments.map(value => ({
      subjectType: value.subjectType, subjectId: value.subjectId, subjectName: value.subjectName,
      repositoryRoleId: value.repositoryRoleId, effect: value.effect,
    })))
    setEditing(true)
    setValidation(undefined)
  }
  const cancelCustomization = () => {
    if (!access.data) return
    setAssignments(access.data.assignments.map(value => ({
      subjectType: value.subjectType, subjectId: value.subjectId, subjectName: value.subjectName,
      repositoryRoleId: value.repositoryRoleId, effect: value.effect,
    })))
    setEditing(false)
    setValidation(undefined)
  }
  const allowedRoles = assignments
    .filter(value => value.effect === 'Allow' && value.repositoryRoleId)
    .map(value => activeRoles.find(role => role.repositoryRoleId === value.repositoryRoleId))
    .filter((value): value is RepositoryRoleRecord => Boolean(value))
  const hasBrowseGrant = allowedRoles.some(value => value.permissions.includes('repository.browse'))
  const hasAccessManagerGrant = allowedRoles.some(value => value.permissions.includes('repository.access.manage'))
  const safetyIssues = [
    !hasBrowseGrant ? 'Add an access level that includes Browse.' : undefined,
    !hasAccessManagerGrant ? 'Keep at least one Manager or custom role with Manage repository access.' : undefined,
  ].filter((value): value is string => Boolean(value))
  const submitAccess = () => {
    if (!assignments.length) { setValidation('Add at least one group or user before saving.'); return }
    if (safetyIssues.length) { setValidation(safetyIssues.join(' ')); return }
    setValidation(undefined)
    save.mutate()
  }
  const busy = save.isPending || reset.isPending
  const error = access.error?.message || administrativeFolders.error?.message || roles.error?.message || principals.error?.message || save.error?.message || reset.error?.message
  const isFolder = Boolean(targetFolderId)
  const isInherited = access.data?.accessMode === 'Inherit'
  const isNewRoomBoundary = !isFolder && !access.data?.hasLocalOverride

  return <Dialog.Root open={open} onOpenChange={next => { if (!next) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-access-dialog"><div className="dialog__title-row"><div><Dialog.Title>{administrativeEntry ? 'Manage room and folder access' : 'Manage access'}</Dialog.Title><Dialog.Description className="dialog__description">Choose who can browse and work in this location. Documents always inherit from their room or folder.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {access.isLoading || administrativeFolders.isLoading || roles.isLoading || principals.isLoading ? <div className="admin-loading">Loading access...</div> : access.data ? <>
      {administrativeEntry && <label className="field repository-access-location-picker"><span>Room or folder</span><select aria-label="Repository location" value={administrativeFolderId} onChange={event => { setAdministrativeFolderId(event.target.value); setValidation(undefined) }}><option value="">Room root</option>{(administrativeFolders.data || []).map(folder => <option key={folder.folderId} value={folder.folderId}>{folder.path}</option>)}</select><small>Select the room root or any child folder, including locations hidden from Documents.</small></label>}
      <div className="repository-access-location"><span>{isFolder ? <FolderKey size={18} /> : <LockKeyhole size={18} />}</span><div><small>{isFolder ? 'Folder' : 'Room root'}</small><strong>{access.data.resourceName}</strong></div><i className={`status ${isInherited ? 'status--neutral' : isNewRoomBoundary ? 'status--warning' : 'status--info'}`}>{isInherited ? `Inherited from ${access.data.sourceName}` : isNewRoomBoundary ? 'Setup required' : isFolder ? 'Unique access' : 'Room access'}</i></div>
      <div className="repository-access-impact"><FileText size={17} /><span><strong>{isFolder ? 'Documents in this folder use this access' : 'Documents saved directly in this room use this access'}</strong><small>{isFolder ? 'Child folders inherit it unless an administrator gives them unique access.' : 'Folders inherit it unless an administrator gives a folder unique access.'}</small></span></div>
      {!editing ? <>
        <div className="repository-access-inherited"><GitBranch size={20} /><div><strong>Access is inherited from {access.data.sourceName}</strong><p>Parent changes automatically apply to this folder. Nothing is maintained separately here.</p></div><button className="button button--primary" onClick={beginCustomization}>Customize access</button></div>
        <EffectiveAssignmentList assignments={access.data.assignments} sourceName={access.data.sourceName} />
      </> : <>
        {isInherited && <div className="repository-access-draft-note"><GitBranch size={16} /><span><strong>Creating unique access</strong><small>The inherited assignments below were copied as a starting point. Saving will create an independent boundary for this folder.</small></span><button className="button button--small" type="button" onClick={cancelCustomization}>Keep inherited access</button></div>}
        <div className="repository-access-add"><label className="field"><span>Group or user</span><select value={principalId} onChange={event => setPrincipalId(event.target.value)}><option value="">Choose a group or user</option>{availablePrincipals.filter(value => value.subjectType === 'Group').map(value => <option key={`Group:${value.subjectId}`} value={`Group:${value.subjectId}`}>Group · {value.displayName}</option>)}{availablePrincipals.filter(value => value.subjectType === 'User').map(value => <option key={`User:${value.subjectId}`} value={`User:${value.subjectId}`}>User · {value.displayName}</option>)}</select></label><label className="field"><span>Access level</span><select value={roleId} onChange={event => setRoleId(event.target.value)}>{activeRoles.map(value => <option key={value.repositoryRoleId} value={value.repositoryRoleId}>{value.displayName}</option>)}</select></label><button className="button" type="button" onClick={add}><Plus size={15} />Add</button></div>
        <div className="repository-access-list"><div className="repository-access-list__head"><span>Group or user</span><span>Access level</span><span /></div>{assignments.length ? assignments.map(assignment => <div key={`${assignment.subjectType}:${assignment.subjectId}`}><span><i className="repository-access-subject-icon">{assignment.subjectType === 'Group' ? <UsersRound size={15} /> : <ShieldCheck size={15} />}</i><span><strong>{assignment.subjectName}</strong><small>{assignment.subjectType === 'Group' ? 'Group assignment' : 'User exception'}</small></span></span><select aria-label={`Access level for ${assignment.subjectName}`} value={assignment.effect === 'NoAccess' ? 'NoAccess' : assignment.repositoryRoleId} onChange={event => setAssignments(values => values.map(value => value.subjectType === assignment.subjectType && value.subjectId === assignment.subjectId ? { ...value, effect: event.target.value === 'NoAccess' ? 'NoAccess' : 'Allow', repositoryRoleId: event.target.value === 'NoAccess' ? undefined : event.target.value } : value))}>{activeRoles.map(value => <option key={value.repositoryRoleId} value={value.repositoryRoleId}>{value.displayName}</option>)}{assignment.subjectType === 'User' && <option value="NoAccess">No access</option>}</select><button className="icon-button" type="button" aria-label={`Remove ${assignment.subjectName}`} onClick={() => setAssignments(values => values.filter(value => value.subjectType !== assignment.subjectType || value.subjectId !== assignment.subjectId))}><Trash2 size={15} /></button></div>) : <div className="admin-empty admin-empty--small"><strong>No assignments at this location</strong><span>Add at least one group before saving a restricted location.</span></div>}</div>
        <div className={`repository-access-safety ${safetyIssues.length ? 'is-warning' : 'is-safe'}`}>{safetyIssues.length ? <CircleAlert size={17} /> : <ShieldCheck size={17} />}<span><strong>{safetyIssues.length ? 'Access setup needs attention' : 'Protected from accidental lockout'}</strong><small>{safetyIssues.length ? safetyIssues.join(' ') : 'At least one assignment can browse this location and at least one can manage its access.'}</small></span></div>
      </>}
      {confirmReset && <div className="repository-access-reset-confirmation" role="alertdialog" aria-label="Confirm reset to parent access"><RotateCcw size={18} /><span><strong>Reset {access.data.resourceName} to parent access?</strong><small>This permanently removes {access.data.assignments.length} local assignment{access.data.assignments.length === 1 ? '' : 's'}. The folder and its inheriting children will immediately follow the nearest parent policy.</small></span><div><button className="button button--small" type="button" onClick={() => setConfirmReset(false)} disabled={busy}>Cancel</button><button className="button button--danger button--small" type="button" onClick={() => reset.mutate()} disabled={busy}>{reset.isPending ? 'Resetting...' : 'Reset to parent'}</button></div></div>}
      {(validation || error) && <p className="form-error">{validation || error}</p>}
      <div className="dialog__actions dialog__actions--split">{isFolder && access.data.hasLocalOverride ? <button className="button" type="button" onClick={() => { setConfirmReset(true); setValidation(undefined) }} disabled={busy || confirmReset}><RotateCcw size={14} />Reset to parent</button> : <span />}<span /><Dialog.Close asChild><button className="button" disabled={busy}>Close</button></Dialog.Close>{editing && <button className="button button--primary" onClick={submitAccess} disabled={busy || safetyIssues.length > 0}>{save.isPending ? 'Saving...' : access.data.hasLocalOverride ? 'Save changes' : isFolder ? 'Create unique access' : 'Set room access'}</button>}</div>
    </> : <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Access settings unavailable</strong><p>{error || 'The repository location was not found.'}</p></div></div>}
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function EffectiveAssignmentList({ assignments, sourceName }: { assignments: RepositoryAccessAssignmentRecord[]; sourceName: string }) {
  return <div className="repository-access-effective"><div className="repository-access-effective__heading"><span><ShieldCheck size={16} /><span><strong>Effective access</strong><small>Read-only assignments inherited from {sourceName}</small></span></span><i>{assignments.length} assignment{assignments.length === 1 ? '' : 's'}</i></div>
    <div className="repository-access-list repository-access-list--readonly">{assignments.length ? assignments.map(assignment => <div key={assignment.assignmentId}><span><i className="repository-access-subject-icon">{assignment.subjectType === 'Group' ? <UsersRound size={15} /> : <ShieldCheck size={15} />}</i><span><strong>{assignment.subjectName}</strong><small>{assignment.subjectType === 'Group' ? 'Group assignment' : 'User exception'}</small></span></span><span><i className={`status ${assignment.effect === 'NoAccess' ? 'status--danger' : 'status--info'}`}>{assignment.effect === 'NoAccess' ? 'No access' : assignment.roleName || 'Access role'}</i></span></div>) : <div className="admin-empty admin-empty--small"><strong>No repository assignments at the source</strong><span>Access is denied until an administrator configures the room.</span></div>}</div>
  </div>
}
