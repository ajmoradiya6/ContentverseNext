import { cancelMetadataUpdate } from '../lib/cancel-metadata-update'
import { createPendingFile, pendingFileForm, appendPendingFile, type PendingFile } from '../lib/pending-files'
import { SourceDocumentViewer, type SourcePreview } from '../components/SourceDocumentViewer'
import {
  Annotation,
  BookmarkView,
  FormFields,
  Inject,
  LinkAnnotation,
  Magnification,
  Navigation,
  PageOrganizer,
  PdfViewerComponent,
  Print,
  TextSearch,
  TextSelection,
  ThumbnailView,
  Toolbar,
} from '@syncfusion/ej2-react-pdfviewer'
import * as Dialog from '@radix-ui/react-dialog'
import type { FormFieldModel, ToolbarItem } from '@syncfusion/ej2-pdfviewer'
import {
  ArrowLeft,
  ArrowRight,
  Check,
  Download,
  FilePlus2,
  FileText,
  LoaderCircle,
  PenLine,
  PanelRightClose,
  PanelRightOpen,
  RefreshCw,
  RotateCcw,
  Save,
  Search,
  ShieldAlert,
  Trash2,
  Upload,
  X,
} from 'lucide-react'
import {
  Component,
  lazy,
  Suspense,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
} from 'react'
import type {
  ChangeEvent,
  CSSProperties,
  DragEvent as ReactDragEvent,
  ErrorInfo,
  FormEvent,
  MouseEvent as ReactMouseEvent,
  PointerEvent as ReactPointerEvent,
  ReactNode,
} from 'react'
import { useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { BrowserDocumentViewer } from '../components/BrowserDocumentViewer'
import type { OfficePreviewPayload } from '../office-preview'
import type { SyncfusionSpreadsheetViewerHandle } from '../components/SyncfusionSpreadsheetViewer'
import type { SyncfusionDocumentViewerHandle } from '../components/SyncfusionDocumentViewer'
import { DocumentInspector } from '../components/DocumentInspector'
import type { MetadataDraft, DocumentInspectorTab } from '../components/DocumentInspector'
import type {
  ArchiveEntryPage,
  DocumentCapabilityDecision,
  DocumentContentCursor,
  DocumentContentItem,
  DocumentContentItemPage,
  DocumentContentItemVersionHistoryItem,
  DocumentContentItemVersionHistoryPage,
  DocumentManifest,
  ViewerRouteDecision,
  WorkflowSignatureFieldSnapshot,
  WorkflowWorkItem,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { isTenantAdministrator } from '../authorization'
import { ApiError } from '../lib/api-client'
import '../syncfusion-pdfviewer.css'

const SyncfusionDocumentViewer = lazy(async () => {
  const module = await import('../components/SyncfusionDocumentViewer')
  return { default: module.SyncfusionDocumentViewer }
})
const SyncfusionSpreadsheetViewer = lazy(async () => {
  const module = await import('../components/SyncfusionSpreadsheetViewer')
  return { default: module.SyncfusionSpreadsheetViewer }
})

interface ViewerDocument {
  capabilities: DocumentCapabilityDecision
  route: ViewerRouteDecision
  objectUrl?: string
  textContent?: string
  officePreview?: OfficePreviewPayload
  archiveEntries?: ArchiveEntryPage
  emailInfo?: { sourceName?: string; sourceArtifactId?: string; extracted: boolean }
  emailSourceId?: string
  sourcePreview?: SourcePreview
  sourceOriginal?: { artifactId: string; name: string }
  pdfCopyName?: string
  notice?: string
}

interface BatchUploadProgress {
  completed: number
  total: number
}

interface ContentContextMenuState {
  x: number
  y: number
  itemId: string
}

interface PdfContentDraft {
  blob: Blob
  fileName: string
}

interface DocumentEditLease {
  leaseId: string
  documentId: string
  sessionId: string
  holderUserId: string
  holderDisplayName: string
  baseDocumentVersionId: string
  workflowInstanceId?: string
  workflowWorkItemId?: string
  acquiredAt: string
  lastHeartbeatAt: string
  expiresAt: string
}

interface DocumentCollaborationStatus {
  otherViewerCount: number
  otherViewers: Array<{
    userId: string
    displayName: string
    sessionCount: number
    lastHeartbeatAt: string
  }>
  activeEditor?: DocumentEditLease
}

interface CollaborationParticipant {
  userId: string
  displayName: string
  editing: boolean
}

interface DocumentEditEligibility {
  allowed: boolean
  reasonCode: string
  mode?: 'RepositoryPermission' | 'WorkflowTask'
  workflowInstanceId?: string
  workflowWorkItemId?: string
  workflowNodeName?: string
}

interface DocumentEditLeaseAcquisition {
  outcome: 'Acquired' | 'Renewed' | 'HeldByAnotherSession'
  lease: DocumentEditLease
}

type PendingViewerExit =
  | { kind: 'back' }
  | { kind: 'close' }
  | { kind: 'reload' }
  | { kind: 'navigate'; href: string }

const contentPageSize = 40
const minimumNavigatorHeight = 112
const maximumNavigatorHeight = 420
const minimumInspectorWidth = 320
const maximumInspectorWidth = 560
const contentItemDragType = 'application/x-contentverse-content-item'
const viewerResourceUrl = new URL('/ej2-pdfviewer-lib', window.location.origin).toString()
const viewerToolbarItems: ToolbarItem[] = [
  'PageNavigationTool',
  'MagnificationTool',
  'SelectionTool',
  'PanTool',
  'UndoRedoTool',
  'CommentTool',
  'SubmitForm',
  'SearchOption',
  'AnnotationEditTool',
  'RedactionEditTool',
  'FormDesignerEditTool',
  'OrganizePagesTool',
  'PrintOption',
  'DownloadOption',
]

const collaborationAvatarColors = [
  '#6d5dfc', '#147d73', '#b45309', '#be185d', '#2563eb', '#7c3aed', '#047857', '#b91c1c',
]
const collaborationSessionStoragePrefix = 'contentverse:collaboration-tab-session:'

function getOrCreateCollaborationSessionId(userId?: string) {
  const storageKey = `${collaborationSessionStoragePrefix}${userId || 'current-user'}`
  try {
    const stored = window.sessionStorage.getItem(storageKey)
    if (stored && /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(stored))
      return stored
    const created = window.crypto.randomUUID()
    window.sessionStorage.setItem(storageKey, created)
    return created
  } catch {
    return window.crypto.randomUUID()
  }
}

function participantInitials(displayName: string) {
  const parts = displayName.trim().split(/\s+/).filter(Boolean)
  if (parts.length === 0) return '?'
  return `${parts[0][0] || ''}${parts.length > 1 ? parts.at(-1)?.[0] || '' : ''}`.toUpperCase()
}

function participantColor(userId: string) {
  let hash = 0
  for (let index = 0; index < userId.length; index += 1)
    hash = ((hash << 5) - hash + userId.charCodeAt(index)) | 0
  return collaborationAvatarColors[Math.abs(hash) % collaborationAvatarColors.length]
}

interface DocumentViewerPageProps {
  standalone?: boolean
}

export function DocumentViewerPage({ standalone = false }: DocumentViewerPageProps) {
  const { documentId } = useParams()
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const workspace = useWorkspace()
  const historicalVersionId = searchParams.get('documentVersionId') || undefined
  const requestedContentItemId = searchParams.get('contentItemId') || undefined
  const readOnlySnapshot = searchParams.get('readonly') === '1' || Boolean(historicalVersionId)
  const viewer = useRef<PdfViewerComponent>(null)
  const spreadsheetViewer = useRef<SyncfusionSpreadsheetViewerHandle>(null)
  const wordViewer = useRef<SyncfusionDocumentViewerHandle>(null)
  const viewerHost = useRef<HTMLDivElement>(null)
  const collaborationSessionId = useRef(getOrCreateCollaborationSessionId(
    workspace.bootstrap?.user.userId,
  ))
  const collaborationRequestController = useRef<AbortController | undefined>(undefined)
  const collaborationLeaveRequested = useRef(false)
  const editLeaseRef = useRef<DocumentEditLease | undefined>(undefined)
  const [pendingFiles, setPendingFiles] = useState<PendingFile[]>([])
  const [metadataDraft, setMetadataDraft] = useState<MetadataDraft>()
  const [editingFiles, setEditingFiles] = useState<Set<string>>(new Set())
  const acquisitionPending = useRef(false)
  const officeDrafts = useRef(new Map<string, { model: string | object; preview: OfficePreviewPayload; artifactId: string; fileName: string }>())
  const pdfDrafts = useRef<Map<string, PdfContentDraft>>(new Map())
  const dirtyContentItemIdsRef = useRef<Set<string>>(new Set())
  const switchingContentItem = useRef(false)
  const addFileInput = useRef<HTMLInputElement>(null)
  const versionFileInput = useRef<HTMLInputElement>(null)
  const navigatorRail = useRef<HTMLDivElement>(null)
  const loadMoreSentinel = useRef<HTMLDivElement>(null)
  const pdfInitializationRetryCount = useRef(0)
  const loadingMoreRef = useRef(false)
  const activeSearchRef = useRef('')
  const automaticallyLoadedShellKey = useRef('')
  const [manifest, setManifest] = useState<DocumentManifest>()
  const [contentPage, setContentPage] = useState<DocumentContentItemPage>()
  const [selectedItem, setSelectedItem] = useState<DocumentContentItem>()
  const [usesLegacyArtifact, setUsesLegacyArtifact] = useState(false)
  const [document, setDocument] = useState<ViewerDocument>()
  const [searchInput, setSearchInput] = useState('')
  const [search, setSearch] = useState('')
  const [loadingMore, setLoadingMore] = useState(false)
  const [loadMoreError, setLoadMoreError] = useState('')
  const [resourcesReady, setResourcesReady] = useState(false)
  const [viewerReady, setViewerReady] = useState(false)
  const [viewerInstance, setViewerInstance] = useState(0)
  const [loadingShell, setLoadingShell] = useState(true)
  const [loadingItem, setLoadingItem] = useState(false)
  const [addingItem, setAddingItem] = useState(false)
  const [uploadProgress] = useState<BatchUploadProgress | null>(null)
  const [uploadMessage, setUploadMessage] = useState('')
  const [navigatorHeight, setNavigatorHeight] = useState(176)
  const [isFileDragOver, setIsFileDragOver] = useState(false)
  const [draggedContentItemId, setDraggedContentItemId] = useState<string>()
  const draggedContentItemIdRef = useRef<string | undefined>(undefined)
  const [dropTargetContentItemId, setDropTargetContentItemId] = useState<string>()
  const [dropPlacement, setDropPlacement] = useState<'before' | 'after'>()
  const [reordering, setReordering] = useState(false)
  const [selectedContentItemIds, setSelectedContentItemIds] = useState<Set<string>>(() => new Set())
  const selectionAnchorId = useRef<string | undefined>(undefined)
  const [contentContextMenu, setContentContextMenu] = useState<ContentContextMenuState>()
  const [versionUploadTarget, setVersionUploadTarget] = useState<DocumentContentItem>()
  const [removalTargets, setRemovalTargets] = useState<DocumentContentItem[]>([])
  const [removingItems, setRemovingItems] = useState(false)
  const [hasUnsavedChanges, setHasUnsavedChanges] = useState(false)
  const [dirtyContentItemIds, setDirtyContentItemIds] = useState<Set<string>>(() => new Set())
  const [signatureAdded, setSignatureAdded] = useState(false)
  const [signatureFields, setSignatureFields] = useState<WorkflowSignatureFieldSnapshot[]>([])
  const [savingChanges, setSavingChanges] = useState(false)
  const [collaborationStatus, setCollaborationStatus] = useState<DocumentCollaborationStatus>()
  const [editEligibility, setEditEligibility] = useState<DocumentEditEligibility>()
  const [editLease, setEditLease] = useState<DocumentEditLease>()
  const [enteringEditMode, setEnteringEditMode] = useState(false)
  const [collaborationError, setCollaborationError] = useState('')
  const [eligibilityError, setEligibilityError] = useState('')
  const [collaborationNotice, setCollaborationNotice] = useState('')
  const [pendingExit, setPendingExit] = useState<PendingViewerExit>()
  const [discardingChanges, setDiscardingChanges] = useState(false)
  const [adminReleaseOpen, setAdminReleaseOpen] = useState(false)
  const [adminReleaseReason, setAdminReleaseReason] = useState('')
  const [adminReleasingLease, setAdminReleasingLease] = useState(false)
  const [adminReleaseError, setAdminReleaseError] = useState('')
  const [saveStatus, setSaveStatus] = useState<{ message: string; error: boolean }>()
  const [inspectorOpen, setInspectorOpen] = useState(() => !standalone && !readOnlySnapshot)
  const [inspectorTab, setInspectorTab] = useState<DocumentInspectorTab>('work')
  const [inspectorWidth, setInspectorWidth] = useState(() => storedInspectorWidth())
  const inspectorTabResolved = useRef(false)
  const [activeWorkflowTask, setActiveWorkflowTask] = useState<WorkflowWorkItem>()
  const [fileHistory, setFileHistory] = useState<DocumentContentItemVersionHistoryPage>()
  const [fileHistoryLoading, setFileHistoryLoading] = useState(false)
  const [fileHistoryError, setFileHistoryError] = useState('')
  const [restoreTarget, setRestoreTarget] = useState<DocumentContentItemVersionHistoryItem>()
  const [restoringVersion, setRestoringVersion] = useState(false)
  const [useDesktopViewer, setUseDesktopViewer] = useState(
    () => window.matchMedia('(min-width: 768px)').matches,
  )
  const [error, setError] = useState('')
  const licenseConfigured = Boolean(import.meta.env.VITE_SYNCFUSION_LICENSE_KEY?.trim())
  const selectedPendingFile = pendingFiles.find(pending => pending.item.contentItemId === selectedItem?.contentItemId)
  const pendingFilesRef = useRef(pendingFiles)
  pendingFilesRef.current = pendingFiles
  const pendingPreviewCache = useRef(new Map<string, Partial<ViewerDocument>>())
  const currentFileEditing = Boolean(selectedItem && editingFiles.has(selectedItem.contentItemId))
  const mayEditDocument = !readOnlySnapshot && editEligibility?.allowed === true
  const canEditDocument = Boolean(editLease) && !readOnlySnapshot
  useEffect(() => {
    pdfDrafts.current.clear()
    officeDrafts.current.clear()
    setEditingFiles(new Set())
    setMetadataDraft(undefined)
    pendingPreviewCache.current.clear()
    pendingFilesRef.current = []
    setPendingFiles([])
    dirtyContentItemIdsRef.current.clear()
    setDirtyContentItemIds(new Set())
    setHasUnsavedChanges(false)
    setEditLease(undefined)
    setCollaborationStatus(undefined)
    setEditEligibility(undefined)
    setEligibilityError('')
    setCollaborationError('')
    setCollaborationNotice('')
    collaborationLeaveRequested.current = false
  }, [documentId])

  useEffect(() => {
    editLeaseRef.current = editLease
  }, [editLease?.leaseId])

  const applyCollaborationStatus = useCallback((status: DocumentCollaborationStatus) => {
    setCollaborationStatus(status)

    const currentLease = editLeaseRef.current
    const activeLease = status.activeEditor
    if (activeLease?.sessionId === collaborationSessionId.current) {
      if (currentLease?.leaseId !== activeLease.leaseId) {
        setResourcesReady(false)
        setViewerReady(false)
        setViewerInstance(value => value + 1)
        editLeaseRef.current = activeLease
        setEditLease(activeLease)
        setCollaborationError('')
        setCollaborationNotice('Editing session restored after refresh.')
      }
    } else if (currentLease && activeLease?.leaseId !== currentLease.leaseId) {
      setResourcesReady(false)
      setViewerReady(false)
      setViewerInstance(value => value + 1)
      editLeaseRef.current = undefined
      setEditLease(undefined)
      setCollaborationNotice('Your editing session ended. The document is now view only.')
    }
  }, [])

  const refreshCollaborationStatus = useCallback(async () => {
    if (!documentId || readOnlySnapshot) return
    const status = await workspace.api.get<DocumentCollaborationStatus>(
      `/api/documents/${documentId}/collaboration`,
    )
    applyCollaborationStatus(status)
  }, [applyCollaborationStatus, documentId, readOnlySnapshot, workspace.api])

  const leaveViewerPresence = useCallback(async () => {
    if (!documentId || readOnlySnapshot || collaborationLeaveRequested.current) return
    collaborationLeaveRequested.current = true
    collaborationRequestController.current?.abort()
    try {
      await workspace.api.request<void>(
        `/api/documents/${documentId}/collaboration/view/${collaborationSessionId.current}`,
        { method: 'DELETE', keepalive: true },
      )
    } catch {
      // Expiry remains the fallback for a closed browser or unavailable network.
    }
  }, [documentId, readOnlySnapshot, workspace.api])

  useEffect(() => {
    if (!documentId || readOnlySnapshot) return
    let disposed = false
    const streamController = new AbortController()
    collaborationRequestController.current = streamController
    const heartbeat = async () => {
      try {
        const status = await workspace.api.postJson<DocumentCollaborationStatus>(
          `/api/documents/${documentId}/collaboration/view`,
          { sessionId: collaborationSessionId.current },
          streamController.signal,
        )
        if (!disposed) applyCollaborationStatus(status)
      } catch {
        // Presence is advisory. Document viewing continues if a heartbeat is temporarily unavailable.
      }
    }
    const loadEligibility = async () => {
      try {
        const eligibility = await workspace.api.get<DocumentEditEligibility>(
          `/api/documents/${documentId}/collaboration/edit-eligibility`,
          streamController.signal,
        )
        if (!disposed) {
          setEditEligibility(eligibility)
          setEligibilityError('')
        }
      } catch {
        if (!disposed && !streamController.signal.aborted) {
          setEditEligibility(undefined)
          setEligibilityError('Unable to check editing permissions. Retrying automatically.')
        }
      }
    }
    const refreshStatus = async () => {
      try {
        await refreshCollaborationStatus()
      } catch {
        // Live presence is advisory; the heartbeat and next reconciliation retry it.
      }
    }
    const streamLiveChanges = async () => {
      while (!disposed) {
        try {
          await workspace.api.stream(
            `/api/documents/${documentId}/collaboration/stream`,
            event => { if (event === 'changed') void refreshStatus() },
            streamController.signal,
          )
        } catch {
          if (disposed || streamController.signal.aborted) return
        }
        if (!disposed) await new Promise(resolve => window.setTimeout(resolve, 3_000))
      }
    }
    void heartbeat()
    void loadEligibility()
    void streamLiveChanges()
    const heartbeatTimer = window.setInterval(() => {
      void heartbeat()
      void loadEligibility()
    }, 30_000)
    const reconciliationTimer = window.setInterval(() => void refreshStatus(), 10_000)
    return () => {
      disposed = true
      streamController.abort()
      window.clearInterval(heartbeatTimer)
      window.clearInterval(reconciliationTimer)
      if (collaborationRequestController.current === streamController)
        collaborationRequestController.current = undefined
      if (!collaborationLeaveRequested.current) {
        collaborationLeaveRequested.current = true
        void workspace.api.request<void>(
          `/api/documents/${documentId}/collaboration/view/${collaborationSessionId.current}`,
          { method: 'DELETE', keepalive: true },
        ).catch(() => undefined)
      }
    }
  }, [applyCollaborationStatus, documentId, readOnlySnapshot, refreshCollaborationStatus, workspace.api])

  useEffect(() => {
    if (!documentId || !editLease) return
    let disposed = false
    const heartbeat = async () => {
      try {
        const renewed = await workspace.api.putJson<DocumentEditLease>(
          `/api/documents/${documentId}/collaboration/edit-lease/${editLease.leaseId}/heartbeat`,
          { sessionId: collaborationSessionId.current },
        )
        if (!disposed) setEditLease(renewed)
      } catch (value) {
        if (!disposed) {
          setEditLease(undefined)
          setCollaborationError(
            `The document edit lock could not be renewed. ${value instanceof Error ? value.message : 'Reopen editing to retry.'}`,
          )
        }
      }
    }
    const timer = window.setInterval(heartbeat, 30_000)
    void heartbeat()
    return () => {
      disposed = true
      window.clearInterval(timer)
    }
  }, [documentId, editLease?.leaseId, workspace.api])
  useEffect(() => {
    inspectorTabResolved.current = false
    setInspectorTab('work')
    setInspectorOpen(!standalone && !readOnlySnapshot)
  }, [documentId, readOnlySnapshot, standalone])

  const refreshViewerLayout = useCallback(() => {
    const instance = viewer.current
    if (!instance) return

    // Syncfusion applies a 500px desktop minimum to its root. The compound
    // viewer must be allowed to follow the percentage height of its host.
    // Do not force a pixel height here; that interrupts Syncfusion's toolbar
    // layout when the viewer processes pointer events.
    instance.element.style.minHeight = '0px'
    instance.updateViewerContainer()
  }, [])

  const editLeaseHeaders = useCallback((): Record<string, string> => {
    const lease = editLeaseRef.current
    if (!lease) throw new Error('The document edit lock is no longer available.')
    return {
      'X-Document-Edit-Lease-Id': lease.leaseId,
      'X-Document-Session-Id': collaborationSessionId.current,
    }
  }, [])

  const postEditForm = useCallback(<T,>(path: string, form: FormData) =>
    workspace.api.request<T>(path, {
      method: 'POST',
      body: form,
      headers: editLeaseHeaders(),
    }), [editLeaseHeaders, workspace.api])

  const postEditJson = useCallback(<T,>(path: string, value: unknown) =>
    workspace.api.request<T>(path, {
      method: 'POST',
      body: JSON.stringify(value),
      headers: { 'Content-Type': 'application/json', ...editLeaseHeaders() },
    }), [editLeaseHeaders, workspace.api])

  const enterEditMode = useCallback(async () => {
    if (acquisitionPending.current) return false
    if (editLeaseRef.current) return true
    if (!documentId || !manifest?.version.versionId || acquisitionPending.current || !mayEditDocument) return false
    acquisitionPending.current = true
    setEnteringEditMode(true)
    setCollaborationError('')
    setCollaborationNotice('')
    try {
      const acquisition = await workspace.api.postJson<DocumentEditLeaseAcquisition>(
        `/api/documents/${documentId}/collaboration/edit-lease`,
        {
          sessionId: collaborationSessionId.current,
          baseDocumentVersionId: manifest.version.versionId,
        },
      )
      editLeaseRef.current = acquisition.lease
      setEditLease(acquisition.lease)
      setCollaborationStatus(current => current
        ? { ...current, activeEditor: acquisition.lease }
        : { otherViewerCount: 0, otherViewers: [], activeEditor: acquisition.lease })
      return true
    } catch (value) {
      if (value instanceof ApiError && value.code === 'DocumentBeingEdited') {
        setCollaborationNotice(value.message)
        void refreshCollaborationStatus().catch(() => undefined)
      } else {
        setCollaborationError(
          value instanceof Error ? value.message : 'The document could not be opened for editing.',
        )
      }
    } finally {
      acquisitionPending.current = false
      setEnteringEditMode(false)
    }
    return false
  }, [documentId, mayEditDocument, manifest?.version.versionId, readOnlySnapshot, refreshCollaborationStatus, workspace.api])

  const releaseEditLease = useCallback(async (reason: 'Saved' | 'Closed' | 'Cancelled' | 'Released') => {
    if (!documentId || !editLease) return
    try {
      await workspace.api.request<void>(
        `/api/documents/${documentId}/collaboration/edit-lease/${editLease.leaseId}`,
        {
          method: 'DELETE',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            sessionId: collaborationSessionId.current,
            reason,
          }),
        },
      )
    } finally {
      setResourcesReady(false)
      setViewerReady(false)
      setViewerInstance(value => value + 1)
      editLeaseRef.current = undefined
      setEditingFiles(new Set())
    setMetadataDraft(undefined)
    pendingPreviewCache.current.clear()
    pendingFilesRef.current = []
    setPendingFiles([])
      setEditLease(undefined)
      setCollaborationStatus(current => current ? { ...current, activeEditor: undefined } : current)
    }
  }, [documentId, editLease, workspace.api])

  const cancelMetadataEditing = async () => {
    if (acquisitionPending.current || savingChanges || addingItem || reordering) return
    acquisitionPending.current = true
    setEnteringEditMode(true)
    try {
      await cancelMetadataUpdate({
        activeFileEditors: editingFiles.size,
        dirtyFiles: dirtyContentItemIdsRef.current.size,
        fileDrafts: pdfDrafts.current.size + officeDrafts.current.size,
        pendingFiles: pendingFilesRef.current.length,
        viewerEdited: viewer.current?.isDocumentEdited === true,
      }, {
        releaseLease: async () => {
          const lease = editLeaseRef.current
          if (!documentId || !lease) return
          await workspace.api.request<void>(`/api/documents/${documentId}/collaboration/edit-lease/${lease.leaseId}`, {
            method: 'DELETE', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ sessionId: collaborationSessionId.current, reason: 'Cancelled' }),
          })
          editLeaseRef.current = undefined
          setEditLease(undefined)
          setCollaborationStatus(current => current ? { ...current, activeEditor: undefined } : current)
        },
        discardMetadata: hasOtherChanges => {
          setMetadataDraft(undefined)
          setHasUnsavedChanges(hasOtherChanges)
          setSaveStatus(undefined)
        },
      })
    } finally {
      acquisitionPending.current = false
      setEnteringEditMode(false)
    }
  }

  const keepViewerToolbarVisible = useCallback(() => {
    if (!useDesktopViewer) return
    requestAnimationFrame(() => {
      viewer.current?.toolbarModule?.showToolbar(true)
    })
  }, [useDesktopViewer])

  const loadContentPage = useCallback(async (
    cursor?: DocumentContentCursor,
    requestedSearch = search,
  ) => {
    if (!documentId) return undefined
    const parameters = new URLSearchParams({ take: String(contentPageSize) })
    if (historicalVersionId) parameters.set('documentVersionId', historicalVersionId)
    if (requestedSearch.trim()) parameters.set('search', requestedSearch.trim())
    if (cursor) {
      parameters.set('afterOrdinal', String(cursor.ordinal))
      parameters.set('afterId', cursor.contentItemId)
    }
    const page = await workspace.api.get<DocumentContentItemPage>(
      `/api/documents/${documentId}/content-items?${parameters}`,
    )
    return page
  }, [documentId, historicalVersionId, search, workspace.api])

  const loadDocumentShell = useCallback(async () => {
    if (!documentId) {
      setError('The document identifier is missing.')
      setLoadingShell(false)
      return
    }

    setLoadingShell(true)
    setError('')
    try {
      const manifestQuery = historicalVersionId ? `?versionId=${historicalVersionId}` : ''
      const itemQuery = historicalVersionId ? `?documentVersionId=${historicalVersionId}` : ''
      const loadedManifest = await workspace.api.get<DocumentManifest>(
        `/api/documents/${documentId}${manifestQuery}`,
      )
      let page: DocumentContentItemPage | undefined
      let requestedItem: DocumentContentItem | undefined
      try {
        [page, requestedItem] = await Promise.all([
          loadContentPage(undefined, search),
          requestedContentItemId
            ? workspace.api.get<DocumentContentItem>(
                `/api/documents/${documentId}/content-items/${requestedContentItemId}${itemQuery}`,
              )
            : Promise.resolve(undefined),
        ])
      } catch (value) {
        if (!historicalVersionId) throw value
      }

      const legacyArtifact = historicalVersionId && !page?.items.length
        ? loadedManifest.artifacts.find(value => value.artifactType === 'Original')
          || loadedManifest.artifacts[0]
        : undefined
      if (legacyArtifact) {
        const legacyItem: DocumentContentItem = {
          contentItemId: legacyArtifact.artifactId,
          documentId,
          contentItemVersionId: loadedManifest.version.versionId,
          documentVersionId: loadedManifest.version.versionId,
          artifactId: legacyArtifact.artifactId,
          name: legacyArtifact.originalFileName,
          mediaType: legacyArtifact.mediaType,
          sizeBytes: legacyArtifact.sizeBytes,
          plaintextSha256: legacyArtifact.plaintextSha256,
          ordinal: 0,
          status: 'Active',
          versionNumber: loadedManifest.version.versionNumber,
          createdAt: legacyArtifact.createdAt,
          updatedAt: legacyArtifact.createdAt,
        }
        page = {
          items: [legacyItem],
          total: 1,
          take: contentPageSize,
        }
        requestedItem = legacyItem
      }

      setManifest(loadedManifest)
      setContentPage(page)
      setUsesLegacyArtifact(Boolean(legacyArtifact))
      setLoadMoreError('')
      setSelectedItem(current => {
        const retained = page?.items.find(item => item.contentItemId === current?.contentItemId)
        return pendingFilesRef.current.find(pending => pending.item.contentItemId === current?.contentItemId)?.item || retained || requestedItem || page?.items[0]
      })
    } catch (value) {
      setError(value instanceof Error ? value.message : 'The document could not be opened.')
    } finally {
      setLoadingShell(false)
    }
  }, [
    documentId,
    historicalVersionId,
    loadContentPage,
    requestedContentItemId,
    search,
    workspace.api,
  ])

  const automaticShellKey = `${documentId || ''}|${historicalVersionId || ''}|${requestedContentItemId || ''}|${search}`
  useEffect(() => {
    if (automaticallyLoadedShellKey.current === automaticShellKey) return
    automaticallyLoadedShellKey.current = automaticShellKey
    void loadDocumentShell()
  }, [automaticShellKey, loadDocumentShell])

  useEffect(() => {
    activeSearchRef.current = search
  }, [search])

  const loadMoreContent = useCallback(async () => {
    const cursor = contentPage?.nextCursor
    if (!cursor || loadingMoreRef.current) return

    const requestedSearch = search
    loadingMoreRef.current = true
    setLoadingMore(true)
    setLoadMoreError('')
    try {
      const nextPage = await loadContentPage(cursor, requestedSearch)
      if (!nextPage || activeSearchRef.current !== requestedSearch) return

      setContentPage(current => {
        if (!current) return nextPage
        const itemsById = new Map<string, DocumentContentItem>()
        for (const item of [...current.items, ...nextPage.items]) {
          itemsById.set(item.contentItemId, item)
        }
        const items = Array.from(itemsById.values())
          .sort((left, right) =>
            left.ordinal - right.ordinal
            || left.contentItemId.localeCompare(right.contentItemId))
        return {
          ...nextPage,
          items,
          total: nextPage.total,
        }
      })
    } catch (value) {
      setLoadMoreError(
        value instanceof Error ? value.message : 'More document files could not be loaded.',
      )
    } finally {
      loadingMoreRef.current = false
      setLoadingMore(false)
    }
  }, [contentPage?.nextCursor, loadContentPage, search])

  useEffect(() => {
    const root = navigatorRail.current
    const target = loadMoreSentinel.current
    if (!root || !target || !contentPage?.nextCursor || typeof IntersectionObserver === 'undefined') {
      return
    }

    const observer = new IntersectionObserver(
      entries => {
        if (entries.some(entry => entry.isIntersecting)) void loadMoreContent()
      },
      { root, rootMargin: '0px 0px 120px', threshold: 0.01 },
    )
    observer.observe(target)
    return () => observer.disconnect()
  }, [contentPage?.nextCursor, loadMoreContent])

  useEffect(() => {
    const query = window.matchMedia('(min-width: 768px)')
    const updateViewerMode = () => setUseDesktopViewer(query.matches)

    query.addEventListener('change', updateViewerMode)
    return () => query.removeEventListener('change', updateViewerMode)
  }, [])

  useEffect(() => {
    const host = viewerHost.current
    if (!host || typeof ResizeObserver === 'undefined') return

    let animationFrame = 0
    const observer = new ResizeObserver(() => {
      cancelAnimationFrame(animationFrame)
      animationFrame = requestAnimationFrame(refreshViewerLayout)
    })
    observer.observe(host)
    return () => {
      cancelAnimationFrame(animationFrame)
      observer.disconnect()
    }
  }, [refreshViewerLayout, viewerInstance])

  useEffect(() => {
    if (!documentId || !manifest || !selectedItem || savingChanges) return
    let cancelled = false
    const abort = new AbortController()

    const loadSelectedItem = async () => {
      pdfInitializationRetryCount.current = 0
      setLoadingItem(true)
      setError('')
      setResourcesReady(false)
      setViewerReady(false)
      setHasUnsavedChanges(dirtyContentItemIdsRef.current.size > 0 || pendingFilesRef.current.length > 0 || metadataDraft?.changed === true)
      setSignatureAdded(false)
      setSignatureFields([])
      setSaveStatus(undefined)
      setViewerInstance(value => value + 1)
      try {
        const pending = pendingFilesRef.current.find(value => value.item.contentItemId === selectedItem.contentItemId)
        if (pending) {
          const id = pending.item.contentItemId
          const path = `/api/documents/${documentId}/pending-files`
          const request = <T,>(mode: string, metadataOnly = false) => workspace.api.request<T>(`${path}/${mode}`, {
            method: 'POST', headers: editLeaseHeaders(), body: pendingFileForm(pending, metadataOnly), signal: abort.signal,
          })
          const binary = (mode: string) => workspace.api.postDownload(`${path}/${mode}`, pendingFileForm(pending), editLeaseHeaders(), abort.signal)
          const options = await request<{ capabilities: DocumentCapabilityDecision; route: ViewerRouteDecision }>('options', true)
          if (!options.route.allowed) throw new Error(options.route.failureReason || 'Preview is not available for this file.')
          let preview: ViewerDocument = { ...options }
          const cached = pendingPreviewCache.current.get(id)
          const copySource = /\.(jpe?g|png|bmp|gif|webp|ico|svg|tiff?|ccit|msg|eml)$/i.test(pending.file.name)
          if (copySource && currentFileEditing) {
            const pdfOptions = await request<typeof options>('pdf-options', true)
            if (!pdfOptions.route.allowed) throw new Error(pdfOptions.route.failureReason || 'PDF editing is not available.')
            const previous = pdfDrafts.current.get(id)
            const blob = previous?.blob ?? await binary('pdf')
            if (cancelled) return
            const fileName = pending.file.name.replace(/\.[^.]+$/, '') + '.pdf'
            pdfDrafts.current.set(id, { blob, fileName })
            dirtyContentItemIdsRef.current.add(id)
            setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
            preview = { ...pdfOptions, objectUrl: URL.createObjectURL(blob), pdfCopyName: fileName,
              notice: 'Editing a pending PDF copy. The original source will be preserved when you save.' }
          } else if (/\.(tiff?|ccit|msg|eml)$/i.test(pending.file.name)) {
            const sourcePreview = cached?.sourcePreview ?? await request<SourcePreview>('preview')
            if (cancelled) return
            pendingPreviewCache.current.set(id, { sourcePreview })
            preview.sourcePreview = sourcePreview
          } else if (['SyncfusionDocument', 'SyncfusionSpreadsheet'].includes(options.capabilities.handler)) {
            const officePreview = officeDrafts.current.get(id)?.preview ?? cached?.officePreview ?? await request<OfficePreviewPayload>('preview')
            if (cancelled) return
            pendingPreviewCache.current.set(id, { officePreview })
            preview.officePreview = officePreview
          } else if (['SyncfusionPdf', 'BrowserImage', 'BrowserVideo', 'BrowserText'].includes(options.capabilities.handler)) {
            const blob = pdfDrafts.current.get(id)?.blob ?? (/\.svg$/i.test(pending.file.name) ? await binary('preview') : pending.file)
            const textContent = options.capabilities.handler === 'BrowserText' ? await blob.text() : undefined
            if (cancelled) return
            preview.objectUrl = URL.createObjectURL(blob)
            preview.textContent = textContent
          } else throw new Error('Preview is unavailable for this pending format. You can remove it or save the original file.')
          if (cancelled) { if (preview.objectUrl) URL.revokeObjectURL(preview.objectUrl); return }
          setDocument(preview)
          return
        }
        const capabilityParameters = new URLSearchParams()
        if (!usesLegacyArtifact) {
          capabilityParameters.set('contentItemId', selectedItem.contentItemId)
        }
        if (historicalVersionId) capabilityParameters.set('versionId', historicalVersionId)
        let capabilities = await workspace.api.get<DocumentCapabilityDecision>(
          `/api/documents/${documentId}/capabilities?${capabilityParameters}`,
        )
        const room = workspace.bootstrap?.rooms.find(value => value.roomId === manifest.document.roomId)
          || workspace.bootstrap?.rooms.find(value => value.roomId === workspace.selection?.roomId)
        let route = await workspace.api.postJson<ViewerRouteDecision>(
          `/api/documents/${documentId}/viewer-route`,
          {
            operation: 'View',
            versionId: selectedItem.documentVersionId,
            artifactId: selectedItem.artifactId,
            deploymentId: room?.deploymentId,
          },
        )
        if (!route.allowed) {
          throw new Error(route.failureReason || 'This file cannot be opened.')
        }
        let emailInfo = await workspace.api.get<{ sourceName?: string; sourceArtifactId?: string; extracted: boolean }>(
          `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/email-info`,
        )
        let emailSourceId = /\.(msg|eml)$/i.test(selectedItem.name) ? selectedItem.artifactId : undefined
        const isCopySource = /\.(jpe?g|png|bmp|gif|webp|ico|svg|tiff?|ccit|msg|eml)$/i.test(selectedItem.name)
        if (isCopySource && (currentFileEditing || /\.(tiff?|ccit|msg|eml)$/i.test(selectedItem.name))) {
          if (currentFileEditing && editLeaseRef.current && !historicalVersionId) {
            if (!capabilities.actions.edit.allowed || !capabilities.actions.createVersion.allowed)
              throw new Error('PDF-copy editing is disabled for this file by the effective format policy.')
            const options = await workspace.api.request<{ capabilities: DocumentCapabilityDecision; route: ViewerRouteDecision }>(
              `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/pdf-copy-options`,
              { method: 'POST', headers: editLeaseHeaders() },
            )
            const previous = pdfDrafts.current.get(selectedItem.contentItemId)
            const blob = previous?.blob ?? await workspace.api.postDownload(
              `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/pdf-copy`, {}, editLeaseHeaders(),
            )
            if (cancelled) return
            const fileName = selectedItem.name.replace(/\.[^.]+$/, '') + '.pdf'
            pdfDrafts.current.set(selectedItem.contentItemId, { blob, fileName })
            dirtyContentItemIdsRef.current.add(selectedItem.contentItemId)
            setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
            setHasUnsavedChanges(true)
            capabilities = options.capabilities
            route = options.route
            const objectUrl = URL.createObjectURL(blob)
            setDocument(current => {
              if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
              return { capabilities, route, emailInfo, emailSourceId, objectUrl, pdfCopyName: fileName,
                notice: /\.(msg|eml)$/i.test(selectedItem.name)
                  ? 'Editing a PDF of the email body and inline images. Attachments remain separate files; the original email is preserved.'
                  : 'Editing a PDF copy. Save to make it the default view for everyone; the original image remains available.' }
            })
            return
          }
          const sourcePreview = await workspace.api.get<SourcePreview>(
            `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/source-preview`,
          )
          if (cancelled) return
          setDocument(current => {
            if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
            return { capabilities, route, emailInfo, emailSourceId, sourcePreview }
          })
          return
        }
        const syncfusionPdf = route.provider === 'Syncfusion'
          && capabilities.handler === 'SyncfusionPdf'
        const syncfusionOffice = route.provider === 'Syncfusion'
          && ['SyncfusionDocument', 'SyncfusionSpreadsheet'].includes(capabilities.handler)
        const browserNative = route.provider === 'Browser'
          && ['BrowserImage', 'BrowserText', 'BrowserVideo', 'BrowserArchive'].includes(capabilities.handler)
        if (!syncfusionPdf && !syncfusionOffice && !browserNative) {
          throw new Error(`The ${capabilities.displayName} viewer is not available in this milestone.`)
        }

        if (syncfusionOffice) {
          if (!licenseConfigured) {
            setDocument(current => {
              if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
              return { capabilities, route }
            })
            return
          }
          const officePreview = officeDrafts.current.get(selectedItem.contentItemId)?.preview ?? await workspace.api.postJson<OfficePreviewPayload>(
            `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/office-preview`,
            {},
          )
          if (cancelled) return
          setDocument(current => {
            if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
            return { capabilities, route, emailInfo, officePreview }
          })
          return
        }

        if (capabilities.handler === 'BrowserArchive') {
          const archiveEntries = await workspace.api.get<ArchiveEntryPage>(
            `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/archive-entries?take=200`,
          )
          if (cancelled) return
          setDocument(current => {
            if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
            return { capabilities, route, archiveEntries }
          })
          return
        }

        const artifactRepresentation = capabilities.handler === 'BrowserImage' ? 'preview' : 'content'
        const draft = !historicalVersionId && capabilities.handler === 'SyncfusionPdf'
          ? pdfDrafts.current.get(selectedItem.contentItemId)
          : undefined
        const blob = draft?.blob ?? await workspace.api.download(
          `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/${artifactRepresentation}`,
        )
        if (cancelled) return
        const objectUrl = URL.createObjectURL(blob)
        const textContent = capabilities.handler === 'BrowserText'
          ? await blob.text()
          : undefined
        if (cancelled) {
          URL.revokeObjectURL(objectUrl)
          return
        }
        const sourceOriginal = syncfusionPdf
          ? await workspace.api.get<{ artifactId: string; name: string }>(
              `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/pdf-source`,
            )
          : undefined
        if (sourceOriginal?.artifactId && /\.(msg|eml)$/i.test(sourceOriginal.name)) {
          emailSourceId = sourceOriginal.artifactId
          const originalInfo = await workspace.api.get<{ extracted: boolean }>(
            `/api/documents/${documentId}/artifacts/${emailSourceId}/email-info`,
          )
          emailInfo = { ...emailInfo, extracted: originalInfo.extracted }
        }
        if (cancelled) { URL.revokeObjectURL(objectUrl); return }
        setDocument(current => {
          if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
          return { capabilities, route, emailInfo, emailSourceId, objectUrl, textContent, sourceOriginal }
        })
      } catch (value) {
        if (!cancelled) {
          setDocument(current => {
            if (current?.objectUrl) URL.revokeObjectURL(current.objectUrl)
            return undefined
          })
          setError(value instanceof Error ? value.message : 'The selected file could not be opened.')
        }
      } finally {
        if (!cancelled) setLoadingItem(false)
      }
    }

    void loadSelectedItem()
    return () => { cancelled = true; abort.abort() }
  }, [
    currentFileEditing,
    savingChanges,
    editLeaseHeaders,
    documentId,
    historicalVersionId,
    licenseConfigured,
    manifest,
    selectedItem,
    usesLegacyArtifact,
    workspace.api,
    workspace.bootstrap?.rooms,
    workspace.selection?.roomId,
  ])

  useEffect(() => {
    if (document?.capabilities.handler !== 'SyncfusionPdf'
      || !resourcesReady
      || !document.objectUrl
      || !viewer.current) return
    viewer.current.load(document.objectUrl, '')
  }, [document?.capabilities.handler, document?.objectUrl, resourcesReady])

  useEffect(() => {
    if (!viewerReady) return
    const updateEditedState = () => {
      if (viewer.current?.isDocumentEdited && selectedItem) {
        dirtyContentItemIdsRef.current.add(selectedItem.contentItemId)
        setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
        setHasUnsavedChanges(true)
      }
    }
    const timer = window.setInterval(updateEditedState, 400)
    return () => window.clearInterval(timer)
  }, [selectedItem, viewerReady, viewerInstance])

  useEffect(() => {
    if (!hasUnsavedChanges) return
    const warnBeforeLeaving = (event: BeforeUnloadEvent) => {
      event.preventDefault()
      event.returnValue = ''
    }
    window.addEventListener('beforeunload', warnBeforeLeaving)
    return () => window.removeEventListener('beforeunload', warnBeforeLeaving)
  }, [hasUnsavedChanges])

  useEffect(() => () => {
    if (document?.objectUrl) URL.revokeObjectURL(document.objectUrl)
  }, [document?.objectUrl])

  const submitSearch = (event: FormEvent) => {
    event.preventDefault()
    setSearch(searchInput.trim())
  }

  const uploadFiles = async (files: globalThis.File[]) => {
    if (!files.length || !documentId || savingChanges || acquisitionPending.current) return
    if (!await enterEditMode()) return
    setPendingFiles(current => [...current, ...files.map(file => createPendingFile(file, documentId, manifest!.version.versionId))])
    setHasUnsavedChanges(true)
    setUploadMessage('Files added to this draft. Save to add them to the document.')
  }

  const addContentItem = async (event: ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(event.target.files ?? [])
    event.target.value = ''
    await uploadFiles(files)
  }

  const selectedContentItems = useMemo(() => {
    if (!contentPage) return []
    return contentPage.items.filter(item => selectedContentItemIds.has(item.contentItemId))
  }, [contentPage, selectedContentItemIds])

  const clearContentSelection = useCallback(() => {
    setSelectedContentItemIds(new Set())
    selectionAnchorId.current = undefined
    setContentContextMenu(undefined)
  }, [])

  const toggleContentSelection = (
    item: DocumentContentItem,
    event: Pick<ReactMouseEvent, 'ctrlKey' | 'metaKey' | 'shiftKey'>,
  ) => {
    const items = contentPage?.items ?? []
    const additive = event.ctrlKey || event.metaKey
    if (event.shiftKey && selectionAnchorId.current) {
      const anchorIndex = items.findIndex(value => value.contentItemId === selectionAnchorId.current)
      const targetIndex = items.findIndex(value => value.contentItemId === item.contentItemId)
      if (anchorIndex >= 0 && targetIndex >= 0) {
        const range = items
          .slice(Math.min(anchorIndex, targetIndex), Math.max(anchorIndex, targetIndex) + 1)
          .map(value => value.contentItemId)
        setSelectedContentItemIds(current => new Set(additive ? [...current, ...range] : range))
        void selectContentItem(item)
        return
      }
    }
    setSelectedContentItemIds(current => {
      const next = new Set(additive ? current : current)
      if (next.has(item.contentItemId)) next.delete(item.contentItemId)
      else next.add(item.contentItemId)
      return next
    })
    selectionAnchorId.current = item.contentItemId
    void selectContentItem(item)
  }

  const openContentContextMenu = (
    event: ReactMouseEvent,
    item: DocumentContentItem,
    position?: { x: number; y: number },
  ) => {
    event.preventDefault()
    event.stopPropagation()
    if (!selectedContentItemIds.has(item.contentItemId)) {
      setSelectedContentItemIds(new Set([item.contentItemId]))
      selectionAnchorId.current = item.contentItemId
    }
    void selectContentItem(item)
    setContentContextMenu({
      x: Math.max(8, Math.min(position?.x ?? event.clientX, window.innerWidth - 220)),
      y: Math.max(8, Math.min(position?.y ?? event.clientY, window.innerHeight - 285)),
      itemId: item.contentItemId,
    })
  }

  useEffect(() => {
    if (!contentContextMenu) return
    const close = () => setContentContextMenu(undefined)
    const closeOnEscape = (event: KeyboardEvent) => { if (event.key === 'Escape') close() }
    window.addEventListener('click', close)
    window.addEventListener('resize', close)
    window.addEventListener('scroll', close, true)
    window.addEventListener('keydown', closeOnEscape)
    return () => {
      window.removeEventListener('click', close)
      window.removeEventListener('resize', close)
      window.removeEventListener('scroll', close, true)
      window.removeEventListener('keydown', closeOnEscape)
    }
  }, [contentContextMenu])

  useEffect(() => clearContentSelection(), [clearContentSelection, documentId, historicalVersionId, search])

  const downloadContentItems = async (items: DocumentContentItem[]) => {
    if (!documentId || items.length === 0) return
    setUploadMessage('Preparing download')
    try {
      const blob = items.length === 1
        ? await workspace.api.download(
            `/api/documents/${documentId}/artifacts/${items[0].artifactId}/content`,
          )
        : await workspace.api.postDownload(
            `/api/documents/${documentId}/content-items/download`,
            { contentItemIds: items.map(item => item.contentItemId) },
          )
      const url = URL.createObjectURL(blob)
      const anchor = window.document.createElement('a')
      anchor.href = url
      anchor.download = items.length === 1 ? items[0].name : `${manifest?.document.name || 'document'}-files.zip`
      anchor.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
      setUploadMessage(items.length === 1 ? 'File downloaded' : `${items.length} files downloaded as ZIP`)
    } catch (value) {
      setUploadMessage(value instanceof Error ? value.message : 'The selected files could not be downloaded.')
    }
  }

  const moveSelectedContentItems = async (direction: 'left' | 'right') => {
    if (!documentId || !contentPage || selectedContentItemIds.size === 0 || search || reordering) return
    const previousItems = contentPage.items
    const reorderedItems = [...previousItems]
    if (direction === 'left') {
      for (let index = 1; index < reorderedItems.length; index++) {
        if (selectedContentItemIds.has(reorderedItems[index].contentItemId)
          && !selectedContentItemIds.has(reorderedItems[index - 1].contentItemId)) {
          ;[reorderedItems[index - 1], reorderedItems[index]] = [reorderedItems[index], reorderedItems[index - 1]]
        }
      }
    } else {
      for (let index = reorderedItems.length - 2; index >= 0; index--) {
        if (selectedContentItemIds.has(reorderedItems[index].contentItemId)
          && !selectedContentItemIds.has(reorderedItems[index + 1].contentItemId)) {
          ;[reorderedItems[index], reorderedItems[index + 1]] = [reorderedItems[index + 1], reorderedItems[index]]
        }
      }
    }
    if (reorderedItems.every((item, index) => item.contentItemId === previousItems[index].contentItemId)) return
    const ordinalSlots = previousItems.map(item => item.ordinal).sort((left, right) => left - right)
    const optimisticItems = reorderedItems.map((item, index) => ({ ...item, ordinal: ordinalSlots[index] }))
    setContentPage(current => current ? { ...current, items: optimisticItems } : current)
    setReordering(true)
    setUploadMessage('Saving file order')
    try {
      await postEditJson(
        `/api/documents/${documentId}/content-items/reorder`,
        { contentItemIds: reorderedItems.map(item => item.contentItemId) },
      )
      setUploadMessage('File order saved')
    } catch (value) {
      setContentPage(current => current ? { ...current, items: previousItems } : current)
      setUploadMessage(value instanceof Error ? value.message : 'The file order could not be saved.')
    } finally {
      setReordering(false)
    }
  }

  const uploadNewFileVersion = async (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0]
    event.target.value = ''
    const target = versionUploadTarget
    setVersionUploadTarget(undefined)
    if (!file || !target || !documentId) return
    setAddingItem(true)
    setUploadMessage(`Uploading a new version of ${target.name}`)
    try {
      const form = new FormData()
      form.append('file', file)
      form.append('contentItemId', target.contentItemId)
      form.append('comment', `Uploaded a new version of ${target.name}`)
      await postEditForm<DocumentManifest>(`/api/documents/${documentId}/versions`, form)
      await loadDocumentShell()
      setUploadMessage(`New version of ${target.name} uploaded`)
    } catch (value) {
      setUploadMessage(value instanceof Error ? value.message : 'The new file version could not be uploaded.')
    } finally {
      setAddingItem(false)
    }
  }

  const removeSelectedContentItems = async () => {
    if (!documentId || removalTargets.length === 0 || removingItems) return
    setRemovingItems(true)
    try {
      await postEditJson<DocumentManifest>(
        `/api/documents/${documentId}/content-items/remove`,
        {
          contentItemIds: removalTargets.map(item => item.contentItemId),
          comment: `Removed ${removalTargets.length} document ${removalTargets.length === 1 ? 'file' : 'files'}`,
        },
      )
      const removedCount = removalTargets.length
      setRemovalTargets([])
      clearContentSelection()
      await loadDocumentShell()
      setUploadMessage(`${removedCount} ${removedCount === 1 ? 'file' : 'files'} removed. Previous versions remain available.`)
    } catch (value) {
      setUploadMessage(value instanceof Error ? value.message : 'The selected files could not be removed.')
    } finally {
      setRemovingItems(false)
    }
  }

  const dragContainsFiles = (event: ReactDragEvent) =>
    Array.from(event.dataTransfer.types).includes('Files')

  const handleFileDragOver = (event: ReactDragEvent<HTMLDivElement>) => {
    if (!mayEditDocument || editingInAnotherSession || !dragContainsFiles(event)) return
    event.preventDefault()
    event.dataTransfer.dropEffect = 'copy'
    setIsFileDragOver(true)
  }

  const handleFileDragLeave = (event: ReactDragEvent<HTMLDivElement>) => {
    if (event.relatedTarget instanceof Node && event.currentTarget.contains(event.relatedTarget)) return
    setIsFileDragOver(false)
  }

  const handleFileDrop = (event: ReactDragEvent<HTMLDivElement>) => {
    if (!mayEditDocument || editingInAnotherSession || !dragContainsFiles(event)) return
    event.preventDefault()
    setIsFileDragOver(false)
    void uploadFiles(Array.from(event.dataTransfer.files))
  }

  const reorderContentItems = async (
    sourceId: string,
    targetId: string,
    placement: 'before' | 'after',
  ) => {
    if (!documentId || sourceId === targetId || !contentPage || search || reordering) return
    const sourceIndex = contentPage.items.findIndex(item => item.contentItemId === sourceId)
    if (sourceIndex < 0 || !contentPage.items.some(item => item.contentItemId === targetId)) return

    const previousItems = contentPage.items
    const reorderedItems = [...previousItems]
    const [movedItem] = reorderedItems.splice(sourceIndex, 1)
    const targetIndex = reorderedItems.findIndex(item => item.contentItemId === targetId)
    if (targetIndex < 0) return
    const insertionIndex = placement === 'after' ? targetIndex + 1 : targetIndex
    reorderedItems.splice(insertionIndex, 0, movedItem)
    const ordinalSlots = previousItems.map(item => item.ordinal).sort((left, right) => left - right)
    const reorderedItemsWithOrdinals = reorderedItems.map((item, index) => ({
      ...item,
      ordinal: ordinalSlots[index],
    }))
    setContentPage(current => current ? {
      ...current,
      items: reorderedItemsWithOrdinals,
      nextCursor: current.nextCursor
        ? toContentCursor(reorderedItemsWithOrdinals[reorderedItemsWithOrdinals.length - 1])
        : undefined,
    } : current)
    setReordering(true)
    setUploadMessage('Saving file order')

    try {
      await postEditJson(
        `/api/documents/${documentId}/content-items/reorder`,
        { contentItemIds: reorderedItems.map(item => item.contentItemId) },
      )
      if (selectedItem) {
        const refreshedSelection = reorderedItemsWithOrdinals.find(
          item => item.contentItemId === selectedItem.contentItemId,
        )
        if (refreshedSelection) setSelectedItem(refreshedSelection)
      }
      setUploadMessage('File order saved')
    } catch (value) {
      setContentPage(current => current ? { ...current, items: previousItems } : current)
      setUploadMessage(value instanceof Error ? value.message : 'The file order could not be saved.')
    } finally {
      draggedContentItemIdRef.current = undefined
      setDraggedContentItemId(undefined)
      setDropTargetContentItemId(undefined)
      setDropPlacement(undefined)
      setReordering(false)
    }
  }

  const beginNavigatorResize = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (event.button !== 0 || window.matchMedia('(max-width: 720px)').matches) return
    event.preventDefault()
    const startY = event.clientY
    const startHeight = navigatorHeight
    const maximumHeight = Math.min(maximumNavigatorHeight, window.innerHeight - 260)
    const previousCursor = window.document.body.style.cursor
    const previousUserSelect = window.document.body.style.userSelect
    window.document.body.style.cursor = 'row-resize'
    window.document.body.style.userSelect = 'none'

    const resize = (pointerEvent: globalThis.PointerEvent) => {
      const nextHeight = startHeight + startY - pointerEvent.clientY
      setNavigatorHeight(Math.max(
        minimumNavigatorHeight,
        Math.min(maximumHeight, nextHeight),
      ))
    }
    const stop = () => {
      window.document.body.style.cursor = previousCursor
      window.document.body.style.userSelect = previousUserSelect
      window.removeEventListener('pointermove', resize)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
      viewer.current?.updateViewerContainer()
    }

    window.addEventListener('pointermove', resize)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
  }

  const beginInspectorResize = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (event.button !== 0 || window.matchMedia('(max-width: 720px)').matches) return
    event.preventDefault()
    const startX = event.clientX
    const startWidth = inspectorWidth
    const availableWidth = Math.max(minimumInspectorWidth, window.innerWidth - 520)
    const maximumWidth = Math.min(maximumInspectorWidth, availableWidth)
    const previousCursor = window.document.body.style.cursor
    const previousUserSelect = window.document.body.style.userSelect
    let latestWidth = startWidth
    window.document.body.style.cursor = 'col-resize'
    window.document.body.style.userSelect = 'none'

    const resize = (pointerEvent: globalThis.PointerEvent) => {
      const nextWidth = startWidth + startX - pointerEvent.clientX
      latestWidth = Math.max(minimumInspectorWidth, Math.min(maximumWidth, nextWidth))
      setInspectorWidth(latestWidth)
    }
    const stop = () => {
      window.document.body.style.cursor = previousCursor
      window.document.body.style.userSelect = previousUserSelect
      window.removeEventListener('pointermove', resize)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
      window.localStorage.setItem('contentverse.documentInspectorWidth', String(latestWidth))
      viewer.current?.updateViewerContainer()
    }

    window.addEventListener('pointermove', resize)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
  }

  const markViewerChanged = useCallback(() => {
    if (selectedItem) {
      dirtyContentItemIdsRef.current.add(selectedItem.contentItemId)
      setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
    }
    setHasUnsavedChanges(true)
    setSaveStatus(undefined)
  }, [selectedItem])

  const captureCurrentPdfDraft = useCallback(async () => {
    const currentItem = selectedItem
    if (!viewerReady) return
    if (currentItem && document?.officePreview && dirtyContentItemIdsRef.current.has(currentItem.contentItemId)) {
      const model = document.capabilities.handler === 'SyncfusionSpreadsheet' ? await spreadsheetViewer.current?.serialize() : wordViewer.current?.serialize()
      if (!model) throw new Error('The Office draft could not be preserved.')
      const content = typeof model === 'string' ? JSON.parse(model) : ('jsonObject' in model ? model.jsonObject : model)
      officeDrafts.current.set(currentItem.contentItemId, { model, preview: { ...document.officePreview, content }, artifactId: currentItem.artifactId, fileName: currentItem.name })
      return
    }
    const currentViewer = viewer.current
    if (!currentItem || !currentViewer || document?.capabilities.handler !== 'SyncfusionPdf') return
    if (!currentViewer.isDocumentEdited &&
      !dirtyContentItemIdsRef.current.has(currentItem.contentItemId)) return

    const blob = await currentViewer.saveAsBlob()
    pdfDrafts.current.set(currentItem.contentItemId, { blob, fileName: document?.pdfCopyName ?? currentItem.name })
    dirtyContentItemIdsRef.current.add(currentItem.contentItemId)
    setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
    setHasUnsavedChanges(true)
  }, [document?.capabilities.handler, document?.officePreview, document?.pdfCopyName, selectedItem, viewerReady])

  const selectContentItem = useCallback(async (item: DocumentContentItem) => {
    if (item.contentItemId === selectedItem?.contentItemId || switchingContentItem.current || savingChanges) return
    switchingContentItem.current = true
    try {
      await captureCurrentPdfDraft()
      setDocument(undefined)
      setViewerReady(false)
      setSelectedItem(item)
    } catch (value) {
      setSaveStatus({
        message: value instanceof Error ? value.message : 'The current PDF draft could not be preserved.',
        error: true,
      })
    } finally {
      switchingContentItem.current = false
    }
  }, [captureCurrentPdfDraft, document?.capabilities.handler, hasUnsavedChanges, savingChanges, selectedItem?.contentItemId])

  const removePendingFile = (pending: PendingFile) => {
    const id = pending.item.contentItemId
    const remaining = pendingFiles.filter(value => value !== pending)
    pdfDrafts.current.delete(id)
    officeDrafts.current.delete(id)
    pendingPreviewCache.current.delete(id)
    dirtyContentItemIdsRef.current.delete(id)
    setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
    setEditingFiles(current => { const next = new Set(current); next.delete(id); return next })
    pendingFilesRef.current = remaining
    setPendingFiles(remaining)
    if (selectedItem?.contentItemId === id) {
      setDocument(undefined)
      setViewerReady(false)
      setSelectedItem(remaining.at(-1)?.item ?? contentPage?.items.at(-1))
    }
    setHasUnsavedChanges(remaining.length > 0 || dirtyContentItemIdsRef.current.size > 0 || metadataDraft?.changed === true)
  }

  const refreshLoadedContentItem = async (contentItemId: string) => {
    const currentItems = contentPage?.items ?? []
    const itemIndex = currentItems.findIndex(item => item.contentItemId === contentItemId)
    const cursor = itemIndex > 0 ? toContentCursor(currentItems[itemIndex - 1]) : undefined
    const refreshedPage = await loadContentPage(cursor, search)
    const refreshedItem = refreshedPage?.items.find(
      item => item.contentItemId === contentItemId,
    )
    if (!refreshedItem) return undefined

    setContentPage(current => current ? {
      ...current,
      total: refreshedPage?.total ?? current.total,
      items: current.items.map(item =>
        item.contentItemId === contentItemId ? refreshedItem : item),
    } : current)
    return refreshedItem
  }

  const saveCurrentPdf = async (_workflowWorkItemId?: string): Promise<DocumentManifest | undefined> => {
    if (!documentId || !selectedItem || savingChanges || acquisitionPending.current) return
    if (!editLease) {
      setSaveStatus({ message: 'Enter edit mode before saving changes.', error: true })
      return
    }

    setSavingChanges(true)
    setSaveStatus(undefined)
    let committed = false
    try {
      await captureCurrentPdfDraft()
      const pendingIds = new Set(pendingFiles.map(value => value.item.contentItemId))
      const changedIds = [...dirtyContentItemIdsRef.current].filter(id => !pendingIds.has(id))
      if (changedIds.length === 0 && !metadataDraft?.changed && !pendingFiles.length) return manifest
      for (const [id, draft] of officeDrafts.current) {
        const pending = pendingFiles.find(value => value.item.contentItemId === id)
        const form = pending ? pendingFileForm(pending, true) : undefined
        form?.append('content', JSON.stringify(draft.model))
        const blob = pending
          ? await workspace.api.postDownload(`/api/documents/${documentId}/pending-files/export`, form!, editLeaseHeaders())
          : await workspace.api.postDownload(`/api/documents/${documentId}/artifacts/${draft.artifactId}/office-export`, { content: draft.model }, editLeaseHeaders())
        pdfDrafts.current.set(id, { blob, fileName: draft.fileName })
      }
      const changedDrafts = changedIds.map(contentItemId => ({
        contentItemId,
        draft: pdfDrafts.current.get(contentItemId),
      }))
      if (changedDrafts.some(value => !value.draft))
        throw new Error('One or more changed PDF drafts could not be prepared for saving.')
      if (!manifest?.version.versionId)
        throw new Error('The base document version is unavailable. Refresh and try again.')

      const form = new FormData()
      changedDrafts.forEach(({ contentItemId, draft }) => {
        form.append('files', draft!.blob, draft!.fileName)
        form.append('contentItemId', contentItemId)
      })
      form.append('baseDocumentVersionId', manifest.version.versionId)
      form.append('comment', `Saved ${changedDrafts.length} changed ${changedDrafts.length === 1 ? 'file' : 'files'} from the Contentverse viewer`)
      let savedManifest = changedIds.length ? await postEditForm<DocumentManifest>(
        `/api/documents/${documentId}/versions/batch`, form,
      ) : manifest!
      committed = changedIds.length > 0
      for (const id of changedIds) {
        pdfDrafts.current.delete(id)
        officeDrafts.current.delete(id)
        dirtyContentItemIdsRef.current.delete(id)
      }
      setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
      setManifest(savedManifest)
      if (pendingFiles.length) {
        const additions = new FormData()
        pendingFiles.forEach((pending, index) => appendPendingFile(additions, pending, index, pdfDrafts.current.get(pending.item.contentItemId)))
        savedManifest = await postEditForm<DocumentManifest>(`/api/documents/${documentId}/content-items/batch`, additions)
        committed = true
        for (const id of pendingIds) {
          pdfDrafts.current.delete(id)
          officeDrafts.current.delete(id)
          dirtyContentItemIdsRef.current.delete(id)
        }
        setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
        pendingPreviewCache.current.clear()
        pendingFilesRef.current = []
        setPendingFiles([])
        setManifest(savedManifest)
      }
      if (metadataDraft?.changed) {
        savedManifest = await workspace.api.request<DocumentManifest>(`/api/documents/${documentId}/metadata`, {
          method: 'PUT', headers: { 'Content-Type': 'application/json', ...editLeaseHeaders() },
          body: JSON.stringify({ expectedDocumentRowVersion: savedManifest.document.rowVersion, values: metadataDraft.submittedValues }),
        })
      }
      setManifest(savedManifest)
      pdfDrafts.current.clear()
      officeDrafts.current.clear()
      setEditingFiles(new Set())
      setMetadataDraft(undefined)
      pendingPreviewCache.current.clear()
      pendingFilesRef.current = []
      setPendingFiles([])
      dirtyContentItemIdsRef.current.clear()
      setDirtyContentItemIds(new Set())
      setHasUnsavedChanges(false)
      await loadDocumentShell()
      if (selectedItem) {
        const refreshed = await workspace.api.get<DocumentContentItem>(`/api/documents/${documentId}/content-items/${selectedItem.contentItemId}`).catch(() => undefined)
        if (refreshed) setSelectedItem(refreshed)
      }
      setSaveStatus({
        message: `Changes saved. Document version ${savedManifest.version.versionNumber}`,
        error: false,
      })
      return savedManifest
    } catch (value) {
      if (committed) await loadDocumentShell().catch(() => undefined)
      setSaveStatus({
        message: (committed ? 'Some changes were saved. Retry Save for the remaining changes. ' : '') + (value instanceof Error ? value.message : 'The remaining changes could not be saved.'),
        error: true,
      })
    } finally {
      setSavingChanges(false)
    }
  }

  const saveCurrentOffice = () => saveCurrentPdf()

  const clearUnsavedDrafts = useCallback(() => {
    pdfDrafts.current.clear()
    officeDrafts.current.clear()
    setEditingFiles(new Set())
    setMetadataDraft(undefined)
    pendingPreviewCache.current.clear()
    pendingFilesRef.current = []
    setPendingFiles([])
    dirtyContentItemIdsRef.current.clear()
    setDirtyContentItemIds(new Set())
    setHasUnsavedChanges(false)
    setSignatureAdded(false)
  }, [])

  const saveBeforeWorkflowTaskCompletion = async () => {
    if (!hasUnsavedChanges && viewer.current?.isDocumentEdited !== true) return true
    const saved = ['SyncfusionDocument', 'SyncfusionSpreadsheet'].includes(document?.capabilities.handler ?? '')
      ? await saveCurrentOffice()
      : await saveCurrentPdf()
    return Boolean(saved)
  }

  const handleWorkflowTaskCompleted = async () => {
    editLeaseRef.current = undefined
    setEditLease(undefined)
    setEditEligibility(undefined)
    setEligibilityError('')
    setCollaborationError('')
    await loadDocumentShell()
  }

  const performViewerExit = useCallback((exit: PendingViewerExit) => {
    if (exit.kind === 'close') window.close()
    else if (exit.kind === 'back') navigate(-1)
    else if (exit.kind === 'navigate') {
      const destination = new URL(exit.href, window.location.href)
      navigate(`${destination.pathname}${destination.search}${destination.hash}`)
    }
    else void loadDocumentShell()
  }, [loadDocumentShell, navigate])

  const requestViewerExit = useCallback(async (exit: PendingViewerExit) => {
    if (acquisitionPending.current) return
    const viewerHasUncapturedChanges = viewer.current?.isDocumentEdited === true
    if (hasUnsavedChanges || viewerHasUncapturedChanges) {
      if (viewerHasUncapturedChanges && selectedItem) {
        dirtyContentItemIdsRef.current.add(selectedItem.contentItemId)
        setDirtyContentItemIds(new Set(dirtyContentItemIdsRef.current))
        setHasUnsavedChanges(true)
      }
      setPendingExit(exit)
      return
    }
    await releaseEditLease('Closed')
    if (exit.kind !== 'reload') await leaveViewerPresence()
    performViewerExit(exit)
  }, [hasUnsavedChanges, leaveViewerPresence, performViewerExit, releaseEditLease, selectedItem])

  const discardAndExit = useCallback(async () => {
    if (!pendingExit || discardingChanges) return
    setDiscardingChanges(true)
    try {
      const exit = pendingExit
      clearUnsavedDrafts()
      await releaseEditLease('Cancelled')
      if (exit.kind !== 'reload') await leaveViewerPresence()
      setPendingExit(undefined)
      performViewerExit(exit)
    } finally {
      setDiscardingChanges(false)
    }
  }, [clearUnsavedDrafts, discardingChanges, leaveViewerPresence, pendingExit, performViewerExit, releaseEditLease])

  const saveAndExit = async () => {
    if (!pendingExit || savingChanges) return
    const exit = pendingExit
    const saved = ['SyncfusionDocument', 'SyncfusionSpreadsheet'].includes(document?.capabilities.handler ?? '')
      ? await saveCurrentOffice()
      : await saveCurrentPdf()
    if (!saved) return
    await releaseEditLease('Saved')
    if (exit.kind !== 'reload') await leaveViewerPresence()
    setPendingExit(undefined)
    performViewerExit(exit)
  }

  useEffect(() => {
    const interceptNavigation = (event: MouseEvent) => {
      if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
        return
      const target = event.target instanceof Element ? event.target.closest('a[href]') : null
      if (!(target instanceof HTMLAnchorElement) || target.target === '_blank' || target.hasAttribute('download')) return
      const destination = new URL(target.href, window.location.href)
      if (destination.href === window.location.href || destination.origin !== window.location.origin) return
      event.preventDefault()
      event.stopPropagation()
      void requestViewerExit({ kind: 'navigate', href: destination.href })
    }
    window.document.addEventListener('click', interceptNavigation, true)
    return () => window.document.removeEventListener('click', interceptNavigation, true)
  }, [requestViewerExit])

  const readSignatureFields = useCallback((): WorkflowSignatureFieldSnapshot[] => {
    const fields = (viewer.current?.formFieldCollections || []) as FormFieldModel[]
    return fields
      .filter(field => field.type === 'SignatureField' || field.type === 'InitialField')
      .filter(field => Boolean(field.name?.trim()))
      .map(field => ({
        name: field.name!.trim(),
        fieldType: field.type as 'SignatureField' | 'InitialField',
        pageNumber: Math.max(1, field.pageNumber ?? ((field.pageIndex ?? 0) + 1)),
        completed: Boolean(field.value?.trim()),
      }))
  }, [])

  const refreshSignatureFields = useCallback(() => {
    setSignatureFields(readSignatureFields())
  }, [readSignatureFields])

  const navigateToSignatureField = useCallback((fieldName: string) => {
    const field = (viewer.current?.formFieldCollections || []).find(item =>
      item.name?.localeCompare(fieldName, undefined, { sensitivity: 'accent' }) === 0)
    if (field) viewer.current?.focusFormField(field)
  }, [readSignatureFields])

  const applySignatureProfile = useCallback(async (
    task: WorkflowWorkItem,
    fieldName: string,
    kind: 'signature' | 'initials',
  ) => {
    const target = (viewer.current?.formFieldCollections || []).find(item =>
      item.name?.localeCompare(fieldName, undefined, { sensitivity: 'accent' }) === 0)
    if (!target || (target.type !== 'SignatureField' && target.type !== 'InitialField'))
      throw new Error(`The PDF field “${fieldName}” is not available.`)
    viewer.current?.focusFormField(target)
    const profile = await workspace.api.postDownload(`/api/me/signature-profile/${kind}/apply`, {
      workItemId: task.workItemId,
      fieldName,
    })
    const dataUrl = await new Promise<string>((resolve, reject) => {
      const reader = new FileReader()
      reader.onload = () => resolve(String(reader.result))
      reader.onerror = () => reject(new Error('The encrypted signing profile could not be read.'))
      reader.readAsDataURL(profile)
    })
    await new Promise(resolve => window.setTimeout(resolve, 120))
    viewer.current?.updateFormFields({ ...target, value: dataUrl, signatureType: 'Image' })
    target.value = dataUrl
    markViewerChanged()
    setSignatureAdded(true)
    requestAnimationFrame(() => {
      refreshSignatureFields()
      const currentIndex = task.requiredSignatureFields.findIndex(name =>
        name.localeCompare(fieldName, undefined, { sensitivity: 'accent' }) === 0)
      const orderedNames = [
        ...task.requiredSignatureFields.slice(currentIndex + 1),
        ...task.requiredSignatureFields.slice(0, Math.max(0, currentIndex)),
      ]
      const next = orderedNames
        .map(name => (viewer.current?.formFieldCollections || []).find(item =>
          item.name?.localeCompare(name, undefined, { sensitivity: 'accent' }) === 0))
        .find(item => item && !item.value?.trim())
      if (next) viewer.current?.focusFormField(next)
    })
  }, [markViewerChanged, refreshSignatureFields, workspace.api])

  const guidedRequiredFields = activeWorkflowTask?.requiredSignatureFields.map(name => ({
    name,
    field: signatureFields.find(field => field.name.localeCompare(name, undefined, { sensitivity: 'accent' }) === 0),
  })) ?? []
  const guidedNextField = guidedRequiredFields.find(item => item.field && !item.field.completed)
  const completedGuidedFields = guidedRequiredFields.filter(item => item.field?.completed).length

  const saveWorkflowSignature = async (task: WorkflowWorkItem) => {
    const fieldSnapshot = readSignatureFields()
    const missingFields = task.requiredSignatureFields.filter(required =>
      !fieldSnapshot.some(field => field.completed && field.name.localeCompare(required, undefined, { sensitivity: 'accent' }) === 0))
    if (missingFields.length > 0)
      throw new Error(`Complete the required PDF signature fields: ${missingFields.join(', ')}.`)
    if (!signatureAdded)
      throw new Error('Use the PDF signature tool to add your signature before saving evidence.')
    if (!hasUnsavedChanges)
      throw new Error('The signed PDF has no unsaved changes to govern.')
    if (!documentId || !selectedItem)
      throw new Error('The signed PDF file could not be identified.')
    const signedContentItemId = selectedItem.contentItemId
    const saved = await saveCurrentPdf(task.workItemId)
    if (!saved) throw new Error('The signed PDF version could not be saved.')
    const signedItem = await workspace.api.get<DocumentContentItem>(
      `/api/documents/${documentId}/content-items/${signedContentItemId}`,
    )
    if (!signedItem.artifactId) throw new Error('The saved PDF artifact could not be verified.')
    setSignatureAdded(false)
    return {
      documentVersionId: saved.version.versionId,
      artifactId: signedItem.artifactId,
      fieldNames: fieldSnapshot.filter(field => field.completed).map(field => field.name),
      fieldSnapshot,
    }
  }

  const pendingPageApi = useMemo(() => {
    if (!selectedPendingFile) return workspace.api
    const pages = new Map<string, Blob>()
    return { download: async (path: string, signal?: AbortSignal) => {
      const page = path.split('/').pop() ?? '1'
      const cached = pages.get(page)
      if (cached) return cached
      const form = pendingFileForm(selectedPendingFile)
      form.append('page', page)
      const blob = await workspace.api.postDownload(`/api/documents/${documentId}/pending-files/page`, form, editLeaseHeaders(), signal)
      if (!signal?.aborted) pages.set(page, blob)
      return blob
    } }
  }, [documentId, selectedPendingFile, workspace.api, editLeaseHeaders])

  const selectedContentItemId = selectedItem?.contentItemId

  const loadFileHistory = useCallback(async () => {
    if (!documentId || !selectedContentItemId || selectedPendingFile) return
    setFileHistoryLoading(true)
    setFileHistoryError('')
    try {
      setFileHistory(await workspace.api.get<DocumentContentItemVersionHistoryPage>(
        `/api/documents/${documentId}/content-items/${selectedContentItemId}/versions?skip=0&take=100`,
      ))
    } catch (value) {
      setFileHistoryError(
        value instanceof Error ? value.message : 'File version history could not be loaded.',
      )
    } finally {
      setFileHistoryLoading(false)
    }
  }, [documentId, selectedContentItemId, selectedPendingFile, workspace.api])

  useEffect(() => {
    setFileHistory(undefined)
    setFileHistoryError('')
    setRestoreTarget(undefined)
    if (inspectorOpen && inspectorTab === 'revisions') void loadFileHistory()
  }, [inspectorOpen, inspectorTab, loadFileHistory, selectedContentItemId])

  const previewFileVersion = (version: DocumentContentItemVersionHistoryItem) => {
    if (!documentId || !selectedItem) return
    const query = new URLSearchParams({
      documentVersionId: version.documentVersionId,
      contentItemId: selectedItem.contentItemId,
      readonly: '1',
    })
    if (workspace.selection?.tenantId) {
      query.set('tenantId', workspace.selection.tenantId)
      query.set('tenantName', workspace.selection.tenantName)
      if (workspace.selection.roomId) query.set('roomId', workspace.selection.roomId)
    }
    const previewUrl = new URL(
      `/viewer/${documentId}/standalone?${query}`,
      window.location.origin,
    ).toString()
    const previewTab = window.open(previewUrl, '_blank')
    if (previewTab) previewTab.opener = null
  }

  const downloadFileVersion = async (version: DocumentContentItemVersionHistoryItem) => {
    if (!documentId) return
    setFileHistoryError('')
    try {
      const blob = await workspace.api.download(
        `/api/documents/${documentId}/artifacts/${version.artifactId}/content`,
      )
      const url = URL.createObjectURL(blob)
      const anchor = window.document.createElement('a')
      anchor.href = url
      anchor.download = version.name
      anchor.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } catch (value) {
      setFileHistoryError(
        value instanceof Error ? value.message : 'The file version could not be downloaded.',
      )
    }
  }

  const resolveInspectorDefault = useCallback((hasActiveTask: boolean, loaded: boolean) => {
    if (!loaded || inspectorTabResolved.current) return
    inspectorTabResolved.current = true
    setInspectorTab(hasActiveTask ? 'work' : 'details')
  }, [])

  const restoreFileVersion = async () => {
    if (!documentId || !selectedItem || !restoreTarget || restoringVersion) return
    setRestoringVersion(true)
    setFileHistoryError('')
    try {
      await postEditJson<DocumentManifest>(
        `/api/documents/${documentId}/content-items/${selectedItem.contentItemId}/versions/${restoreTarget.contentItemVersionId}/restore`,
        { comment: `Restored ${selectedItem.name} from version ${restoreTarget.versionNumber}` },
      )
      const selectedContentItemId = selectedItem.contentItemId
      setRestoreTarget(undefined)
      await loadDocumentShell()
      const refreshedItem = await refreshLoadedContentItem(selectedContentItemId)
      if (refreshedItem) setSelectedItem(refreshedItem)
      await loadFileHistory()
      setSaveStatus({
        message: `Restored file version ${restoreTarget.versionNumber} as a new version`,
        error: false,
      })
    } catch (value) {
      setFileHistoryError(
        value instanceof Error ? value.message : 'The file version could not be restored.',
      )
    } finally {
      setRestoringVersion(false)
    }
  }

  const selectedPosition = useMemo(() => {
    const loadedIndex = contentPage?.items.findIndex(
      item => item.contentItemId === selectedItem?.contentItemId,
    ) ?? -1
    const pendingIndex = pendingFiles.findIndex(pending => pending.item.contentItemId === selectedItem?.contentItemId)
    return pendingIndex >= 0 ? (contentPage?.total ?? 0) + pendingIndex + 1 : loadedIndex >= 0 ? loadedIndex + 1 : undefined
  }, [contentPage?.items, contentPage?.total, pendingFiles, selectedItem?.contentItemId])
  const navigatorStatus = useMemo(() => {
    const total = (contentPage?.total ?? 0) + pendingFiles.length
    const loaded = contentPage?.items.length ?? 0

    if (addingItem && uploadProgress) {
      return `Uploading ${uploadProgress.completed} of ${uploadProgress.total}`
    }
    if (reordering) return 'Saving file order'
    if (loadingMore) {
      const start = Math.min(loaded + 1, total)
      const end = Math.min(loaded + contentPageSize, total)
      return `Loading files ${start}-${end} of ${total}`
    }
    if (loadMoreError) return 'Could not load more files'
    if (uploadMessage) return uploadMessage
    if (selectedPosition) {
      return search
        ? `${selectedPosition} of ${total} matching files selected`
        : `${selectedPosition} of ${total} selected`
    }
    return search ? `${total} matching files` : `${total} files`
  }, [
    addingItem,
    contentPage?.items.length,
    contentPage?.total,
    loadMoreError,
    loadingMore,
    reordering,
    search,
    selectedPosition,
    uploadMessage,
    uploadProgress,
    pendingFiles.length,
  ])

  useEffect(() => {
    if (!uploadMessage || addingItem || reordering) return

    const timeout = window.setTimeout(() => setUploadMessage(''), 4000)
    return () => window.clearTimeout(timeout)
  }, [addingItem, reordering, uploadMessage])

  const name = manifest?.document.name || 'Document viewer'
  const canPrint = document?.capabilities.actions.print.allowed === true
  const canDownload = document?.capabilities.actions.download.allowed === true
  const isSyncfusionPdf = document?.route.provider === 'Syncfusion'
    && document.capabilities.handler === 'SyncfusionPdf'
  const isSyncfusionOffice = document?.route.provider === 'Syncfusion'
    && ['SyncfusionDocument', 'SyncfusionSpreadsheet'].includes(document.capabilities.handler)
  const canCreateVersion = canEditDocument && (isSyncfusionPdf
    || document?.capabilities.actions.createVersion.allowed === true)
  const canAnnotate = canEditDocument && currentFileEditing && isSyncfusionPdf
  const canSplit = canEditDocument && currentFileEditing && isSyncfusionPdf
  const canMerge = canEditDocument && currentFileEditing && isSyncfusionPdf
  const canOrganizePages = canSplit || canMerge
  const isEditableOffice = isSyncfusionOffice && document?.officePreview?.canEdit === true
    && canEditDocument && currentFileEditing && canCreateVersion
  const isEditableWord = isEditableOffice && document?.capabilities.handler === 'SyncfusionDocument'
  const isEditableSpreadsheet = isEditableOffice && document?.capabilities.handler === 'SyncfusionSpreadsheet'
  const hasInlineChanges = dirtyContentItemIds.size > 0 || metadataDraft?.changed === true || pendingFiles.length > 0
  const inlineSaveTitle = 'Save all pending file changes'
  const isSyncfusion = isSyncfusionPdf || isSyncfusionOffice
  const isBrowserNative = document?.route.provider === 'Browser'
    && ['BrowserImage', 'BrowserText', 'BrowserVideo', 'BrowserArchive'].includes(document.capabilities.handler)
  const pageOrganizerSettings = useMemo(() => ({
    canDelete: canSplit,
    canInsert: canSplit,
    canRotate: canSplit,
    canCopy: canSplit,
    canRearrange: canSplit,
    canImport: canMerge,
    canExtractPages: canSplit,
    showExtractPagesOption: canSplit,
    showImageZoomingSlider: true,
    imageZoomMin: 1,
    imageZoomMax: 5,
    imageZoom: 1,
  }), [canMerge, canSplit])
  const restartPdfViewer = useCallback(() => {
    setResourcesReady(false)
    setViewerReady(false)
    setError('')
    setViewerInstance(value => value + 1)
  }, [])
  const handlePdfInitializationError = useCallback(() => {
    if (pdfInitializationRetryCount.current >= 1) return
    pdfInitializationRetryCount.current += 1
    window.setTimeout(restartPdfViewer, 0)
  }, [restartPdfViewer])
  const retryPdfInitialization = useCallback(() => {
    pdfInitializationRetryCount.current = 0
    restartPdfViewer()
  }, [restartPdfViewer])
  const contextMenuItem = contentContextMenu
    ? contentPage?.items.find(item => item.contentItemId === contentContextMenu.itemId)
    : undefined
  const contextMenuItems = contextMenuItem
    ? selectedContentItemIds.has(contextMenuItem.contentItemId)
      ? selectedContentItems
      : [contextMenuItem]
    : []
  const activeEditorIsCurrentUser = collaborationStatus?.activeEditor?.holderUserId
    === workspace.bootstrap?.user.userId
  const activeEditor = collaborationStatus?.activeEditor
  const activeEditorIsCurrentSession = activeEditor?.sessionId === collaborationSessionId.current
  const editingInAnotherSession = Boolean(activeEditor && !activeEditorIsCurrentSession)
  const collaborationParticipants = useMemo<CollaborationParticipant[]>(() => {
    const participants = new Map<string, CollaborationParticipant>()
    if (activeEditor && !activeEditorIsCurrentSession) {
      participants.set(activeEditor.holderUserId, {
        userId: activeEditor.holderUserId,
        displayName: activeEditorIsCurrentUser ? 'You (another tab)' : activeEditor.holderDisplayName,
        editing: true,
      })
    }
    collaborationStatus?.otherViewers.forEach(viewer => {
      if (!participants.has(viewer.userId)) participants.set(viewer.userId, {
        userId: viewer.userId,
        displayName: viewer.displayName,
        editing: false,
      })
    })
    return [...participants.values()].sort((left, right) => Number(right.editing) - Number(left.editing))
  }, [activeEditor, activeEditorIsCurrentSession, activeEditorIsCurrentUser, collaborationStatus?.otherViewers])
  const visibleCollaborationParticipants = collaborationParticipants.slice(0, 3)
  const hiddenCollaborationParticipantCount = Math.max(0, collaborationParticipants.length - 3)
  const canAdministrativelyReleaseLease = isTenantAdministrator(workspace.bootstrap?.user)
    && Boolean(activeEditor && !activeEditorIsCurrentUser)

  const administrativelyReleaseEditLease = async () => {
    if (!documentId || !adminReleaseReason.trim() || adminReleasingLease) return
    setAdminReleasingLease(true)
    setAdminReleaseError('')
    try {
      await workspace.api.postJson(
        `/admin/documents/${documentId}/collaboration/edit-lease/force-release`,
        { reason: adminReleaseReason.trim() },
      )
      const status = await workspace.api.get<DocumentCollaborationStatus>(
        `/api/documents/${documentId}/collaboration`,
      )
      setCollaborationStatus(status)
      setAdminReleaseReason('')
      setAdminReleaseOpen(false)
      setCollaborationError('The previous edit lock was released by an administrator. The assigned user may now enter edit mode.')
    } catch (value) {
      setAdminReleaseError(value instanceof Error ? value.message : 'The edit lock could not be released.')
    } finally {
      setAdminReleasingLease(false)
    }
  }

  const fileEditAction = mayEditDocument && (isSyncfusionPdf
    ? document?.capabilities.actions.annotate.allowed : document?.capabilities.actions.edit.allowed)
    && document?.capabilities.actions.createVersion.allowed ? <button
      type="button" className="button button--small viewer-edit-file"
      disabled={currentFileEditing || enteringEditMode || editingInAnotherSession || loadingItem || savingChanges}
      title={currentFileEditing ? 'This file is already open for editing' : 'Edit the selected file'}
      onClick={async () => {
        const id = selectedItem?.contentItemId
        if (id && await enterEditMode()) setEditingFiles(current => new Set(current).add(id))
      }}><PenLine size={14} />{currentFileEditing ? 'Editing this file' : 'Edit this file'}</button> : null

  const viewerContent = (
    <section
      className={`viewer-page viewer-page--compound${standalone ? ' viewer-page--standalone' : ''}${inspectorOpen ? ' viewer-page--inspector-open' : ''}`}
      style={{
        '--content-navigator-height': `${navigatorHeight}px`,
        '--document-inspector-width': `${inspectorWidth}px`,
      } as CSSProperties}>
        <header className="viewer-header">
          <button
            className="icon-button"
            onClick={() => void requestViewerExit({ kind: standalone ? 'close' : 'back' })}
            aria-label={standalone ? 'Close viewer' : 'Back to documents'}>
            <ArrowLeft size={18} />
          </button>
          <span className="file-icon"><FileText size={17} /></span>
          <div>
            <strong title={name}>{name}</strong>
            <small title={selectedItem?.name}>
              {selectedItem
                ? `${selectedItem.name} · File ${selectedPosition || '-'} of ${(contentPage?.total ?? 0) + pendingFiles.length} · ${selectedPendingFile ? 'Pending save' : `Version ${selectedItem.versionNumber}`}`
                : 'Preparing secure viewer'}
            </small>
          </div>
          <div className="viewer-header__actions">
            {saveStatus && (
              <span
                className={`viewer-header__save-status${saveStatus.error ? ' is-error' : ''}`}
                title={saveStatus.message}
                role={saveStatus.error ? 'alert' : 'status'}>
                {saveStatus.message}
              </span>
            )}
            {eligibilityError && (
              <span className="viewer-header__save-status is-error" role="alert" title={eligibilityError}>
                {eligibilityError}
              </span>
            )}
            {collaborationError && (
              <span className="viewer-header__save-status is-error" role="alert" title={collaborationError}>
                {collaborationError}
              </span>
            )}
            {collaborationNotice && (
              <span className="viewer-header__collaboration-notice" role="status" title={collaborationNotice}>
                {collaborationNotice}
              </span>
            )}
            {!readOnlySnapshot && collaborationStatus && (
              <details className="viewer-presence">
                <summary aria-label={`${collaborationParticipants.length} other people are in this document`}>
                  <span className="viewer-presence__avatars" aria-hidden="true">
                    {visibleCollaborationParticipants.map(participant => (
                      <span
                        key={participant.userId}
                        className={`viewer-presence__avatar${participant.editing ? ' is-editing' : ''}`}
                        style={{ '--presence-color': participantColor(participant.userId) } as CSSProperties}
                        title={`${participant.displayName} — ${participant.editing ? 'Editing' : 'Viewing'}`}>
                        {participantInitials(participant.displayName)}
                        {participant.editing && <span className="viewer-presence__editing-badge"><PenLine size={7} /></span>}
                      </span>
                    ))}
                    {hiddenCollaborationParticipantCount > 0 && (
                      <span className="viewer-presence__more">+{hiddenCollaborationParticipantCount}</span>
                    )}
                    {collaborationParticipants.length === 0 && (
                      <span className="viewer-presence__solo">Only you</span>
                    )}
                  </span>
                  {activeEditor && !activeEditorIsCurrentSession && (
                    <span className="viewer-presence__editor-label">
                      {activeEditorIsCurrentUser ? 'Editing in another tab' : `${activeEditor.holderDisplayName} is editing`}
                    </span>
                  )}
                </summary>
                <div className="viewer-presence__popover">
                  <strong>In this document</strong>
                  {collaborationParticipants.length === 0
                    ? <p>No other viewers</p>
                    : collaborationParticipants.map(participant => (
                      <div key={participant.userId} className="viewer-presence__person">
                        <span
                          className={`viewer-presence__avatar${participant.editing ? ' is-editing' : ''}`}
                          style={{ '--presence-color': participantColor(participant.userId) } as CSSProperties}>
                          {participantInitials(participant.displayName)}
                        </span>
                        <span><strong>{participant.displayName}</strong><small>{participant.editing ? 'Editing now' : 'Viewing'}</small></span>
                      </div>
                    ))}
                </div>
              </details>
            )}
            {canAdministrativelyReleaseLease && (
              <button className="button viewer-header__edit viewer-header__admin-release"
                onClick={() => { setAdminReleaseError(''); setAdminReleaseOpen(true) }}
                title={`Release ${activeEditor?.holderDisplayName}'s edit lock. A reason is required and audited.`}>
                <ShieldAlert size={14} />Release lock
              </button>
            )}
            {document?.emailSourceId && !document.emailInfo?.extracted && (document.sourcePreview?.attachmentCount ?? 1) > 0 && <button
              className="button" type="button" disabled={!editLease || savingChanges || loadingItem || readOnlySnapshot}
              title={editLease ? 'Add attachments as separate document files' : 'Enter Edit mode to extract attachments'}
              onClick={async () => {
                setSavingChanges(true)
                try {
                  await captureCurrentPdfDraft()
                  const result = await workspace.api.request<{ extracted: number }>(
                    `/api/documents/${documentId}/artifacts/${document.emailSourceId}/extract-email-attachments`,
                    { method: 'POST', headers: editLeaseHeaders() },
                  )
                  await loadDocumentShell()
                  setSaveStatus({ message: `Extracted ${result.extracted} attachments as separate files.`, error: false })
                } catch (value) { setSaveStatus({ message: value instanceof Error ? value.message : 'Attachment extraction failed.', error: true }) }
                finally { setSavingChanges(false) }
              }}>Extract attachments</button>}
            {canDownload && document?.sourceOriginal?.artifactId && <button className="button" type="button" onClick={() => {
              const original = document.sourceOriginal!
              if (selectedItem) void downloadContentItems([{ ...selectedItem, artifactId: original.artifactId, name: original.name }])
            }}>Download original</button>}
            {(mayEditDocument || editLease) && <div className="viewer-header__editing-actions" aria-label="File editing and document save controls">
              <div className="viewer-header__file-edit-slot">{fileEditAction}</div>
              <div><button className="button button--primary viewer-header__save"
                onClick={async () => { if (await saveCurrentPdf()) await releaseEditLease('Saved') }}
                disabled={!editLease || !hasInlineChanges || savingChanges || enteringEditMode || loadingItem || addingItem} title={inlineSaveTitle}>
                {savingChanges ? <LoaderCircle className="spin" size={14} /> : <Save size={14} />}
                {savingChanges ? 'Saving' : 'Save'}
              </button></div>
              <div><button className="button viewer-header__edit"
                onClick={() => void requestViewerExit({ kind: 'reload' })} disabled={!editLease || savingChanges || enteringEditMode}
                title="Cancel pending document changes and finish editing">
                <X size={14} />Cancel
              </button></div>
            </div>}
            {!standalone && <button
              className={`icon-button${inspectorOpen ? ' is-active' : ''}`}
              onClick={() => setInspectorOpen(open => !open)}
              disabled={!documentId}
              aria-pressed={inspectorOpen}
              aria-label={inspectorOpen ? 'Close document inspector' : 'Open document inspector'}
              title={inspectorOpen ? 'Close document inspector' : 'Open document inspector'}>
              {inspectorOpen ? <PanelRightClose size={17} /> : <PanelRightOpen size={17} />}
            </button>}
            <button
              className="icon-button"
              onClick={() => void requestViewerExit({ kind: 'reload' })}
              disabled={loadingShell || loadingItem || savingChanges}
              aria-label="Reload document">
              <RefreshCw size={17} />
            </button>
          </div>
        </header>

        <div className="viewer-stage viewer-stage--file-actions">
          <div className="viewer-file-body">
          {isSyncfusion && !licenseConfigured && (
            <ViewerMessage
              title="Syncfusion license is not configured"
              message="Set VITE_SYNCFUSION_LICENSE_KEY for the web application and Syncfusion__LicenseKey for the API, then restart both services." />
          )}
          {licenseConfigured && isSyncfusionPdf && document && !error && (
            <div
              className={`syncfusion-viewer-host${viewerReady ? '' : ' syncfusion-viewer-host--starting'}`}
              ref={viewerHost}
              onPointerDownCapture={keepViewerToolbarVisible}>
              <PdfViewerErrorBoundary
                key={viewerInstance}
                onInitializationError={handlePdfInitializationError}
                onRetry={retryPdfInitialization}>
                <PdfViewerComponent
                  id={`contentverse-pdf-viewer-${documentId}-${selectedItem?.contentItemId}`}
                  ref={viewer}
                  resourceUrl={viewerResourceUrl}
                  height="100%"
                  width="100%"
                  enableToolbar
                  toolbarSettings={{
                    showTooltip: true,
                    toolbarItems: viewerToolbarItems,
                  }}
                  enableDesktopMode={useDesktopViewer}
                  enableDownload={canDownload}
                  enablePrint={canPrint}
                  enableAnnotation={canAnnotate}
                  enableAnnotationToolbar={canAnnotate}
                  annotationSettings={{
                    author: workspace.bootstrap?.user.displayName || workspace.bootstrap?.user.email || 'Contentverse user',
                  }}
                  enableFormFields={canAnnotate}
                  enablePageOrganizer={canOrganizePages}
                  pageOrganizerSettings={pageOrganizerSettings}
                  resourcesLoaded={() => setResourcesReady(true)}
                  documentLoad={() => {
                    pdfInitializationRetryCount.current = 0
                    setViewerReady(true)
                    setHasUnsavedChanges(dirtyContentItemIdsRef.current.size > 0)
                    setSignatureAdded(false)
                    requestAnimationFrame(() => { refreshViewerLayout(); refreshSignatureFields() })
                    keepViewerToolbarVisible()
                  }}
                  annotationAdd={markViewerChanged}
                  annotationRemove={markViewerChanged}
                  annotationPropertiesChange={markViewerChanged}
                  annotationResize={markViewerChanged}
                  addSignature={() => { markViewerChanged(); setSignatureAdded(true); requestAnimationFrame(refreshSignatureFields) }}
                  removeSignature={() => { markViewerChanged(); setSignatureAdded(false); requestAnimationFrame(refreshSignatureFields) }}
                  moveSignature={markViewerChanged}
                  formFieldFocusOut={(event) => {
                    markViewerChanged()
                    const field = (viewer.current?.formFieldCollections || []).find(item => item.name === event.fieldName)
                    if (field?.type === 'SignatureField' || field?.type === 'InitialField')
                      setSignatureAdded(Boolean(event.value?.trim()))
                    requestAnimationFrame(refreshSignatureFields)
                  }}
                  pageClick={keepViewerToolbarVisible}
                  documentLoadFailed={(event) => {
                    setError(event?.message || 'Syncfusion could not render this PDF.')
                  }}
                  style={{ height: '100%', width: '100%' }}>
                  <Inject services={[
                    Toolbar,
                    Magnification,
                    Navigation,
                    LinkAnnotation,
                    BookmarkView,
                    ThumbnailView,
                    Print,
                    TextSelection,
                    TextSearch,
                    Annotation,
                    FormFields,
                    PageOrganizer,
                  ]} />
                </PdfViewerComponent>
              </PdfViewerErrorBoundary>
            </div>
          )}
          {document?.emailInfo?.sourceName && <p role="note" style={{ padding: '8px 16px' }}>Extracted from {document.emailInfo.sourceName}</p>}
          {document?.notice && <p role="note" style={{ padding: '8px 16px' }}>{document.notice}</p>}
          {document?.sourcePreview && selectedItem && !error && <SourceDocumentViewer
            key={selectedItem.artifactId}
            preview={document.sourcePreview}
            pageUrl={`/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/source-pages`}
            api={pendingPageApi} onReady={() => setViewerReady(true)} onError={setError}
          />}
          {isBrowserNative && document && !document.sourcePreview && !error && (
            <BrowserDocumentViewer
              key={viewerInstance}
                handler={document.capabilities.handler}
              name={selectedItem?.name || name}
              mediaType={document.capabilities.mediaType}
              objectUrl={document.objectUrl}
              textContent={document.textContent}
              archiveEntries={document.archiveEntries}
              onArchivePageChange={async skip => {
                if (!selectedItem) return
                const archiveEntries = await workspace.api.get<ArchiveEntryPage>(
                  `/api/documents/${documentId}/artifacts/${selectedItem.artifactId}/archive-entries?skip=${skip}&take=200`,
                )
                setDocument(current => current ? { ...current, archiveEntries } : current)
              }}
              onReady={() => setViewerReady(true)}
              onError={setError}
            />
          )}
          {licenseConfigured && isSyncfusionOffice && document?.officePreview && !error && (
            <Suspense fallback={null}>
              {document.officePreview.schema === 'contentverse.office.document.v1'
                ? <SyncfusionDocumentViewer
                    key={viewerInstance}
                    ref={wordViewer}
                    payload={document.officePreview}
                    editable={isEditableWord && !savingChanges}
                    onChange={markViewerChanged}
                    onReady={() => setViewerReady(true)}
                    onError={setError} />
                : <SyncfusionSpreadsheetViewer
                    key={viewerInstance}
                    ref={spreadsheetViewer}
                    payload={document.officePreview}
                    editable={isEditableSpreadsheet && !savingChanges}
                    onChange={markViewerChanged}
                    onReady={() => setViewerReady(true)}
                    onError={setError} />}
            </Suspense>
          )}
          {!error
            && !(isSyncfusion && !licenseConfigured)
            && (loadingShell || loadingItem || (document && !viewerReady)) && (
            <div className="viewer-loading">
              <LoaderCircle className="spin" size={24} />
              <span>{loadingShell ? 'Loading document' : loadingItem ? 'Opening selected file securely' : isSyncfusion ? 'Starting Syncfusion viewer' : 'Preparing preview'}</span>
            </div>
          )}
          {!loadingShell && !loadingItem && error && (
            <ViewerMessage title="File could not be opened" message={error}>
              <button className="button" onClick={() => void loadDocumentShell()}>Try again</button>
            </ViewerMessage>
          )}
          {isSyncfusionPdf && inspectorOpen && inspectorTab === 'work' && activeWorkflowTask?.signatureRequired && guidedNextField && <aside className="viewer-signature-guide" aria-live="polite"><span><PenLine size={15} /></span><div><small>Required signature fields</small><strong>{guidedNextField.name}</strong><em>{completedGuidedFields} of {guidedRequiredFields.length} completed</em></div><button type="button" onClick={() => navigateToSignatureField(guidedNextField.name)}>Go to field</button></aside>}
          </div>
        </div>

        <section className="content-navigator" aria-label="Files in this document">
          <div
            className="content-navigator__resize-handle"
            role="separator"
            aria-label="Resize document file navigator"
            aria-orientation="horizontal"
            aria-valuemin={minimumNavigatorHeight}
            aria-valuemax={maximumNavigatorHeight}
            aria-valuenow={navigatorHeight}
            onPointerDown={beginNavigatorResize} />
          <div className="content-navigator__toolbar">
            <div>
              <strong>{selectedContentItems.length > 0 ? `${selectedContentItems.length} selected` : 'Document files'}</strong>
              <span className={loadMoreError ? 'is-error' : ''} aria-live="polite">
                {navigatorStatus}
              </span>
              {loadMoreError && (
                <button
                  type="button"
                  className="content-navigator__retry"
                  onClick={() => void loadMoreContent()}>
                  Retry
                </button>
              )}
            </div>
            {selectedContentItems.length === 1 && <div className="content-navigator__bulk-actions" role="toolbar" aria-label="Selected file actions">
              <button type="button" disabled={!canDownload} onClick={() => void downloadContentItems(selectedContentItems)}><Download size={13} />Download</button>
              {canEditDocument && <button type="button" disabled={addingItem} onClick={() => { setVersionUploadTarget(selectedContentItems[0]); window.setTimeout(() => versionFileInput.current?.click(), 0) }}><Upload size={13} />Upload new version</button>}
              <button type="button" disabled={!canEditDocument || Boolean(search) || reordering} onClick={() => void moveSelectedContentItems('left')} title={search ? 'Clear the search before changing file order' : 'Move file left'}><ArrowLeft size={13} />Move left</button>
              <button type="button" disabled={!canEditDocument || Boolean(search) || reordering} onClick={() => void moveSelectedContentItems('right')} title={search ? 'Clear the search before changing file order' : 'Move file right'}><ArrowRight size={13} />Move right</button>
              <button type="button" className="is-danger" disabled={!canEditDocument || selectedContentItems.length >= (contentPage?.total ?? 0)} onClick={() => setRemovalTargets(selectedContentItems)} title={selectedContentItems.length >= (contentPage?.total ?? 0) ? 'A document must retain at least one file' : 'Remove this file from the document'}><Trash2 size={13} />Remove</button>
              <button type="button" className="is-clear" onClick={clearContentSelection}><X size={13} />Clear</button>
            </div>}
            {selectedContentItems.length > 1 && <div className="content-navigator__bulk-actions" role="toolbar" aria-label="Multiple selected file actions">
              <button type="button" onClick={() => setSelectedContentItemIds(new Set(contentPage?.items.map(item => item.contentItemId) ?? []))}>Select all visible</button>
              <button type="button" disabled={!canDownload} onClick={() => void downloadContentItems(selectedContentItems)}><Download size={13} />Download ZIP</button>
              <button type="button" disabled={!canEditDocument || Boolean(search) || reordering} onClick={() => void moveSelectedContentItems('left')} title={search ? 'Clear the search before changing file order' : 'Move selected files left'}><ArrowLeft size={13} />Move selected left</button>
              <button type="button" disabled={!canEditDocument || Boolean(search) || reordering} onClick={() => void moveSelectedContentItems('right')} title={search ? 'Clear the search before changing file order' : 'Move selected files right'}><ArrowRight size={13} />Move selected right</button>
              <button type="button" className="is-danger" disabled={!canEditDocument || selectedContentItems.length >= (contentPage?.total ?? 0)} onClick={() => setRemovalTargets(selectedContentItems)} title={selectedContentItems.length >= (contentPage?.total ?? 0) ? 'A document must retain at least one file' : 'Remove selected files from this document'}><Trash2 size={13} />Remove selected</button>
              <button type="button" className="is-clear" onClick={clearContentSelection}><X size={13} />Clear selection</button>
            </div>}
            {addingItem && uploadProgress && (
              <progress
                className="content-navigator__progress"
                max={uploadProgress.total}
                value={uploadProgress.completed}
                aria-label={`Uploading ${uploadProgress.completed} of ${uploadProgress.total} files`} />
            )}
            {selectedContentItems.length === 0 && mayEditDocument && <button
              type="button"
              className="button button--small content-navigator__add"
              disabled={addingItem || enteringEditMode || editingInAnotherSession || savingChanges}
              onClick={() => addFileInput.current?.click()}>
              {addingItem ? <LoaderCircle className="spin" size={12} /> : <FilePlus2 size={12} />}
              {addingItem ? 'Adding files' : 'Add page'}
            </button>}
            {selectedContentItems.length === 0 && <form className="content-navigator__search" onSubmit={submitSearch}>
              <Search size={14} />
              <input
                value={searchInput}
                onChange={event => setSearchInput(event.target.value)}
                placeholder="Find a file"
                aria-label="Find a file in this document" />
            </form>}
            {mayEditDocument && (
              <>
                <input
                  ref={addFileInput}
                  className="visually-hidden"
                  type="file"
                  multiple
                  onChange={event => void addContentItem(event)} />
                <input
                  ref={versionFileInput}
                  className="visually-hidden"
                  type="file"
                  onChange={event => void uploadNewFileVersion(event)} />
              </>
            )}
          </div>

          <div
            ref={navigatorRail}
            className={`content-navigator__rail${isFileDragOver ? ' is-file-drag-over' : ''}`}
            onDragOver={handleFileDragOver}
            onDragLeave={handleFileDragLeave}
            onDrop={handleFileDrop}>
            {isFileDragOver && (
              <div className="content-navigator__drop-message">
                <FilePlus2 size={18} />
                <strong>Drop files to add them to this document</strong>
              </div>
            )}
            {contentPage?.items.map((item, index) => (
              <div
                key={item.contentItemId}
                role="option"
                tabIndex={0}
                aria-selected={selectedContentItemIds.has(item.contentItemId)}
                className={[
                  'content-tile',
                  item.contentItemId === selectedItem?.contentItemId ? 'is-selected' : '',
                  dirtyContentItemIds.has(item.contentItemId) ? 'has-unsaved-draft' : '',
                  selectedContentItemIds.has(item.contentItemId) ? 'is-bulk-selected' : '',
                  item.contentItemId === draggedContentItemId ? 'is-dragging' : '',
                  item.contentItemId === dropTargetContentItemId ? 'is-drop-target' : '',
                  item.contentItemId === dropTargetContentItemId && dropPlacement
                    ? `is-drop-${dropPlacement}`
                    : '',
                ].filter(Boolean).join(' ')}
                draggable={canEditDocument && !search && !addingItem && !reordering}
                onDragStart={event => {
                  draggedContentItemIdRef.current = item.contentItemId
                  setDraggedContentItemId(item.contentItemId)
                  event.dataTransfer.effectAllowed = 'move'
                  event.dataTransfer.setData(contentItemDragType, item.contentItemId)
                }}
                onDragOver={event => {
                  const sourceId = draggedContentItemIdRef.current
                  if (!sourceId || sourceId === item.contentItemId) return
                  event.preventDefault()
                  event.stopPropagation()
                  event.dataTransfer.dropEffect = 'move'
                  const bounds = event.currentTarget.getBoundingClientRect()
                  setDropPlacement(
                    event.clientX < bounds.left + bounds.width / 2 ? 'before' : 'after',
                  )
                  setDropTargetContentItemId(item.contentItemId)
                }}
                onDragLeave={() => {
                  if (dropTargetContentItemId === item.contentItemId) {
                    setDropTargetContentItemId(undefined)
                    setDropPlacement(undefined)
                  }
                }}
                onDrop={event => {
                  const sourceId = draggedContentItemIdRef.current
                    || event.dataTransfer.getData(contentItemDragType)
                  if (!sourceId) return
                  event.preventDefault()
                  event.stopPropagation()
                  void reorderContentItems(sourceId, item.contentItemId, dropPlacement || 'before')
                }}
                onDragEnd={() => {
                  draggedContentItemIdRef.current = undefined
                  setDraggedContentItemId(undefined)
                  setDropTargetContentItemId(undefined)
                  setDropPlacement(undefined)
                }}
                onClick={event => {
                  if (event.ctrlKey || event.metaKey || event.shiftKey) toggleContentSelection(item, event)
                  else {
                    if (selectedContentItemIds.size > 0) clearContentSelection()
                    void selectContentItem(item)
                  }
                }}
                onKeyDown={event => {
                  if (event.key === 'Enter' || event.key === ' ') {
                    event.preventDefault()
                    if (event.ctrlKey || event.metaKey || event.shiftKey) toggleContentSelection(item, event)
                    else void selectContentItem(item)
                  }
                }}
                onContextMenu={event => openContentContextMenu(event, item)}
                title={search
                  ? `${item.name}. Clear the search to rearrange files.`
                  : `${item.name}${dirtyContentItemIds.has(item.contentItemId) ? ' (unsaved changes)' : ''}. Drag to rearrange.`}>
                <button
                  type="button"
                  className="content-tile__check"
                  aria-label={`${selectedContentItemIds.has(item.contentItemId) ? 'Deselect' : 'Select'} ${item.name}`}
                  aria-pressed={selectedContentItemIds.has(item.contentItemId)}
                  onClick={event => {
                    event.stopPropagation()
                    toggleContentSelection(item, event)
                  }}>
                  {selectedContentItemIds.has(item.contentItemId) && <Check size={11} />}
                </button>
                <span className="content-tile__number">{index + 1}</span>
                <ContentThumbnail documentId={documentId!} item={item} documentVersionId={historicalVersionId} />
                <span className="content-tile__caption" aria-hidden="true">
                  <strong>{item.name}</strong>
                  <small>{formatBytes(item.sizeBytes)} · v{item.versionNumber}{dirtyContentItemIds.has(item.contentItemId) ? ' · Unsaved' : ''}</small>
                </span>
              </div>
            ))}
            {loadingMore && Array.from({ length: 8 }, (_, index) => (
              <div className="content-tile content-tile--skeleton" aria-hidden="true" key={index}>
                <span className="content-tile-skeleton__icon" />
                <span className="content-tile-skeleton__text">
                  <span />
                  <span />
                </span>
              </div>
            ))}
            {pendingFiles.map((pending, index) => <div
              className={`content-tile content-tile--pending has-unsaved-draft${selectedItem?.contentItemId === pending.item.contentItemId ? ' is-selected' : ''}`}
              key={pending.item.contentItemId} title={`${pending.file.name} — Pending save`}
              role="option" tabIndex={0} aria-selected={selectedItem?.contentItemId === pending.item.contentItemId}
              onClick={() => { clearContentSelection(); void selectContentItem(pending.item) }}
              onKeyDown={event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); void selectContentItem(pending.item) } }}>
              <span className="content-tile__number">{(contentPage?.total ?? 0) + index + 1}</span>
              <span className="content-tile__preview"><ContentTypeFallback name={pending.file.name} /></span>
              <span className="content-tile__caption"><strong>{pending.file.name}</strong><small>Pending save</small></span>
              <button type="button" className="icon-button content-tile__remove-pending" aria-label={`Remove pending ${pending.file.name}`} title="Remove pending file" disabled={savingChanges}
                onClick={event => { event.stopPropagation(); removePendingFile(pending) }}><X size={12} /></button>
            </div>)}
            {!loadingShell && !loadingMore && contentPage?.items.length === 0 && (
              <div className="content-navigator__empty">No files match this search.</div>
            )}
            <div
              ref={loadMoreSentinel}
              className="content-navigator__sentinel"
              aria-hidden="true" />
          </div>
        </section>
        {contentContextMenu && contextMenuItem && <div
          className="content-item-context-menu"
          role="menu"
          aria-label={`${contextMenuItems.length} selected file ${contextMenuItems.length === 1 ? 'action' : 'actions'}`}
          style={{ left: contentContextMenu.x, top: contentContextMenu.y }}
          onClick={event => event.stopPropagation()}>
          <div className="content-item-context-menu__label">{contextMenuItems.length === 1 ? contextMenuItem.name : `${contextMenuItems.length} files selected`}</div>
          {contextMenuItems.length === 1 && <button type="button" role="menuitem" onClick={() => { void selectContentItem(contextMenuItem); clearContentSelection() }}><FileText size={14} />Open</button>}
          <button type="button" role="menuitem" disabled={!canDownload} onClick={() => { setContentContextMenu(undefined); void downloadContentItems(contextMenuItems) }}><Download size={14} />{contextMenuItems.length === 1 ? 'Download' : 'Download selected as ZIP'}</button>
          {contextMenuItems.length === 1 && canEditDocument && <button type="button" role="menuitem" onClick={() => { setContentContextMenu(undefined); setVersionUploadTarget(contextMenuItem); window.setTimeout(() => versionFileInput.current?.click(), 0) }}><Upload size={14} />Upload new version</button>}
          <div className="content-item-context-menu__separator" />
          <button type="button" role="menuitem" disabled={!canEditDocument || Boolean(search) || reordering} title={search ? 'Clear the search before changing file order' : undefined} onClick={() => { setContentContextMenu(undefined); void moveSelectedContentItems('left') }}><ArrowLeft size={14} />Move {contextMenuItems.length === 1 ? 'left' : 'selected left'}</button>
          <button type="button" role="menuitem" disabled={!canEditDocument || Boolean(search) || reordering} title={search ? 'Clear the search before changing file order' : undefined} onClick={() => { setContentContextMenu(undefined); void moveSelectedContentItems('right') }}><ArrowRight size={14} />Move {contextMenuItems.length === 1 ? 'right' : 'selected right'}</button>
          <div className="content-item-context-menu__separator" />
          <button type="button" role="menuitem" className="is-danger" disabled={!canEditDocument || contextMenuItems.length >= (contentPage?.total ?? 0)} title={contextMenuItems.length >= (contentPage?.total ?? 0) ? 'A document must retain at least one file' : undefined} onClick={() => { setContentContextMenu(undefined); setRemovalTargets(contextMenuItems) }}><Trash2 size={14} />Remove {contextMenuItems.length === 1 ? 'from document' : 'selected from document'}</button>
        </div>}
        {inspectorOpen && documentId && <DocumentInspector
          documentId={documentId}
          tab={inspectorTab}
          onTabChange={tab => { inspectorTabResolved.current = true; setInspectorTab(tab) }}
          onResizeStart={beginInspectorResize}
          width={inspectorWidth}
          onWidthChange={width => { setInspectorWidth(width); window.localStorage.setItem('contentverse.documentInspectorWidth', String(width)) }}
          manifest={manifest}
          selectedItem={selectedItem}
          loading={loadingShell || loadingItem}
          fileHistory={fileHistory}
          fileHistoryLoading={fileHistoryLoading}
          fileHistoryError={fileHistoryError}
          onRefreshVersions={loadFileHistory}
          onPreviewVersion={previewFileVersion}
          onDownloadVersion={downloadFileVersion}
          onRestoreVersion={setRestoreTarget}
          canRestoreVersions={canEditDocument}
          canEditMetadata={mayEditDocument}
          metadataDisabled={editingInAnotherSession || enteringEditMode || savingChanges || addingItem || reordering}
          onBeginMetadataUpdate={enterEditMode}
          onCancelMetadataUpdate={cancelMetadataEditing}
          metadataDraft={metadataDraft}
          onMetadataDraftChange={draft => { setMetadataDraft(draft); if (draft?.changed) setHasUnsavedChanges(true) }}
          onDocumentChanged={loadDocumentShell}
          onSaveSignature={saveWorkflowSignature}
          onSaveBeforeTaskCompletion={saveBeforeWorkflowTaskCompletion}
          hasUnsavedDocumentChanges={hasUnsavedChanges || viewer.current?.isDocumentEdited === true}
          onTaskCompleted={handleWorkflowTaskCompleted}
          signatureFields={signatureFields}
          onNavigateSignatureField={navigateToSignatureField}
          onApplySignatureProfile={applySignatureProfile}
          onActiveTaskChange={setActiveWorkflowTask}
          onWorkAvailabilityChange={resolveInspectorDefault} />}
        <Dialog.Root
          open={pendingExit !== undefined}
          onOpenChange={open => {
            if (!open && !savingChanges && !discardingChanges) setPendingExit(undefined)
          }}>
          <Dialog.Portal>
            <Dialog.Overlay className="dialog-overlay" />
            <Dialog.Content className="dialog confirm-dialog viewer-unsaved-dialog">
              <div className="dialog__title-row">
                <div>
                  <Dialog.Title>Close document without saving?</Dialog.Title>
                  <Dialog.Description className="dialog__description">
                    {isSyncfusionOffice
                      ? 'You have unsaved Office changes. Save preserves the original file format and creates a new version.'
                      : `You have unsaved changes in ${Math.max(1, dirtyContentItemIds.size)} PDF files. Save creates one document version containing every changed file.`}
                  </Dialog.Description>
                </div>
                <Dialog.Close asChild>
                  <button className="icon-button" disabled={savingChanges || discardingChanges} aria-label="Cancel closing"><X size={17} /></button>
                </Dialog.Close>
              </div>
              {!editLease && <p className="form-error">The edit lease is no longer active. You can close without saving or cancel and try to enter edit mode again.</p>}
              <div className="dialog__actions">
                <Dialog.Close asChild><button className="button" disabled={savingChanges || discardingChanges}>Cancel</button></Dialog.Close>
                <button className="button button--danger" disabled={savingChanges || discardingChanges} onClick={() => void discardAndExit()}>
                  {discardingChanges ? <LoaderCircle className="spin" size={14} /> : <Trash2 size={14} />}
                  {discardingChanges ? 'Closing' : 'Close without saving'}
                </button>
                <button className="button button--primary" disabled={!editLease || savingChanges || discardingChanges} onClick={() => void saveAndExit()}>
                  {savingChanges ? <LoaderCircle className="spin" size={14} /> : <Save size={14} />}
                  {savingChanges ? 'Saving' : 'Save and close'}
                </button>
              </div>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>
        <Dialog.Root open={adminReleaseOpen} onOpenChange={open => {
          if (!adminReleasingLease) setAdminReleaseOpen(open)
        }}>
          <Dialog.Portal>
            <Dialog.Overlay className="dialog-overlay" />
            <Dialog.Content className="dialog confirm-dialog viewer-unsaved-dialog">
              <div className="dialog__title-row">
                <div>
                  <Dialog.Title>Release active edit lock?</Dialog.Title>
                  <Dialog.Description className="dialog__description">
                    {activeEditor?.holderDisplayName || 'Another user'} may have unsaved work. Releasing the lock disconnects their editing session and cannot recover browser-only drafts.
                  </Dialog.Description>
                </div>
                <Dialog.Close asChild><button className="icon-button" disabled={adminReleasingLease} aria-label="Cancel releasing lock"><X size={17} /></button></Dialog.Close>
              </div>
              <label className="field"><span>Administrative reason <small>Required</small></span><textarea rows={4} minLength={5} maxLength={1000} value={adminReleaseReason} onChange={event => setAdminReleaseReason(event.target.value)} placeholder="Explain why this lock must be released" /></label>
              {adminReleaseError && <p className="form-error">{adminReleaseError}</p>}
              <div className="dialog__actions">
                <Dialog.Close asChild><button className="button" disabled={adminReleasingLease}>Cancel</button></Dialog.Close>
                <button className="button button--danger" disabled={adminReleasingLease || adminReleaseReason.trim().length < 5} onClick={() => void administrativelyReleaseEditLease()}>
                  {adminReleasingLease ? <LoaderCircle className="spin" size={14} /> : <ShieldAlert size={14} />}
                  {adminReleasingLease ? 'Releasing lock' : 'Release edit lock'}
                </button>
              </div>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>
        <Dialog.Root
          open={removalTargets.length > 0}
          onOpenChange={open => {
            if (!open && !removingItems) setRemovalTargets([])
          }}>
          <Dialog.Portal>
            <Dialog.Overlay className="dialog-overlay" />
            <Dialog.Content className="dialog confirm-dialog content-removal-dialog">
              <div className="dialog__title-row">
                <div>
                  <Dialog.Title>Remove {removalTargets.length === 1 ? 'file' : `${removalTargets.length} files`} from this document?</Dialog.Title>
                  <Dialog.Description className="dialog__description">
                    A new document version will be created without {removalTargets.length === 1 ? <strong>{removalTargets[0]?.name}</strong> : 'the selected files'}. Previous versions and audit history will remain available.
                  </Dialog.Description>
                </div>
                <Dialog.Close asChild>
                  <button className="icon-button" disabled={removingItems} aria-label="Close"><X size={17} /></button>
                </Dialog.Close>
              </div>
              {removalTargets.length > 1 && <div className="content-removal-dialog__files">{removalTargets.map(item => <span key={item.contentItemId}>{item.name}</span>)}</div>}
              <div className="dialog__actions">
                <Dialog.Close asChild><button className="button" disabled={removingItems}>Cancel</button></Dialog.Close>
                <button className="button button--danger" disabled={removingItems} onClick={() => void removeSelectedContentItems()}>{removingItems ? <LoaderCircle className="spin" size={14} /> : <Trash2 size={14} />}{removingItems ? 'Removing' : 'Remove from document'}</button>
              </div>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>
        <Dialog.Root
          open={restoreTarget !== undefined}
          onOpenChange={open => {
            if (!open && !restoringVersion) setRestoreTarget(undefined)
          }}>
          <Dialog.Portal>
            <Dialog.Overlay className="dialog-overlay" />
            <Dialog.Content className="dialog confirm-dialog version-restore-dialog">
              <div className="dialog__title-row">
                <div>
                  <Dialog.Title>Restore file version?</Dialog.Title>
                  <Dialog.Description className="dialog__description">
                    Version {restoreTarget?.versionNumber} will become a new current version of
                    this file. Existing versions and audit history will remain unchanged.
                  </Dialog.Description>
                </div>
                <Dialog.Close asChild>
                  <button className="icon-button" disabled={restoringVersion} aria-label="Close">
                    <X size={17} />
                  </button>
                </Dialog.Close>
              </div>
              <div className="dialog__actions">
                <Dialog.Close asChild>
                  <button className="button" disabled={restoringVersion}>Cancel</button>
                </Dialog.Close>
                <button
                  className="button button--primary"
                  onClick={() => void restoreFileVersion()}
                  disabled={restoringVersion}>
                  {restoringVersion
                    ? <LoaderCircle className="spin" size={14} />
                    : <RotateCcw size={14} />}
                  {restoringVersion ? 'Restoring' : 'Restore as new version'}
                </button>
              </div>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>
    </section>
  )

  if (standalone) return viewerContent

  return (
    <AppShell pageTitle="Document Viewer" showDocumentTools={false} assistantContext={{
      scope: selectedItem ? 'CurrentFile' : 'EntireDocument',
      label: selectedItem ? `${manifest?.document.name || 'Document'} / ${selectedItem.name}` : manifest?.document.name || 'Entire document',
      documentId,
      documentVersionId: manifest?.version.versionId,
      contentItemId: selectedItem?.contentItemId,
      contentItemVersionId: selectedItem?.contentItemVersionId,
      contentItemName: selectedItem?.name,
    }}>
      {viewerContent}
    </AppShell>
  )
}

