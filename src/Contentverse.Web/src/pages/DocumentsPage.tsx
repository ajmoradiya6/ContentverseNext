import { renameDocument } from '../lib/rename-document'
import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Archive, Pencil, RotateCcw, Trash2, X } from 'lucide-react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { RepositoryExplorer } from '../components/RepositoryExplorer'
import type { RepositorySelectedItem } from '../components/RepositoryExplorer'
import { RepositoryAccessDialog } from '../components/access/RepositoryAccessDialog'
import { RepositoryAccessRequestDialog } from '../components/access/RepositoryAccessRequestDialog'
import { UploadDialog } from '../components/UploadDialog'
import type {
  DocumentCapabilityDecision, DocumentListItem, DocumentManifest, RepositoryFolder,
  RepositoryColumnField, RepositoryColumnFieldPage, RepositoryFolderOption, RepositoryWorkspacePage,
  RepositoryEffectivePermissions, RepositoryListLayout, RepositoryListLayoutResolution, UserPreferenceSet,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

const pageSize = 50
const customColumnsPreferenceKey = 'preferences.repository.custom-columns'
const systemColumnDefaults = [
  { key: 'system:name', width: 360 },
  { key: 'system:type', width: 140 },
  { key: 'system:size', width: 100 },
  { key: 'system:modified', width: 180 },
  { key: 'system:status', width: 110 },
] as const
const optionalSystemColumnKeys = [
  'system:document-type',
  'system:workflow-status', 'system:workflow-stage', 'system:workflow-due',
  'system:workflow-owner', 'system:workflow-assignee', 'system:workflow-sla',
  'system:evidence-completion', 'system:missing-evidence',
  'system:external-response', 'system:last-external-contact', 'system:last-activity',
] as const
type ViewMode = 'list' | 'grid'
type LifecycleTarget = RepositorySelectedItem[]

export function DocumentsPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const search = params.get('search') || ''
  const folderId = params.get('folder') || undefined
  const requestedRoomId = params.get('roomId') || undefined
  const includeArchived = params.get('archived') === 'true'
  const [searchDraft, setSearchDraft] = useState(search)
  const [page, setPage] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [uploadOpen, setUploadOpen] = useState(false)
  const [folderDialog, setFolderDialog] = useState<RepositoryFolder | 'new' | null>(null)
  const [documentDialog, setDocumentDialog] = useState<DocumentListItem | null>(null)
  const [lifecycleTarget, setLifecycleTarget] = useState<LifecycleTarget | null>(null)
  const [deleteTarget, setDeleteTarget] = useState<LifecycleTarget | null>(null)
  const [accessTarget, setAccessTarget] = useState<{ folderId?: string } | null>(null)
  const [accessRequestTarget, setAccessRequestTarget] = useState<{ folderId?: string; resourceName: string } | null>(null)
  const [viewMode, setViewMode] = useState<ViewMode>(() =>
    window.localStorage.getItem('contentverse.repository.view') === 'grid' ? 'grid' : 'list')
  const [listLayout, setListLayout] = useState<RepositoryListLayout>(() => defaultRepositoryListLayout())
  const listLayoutRef = useRef(listLayout)
  const layoutVersionsRef = useRef(new Map<string, number>())
  const preferenceSaveQueue = useRef<Promise<void>>(Promise.resolve())
  const roomId = workspace.selection?.roomId
  const allRooms = roomId === 'all'
  const roomName = workspace.bootstrap?.rooms.find(room => room.roomId === roomId)?.displayName
  const effectivePermissions = useQuery({
    queryKey: ['repository-effective-permissions', roomId, folderId],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ roomId: roomId! })
      if (folderId) query.set('folderId', folderId)
      return workspace.api.get<RepositoryEffectivePermissions>(`/api/repository/access/effective?${query}`, signal)
    },
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms),
  })
  const permissionCodes = effectivePermissions.data?.permissions ?? []
  const canCreate = permissionCodes.includes('document.create')
  const canModify = permissionCodes.includes('document.modify')
  const canDelete = permissionCodes.includes('document.delete')
  const canManageAccess = effectivePermissions.data?.canManageAccess === true

  const columnPreferences = useQuery({
    queryKey: ['repository-column-preferences', roomId],
    queryFn: ({ signal }) => workspace.api.get<UserPreferenceSet>(`/api/me/preferences/?roomId=${roomId}`, signal),
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms),
  })

  const listLayoutResolution = useQuery({
    queryKey: ['repository-list-layout', roomId, folderId],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ roomId: roomId! })
      if (folderId) query.set('folderId', folderId)
      return workspace.api.get<RepositoryListLayoutResolution>(`/api/repository/list-layout?${query}`, signal)
    },
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms),
  })

  useEffect(() => {
    if (!columnPreferences.data || !listLayoutResolution.data) return
    const preference = columnPreferences.data?.values.find(value => value.preferenceKey === customColumnsPreferenceKey)
    const next = normalizeRepositoryListLayout(listLayoutResolution.data.layout ?? preference?.value)
    layoutVersionsRef.current.set(layoutScopeKey(roomId!, folderId), listLayoutResolution.data.localVersion)
    listLayoutRef.current = next
    setListLayout(next)
  }, [columnPreferences.data, folderId, listLayoutResolution.data, roomId])

  const customFieldIds = listLayout.columns
    .filter(column => column.key.startsWith('field:'))
    .map(column => column.key.slice('field:'.length))

  const resetFolderLayout = useCallback(async (
    expectedVersion: number | undefined = undefined,
    scopeRoomId = roomId!,
    scopeFolderId = folderId,
  ) => {
    const scopeKey = layoutScopeKey(scopeRoomId, scopeFolderId)
    const version = expectedVersion ?? layoutVersionsRef.current.get(scopeKey) ?? 0
    const query = new URLSearchParams({
      roomId: scopeRoomId,
      expectedVersion: String(version),
      operationId: crypto.randomUUID(),
    })
    if (scopeFolderId) query.set('folderId', scopeFolderId)
    const resolved = await workspace.api.delete<RepositoryListLayoutResolution>(`/api/repository/list-layout?${query}`)
    await queryClient.invalidateQueries({ queryKey: ['user-notifications'] })
    layoutVersionsRef.current.set(scopeKey, resolved.localVersion)
    queryClient.setQueryData(['repository-list-layout', scopeRoomId, scopeFolderId], resolved)
    if (scopeRoomId === roomId && scopeFolderId === folderId) {
      const legacy = columnPreferences.data?.values.find(value => value.preferenceKey === customColumnsPreferenceKey)?.value
      const next = normalizeRepositoryListLayout(resolved.layout ?? legacy)
      listLayoutRef.current = next
      setListLayout(next)
    }
  }, [columnPreferences.data, folderId, queryClient, roomId, workspace.api])

  const saveListLayout = useCallback((next: RepositoryListLayout) => {
    const previous = listLayoutRef.current
    const customColumnsChanged = !sameCustomColumnSet(previous, next)
    const scopeRoomId = roomId!
    const scopeFolderId = folderId
    const scopeKey = layoutScopeKey(scopeRoomId, scopeFolderId)
    listLayoutRef.current = next
    setListLayout(next)
    const save = preferenceSaveQueue.current.then(async () => {
      const saved = await workspace.api.putJson<RepositoryListLayoutResolution>(
        '/api/repository/list-layout',
        {
          roomId: scopeRoomId,
          folderId: scopeFolderId,
          layout: next,
          expectedVersion: layoutVersionsRef.current.get(scopeKey) ?? 0,
          operationId: crypto.randomUUID(),
        },
      )
      layoutVersionsRef.current.set(scopeKey, saved.localVersion)
      queryClient.setQueryData(['repository-list-layout', scopeRoomId, scopeFolderId], saved)
      if (customColumnsChanged) await queryClient.invalidateQueries({ queryKey: ['user-notifications'] })
    })
    preferenceSaveQueue.current = save.catch(() => undefined)
    return save.catch(error => {
      if (listLayoutRef.current === next) {
        listLayoutRef.current = previous
        setListLayout(previous)
      }
      throw error
    })
  }, [folderId, queryClient, roomId, workspace.api])

  const columnFields = useQuery({
    queryKey: ['repository-column-fields', roomId, customFieldIds.join(',')],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ roomId: roomId!, take: '200' })
      if (customFieldIds.length) query.set('includeFieldIds', customFieldIds.join(','))
      return workspace.api.get<RepositoryColumnFieldPage>(`/api/repository/column-fields?${query}`, signal)
    },
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms),
  })
  const selectedCustomColumns = customFieldIds
    .map(fieldId => columnFields.data?.items.find(field => field.fieldId === fieldId))
    .filter((field): field is RepositoryColumnField => Boolean(field))
  const legacyRoomLayout = columnPreferences.data?.values.some(value => value.preferenceKey === customColumnsPreferenceKey)
  const layoutSourceKind = listLayoutResolution.data?.sourceKind === 'Default' && legacyRoomLayout
    ? 'Room'
    : (listLayoutResolution.data?.sourceKind || 'Default')
  const layoutSourceName = listLayoutResolution.data?.sourceKind === 'Default' && legacyRoomLayout
    ? roomName
    : listLayoutResolution.data?.sourceName

  useEffect(() => {
    if (requestedRoomId && requestedRoomId !== roomId) workspace.selectRoom(requestedRoomId)
  }, [requestedRoomId, roomId, workspace])

  useEffect(() => {
    setSearchDraft(search)
    setPage(0)
    setSelectedId(null)
  }, [roomId, folderId, search, includeArchived])

  const repository = useQuery({
    queryKey: ['repository-workspace', roomId, folderId, search, includeArchived, page, customFieldIds.join(','), listLayout.sort?.key, listLayout.sort?.direction],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({
        roomId: roomId!,
        skip: String(page * pageSize),
        take: String(pageSize),
      })
      if (folderId) query.set('folderId', folderId)
      if (search) query.set('search', search)
      if (includeArchived) query.set('includeArchived', 'true')
      if (customFieldIds.length) query.set('customFieldIds', customFieldIds.join(','))
      if (listLayout.sort) {
        query.set('sortKey', listLayout.sort.key)
        query.set('sortDirection', listLayout.sort.direction)
      }
      return workspace.api.get<RepositoryWorkspacePage>(`/api/repository/workspace?${query}`, signal)
    },
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms && (!requestedRoomId || requestedRoomId === roomId)),
  })
  const folderOptions = useQuery({
    queryKey: ['repository-folder-options', roomId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(`/api/repository/folders?roomId=${roomId}`, signal),
    enabled: Boolean(workspace.bootstrap && roomId && !allRooms),
  })

  const selectedItem = repository.data?.documents.find(item => item.documentId === selectedId)
  const manifest = useQuery({
    queryKey: ['document-manifest', selectedId],
    queryFn: ({ signal }) => workspace.api.get<DocumentManifest>(`/api/documents/${selectedId}`, signal),
    enabled: Boolean(selectedId),
  })
  const capabilities = useQuery({
    queryKey: ['document-capabilities', selectedId],
    queryFn: ({ signal }) => workspace.api.get<DocumentCapabilityDecision>(
      `/api/documents/${selectedId}/capabilities`,
      signal,
    ),
    enabled: Boolean(selectedId),
  })

  const totalPages = Math.max(1, Math.ceil((repository.data?.totalDocuments || 0) / pageSize))
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ['repository-workspace'] })
    await queryClient.invalidateQueries({ queryKey: ['repository-folder-options'] })
  }

  const navigateFolder = (nextFolderId?: string) => {
    const next = new URLSearchParams(params)
    if (nextFolderId) next.set('folder', nextFolderId)
    else next.delete('folder')
    next.delete('search')
    setParams(next)
  }

  const applySearch = (event: FormEvent) => {
    event.preventDefault()
    const next = new URLSearchParams(params)
    if (searchDraft.trim()) next.set('search', searchDraft.trim())
    else next.delete('search')
    setParams(next)
  }

  const setView = (value: ViewMode) => {
    setViewMode(value)
    window.localStorage.setItem('contentverse.repository.view', value)
  }

  const setArchived = () => {
    const next = new URLSearchParams(params)
    if (includeArchived) next.delete('archived')
    else next.set('archived', 'true')
    setParams(next)
  }
  const assistantContext = useMemo(() => ({
    scope: selectedItem ? 'SelectedDocument' : 'Documents',
    label: selectedItem ? `Document: ${selectedItem.name}` : `Documents${roomName ? ` · ${roomName}` : ''}`,
    documentId: selectedItem?.documentId,
    documentVersionId: selectedItem?.currentVersionId,
    entities: [
      ...(repository.data?.folders || []).slice(0, 50).map(folder => ({
        kind: 'Folder' as const,
        id: folder.folderId,
        name: folder.name,
        description: `${folder.status}; ${folder.documentCount} document${folder.documentCount === 1 ? '' : 's'}; ${folder.childFolderCount} child folder${folder.childFolderCount === 1 ? '' : 's'}`,
      })),
      ...(repository.data?.documents || []).slice(0, 50).map(document => ({
        kind: 'Document' as const,
        id: document.documentId,
        name: document.name,
        description: `${document.documentTypeName || 'Unclassified'}; ${document.status}; revision ${document.revisionNumber || document.versionNumber || 1}`,
        selected: document.documentId === selectedId,
      })),
    ],
  }), [repository.data?.documents, repository.data?.folders, roomName, selectedId, selectedItem])

  return (
    <AppShell onUpload={() => setUploadOpen(true)} assistantContext={assistantContext}>
      {roomId && !allRooms && roomName ? (
        <RepositoryExplorer
          roomId={roomId}
          roomName={roomName}
          apiPost={(path, value) => workspace.api.postJson(path, value)}
          folderId={folderId}
          search={search}
          searchDraft={searchDraft}
          includeArchived={includeArchived}
          viewMode={viewMode}
          page={page}
          totalPages={totalPages}
          data={repository.data}
          folderOptions={folderOptions.data || []}
          loading={repository.isLoading}
          error={repository.error?.message}
          selectedDocument={selectedItem}
          manifest={manifest.data}
          manifestLoading={manifest.isLoading}
          capabilities={capabilities.data}
          capabilitiesLoading={capabilities.isLoading}
          canCreate={canCreate}
          canModify={canModify}
          canDelete={canDelete}
          canManageAccess={canManageAccess}
          customColumns={selectedCustomColumns}
          listLayout={listLayout}
          layoutSourceKind={layoutSourceKind}
          layoutSourceName={layoutSourceName}
          hasLocalLayout={Boolean(listLayoutResolution.data?.hasLocalOverride)}
          loadColumnFields={(columnSearch, signal) => {
            const query = new URLSearchParams({ roomId, take: '200' })
            if (columnSearch.trim()) query.set('search', columnSearch.trim())
            if (customFieldIds.length) query.set('includeFieldIds', customFieldIds.join(','))
            return workspace.api.get<RepositoryColumnFieldPage>(`/api/repository/column-fields?${query}`, signal)
          }}
          onCustomColumnsChange={async fieldIds => {
            const firstCustomIndex = listLayout.columns.findIndex(column => column.key.startsWith('field:'))
            const columns = listLayout.columns.filter(column => !column.key.startsWith('field:'))
            const custom = fieldIds.map(fieldId => {
              const key = `field:${fieldId}`
              return listLayout.columns.find(column => column.key === key) || { key, width: 180 }
            })
            columns.splice(firstCustomIndex < 0 ? columns.length : Math.min(firstCustomIndex, columns.length), 0, ...custom)
            const sort = listLayout.sort && columns.some(column => column.key === listLayout.sort?.key)
              ? listLayout.sort
              : undefined
            await saveListLayout({ version: 1, columns, sort })
          }}
          onListLayoutChange={async next => {
            if (next.sort?.key !== listLayout.sort?.key || next.sort?.direction !== listLayout.sort?.direction) setPage(0)
            await saveListLayout(next)
          }}
          onResetListLayout={async () => {
            if (folderId && listLayoutResolution.data?.hasLocalOverride) {
              await resetFolderLayout()
              return
            }
            await saveListLayout(defaultRepositoryListLayout())
          }}
          onSearchDraftChange={setSearchDraft}
          onSearch={applySearch}
          onNavigateFolder={navigateFolder}
          onOpenDocument={(document, openInNewTab) => {
            if (openInNewTab) {
              const query = new URLSearchParams()
              if (workspace.selection?.tenantId) {
                query.set('tenantId', workspace.selection.tenantId)
                query.set('tenantName', workspace.selection.tenantName)
                if (workspace.selection.roomId) query.set('roomId', workspace.selection.roomId)
              }
              const viewerUrl = new URL(
                `/viewer/${document.documentId}/standalone${query.size ? `?${query}` : ''}`,
                window.location.origin,
              ).toString()
              const viewerTab = window.open(viewerUrl, '_blank')
              if (viewerTab) viewerTab.opener = null
              return
            }
            navigate(`/viewer/${document.documentId}`)
          }}
          onSelectDocument={setSelectedId}
          onViewChange={setView}
          onArchivedChange={setArchived}
          onRefresh={() => void refresh()}
          onRetry={() => void repository.refetch()}
          onNewFolder={() => setFolderDialog('new')}
          onUpload={() => setUploadOpen(true)}
          onEditFolder={setFolderDialog}
          onEditDocument={setDocumentDialog}
          onLifecycleItems={setLifecycleTarget}
          onDeleteDocuments={setDeleteTarget}
          onManageAccess={targetFolderId => setAccessTarget({ folderId: targetFolderId })}
          onRequestAccess={(targetFolderId, resourceName) => setAccessRequestTarget({ folderId: targetFolderId, resourceName: resourceName || roomName })}
          onPageChange={setPage} />
      ) : (
        <section className="repository-page">
          <div className="table-panel repository-room-empty">
            <strong>{allRooms ? 'Choose one room to browse its repository' : 'No active room selected'}</strong>
            <span>Documents and folders are isolated by room.</span>
          </div>
        </section>
      )}
      <UploadDialog open={uploadOpen} onOpenChange={setUploadOpen} onCreated={setSelectedId} folderId={folderId} />
      {roomId && !allRooms && (
        <FolderDialog
          value={folderDialog}
          roomId={roomId}
          parentFolderId={folderId}
          onClose={() => setFolderDialog(null)}
          onSaved={refresh} />
      )}
      {roomId && !allRooms && (
        <DocumentRenameDialog
          value={documentDialog}
          roomId={roomId}
          onClose={() => setDocumentDialog(null)}
          onSaved={async () => { setSelectedId(null); await refresh() }} />
      )}
      {roomId && !allRooms && (
        <LifecycleDialog
          value={lifecycleTarget}
          roomId={roomId}
          onClose={() => setLifecycleTarget(null)}
          onSaved={async () => {
            setSelectedId(null)
            await refresh()
          }} />
      )}
      {roomId && !allRooms && (
        <RepositoryAccessDialog
          open={accessTarget !== null}
          roomId={roomId}
          folderId={accessTarget?.folderId}
          onClose={() => setAccessTarget(null)}
          onSaved={async () => {
            setSelectedId(null)
            await refresh()
          }} />
      )}
      {roomId && !allRooms && (
        <RepositoryAccessRequestDialog
          open={accessRequestTarget !== null}
          roomId={roomId}
          folderId={accessRequestTarget?.folderId}
          resourceName={accessRequestTarget?.resourceName || roomName || 'Repository location'}
          onClose={() => setAccessRequestTarget(null)} />
      )}
      {roomId && !allRooms && (
        <DeleteDocumentsDialog
          value={deleteTarget}
          roomId={roomId}
          onClose={() => setDeleteTarget(null)}
          onSaved={async () => {
            setSelectedId(null)
            await refresh()
          }} />
      )}
    </AppShell>
  )
}

function defaultRepositoryListLayout(): RepositoryListLayout {
  return {
    version: 1,
    columns: systemColumnDefaults.map(column => ({ ...column })),
  }
}

function sameCustomColumnSet(left: RepositoryListLayout, right: RepositoryListLayout) {
  const leftKeys = new Set(left.columns.filter(column => column.key.startsWith('field:')).map(column => column.key))
  const rightKeys = new Set(right.columns.filter(column => column.key.startsWith('field:')).map(column => column.key))
  return leftKeys.size === rightKeys.size && [...leftKeys].every(key => rightKeys.has(key))
}

function normalizeRepositoryListLayout(value: unknown): RepositoryListLayout {
  if (Array.isArray(value)) {
    return {
      ...defaultRepositoryListLayout(),
      columns: [
        ...systemColumnDefaults.map(column => ({ ...column })),
        ...value.filter((fieldId): fieldId is string => typeof fieldId === 'string')
          .slice(0, 20).map(fieldId => ({ key: `field:${fieldId}`, width: 180 })),
      ],
    }
  }
  if (!value || typeof value !== 'object') return defaultRepositoryListLayout()
  const candidate = value as Partial<RepositoryListLayout>
  if (candidate.version !== 1 || !Array.isArray(candidate.columns)) return defaultRepositoryListLayout()
  const allowedSystems = new Set<string>([
    ...systemColumnDefaults.map(column => column.key), ...optionalSystemColumnKeys,
  ])
  const seen = new Set<string>()
  const columns = candidate.columns.flatMap(column => {
    if (!column || typeof column.key !== 'string' || seen.has(column.key)) return []
    const customId = column.key.startsWith('field:') ? column.key.slice('field:'.length) : undefined
    if (!allowedSystems.has(column.key as typeof systemColumnDefaults[number]['key']) &&
        (!customId || !/^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(customId))) return []
    seen.add(column.key)
    return [{ key: column.key, width: clampColumnWidth(column.width) }]
  })
  systemColumnDefaults.forEach(defaultColumn => {
    if (!seen.has(defaultColumn.key)) columns.push({ ...defaultColumn })
  })
  const nameIndex = columns.findIndex(column => column.key === 'system:name')
  if (nameIndex > 0) columns.unshift(...columns.splice(nameIndex, 1))
  const sort = candidate.sort && columns.some(column => column.key === candidate.sort?.key) &&
      (candidate.sort.direction === 'asc' || candidate.sort.direction === 'desc')
    ? candidate.sort
    : undefined
  return { version: 1, columns: columns.slice(0, 25), sort }
}