function ContentTypeFallback({ name }: { name: string }) {
  const parts = name.split('.')
  const extension = parts.length > 1
    ? parts.at(-1)?.replace(/[^a-z0-9]/gi, '').toUpperCase().slice(0, 8)
    : undefined
  return <span className="content-tile__format">{extension || 'FILE'}</span>
}

function ContentThumbnail({ documentId, item, documentVersionId }: {
  documentId: string
  item: DocumentContentItem
  documentVersionId?: string
}) {
  const workspace = useWorkspace()
  const host = useRef<HTMLSpanElement>(null)
  const [source, setSource] = useState<string>()

  useEffect(() => {
    setSource(undefined)
    if (!host.current) return
    const controller = new AbortController()
    let disposed = false
    let visible = false
    let loading = false
    let attempts = 0
    let objectUrl: string | undefined
    let timer: ReturnType<typeof setTimeout> | undefined
    const query = new URLSearchParams({ revision: item.contentItemVersionId })
    if (documentVersionId) query.set('documentVersionId', documentVersionId)
    const schedule = (delay: number) => {
      if (disposed || !visible || objectUrl || loading || timer || attempts >= 20) return
      timer = setTimeout(() => { timer = undefined; void load() }, delay)
    }
    const load = async () => {
      if (disposed || !visible) return
      loading = true
      attempts += 1
      try {
        const blob = await workspace.api.downloadThumbnail(
          `/api/documents/${documentId}/content-items/${item.contentItemId}/thumbnail?${query}`,
          controller.signal,
        )
        if (disposed) return
        if (blob) {
          objectUrl = URL.createObjectURL(blob)
          setSource(objectUrl)
        }
      } catch (error) {
        if (error instanceof ApiError && error.status >= 400 && error.status < 500) attempts = 20
      } finally {
        loading = false
        schedule(Math.min(15000, 3000 * 2 ** Math.min(attempts - 1, 3)))
      }
    }
    const observer = new IntersectionObserver(entries => {
      visible = entries.some(entry => entry.isIntersecting)
      if (visible) schedule(1000)
      else if (timer) { clearTimeout(timer); timer = undefined }
    }, { root: host.current.closest('.content-navigator__rail'), rootMargin: '0px' })
    observer.observe(host.current)
    return () => {
      disposed = true
      observer.disconnect()
      controller.abort()
      if (timer) clearTimeout(timer)
      if (objectUrl) URL.revokeObjectURL(objectUrl)
    }
  }, [documentId, documentVersionId, item.contentItemId, item.contentItemVersionId, workspace.api])
  return <span ref={host} className={`content-tile__preview${source ? ' is-ready' : ''}`}>
    {source
      ? <img src={source} alt="" decoding="async" draggable={false} onError={() => setSource(undefined)} />
      : <ContentTypeFallback name={item.name} />}
  </span>
}