function clampColumnWidth(value: unknown) {
  return Math.max(72, Math.min(720, typeof value === 'number' && Number.isFinite(value) ? Math.round(value) : 180))
}

function layoutScopeKey(roomId: string, folderId?: string) {
  return `${roomId}:${folderId || 'root'}`
}

function FolderDialog({ value, roomId, parentFolderId, onClose, onSaved }: {
  value: RepositoryFolder | 'new' | null
  roomId: string
  parentFolderId?: string
  onClose: () => void
  onSaved: () => Promise<void>
}) {
  const workspace = useWorkspace()
  const folder = value && value !== 'new' ? value : null
  const [name, setName] = useState('')
  useEffect(() => setName(folder?.name || ''), [folder, value])
  const save = useMutation({
    mutationFn: async () => folder
      ? workspace.api.putJson<RepositoryFolder>(`/api/repository/folders/${folder.folderId}`, { roomId, name, rowVersion: folder.rowVersion })
      : workspace.api.postJson<RepositoryFolder>('/api/repository/folders', { roomId, parentFolderId, name }),
    onSuccess: async () => { await onSaved(); onClose() },
  })
  return (
    <Dialog.Root open={value !== null} onOpenChange={open => { if (!open) onClose() }}>
      <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog">
        <div className="dialog__title-row"><div><Dialog.Title>{folder ? 'Rename folder' : 'New folder'}</Dialog.Title><Dialog.Description className="dialog__description">{folder ? 'Change the display name of this folder.' : 'Create a folder in the current location.'}</Dialog.Description></div><Dialog.Close className="icon-button"><X size={18} /></Dialog.Close></div>
        <form onSubmit={event => { event.preventDefault(); save.mutate() }}>
          <label className="field"><span>Folder name</span><input autoFocus value={name} onChange={event => setName(event.target.value)} maxLength={255} disabled={folder?.status === 'Archived'} /></label>
          {save.error && <p className="form-error">{save.error.message}</p>}
          <div className="dialog__actions">
            <Dialog.Close className="button" type="button">Cancel</Dialog.Close>
            <button className="button button--primary" disabled={!name.trim() || save.isPending || folder?.status === 'Archived'} type="submit">{save.isPending ? 'Saving...' : 'Save'}</button>
          </div>
        </form>
      </Dialog.Content></Dialog.Portal>
    </Dialog.Root>
  )
}

function DocumentRenameDialog({ value, roomId, onClose, onSaved }: {
  value: DocumentListItem | null
  roomId: string
  onClose: () => void
  onSaved: () => Promise<void>
}) {
  const workspace = useWorkspace()
  const [name, setName] = useState('')
  useEffect(() => setName(value?.name || ''), [value])
  const save = useMutation({
    mutationFn: () => renameDocument(workspace.api, value!, roomId, name),
    onSuccess: async () => { await onSaved(); onClose() },
  })
  return (
    <Dialog.Root open={value !== null} onOpenChange={open => { if (!open && !save.isPending) onClose() }}>
      <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog">
        <div className="dialog__title-row"><div><Dialog.Title>Rename document</Dialog.Title><Dialog.Description className="dialog__description">Change the display name of this document.</Dialog.Description></div><Dialog.Close className="icon-button" disabled={save.isPending}><X size={18} /></Dialog.Close></div>
        <form onSubmit={event => { event.preventDefault(); save.mutate() }}>
          <label className="field"><span>Document name</span><input autoFocus disabled={save.isPending} value={name} onChange={event => setName(event.target.value)} maxLength={255} /></label>
          {save.error && <p className="form-error">{save.error.message}</p>}
          <div className="dialog__actions">
            <Dialog.Close className="button" type="button" disabled={save.isPending}>Cancel</Dialog.Close>
            <button className="button button--primary" disabled={!name.trim() || save.isPending} type="submit"><Pencil size={15} />Rename</button>
          </div>
        </form>
      </Dialog.Content></Dialog.Portal>
    </Dialog.Root>
  )
}