function toContentCursor(item: DocumentContentItem): DocumentContentCursor {
  return {
    ordinal: item.ordinal,
    contentItemId: item.contentItemId,
  }
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`
  return `${(value / 1024 / 1024 / 1024).toFixed(1)} GB`
}

function storedInspectorWidth() {
  const stored = Number(window.localStorage.getItem('contentverse.documentInspectorWidth'))
  return Number.isFinite(stored)
    ? Math.max(minimumInspectorWidth, Math.min(maximumInspectorWidth, stored))
    : 410
}

class PdfViewerErrorBoundary extends Component<
  { children: ReactNode; onInitializationError: () => void; onRetry: () => void },
  { message?: string }
> {
  state: { message?: string } = {}

  static getDerivedStateFromError(error: unknown) {
    return {
      message: error instanceof Error
        ? error.message
        : 'The Syncfusion viewer could not be initialized.',
    }
  }

  componentDidCatch(error: unknown, info: ErrorInfo) {
    console.error('Syncfusion PDF Viewer failed.', error, info)
    this.props.onInitializationError()
  }

  render() {
    if (this.state.message) {
      return (
        <ViewerMessage
          title="PDF viewer could not be initialized"
          message={this.state.message}>
          <button className="button button--primary" type="button" onClick={this.props.onRetry}>
            <RefreshCw size={14} />Try again
          </button>
        </ViewerMessage>
      )
    }
    return this.props.children
  }
}

function ViewerMessage({
  title,
  message,
  children,
}: {
  title: string
  message: string
  children?: ReactNode
}) {
  return (
    <div className="viewer-message">
      <span className="file-icon file-icon--large"><FileText size={20} /></span>
      <strong>{title}</strong>
      <p>{message}</p>
      {children}
    </div>
  )
}