function LifecycleDialog({ value, roomId, onClose, onSaved }: {
  value: LifecycleTarget | null
  roomId: string
  onClose: () => void
  onSaved: () => Promise<void>
}) {
  const workspace = useWorkspace()
  const restoring = value?.[0]?.item.status === 'Archived'
  const itemCount = value?.length || 0
  const single = itemCount === 1 ? value?.[0] : undefined
  const itemLabel = single?.kind || 'items'
  const containsFolder = Boolean(value?.some(item => item.kind === 'folder'))
  const mutation = useMutation({
    mutationFn: async () => {
      if (!value?.length) return
      const status = restoring ? 'Active' : 'Archived'
      await workspace.api.postJson<void>('/api/repository/operations/batch/status', {
        operationId: crypto.randomUUID(),
        roomId,
        status,
        items: value.map(target => ({
          itemType: target.kind === 'folder' ? 'Folder' : 'Document',
          itemId: target.kind === 'folder' ? target.item.folderId : target.item.documentId,
          rowVersion: target.item.rowVersion,
        })),
      })
    },
    onSuccess: async () => {
      await onSaved()
      onClose()
    },
  })

  return (
    <Dialog.Root open={Boolean(value?.length)} onOpenChange={open => { if (!open) onClose() }}>
      <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog repository-dialog">
        <div className="dialog__title-row">
          <div>
            <Dialog.Title>
              {restoring
                ? `Restore ${single ? itemLabel : `${itemCount} items`}?`
                : `Archive ${single ? itemLabel : `${itemCount} items`}?`}
            </Dialog.Title>
            <Dialog.Description className="dialog__description">
              {restoring
                ? `${single?.item.name || `${itemCount} selected items`} will return to active document access.`
                : `${single?.item.name || `${itemCount} selected items`} will be hidden from active document access while content and audit history are retained.${containsFolder ? ' Selected folders must be empty.' : ''}`}
            </Dialog.Description>
          </div>
          <Dialog.Close className="icon-button"><X size={18} /></Dialog.Close>
        </div>
        {mutation.error && <p className="form-error">{mutation.error.message}</p>}
        <div className="dialog__actions">
          <Dialog.Close className="button" type="button">Cancel</Dialog.Close>
          <button
            className={`button ${restoring ? 'button--primary' : 'button--danger'}`}
            disabled={mutation.isPending}
            onClick={() => mutation.mutate()}>
            {restoring ? <RotateCcw size={15} /> : <Archive size={15} />}
            {mutation.isPending
              ? 'Saving...'
              : restoring
                ? `Restore ${single ? itemLabel : `${itemCount} items`}`
                : `Archive ${single ? itemLabel : `${itemCount} items`}`}
          </button>
        </div>
      </Dialog.Content></Dialog.Portal>
    </Dialog.Root>
  )
}

function DeleteDocumentsDialog({ value, roomId, onClose, onSaved }: {
  value: LifecycleTarget | null
  roomId: string
  onClose: () => void
  onSaved: () => Promise<void>
}) {
  const workspace = useWorkspace()
  const documents = value?.filter(target => target.kind === 'document') || []
  const count = documents.length
  const singleName = count === 1 ? documents[0].item.name : undefined
  const mutation = useMutation({
    mutationFn: async () => {
      if (!count || count !== value?.length) throw new Error('Only documents can be deleted.')
      await workspace.api.postJson<void>('/api/repository/operations/batch/status', {
        operationId: crypto.randomUUID(),
        roomId,
        status: 'Deleted',
        items: documents.map(target => ({
          itemType: 'Document',
          itemId: target.kind === 'document' ? target.item.documentId : '',
          rowVersion: target.item.rowVersion,
        })),
      })
    },
    onSuccess: async () => {
      await onSaved()
      onClose()
    },
  })

  return (
    <Dialog.Root open={Boolean(value?.length)} onOpenChange={open => { if (!open) onClose() }}>
      <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog repository-dialog">
        <div className="dialog__title-row">
          <div>
            <Dialog.Title>{count === 1 ? 'Delete document?' : `Delete ${count} documents?`}</Dialog.Title>
            <Dialog.Description className="dialog__description">
              {singleName || `${count} selected documents`} will be removed from repository access. Versions, workflow evidence,
              audit history, and encrypted content are retained under governance policy. A document with a running workflow cannot be deleted.
            </Dialog.Description>
          </div>
          <Dialog.Close className="icon-button"><X size={18} /></Dialog.Close>
        </div>
        {mutation.error && <p className="form-error">{mutation.error.message}</p>}
        <div className="dialog__actions">
          <Dialog.Close className="button" type="button">Cancel</Dialog.Close>
          <button className="button button--danger" disabled={!count || mutation.isPending} onClick={() => mutation.mutate()}>
            <Trash2 size={15} />{mutation.isPending ? 'Deleting...' : count === 1 ? 'Delete document' : `Delete ${count} documents`}
          </button>
        </div>
      </Dialog.Content></Dialog.Portal>
    </Dialog.Root>
  )
}
