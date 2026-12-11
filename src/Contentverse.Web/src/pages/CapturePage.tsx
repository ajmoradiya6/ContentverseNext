import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import * as Dialog from '@radix-ui/react-dialog'
import {
  AlertTriangle, Archive, CheckCircle2, FileImage, FileText, FolderOpen, LoaderCircle,
  ChevronLeft, ChevronRight, Pencil, Plus, RefreshCw, RotateCw, ScanLine, Settings2,
  GripVertical, Play, Search, ShieldCheck, Sparkles, Trash2, Undo2, X, XCircle,
} from 'lucide-react'
import { Fragment, createContext, useContext, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import type { ChangeEvent, FormEvent, ReactNode } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type {
  ActiveCaptureSession, AvailableDocumentType, CaptureDocumentCandidate, CaptureInboxItem, CaptureOperationsHealth, CaptureProcessingProgress,
  CaptureManifestBatchCreated, CaptureManifestBatchDetails, CaptureProfile, CaptureSession, CaptureSessionCreated, DocumentMetadataFieldDefinition,
  CaptureWatchEnrollment, CaptureWorkstationPage, RepositoryFolderOption,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { normalizeManifestPath, parseCaptureBatchManifest, parseCaptureBatchManifestFile } from '../capture-manifest'
import type { CaptureBatchManifest, CaptureManifestFileReference } from '../capture-manifest'

type ProcessingAvailability = 'Checking' | 'Available' | 'Offline' | 'Unknown'
const ProcessingAvailabilityContext = createContext<ProcessingAvailability>('Checking')
const isIndexing = (status: string) => status === 'Queued' || status === 'Processing'
const availabilityLabel = (value: ProcessingAvailability) => value === 'Offline' ? 'Processing service is offline' : value === 'Unknown' ? 'Unable to confirm processing availability' : 'Checking processing availability'
function ProcessingAvailabilityNotice() {
  const availability = useContext(ProcessingAvailabilityContext)
  if (availability === 'Available') return null
  return <div role="status" aria-live="polite" className="capture-session-message is-warning"><AlertTriangle size={20} /><span><strong>{availabilityLabel(availability)}</strong><small>{availability === 'Offline' ? 'Indexing is paused. Submitted documents are retained and will resume automatically when the service is available. You do not need to upload them again.' : availability === 'Unknown' ? 'We cannot confirm whether indexing can proceed. Your submitted documents remain in the queue. This page will check again automatically.' : 'Checking whether indexing can proceed.'}</small></span></div>
}

const supportedExtensions = ['.jpg', '.jpeg', '.png', '.tif', '.tiff', '.pdf']
const supportedSidecarExtensions = ['.json', '.xml', '.csv']
const terminalStatuses = new Set<CaptureSession['status']>(['NeedsReview', 'Completed', 'Failed', 'Expired'])

interface IntakeProgress {
  phase: 'creating' | 'uploading' | 'queuing'
  completed: number
  total: number
  fileName?: string
  groupName?: string
  groupsCompleted?: number
  groupTotal?: number
}

interface FolderImportGroup {
  key: string
  name: string
  relativePath: string
  files: File[]
  sidecarFiles: File[]
  sourceMetadata?: Record<string, string | null>
  sourceBatchId?: string
  externalDocumentId?: string
  documentTypeId?: string
  documentTypeName?: string
  pageSources?: Array<{ reference: CaptureManifestFileReference, file?: File }>
  resumeSessionId?: string
}

interface CaptureResumableUploadCreated {
  upload: { uploadId: string, receivedBytes: number, totalBytes: number, status: string }
  chunkSizeBytes: number
}

interface CaptureAiJobStarted {
  jobId: string
  status: string
  capability: 'ClassifyDocument' | 'ExtractMetadata' | 'QuestionAnswer'
  candidateOrdinal: number
  pageOrdinals: number[]
}

interface CaptureAiJobResult extends CaptureAiJobStarted {
  sessionId: string
  modelId: string
  resultJson?: string
  errorCode?: string
  errorMessage?: string
  reviewStatus: 'Pending' | 'Accepted' | 'PartiallyAccepted' | 'Rejected'
  reviewedBy?: string
  reviewJson?: string
  reviewedAt?: string
  createdAt: string
  completedAt?: string
}

interface CaptureAiClassificationSuggestion {
  documentTypeId?: string | null
  documentTypeCode?: string | null
  confidence: number
  reasoning?: string | null
}

interface CaptureAiMetadataSuggestion {
  values: Record<string, unknown>
  confidence: number
  unresolvedFields?: string[]
}

interface LocalScannerDevice {
  deviceId: string
  displayName: string
  adapterType: string
  hasFeeder: boolean
  supportsDuplex: boolean
  resolutions: number[]
  colorModes: string[]
}

interface ScannerSelection {
  deviceId: string
  displayName: string
  dpi: number
  colorMode: string
  useFeeder: boolean
  duplex: boolean
}

interface WorkstationPage extends CaptureWorkstationPage {
  rotationDegrees: number
  excluded: boolean
  documentGroup?: number
}

type CaptureInputMode = 'scanner' | 'files' | 'folder' | 'manifest'
type FolderGroupingMode = 'FirstLevelFolder' | 'LeafFolder' | 'File'
type CaptureSetupMode = 'quick' | 'profile'
type CaptureWizardStep = 'source' | 'configure' | 'intake' | 'review'

interface CaptureConfigurationRequest {
  profileId: null
  expectedRowVersion: null
  name: string
  sourceKind: CaptureProfile['sourceKind']
  roomId: string
  folderId: string | null
  documentTypeId: string
  workflowId: string | null
  documentNamePattern: string
  destinationPathPattern: string | null
  defaultMetadata: Record<string, string | null>
  scannerSettings: Record<string, string>
  automaticProcessingThreshold: number
  isEnabled: boolean
}

export function CapturePage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [searchParams] = useSearchParams()
  const fileInput = useRef<HTMLInputElement>(null)
  const folderInput = useRef<HTMLInputElement>(null)
  const manifestInput = useRef<HTMLInputElement>(null)
  const manifestFolderInput = useRef<HTMLInputElement>(null)
  const replacementIndex = useRef<number | null>(null)
  const replacementPageId = useRef('')
  const previousTenantId = useRef(workspace.selection?.tenantId)
  const activeRoomId = workspace.selection?.roomId && workspace.selection.roomId !== 'all'
    ? workspace.selection.roomId
    : workspace.bootstrap?.rooms.find(room => room.status === 'Active')?.roomId
  const [profileId, setProfileId] = useState('')
  const [setupMode, setSetupMode] = useState<CaptureSetupMode>('quick')
  const [quickConfiguration, setQuickConfiguration] = useState<CaptureConfigurationRequest>()
  const [files, setFiles] = useState<File[]>([])
  const [inputMode, setInputMode] = useState<CaptureInputMode>('files')
  const [captureWizardStep, setCaptureWizardStep] = useState<CaptureWizardStep>('source')
  const [folderGroups, setFolderGroups] = useState<FolderImportGroup[]>([])
  const [manifest, setManifest] = useState<CaptureBatchManifest>()
  const [manifestGroups, setManifestGroups] = useState<FolderImportGroup[]>([])
  const [folderImportSummary, setFolderImportSummary] = useState('')
  const [scanLaunchUri, setScanLaunchUri] = useState('')
  const [workstationPages, setWorkstationPages] = useState<WorkstationPage[]>([])
  const [selectedPageId, setSelectedPageId] = useState('')
  const [draggedPageId, setDraggedPageId] = useState('')
  const [pageDropTarget, setPageDropTarget] = useState<{ pageId: string, position: 'before' | 'after' }>()
  const [intakeError, setIntakeError] = useState('')
  const [progress, setProgress] = useState<IntakeProgress>()
  const [sessionId, setSessionId] = useState('')
  const [showProfileForm, setShowProfileForm] = useState(false)
  const [editingProfile, setEditingProfile] = useState<CaptureProfile>()
  const [reviewSessionId, setReviewSessionId] = useState('')
  const [reviewMetadata, setReviewMetadata] = useState<Record<number, Record<string, unknown>>>({})
  const [reviewDocumentTypeIds, setReviewDocumentTypeIds] = useState<Record<number, string>>({})
  const reviewMetadataRef = useRef(reviewMetadata)
  const reviewDocumentTypeIdsRef = useRef(reviewDocumentTypeIds)
  const activeReviewSessionRef = useRef('')
  const reviewDrafts = useRef<Record<string, { metadata: Record<number, Record<string, unknown>>, documentTypeIds: Record<number, string> }>>({})
  const [deleteTarget, setDeleteTarget] = useState<CaptureProfile>()
  const [watchMessage, setWatchMessage] = useState('')
  const [holdForIndexing, setHoldForIndexing] = useState(false)
  const [scannerDialogOpen, setScannerDialogOpen] = useState(false)
  const [closeWorkstationOpen, setCloseWorkstationOpen] = useState(false)
  const [scannerDevices, setScannerDevices] = useState<LocalScannerDevice[]>([])
  const [scannerDraft, setScannerDraft] = useState<ScannerSelection>()
  const [scannerSelection, setScannerSelection] = useState<ScannerSelection | undefined>(() => loadScannerSelection())
  const [scannerDiscoveryState, setScannerDiscoveryState] = useState<'idle' | 'launching' | 'loading' | 'ready' | 'error'>('idle')
  const [scannerDiscoveryError, setScannerDiscoveryError] = useState('')
  const [workbenchFilter, setWorkbenchFilter] = useState<'All' | 'Staged' | 'Indexing' | 'NeedsReview' | 'Completed' | 'Failed'>(() => searchParams.get('filter') === 'Staged' ? 'Staged' : 'All')
  const [workbenchSearch, setWorkbenchSearch] = useState('')
  const [workbenchDetailSessionId, setWorkbenchDetailSessionId] = useState('')
  const [workbenchDetailCandidates, setWorkbenchDetailCandidates] = useState<CaptureDocumentCandidate[]>([])
  const [workbenchOpeningSessionId, setWorkbenchOpeningSessionId] = useState('')
  const [workbenchActionError, setWorkbenchActionError] = useState('')
  const configureQuickCapture = useCallback((configuration?: CaptureConfigurationRequest) => {
    setQuickConfiguration(configuration)
    setIntakeError('')
  }, [])
  const discoverScanners = useCallback(async () => {
    const nonce = crypto.randomUUID().replaceAll('-', '')
    setScannerDialogOpen(true)
    setScannerDevices([])
    setScannerDiscoveryError('')
    setScannerDiscoveryState('launching')
    window.location.assign(`contentverse-capture://setup/${nonce}?origin=${encodeURIComponent(window.location.origin)}`)
    let lastError = 'Contentverse Capture Agent did not respond.'
    for (let attempt = 0; attempt < 60; attempt += 1) {
      await delay(500)
      try {
        setScannerDiscoveryState('loading')
        const response = await fetch(`http://127.0.0.1:17843/scanners?nonce=${encodeURIComponent(nonce)}`, {
          headers: { Accept: 'application/json' }, cache: 'no-store',
        })
        const payload = await response.json() as { devices?: LocalScannerDevice[], message?: string }
        if (!response.ok) throw new Error(payload.message || `Scanner discovery failed (${response.status}).`)
        const devices = payload.devices || []
        setScannerDevices(devices)
        if (!devices.length) {
          setScannerDiscoveryError('No Windows WIA scanners were found. Connect and power on a scanner, then retry.')
          setScannerDiscoveryState('error')
          return
        }
        const device = devices.find(item => item.deviceId === scannerSelection?.deviceId) || devices[0]
        setScannerDraft(scannerSelectionForDevice(device, scannerSelection))
        setScannerDiscoveryState('ready')
        return
      } catch (error) {
        lastError = error instanceof Error ? error.message : lastError
      }
    }
    setScannerDiscoveryError(`${lastError} Allow the browser to open Contentverse Capture Agent, then try again.`)
    setScannerDiscoveryState('error')
  }, [scannerSelection])

  const profiles = useQuery({
    queryKey: ['capture-profiles', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureProfile[]>('/admin/capture/profiles', signal),
  })
  const manifestDocumentTypes = useQuery({
    queryKey: ['capture-manifest-document-types', activeRoomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(`/api/document-types?roomId=${activeRoomId}`, signal),
    enabled: Boolean(activeRoomId),
  })
  const processingAvailability = useQuery({
    queryKey: ['capture-processing-availability', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<{ available: boolean }>('/admin/capture/processing-availability', signal),
    refetchInterval: 10_000,
    retry: false,
  })
  const availability: ProcessingAvailability = processingAvailability.isError ? 'Unknown'
    : processingAvailability.data ? processingAvailability.data.available ? 'Available' : 'Offline' : 'Checking'
  const health = useQuery({
    queryKey: ['capture-health', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureOperationsHealth>('/admin/capture/health', signal),
    refetchInterval: 15_000,
  })
  const watches = useQuery({
    queryKey: ['capture-watches', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureWatchEnrollment[]>('/admin/capture/watches', signal),
    refetchInterval: 15_000,
  })
  const exceptions = useQuery({
    queryKey: ['capture-exceptions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureSession[]>('/admin/capture/exceptions?limit=100', signal),
    refetchInterval: 15_000,
  })
  const activeSessions = useQuery({
    queryKey: ['capture-active-sessions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<ActiveCaptureSession[]>('/admin/capture/active?limit=100', signal),
    enabled: Boolean(workspace.selection?.tenantId && sessionId),
    refetchInterval: 2_000,
  })
  const workbench = useQuery({
    queryKey: ['capture-workbench', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<ActiveCaptureSession[]>('/admin/capture/workbench?limit=300', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: 3_000,
  })
  const workbenchDetailItem = workbench.data?.find(item => item.session.sessionId === workbenchDetailSessionId)
  const startWorkbenchIndexing = useMutation({
    mutationFn: (id: string) => workspace.api.postJson<CaptureSession>(`/api/capture/sessions/${id}/complete`, {}),
    onSuccess: async value => {
      setSessionId(value.sessionId)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-workbench'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-inbox'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-active-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })
  const resumableSessions = useQuery({
    queryKey: ['capture-resumable-sessions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureSession[]>('/api/capture/sessions/resumable?limit=20', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: sessionId ? false : 5_000,
  })
  const session = useQuery({
    queryKey: ['capture-session', sessionId],
    queryFn: ({ signal }) => workspace.api.get<CaptureSession>(`/api/capture/sessions/${sessionId}`, signal),
    enabled: Boolean(sessionId),
    refetchInterval: query => {
      const status = (query.state.data as CaptureSession | undefined)?.status
      // A review can be resolved from the exception queue or another tab. Keep
      // this session fresh so a previously rendered review cannot remain open.
      if (status === 'NeedsReview') return 5_000
      return status && terminalStatuses.has(status) ? false : 2_000
    },
  })
  const interactiveSession = Boolean(session.data && CaptureSessionUsesWorkstation(session.data))
  const acquisitionComplete = session.data?.scannerSettings['contentverse.acquisitionComplete']?.toLowerCase() === 'true'
  const sessionCandidates = useQuery({
    queryKey: ['capture-session-candidates', sessionId],
    queryFn: ({ signal }) => workspace.api.get<CaptureDocumentCandidate[]>(`/api/capture/sessions/${sessionId}/candidates`, signal),
    enabled: Boolean(sessionId && session.data && session.data.status !== 'Open'),
    refetchInterval: session.data?.status === 'Queued' || session.data?.status === 'Processing' ? 2_000 : false,
  })
  const capturedPages = useQuery({
    queryKey: ['capture-session-pages', sessionId],
    queryFn: ({ signal }) => workspace.api.get<CaptureWorkstationPage[]>(`/api/capture/sessions/${sessionId}/pages`, signal),
    enabled: Boolean(sessionId && interactiveSession && session.data?.status === 'Open'),
    refetchInterval: 1_500,
  })
  const selectedWorkstationPage = workstationPages.find(page => page.pageId === selectedPageId)
  const selectedPreview = useQuery({
    queryKey: ['capture-page-preview', sessionId, selectedPageId],
    queryFn: ({ signal }) => workspace.api.download(`/api/capture/sessions/${sessionId}/pages/${selectedPageId}/preview`, signal),
    enabled: Boolean(sessionId && selectedPageId && selectedWorkstationPage),
    staleTime: Infinity,
  })
  const selectedPreviewUrl = useBlobUrl(selectedPreview.data)
  const candidates = useQuery({
    queryKey: ['capture-candidates', reviewSessionId],
    queryFn: ({ signal }) => workspace.api.get<CaptureDocumentCandidate[]>(`/api/capture/sessions/${reviewSessionId}/candidates`, signal),
    enabled: Boolean(reviewSessionId),
  })
  const reviewSession = exceptions.data?.find(item => item.sessionId === reviewSessionId)
    || (session.data?.sessionId === reviewSessionId && session.data.status === 'NeedsReview' ? session.data : undefined)
    || workbench.data?.find(item => item.session.sessionId === reviewSessionId && item.session.status === 'NeedsReview')?.session
  const reviewPages = useQuery({
    queryKey: ['capture-review-pages', reviewSessionId],
    queryFn: ({ signal }) => workspace.api.get<CaptureWorkstationPage[]>(`/api/capture/sessions/${reviewSessionId}/pages`, signal),
    enabled: Boolean(reviewSessionId && reviewSession),
    staleTime: 30_000,
  })
  const reviewDocumentTypes = useQuery({
    queryKey: ['capture-review-document-types', reviewSession?.roomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(`/api/document-types?roomId=${reviewSession?.roomId}`, signal),
    enabled: Boolean(reviewSession?.roomId && reviewSessionId),
  })
  const reviewTypesAvailable = Boolean(candidates.data?.length && candidates.data.every(candidate => {
    const selectedId = reviewDocumentTypeIds[candidate.ordinal] || candidate.documentTypeId || reviewSession?.documentTypeId
    return reviewDocumentTypes.data?.some(type => type.documentTypeId === selectedId)
  }))

  const enabledProfiles = useMemo(
    () => (profiles.data || []).filter(profile => profile.isEnabled && (!activeRoomId || profile.roomId === activeRoomId)),
    [activeRoomId, profiles.data],
  )

  useEffect(() => {
    const requestedSessionId = searchParams.get('session')
    if (requestedSessionId && requestedSessionId !== sessionId) setSessionId(requestedSessionId)
  }, [searchParams, sessionId])

  useEffect(() => {
    const requestedFilter = searchParams.get('filter')
    if (requestedFilter && ['All', 'Staged', 'Indexing', 'NeedsReview', 'Completed', 'Failed'].includes(requestedFilter))
      setWorkbenchFilter(requestedFilter as 'All' | 'Staged' | 'Indexing' | 'NeedsReview' | 'Completed' | 'Failed')
  }, [searchParams])

  useEffect(() => {
    if (profileId && enabledProfiles.some(profile => profile.profileId === profileId)) return
    setProfileId(enabledProfiles[0]?.profileId || '')
  }, [enabledProfiles, profileId])

  useEffect(() => {
    const handoff = sessionStorage.getItem('contentverse.cloudImport.handoff')
    if (!handoff || !enabledProfiles.length || !manifestDocumentTypes.data?.length) return
    try {
      const payload = JSON.parse(handoff) as { profileId?: string, manifest?: unknown }
      const profile = enabledProfiles.find(item => item.profileId === payload.profileId)
      if (!profile) throw new Error('The Cloud Import Capture Profile is not available in this room.')
      const parsed = parseCaptureBatchManifest(JSON.stringify(payload.manifest))
      const available = manifestDocumentTypes.data
      const groups = parsed.documents.map(document => {
        const documentType = document.documentType
          ? available.find(type => [type.documentTypeId, type.typeCode, type.name]
            .some(value => value.localeCompare(document.documentType!, undefined, { sensitivity: 'base' }) === 0))
          : available.find(type => type.documentTypeId === profile.documentTypeId)
        if (!documentType) throw new Error(`Document Type for '${document.externalId}' is not available in this room.`)
        if (documentType.documentTypeId !== profile.documentTypeId)
          throw new Error(`Cloud document '${document.externalId}' does not match Capture Profile '${profile.name}'.`)
        return {
          key: `${parsed.batchId}:${document.externalId}`,
          name: document.documentName,
          relativePath: `manifest/${parsed.batchId}/${document.externalId}`,
          files: [], sidecarFiles: [], sourceMetadata: document.indexFields,
          sourceBatchId: parsed.batchId, externalDocumentId: document.externalId,
          documentTypeId: documentType.documentTypeId, documentTypeName: documentType.name,
          pageSources: document.files.map(reference => ({ reference })),
        }
      })
      setSetupMode('profile'); setProfileId(profile.profileId); setInputMode('manifest')
      setManifest(parsed); setManifestGroups(groups); setFiles([]); setFolderGroups([])
      setCaptureWizardStep('review')
      setFolderImportSummary(`${groups.length} cloud document${groups.length === 1 ? '' : 's'} ready for governed intake.`)
      setIntakeError('')
    } catch (error) {
      setIntakeError(error instanceof Error ? error.message : 'Cloud Import could not be handed to Capture.')
    } finally {
      sessionStorage.removeItem('contentverse.cloudImport.handoff')
    }
  }, [enabledProfiles, manifestDocumentTypes.data])

  useEffect(() => {
    if (previousTenantId.current === workspace.selection?.tenantId) return
    previousTenantId.current = workspace.selection?.tenantId
    setSessionId('')
    setReviewSessionId('')
  }, [workspace.selection?.tenantId])

  useEffect(() => {
    if (sessionId || !resumableSessions.data?.length) return
    const restored = resumableSessions.data[0]
    setSessionId(restored.sessionId)
    if (enabledProfiles.some(profile => profile.profileId === restored.profileId)) setProfileId(restored.profileId)
  }, [enabledProfiles, resumableSessions.data, sessionId])

  useEffect(() => {
    if (session.data?.status === 'NeedsReview') {
      setReviewSessionId(session.data.sessionId)
      void queryClient.invalidateQueries({ queryKey: ['capture-exceptions'] })
    }
    if (session.data && terminalStatuses.has(session.data.status)) {
      void queryClient.invalidateQueries({ queryKey: ['capture-health'] })
    }
  }, [queryClient, session.data])

  useEffect(() => {
    if (!reviewSessionId || reviewSession || exceptions.isLoading) return
    if (sessionId === reviewSessionId && (session.isLoading || !session.data)) return
    setReviewSessionId('')
  }, [exceptions.isLoading, reviewSession, reviewSessionId, session.data, session.isLoading, sessionId])

  useEffect(() => { reviewMetadataRef.current = reviewMetadata }, [reviewMetadata])
  useEffect(() => { reviewDocumentTypeIdsRef.current = reviewDocumentTypeIds }, [reviewDocumentTypeIds])
  useEffect(() => {
    const previous = activeReviewSessionRef.current
    if (previous) reviewDrafts.current[previous] = {
      metadata: reviewMetadataRef.current,
      documentTypeIds: reviewDocumentTypeIdsRef.current,
    }
    const saved = reviewSessionId ? reviewDrafts.current[reviewSessionId] : undefined
    setReviewMetadata(saved?.metadata || {})
    setReviewDocumentTypeIds(saved?.documentTypeIds || {})
    activeReviewSessionRef.current = reviewSessionId
  }, [reviewSessionId])

  useEffect(() => {
    if (inputMode === 'scanner' && (captureWizardStep === 'intake' || captureWizardStep === 'review'))
      setCaptureWizardStep('configure')
  }, [captureWizardStep, inputMode])

  const captureConfigurationReady = setupMode === 'profile' ? Boolean(profileId) : Boolean(quickConfiguration)
  const scannerConfigurationReady = inputMode !== 'scanner' || Boolean(scannerSelection)
  const captureConfigurationStepReady = captureConfigurationReady && scannerConfigurationReady
  const selectedScannerSettings = () => scannerSelection ? {
    deviceId: scannerSelection.deviceId,
    dpi: String(scannerSelection.dpi),
    colorMode: scannerSelection.colorMode,
    useFeeder: String(scannerSelection.useFeeder),
    duplex: String(scannerSelection.duplex),
  } : undefined
  const sessionConfiguration = () => setupMode === 'profile'
    ? { profileId, configuration: null, scannerSettings: inputMode === 'scanner' ? selectedScannerSettings() : undefined }
    : { profileId: null, configuration: quickConfiguration, scannerSettings: inputMode === 'scanner' ? selectedScannerSettings() : undefined }
  const sessionConfigurationFor = (group: FolderImportGroup) => {
    if (setupMode === 'profile' || !quickConfiguration || !group.documentTypeId ||
        group.documentTypeId === quickConfiguration.documentTypeId)
      return sessionConfiguration()
    return {
      profileId: null,
      configuration: {
        ...quickConfiguration,
        documentTypeId: group.documentTypeId,
        workflowId: null,
        defaultMetadata: {},
        destinationPathPattern: null,
      },
    }
  }

  useEffect(() => {
    if (!capturedPages.data) return
    setWorkstationPages(current => {
      const incoming = new Map(capturedPages.data.map(page => [page.pageId, page]))
      const existingIds = new Set(current.map(page => page.pageId))
      const retained = current.filter(page => incoming.has(page.pageId)).map(page => ({ ...page, ...incoming.get(page.pageId)! }))
      const lastDocumentGroup = current.reduce((maximum, page) => Math.max(maximum, page.documentGroup || 0), 0)
      const added = capturedPages.data.filter(page => !existingIds.has(page.pageId))
        .map(page => ({ ...page, rotationDegrees: 0, excluded: false, documentGroup: lastDocumentGroup || undefined }))
      if (replacementIndex.current != null && added.length) {
        retained.splice(Math.min(replacementIndex.current, retained.length), 0, added[0])
        replacementIndex.current = null
        replacementPageId.current = ''
        return [...retained, ...added.slice(1)]
      }
      return [...retained, ...added]
    })
  }, [capturedPages.data])

  useEffect(() => {
    if (selectedPageId && workstationPages.some(page => page.pageId === selectedPageId)) return
    setSelectedPageId(workstationPages.find(page => !page.excluded)?.pageId || workstationPages[0]?.pageId || '')
  }, [selectedPageId, workstationPages])

  useEffect(() => {
    if (!reviewDocumentTypes.data || !candidates.data || !reviewSession) return
    setReviewDocumentTypeIds(current => {
      const next = { ...current }
      for (const candidate of candidates.data)
        if (!next[candidate.ordinal]) next[candidate.ordinal] = candidate.documentTypeId || reviewSession.documentTypeId
      return next
    })
    setReviewMetadata(current => {
      const next = { ...current }
      for (const candidate of candidates.data) {
        if (next[candidate.ordinal]) continue
        const candidateTypeId = candidate.documentTypeId || reviewSession.documentTypeId
        const candidateType = reviewDocumentTypes.data.find(type => type.documentTypeId === candidateTypeId)
        if (!candidateType) continue
        const stored = { ...candidate.extractedMetadata, ...candidate.metadataOverrides }
        next[candidate.ordinal] = Object.fromEntries(candidateType.fields.map(field => [
          field.fieldKey,
          Object.prototype.hasOwnProperty.call(stored, field.fieldKey)
            ? parseMetadataValue(stored[field.fieldKey])
            : initialMetadataValue(field),
        ]))
      }
      return next
    })
  }, [candidates.data, reviewDocumentTypes.data, reviewSession])

  const uploadCaptureFile = async (created: CaptureSessionCreated, ordinal: number, file: File) => {
    const headers = { 'X-Contentverse-Capture-Token': created.agentToken }
    if (file.size < 8 * 1024 * 1024) {
      return workspace.api.request(`/api/capture-agent/sessions/${created.session.sessionId}/pages/${ordinal}`, {
        method: 'PUT', body: file,
        headers: {
          ...headers,
          'Content-Type': mediaType(file),
          'X-Contentverse-File-Name-Encoded': encodeFileNameHeader(file.name),
        },
      })
    }
    const checkpoint = await workspace.api.request<CaptureResumableUploadCreated>(
      `/api/capture-agent/sessions/${created.session.sessionId}/uploads`, {
        method: 'POST',
        body: JSON.stringify({ ordinal, fileName: file.name, mediaType: mediaType(file), totalBytes: file.size }),
        headers: { ...headers, 'Content-Type': 'application/json' },
      })
    let offset = checkpoint.upload.receivedBytes
    while (offset < file.size) {
      const chunk = file.slice(offset, Math.min(offset + checkpoint.chunkSizeBytes, file.size), file.type)
      const state = await workspace.api.request<CaptureResumableUploadCreated>(
        `/api/capture-agent/sessions/${created.session.sessionId}/uploads/${checkpoint.upload.uploadId}/chunks/${offset}`, {
          method: 'PUT', body: chunk, headers: { ...headers, 'Content-Type': 'application/octet-stream' },
        })
      offset = state.upload.receivedBytes
    }
    return workspace.api.request(
      `/api/capture-agent/sessions/${created.session.sessionId}/uploads/${checkpoint.upload.uploadId}/complete`,
      { method: 'POST', headers })
  }

  const importRemoteCapturePage = (created: CaptureSessionCreated, ordinal: number, reference: CaptureManifestFileReference) =>
    workspace.api.request(`/api/capture-agent/sessions/${created.session.sessionId}/pages/${ordinal}/remote`, {
      method: 'POST',
      body: JSON.stringify({
        uri: reference.uri,
        fileName: reference.fileName,
        mediaType: reference.mediaType,
        expectedSha256: reference.sha256 || null,
      }),
      headers: { 'Content-Type': 'application/json', 'X-Contentverse-Capture-Token': created.agentToken },
    })

  const startCapture = useMutation({
    mutationFn: async () => {
      if (!captureConfigurationReady) throw new Error('Apply Quick Scan settings or choose a saved profile before adding pages.')
      if (!files.length) throw new Error('Choose at least one page or PDF.')
      setProgress({ phase: 'creating', completed: 0, total: files.length })
      const resumeKey = `contentverse.capture.upload.${workspace.selection?.tenantId || 'tenant'}`
      const selectionIdentity = fileSelectionIdentity(files)
      let resumeSessionId = ''
      try {
        const saved = JSON.parse(sessionStorage.getItem(resumeKey) || '{}') as { sessionId?: string, selectionIdentity?: string }
        if (saved.selectionIdentity === selectionIdentity) resumeSessionId = saved.sessionId || ''
      } catch { sessionStorage.removeItem(resumeKey) }
      const canResume = Boolean(resumeSessionId)
      const created = canResume
        ? await workspace.api.postJson<CaptureSessionCreated>(`/api/capture/sessions/${resumeSessionId}/resume`, {})
        : await workspace.api.postJson<CaptureSessionCreated>('/api/capture/sessions', {
          ...sessionConfiguration(), expectedPageCount: files.length,
        })
      sessionStorage.setItem(resumeKey, JSON.stringify({ sessionId: created.session.sessionId, selectionIdentity }))
      setSessionId(created.session.sessionId)
      for (let index = 0; index < files.length; index += 1) {
        const file = files[index]
        setProgress({ phase: 'uploading', completed: index, total: files.length, fileName: file.name })
        await uploadCaptureFile(created, index + 1, file)
        setProgress({ phase: 'uploading', completed: index + 1, total: files.length, fileName: file.name })
      }
      setProgress({ phase: 'queuing', completed: files.length, total: files.length })
      if (holdForIndexing)
        return workspace.api.postJson<CaptureSession>(`/api/capture/sessions/${created.session.sessionId}/hold`, {})
      return workspace.api.request<CaptureSession>(`/api/capture-agent/sessions/${created.session.sessionId}/complete`, {
        method: 'POST',
        body: JSON.stringify({ expectedPageCount: files.length }),
        headers: {
          'Content-Type': 'application/json',
          'X-Contentverse-Capture-Token': created.agentToken,
        },
      })
    },
    onSuccess: async value => {
      setSessionId(value.sessionId)
      setFiles([])
      sessionStorage.removeItem(`contentverse.capture.upload.${workspace.selection?.tenantId || 'tenant'}`)
      setProgress(undefined)
      setIntakeError('')
      if (fileInput.current) fileInput.current.value = ''
      await queryClient.invalidateQueries({ queryKey: ['capture-health'] })
      await queryClient.invalidateQueries({ queryKey: ['capture-inbox'] })
    },
    onError: error => {
      setProgress(undefined)
      setIntakeError(error.message)
    },
  })

  const startFolderImport = useMutation({
    mutationFn: async () => {
      if (!captureConfigurationReady) throw new Error('Apply Quick Scan settings or choose a saved profile before importing a folder.')
      let importGroups = inputMode === 'manifest' ? manifestGroups : folderGroups
      if (!importGroups.length) throw new Error(inputMode === 'manifest'
        ? 'Choose a valid manifest and its source folder.'
        : 'Choose a folder containing at least one supported file.')
      let totalFiles = importGroups.reduce((total, group) => total + (group.pageSources?.length || group.files.length), 0)
      let completedFiles = 0
      let duplicateCount = 0
      let lastSession: CaptureSession | undefined
      let durableManifestBatchId: string | undefined
      setFolderImportSummary('')
      if (inputMode === 'manifest' && manifest) {
        const roomId = setupMode === 'profile' ? currentProfile?.roomId : quickConfiguration?.roomId
        if (!roomId) throw new Error('The manifest capture configuration is incomplete.')
        const groupsByExternalId = new Map(manifestGroups.map(group => [group.externalDocumentId?.toLocaleLowerCase(), group]))
        const documentTypeIds = [...new Set(manifestGroups.map(group => group.documentTypeId)
          .filter((value): value is string => Boolean(value)))]
        if (documentTypeIds.length < 1) throw new Error('The manifest Document Types could not be resolved.')
        const durable = await workspace.api.postJson<CaptureManifestBatchCreated>('/admin/capture/manifests', {
          externalBatchId: manifest.batchId,
          schemaVersion: manifest.schemaVersion,
          roomId,
          documentTypeId: documentTypeIds.length === 1 ? documentTypeIds[0] : null,
          documents: manifest.documents.map(document => ({
            externalDocumentId: document.externalId,
            documentName: document.documentName,
            documentTypeId: groupsByExternalId.get(document.externalId.toLocaleLowerCase())!.documentTypeId!,
            indexFields: document.indexFields,
            fileReferences: document.files.map(file => file.path),
          })),
        })
        durableManifestBatchId = durable.batch.manifestBatchId
        if (durable.alreadyExisted) {
          const details = await workspace.api.get<CaptureManifestBatchDetails>(`/admin/capture/manifests/${durableManifestBatchId}`)
          const existing = new Map(details.items.map(item => [item.externalDocumentId.toLocaleLowerCase(), item]))
          importGroups = importGroups.flatMap(group => {
            const item = existing.get((group.externalDocumentId || '').toLocaleLowerCase())
            if (!item?.sessionId) return [group]
            return item.status === 'Open' ? [{ ...group, resumeSessionId: item.sessionId }] : []
          })
          totalFiles = importGroups.reduce((total, group) => total + (group.pageSources?.length || group.files.length), 0)
          if (!importGroups.length)
            throw new Error(`Manifest batch '${manifest.batchId}' is already fully submitted. Open Processing Jobs to inspect it.`)
        }
      }
      for (let groupIndex = 0; groupIndex < importGroups.length; groupIndex += 1) {
        const group = importGroups[groupIndex]
        const sourceMetadata = group.sourceMetadata || await readSourceMetadata(group.sidecarFiles)
        const pageSources = group.pageSources || group.files.map((file, index) => ({
          reference: { path: file.name, ordinal: index + 1 } as CaptureManifestFileReference,
          file,
        }))
        setProgress({
          phase: 'creating', completed: completedFiles, total: totalFiles, groupName: group.name,
          groupsCompleted: groupIndex, groupTotal: importGroups.length,
        })
        const created = group.resumeSessionId
          ? await workspace.api.postJson<CaptureSessionCreated>(`/api/capture/sessions/${group.resumeSessionId}/resume`, {})
          : await workspace.api.postJson<CaptureSessionCreated>('/api/capture/sessions', {
            ...sessionConfigurationFor(group),
            expectedPageCount: pageSources.length,
            groupingMode: 'SingleDocument',
            sourceFolderName: group.name,
            sourceRelativePath: group.relativePath,
            sourceMetadata,
            sourceBatchId: group.sourceBatchId || null,
            externalDocumentId: group.externalDocumentId || null,
            manifestBatchId: durableManifestBatchId || null,
          })
        setSessionId(created.session.sessionId)
        for (let fileIndex = 0; fileIndex < pageSources.length; fileIndex += 1) {
          const source = pageSources[fileIndex]
          setProgress({
            phase: 'uploading', completed: completedFiles, total: totalFiles,
            fileName: source.file?.name || source.reference.fileName || source.reference.path,
            groupName: group.name, groupsCompleted: groupIndex, groupTotal: importGroups.length,
          })
          if (source.file) await uploadCaptureFile(created, fileIndex + 1, source.file)
          else await importRemoteCapturePage(created, fileIndex + 1, source.reference)
          completedFiles += 1
        }
        setProgress({
          phase: 'queuing', completed: completedFiles, total: totalFiles, groupName: group.name,
          groupsCompleted: groupIndex, groupTotal: importGroups.length,
        })
        lastSession = holdForIndexing
          ? await workspace.api.postJson<CaptureSession>(`/api/capture/sessions/${created.session.sessionId}/hold`, {})
          : await workspace.api.request<CaptureSession>(`/api/capture-agent/sessions/${created.session.sessionId}/complete`, {
            method: 'POST',
            body: JSON.stringify({ expectedPageCount: pageSources.length }),
            headers: {
              'Content-Type': 'application/json',
              'X-Contentverse-Capture-Token': created.agentToken,
            },
          })
        if (lastSession.status === 'Duplicate') duplicateCount += 1
      }
      if (!lastSession) throw new Error('No folder import sessions were created.')
      return { lastSession, groupCount: importGroups.length, fileCount: totalFiles, duplicateCount,
        manifestBatchId: inputMode === 'manifest' ? manifest?.batchId : undefined }
    },
    onSuccess: async value => {
      setSessionId(value.lastSession.sessionId)
      const queuedCount = value.groupCount - value.duplicateCount
      setFolderImportSummary(`${queuedCount} document${queuedCount === 1 ? '' : 's'} ${holdForIndexing ? 'securely staged for later indexing' : 'queued'} from ${value.fileCount} file${value.fileCount === 1 ? '' : 's'}${value.duplicateCount ? ` · ${value.duplicateCount} duplicate${value.duplicateCount === 1 ? '' : 's'} skipped` : ''}.`)
      setFolderGroups([])
      setManifestGroups([])
      setProgress(undefined)
      setIntakeError('')
      if (folderInput.current) folderInput.current.value = ''
      if (manifestFolderInput.current) manifestFolderInput.current.value = ''
      await queryClient.invalidateQueries({ queryKey: ['capture-health'] })
      await queryClient.invalidateQueries({ queryKey: ['capture-manifest-batches'] })
      await queryClient.invalidateQueries({ queryKey: ['capture-inbox'] })
    },
    onError: error => {
      setProgress(undefined)
      setIntakeError(error.message)
    },
  })

  const startDeviceScan = useMutation({
    mutationFn: async () => {
      if (!captureConfigurationReady) throw new Error('Complete the required scan settings or choose a saved profile before starting the scanner.')
      if (!scannerSelection) throw new Error('Select a connected scanner before starting the scan.')
      setIntakeError('')
      const created = await workspace.api.postJson<CaptureSessionCreated>('/api/capture/sessions', {
        ...sessionConfiguration(),
        expectedPageCount: null,
        interactiveReview: true,
      })
      setSessionId(created.session.sessionId)
      setScanLaunchUri(created.launchUri)
      setWorkstationPages([])
      setSelectedPageId('')
      window.location.assign(created.launchUri)
      return created.session
    },
    onError: error => setIntakeError(error.message),
  })

  const finishWorkstation = useMutation({
    mutationFn: async () => {
      const included = workstationPages.filter(page => !page.excluded)
      if (!sessionId || !included.length) throw new Error('Keep at least one page before finishing the scan.')
      return workspace.api.postJson<CaptureSession>(`/api/capture/sessions/${sessionId}/complete`, {
        pages: included.map(page => ({ pageId: page.pageId, rotationDegrees: page.rotationDegrees, documentGroup: page.documentGroup || null })),
      })
    },
    onSuccess: async value => {
      setSessionId(value.sessionId)
      setScanLaunchUri('')
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-session', value.sessionId] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
    onError: error => setIntakeError(error.message),
  })

  const holdWorkstation = useMutation({
    mutationFn: async () => {
      if (!sessionId || !workstationPages.some(page => !page.excluded))
        throw new Error('Capture at least one page before saving to Staged.')
      const included = workstationPages.filter(page => !page.excluded)
      return workspace.api.postJson<CaptureSession>(`/api/capture/sessions/${sessionId}/hold`, {
        pages: included.map(page => ({ pageId: page.pageId, rotationDegrees: page.rotationDegrees, documentGroup: page.documentGroup || null })),
      })
    },
    onSuccess: async value => {
      setCloseWorkstationOpen(false)
      setSessionId(value.sessionId)
      setScanLaunchUri('')
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-session', value.sessionId] }),
        queryClient.invalidateQueries({ queryKey: ['capture-inbox'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
      setWorkbenchFilter('Staged')
      navigate('/capture?filter=Staged')
    },
    onError: error => setIntakeError(error.message),
  })

  const discardWorkstation = useMutation({
    mutationFn: async () => {
      if (!sessionId) throw new Error('The scan workstation session is no longer available.')
      await workspace.api.delete<void>(`/api/capture/sessions/${sessionId}`)
      return sessionId
    },
    onSuccess: async discardedSessionId => {
      setCloseWorkstationOpen(false)
      setSessionId('')
      setScanLaunchUri('')
      setWorkstationPages([])
      setSelectedPageId('')
      setCaptureWizardStep('source')
      setIntakeError('')
      await Promise.all([
        queryClient.removeQueries({ queryKey: ['capture-session', discardedSessionId] }),
        queryClient.removeQueries({ queryKey: ['capture-session-pages', discardedSessionId] }),
        queryClient.invalidateQueries({ queryKey: ['capture-resumable-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-active-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-workbench'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })

  const scanMore = useMutation({
    mutationFn: async () => {
      if (!sessionId || !scanLaunchUri) throw new Error('The scanner launch session is no longer available.')
      await workspace.api.postJson<void>(`/api/capture/sessions/${sessionId}/scan-more`, {})
      window.location.assign(scanLaunchUri)
    },
    onError: error => {
      if (replacementPageId.current)
        excludeWorkstationPage(replacementPageId.current, false)
      replacementIndex.current = null
      replacementPageId.current = ''
      setIntakeError(error.message)
    },
  })

  const rotateWorkstationPage = (pageId: string) => setWorkstationPages(current => current.map(page =>
    page.pageId === pageId ? { ...page, rotationDegrees: (page.rotationDegrees + 90) % 360 } : page))
  const excludeWorkstationPage = (pageId: string, excluded: boolean) => setWorkstationPages(current => {
    const index = current.findIndex(page => page.pageId === pageId)
    if (index < 0) return current
    const manual = current.some(page => page.documentGroup)
    const neighborGroup = [...current.slice(0, index)].reverse().find(page => !page.excluded)?.documentGroup
      || current.slice(index + 1).find(page => !page.excluded)?.documentGroup || 1
    const changed = current.map(page => page.pageId === pageId
      ? { ...page, excluded, documentGroup: !excluded && manual ? neighborGroup : page.documentGroup }
      : page)
    return manual ? normalizeDocumentGroups(changed) : changed
  })
  const moveWorkstationPage = (pageId: string, direction: -1 | 1) => setWorkstationPages(current => {
    const from = current.findIndex(page => page.pageId === pageId)
    const to = from + direction
    if (from < 0 || to < 0 || to >= current.length) return current
    if (current.some(page => page.documentGroup) && current[from].documentGroup !== current[to].documentGroup)
      return current
    const next = [...current]
    ;[next[from], next[to]] = [next[to], next[from]]
    return next
  })
  const reorderWorkstationPage = (pageId: string, targetPageId: string, position: 'before' | 'after') => setWorkstationPages(current => {
    const from = current.findIndex(page => page.pageId === pageId)
    const target = current.findIndex(page => page.pageId === targetPageId)
    if (from < 0 || target < 0 || from === target) return current
    if (current.some(page => page.documentGroup) && current[from].documentGroup !== current[target].documentGroup)
      return current
    const next = [...current]
    const [moved] = next.splice(from, 1)
    const adjustedTarget = next.findIndex(page => page.pageId === targetPageId)
    next.splice(adjustedTarget + (position === 'after' ? 1 : 0), 0, moved)
    return next
  })
  const rescanWorkstationPage = (pageId: string) => {
    const index = workstationPages.findIndex(page => page.pageId === pageId)
    if (index < 0) return
    replacementIndex.current = index
    replacementPageId.current = pageId
    excludeWorkstationPage(pageId, true)
    scanMore.mutate()
  }
  const splitBeforeWorkstationPage = (pageId: string) => setWorkstationPages(current => {
    const normalized = normalizeDocumentGroups(current)
    const index = normalized.findIndex(page => page.pageId === pageId)
    if (index <= 0 || !normalized.slice(0, index).some(page => !page.excluded)) return current
    return normalizeDocumentGroups(normalized.map((page, pageIndex) =>
      pageIndex >= index && !page.excluded ? { ...page, documentGroup: (page.documentGroup || 1) + 1 } : page))
  })
  const mergeWithPreviousDocument = (pageId: string) => setWorkstationPages(current => {
    const normalized = normalizeDocumentGroups(current)
    const selected = normalized.find(page => page.pageId === pageId)
    const group = selected?.documentGroup || 1
    if (group <= 1) return current
    return normalizeDocumentGroups(normalized.map(page => {
      if (!page.documentGroup || page.documentGroup < group) return page
      return { ...page, documentGroup: page.documentGroup - 1 }
    }))
  })
  const useAutomaticBoundaries = () => setWorkstationPages(current => current.map(page => ({ ...page, documentGroup: undefined })))

  const resolveReview = useMutation({
    mutationFn: async () => {
      if (!reviewSessionId || !reviewDocumentTypes.data)
        throw new Error('The Document Type snapshot is unavailable for this review.')
      const missing = (candidates.data || []).flatMap(candidate => {
        const candidateType = reviewDocumentTypes.data?.find(type => type.documentTypeId === reviewDocumentTypeIds[candidate.ordinal])
        return (candidateType?.fields || [])
        .filter(field => field.fieldType !== 'AutoSequence' && field.isRequired
          && isEmptyMetadataValue(reviewMetadata[candidate.ordinal]?.[field.fieldKey]))
        .map(field => `Document ${candidate.ordinal}: ${field.label}`)
      })
      if (missing.length) throw new Error(`Complete required index fields: ${missing.join(', ')}`)
      return workspace.api.postJson<CaptureSession>(`/admin/capture/exceptions/${reviewSessionId}/resolve`, {
        candidates: (candidates.data || []).map(candidate => {
          const candidateType = reviewDocumentTypes.data?.find(type => type.documentTypeId === reviewDocumentTypeIds[candidate.ordinal])
          return {
            candidateOrdinal: candidate.ordinal, documentTypeId: candidateType?.documentTypeId,
            metadata: Object.fromEntries((candidateType?.fields || [])
            .filter(field => field.fieldType !== 'AutoSequence')
            .map(field => [field.fieldKey,
              metadataValueJson(field, reviewMetadata[candidate.ordinal]?.[field.fieldKey])])),
          }
        }),
      })
    },
    onSuccess: async value => {
      queryClient.setQueryData(['capture-session', value.sessionId], value)
      const nextReview = workbench.data?.find(item =>
        item.session.sessionId !== value.sessionId && item.session.status === 'NeedsReview')
      setSessionId(nextReview?.session.sessionId || value.sessionId)
      setReviewSessionId(nextReview?.session.sessionId || '')
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-session', value.sessionId] }),
        queryClient.invalidateQueries({ queryKey: ['capture-session-candidates', value.sessionId] }),
        queryClient.invalidateQueries({ queryKey: ['capture-active-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-workbench'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-exceptions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })

  const changeReviewDocumentType = (candidate: CaptureDocumentCandidate, documentTypeId: string) => {
    const documentType = reviewDocumentTypes.data?.find(type => type.documentTypeId === documentTypeId)
    if (!documentType) return
    const stored = { ...candidate.extractedMetadata, ...candidate.metadataOverrides }
    setReviewDocumentTypeIds(current => ({ ...current, [candidate.ordinal]: documentTypeId }))
    setReviewMetadata(current => {
      const existing = current[candidate.ordinal] || {}
      return {
        ...current,
        [candidate.ordinal]: Object.fromEntries(documentType.fields.map(field => [
          field.fieldKey,
          Object.prototype.hasOwnProperty.call(existing, field.fieldKey) ? existing[field.fieldKey]
            : Object.prototype.hasOwnProperty.call(stored, field.fieldKey) ? parseMetadataValue(stored[field.fieldKey])
              : initialMetadataValue(field),
        ])),
      }
    })
  }

  const deleteProfile = useMutation({
    mutationFn: (profile: CaptureProfile) => workspace.api.request<void>(
      `/admin/capture/profiles/${profile.profileId}?expectedRowVersion=${profile.rowVersion}`,
      { method: 'DELETE' },
    ),
    onSuccess: async (_, profile) => {
      if (profileId === profile.profileId) setProfileId('')
      setDeleteTarget(undefined)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-profiles'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })

  const enrollWatch = useMutation({
    mutationFn: (profile: CaptureProfile) => workspace.api.postJson<{ enrollment: CaptureWatchEnrollment; launchUri: string }>(`/admin/capture/watches/enroll/${profile.profileId}`, {}),
    onSuccess: async value => {
      setWatchMessage('Capture Agent enrollment created. Approve the application launch to start continuous monitoring.')
      await queryClient.invalidateQueries({ queryKey: ['capture-watches'] })
      window.location.assign(value.launchUri)
    },
  })

  const selectFiles = (event: ChangeEvent<HTMLInputElement>) => {
    const selected = Array.from(event.target.files || []).sort((left, right) => left.name.localeCompare(right.name, undefined, { numeric: true }))
    const invalid = invalidCaptureFile(selected)
    if (invalid) {
      setFiles([])
      setIntakeError(`${invalid.name} is not a supported JPEG, PNG, TIFF, or PDF page under 64 MB.`)
      return
    }
    setFolderGroups([])
    setFolderImportSummary('')
    setIntakeError('')
    setFiles(selected)
  }

  const selectFolder = (event: ChangeEvent<HTMLInputElement>) => {
    const selected = Array.from(event.target.files || [])
    const pageFiles = selected.filter(file => isCapturePage(file.name))
    if (pageFiles.length > 10_000) {
      setFolderGroups([])
      setIntakeError('A folder import cannot contain more than 10,000 supported files.')
      return
    }
    const invalid = selected.find(file =>
      (!isCapturePage(file.name) && !isSidecar(file.name)) ||
      (isCapturePage(file.name) ? file.size > 64 * 1024 * 1024 : file.size > 1024 * 1024))
    if (invalid) {
      setFolderGroups([])
      setIntakeError(`${invalid.name} is not a supported page under 64 MB or JSON, XML, or CSV metadata sidecar under 1 MB.`)
      return
    }
    let groups: FolderImportGroup[]
    try {
      const settings = setupMode === 'profile'
        ? enabledProfiles.find(profile => profile.profileId === profileId)?.scannerSettings
        : quickConfiguration?.scannerSettings
      groups = groupFolderFiles(selected, folderGroupingModeFromSettings(settings))
    } catch (error) {
      setFolderGroups([])
      setIntakeError(error instanceof Error ? error.message : 'Folder metadata sidecars could not be matched.')
      return
    }
    setFiles([])
    setFolderImportSummary('')
    setIntakeError(groups.length ? '' : 'The selected folder does not contain supported JPEG, PNG, TIFF, or PDF files.')
    setFolderGroups(groups)
  }

  const selectManifest = async (event: ChangeEvent<HTMLInputElement>) => {
    const selected = event.target.files?.[0]
    setManifestGroups([])
    if (!selected) { setManifest(undefined); return }
    if (selected.size > 256 * 1024 * 1024) {
      setManifest(undefined)
      setIntakeError('A batch manifest cannot exceed 256 MB. Partition larger batches into multiple manifests.')
      return
    }
    try {
      const parsed = await parseCaptureBatchManifestFile(selected)
      validateManifestDocumentTypes(parsed)
      setManifest(parsed)
      if (parsed.documents.every(document => document.files.every(reference => reference.uri))) {
        setManifestGroups(parsed.documents.map(document => ({
          key: `${parsed.batchId}:${document.externalId}`,
          name: document.documentName,
          relativePath: `manifest/${parsed.batchId}/${document.externalId}`,
          files: [],
          pageSources: document.files.map(reference => ({ reference })),
          sidecarFiles: [],
          sourceMetadata: document.indexFields,
          sourceBatchId: parsed.batchId,
          externalDocumentId: document.externalId,
          documentTypeId: resolveManifestDocumentType(document.documentType).documentTypeId,
          documentTypeName: resolveManifestDocumentType(document.documentType).name,
        })))
      }
      setIntakeError('')
    } catch (error) {
      setManifest(undefined)
      setIntakeError(error instanceof Error ? error.message : 'The batch manifest is invalid.')
    }
  }

  const selectManifestFolder = (event: ChangeEvent<HTMLInputElement>) => {
    if (!manifest) { setIntakeError('Choose a valid batch manifest first.'); return }
    const selected = Array.from(event.target.files || []).filter(file => isCapturePage(file.name))
    const invalid = selected.find(file => file.size > 64 * 1024 * 1024)
    if (invalid) { setManifestGroups([]); setIntakeError(`${invalid.name} exceeds the 64 MB page limit.`); return }
    try {
      const available = new Map<string, File[]>()
      for (const file of selected) {
        const fullPath = normalizeManifestPath(file.webkitRelativePath || file.name).toLocaleLowerCase()
        const withoutRoot = fullPath.split('/').slice(1).join('/')
        for (const key of new Set([fullPath, withoutRoot]))
          if (key) available.set(key, [...(available.get(key) || []), file])
      }
      const groups = manifest.documents.map(document => {
        const pageSources = document.files.map(reference => {
          if (reference.uri) return { reference }
          const matches = available.get(reference.path.toLocaleLowerCase()) || []
          if (matches.length !== 1)
            throw new Error(matches.length ? `File '${reference.path}' is ambiguous in the selected folder.` : `File '${reference.path}' was not found in the selected folder.`)
          return { reference, file: matches[0] }
        })
        return {
        key: `${manifest.batchId}:${document.externalId}`,
        name: document.documentName,
        relativePath: `manifest/${manifest.batchId}/${document.externalId}`,
        files: pageSources.flatMap(source => source.file ? [source.file] : []),
        pageSources,
        sidecarFiles: [],
        sourceMetadata: document.indexFields,
        sourceBatchId: manifest.batchId,
        externalDocumentId: document.externalId,
        documentTypeId: resolveManifestDocumentType(document.documentType).documentTypeId,
        documentTypeName: resolveManifestDocumentType(document.documentType).name,
      }})
      setManifestGroups(groups)
      setFolderGroups([])
      setFiles([])
      setFolderImportSummary('')
      setIntakeError('')
    } catch (error) {
      setManifestGroups([])
      setIntakeError(error instanceof Error ? error.message : 'Manifest files could not be matched.')
    }
  }

  const validateManifestDocumentTypes = (value: CaptureBatchManifest) => {
    const selectedTypeId = setupMode === 'profile' ? currentProfile?.documentTypeId : quickConfiguration?.documentTypeId
    const selectedType = manifestDocumentTypes.data?.find(type => type.documentTypeId === selectedTypeId)
    if (!selectedTypeId || !selectedType) throw new Error('Apply capture settings before loading the manifest.')
    const resolved = value.documents.map(document => ({ document, type: resolveManifestDocumentType(document.documentType) }))
    if (setupMode === 'profile') {
      const mismatch = resolved.find(item => item.type.documentTypeId !== selectedType.documentTypeId)
      if (mismatch)
        throw new Error(`Document '${mismatch.document.externalId}' uses Document Type '${mismatch.type.name}'. Choose Quick Scan to import a mixed-type manifest.`)
    }
  }

  const resolveManifestDocumentType = (identifier?: string) => {
    const fallbackId = setupMode === 'profile' ? currentProfile?.documentTypeId : quickConfiguration?.documentTypeId
    const available = manifestDocumentTypes.data || []
    const resolved = identifier
      ? available.find(type => [type.documentTypeId, type.typeCode, type.name]
        .some(value => value.localeCompare(identifier, undefined, { sensitivity: 'base' }) === 0))
      : available.find(type => type.documentTypeId === fallbackId)
    if (!resolved)
      throw new Error(identifier ? `Document Type '${identifier}' is not available in this room.` : 'Apply capture settings before loading the manifest.')
    return resolved
  }

  const removeFile = (index: number) => {
    setFiles(current => current.filter((_, currentIndex) => currentIndex !== index))
    setIntakeError('')
    if (fileInput.current) fileInput.current.value = ''
  }

  const clearFiles = () => {
    setFiles([])
    setIntakeError('')
    if (fileInput.current) fileInput.current.value = ''
  }

  const removeFolderGroup = (key: string) => {
    setFolderGroups(current => current.filter(group => group.key !== key))
    setIntakeError('')
  }

  const clearFolderGroups = () => {
    setFolderGroups([])
    setIntakeError('')
    setFolderImportSummary('')
    if (folderInput.current) folderInput.current.value = ''
  }


  const clearManifest = () => {
    setManifest(undefined)
    setManifestGroups([])
    setIntakeError('')
    setFolderImportSummary('')
    if (manifestInput.current) manifestInput.current.value = ''
    if (manifestFolderInput.current) manifestFolderInput.current.value = ''
  }

  const changeInputMode = (mode: CaptureInputMode) => {
    setInputMode(mode)
    setCaptureWizardStep('configure')
    if (setupMode === 'quick') setQuickConfiguration(undefined)
    clearFiles()
    clearFolderGroups()
    clearManifest()
    setIntakeError('')
    setFolderImportSummary('')
  }

  const printSeparatorSheet = async (profile: CaptureProfile) => {
    const printWindow = window.open('', '_blank')
    if (!printWindow) { setIntakeError('Allow pop-ups to open the printable separator sheet.'); return }
    try {
      const sheet = await workspace.api.download(`/api/capture/separator-sheet/${profile.profileId}`)
      const url = URL.createObjectURL(sheet)
      printWindow.location.href = url
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } catch (error) {
      printWindow.close()
      setIntakeError(error instanceof Error ? error.message : 'Separator sheet could not be generated.')
    }
  }

  const openWorkbenchItem = async (item: ActiveCaptureSession) => {
    const state = workbenchState(item.session)
    if (state === 'NeedsReview') {
      setSessionId(item.session.sessionId)
      setWorkbenchFilter('NeedsReview')
      setReviewSessionId(item.session.sessionId)
      return
    }
    setWorkbenchActionError('')
    setWorkbenchOpeningSessionId(item.session.sessionId)
    try {
      let itemCandidates: CaptureDocumentCandidate[] = []
      if (state === 'Completed') {
        itemCandidates = await workspace.api.get<CaptureDocumentCandidate[]>(`/api/capture/sessions/${item.session.sessionId}/candidates`)
        const documentIds = [...new Set([
          ...itemCandidates.map(candidate => candidate.documentId).filter((value): value is string => Boolean(value)),
          ...(item.session.documentId ? [item.session.documentId] : []),
        ])]
        if (documentIds.length === 1) {
          navigate(`/viewer/${documentIds[0]}`)
          return
        }
      }
      setWorkbenchDetailCandidates(itemCandidates)
      setWorkbenchDetailSessionId(item.session.sessionId)
    } catch (error) {
      setWorkbenchActionError(error instanceof Error ? error.message : 'Capture details could not be opened.')
      setWorkbenchDetailCandidates([])
      setWorkbenchDetailSessionId(item.session.sessionId)
    } finally {
      setWorkbenchOpeningSessionId('')
    }
  }

  const refresh = () => void Promise.all([profiles.refetch(), processingAvailability.refetch(), health.refetch(), exceptions.refetch(), activeSessions.refetch(), workbench.refetch(), sessionId ? session.refetch() : Promise.resolve()])
  const currentProfile = enabledProfiles.find(profile => profile.profileId === profileId)
  const folderGroupingMode = setupMode === 'profile'
    ? profileFolderGroupingMode(currentProfile)
    : folderGroupingModeFromSettings(quickConfiguration?.scannerSettings)
  const currentWatch = watches.data?.find(watch => watch.profileId === currentProfile?.profileId && watch.isEnabled)
  const currentSession = session.data
  const currentProgress = activeSessions.data?.find(item => item.session.sessionId === currentSession?.sessionId)?.progress
  const workstationActive = Boolean(interactiveSession && currentSession?.status === 'Open')
  const reviewDocumentCount = inputMode === 'manifest' ? manifestGroups.length
    : inputMode === 'folder' ? folderGroups.length
      : inputMode === 'files' && files.length ? 1 : 0
  const reviewFiles = inputMode === 'manifest' ? manifestGroups.flatMap(group => group.files)
    : inputMode === 'folder' ? folderGroups.flatMap(group => group.files)
      : inputMode === 'files' ? files : []
  const reviewPageCount = inputMode === 'manifest'
    ? manifestGroups.reduce((total, group) => total + (group.pageSources?.length || group.files.length), 0)
    : reviewFiles.length
  const wizardSteps: Array<{ id: CaptureWizardStep, label: string, description: string }> = inputMode === 'scanner' ? [
    { id: 'source', label: 'Source', description: 'Connected scanner' },
    { id: 'configure', label: 'Scanner setup', description: 'Configure and start scanning' },
  ] : inputMode === 'files' ? [
    { id: 'source', label: 'Source', description: 'Files from this device' },
    { id: 'configure', label: 'Document settings', description: 'Type, destination, and automation' },
    { id: 'intake', label: 'Select files', description: 'Choose and order pages' },
    { id: 'review', label: 'Upload', description: 'Confirm and securely submit' },
  ] : inputMode === 'folder' ? [
    { id: 'source', label: 'Source', description: 'Structured folder import' },
    { id: 'configure', label: 'Import rules', description: 'Grouping, metadata, and routing' },
    { id: 'intake', label: 'Select folder', description: 'Detect document groups' },
    { id: 'review', label: 'Import', description: 'Confirm detected documents' },
  ] : [
    { id: 'source', label: 'Source', description: 'Authoritative batch manifest' },
    { id: 'configure', label: 'Governance', description: 'Destination and fallback policy' },
    { id: 'intake', label: 'Manifest files', description: 'Validate metadata and references' },
    { id: 'review', label: 'Import', description: 'Create the governed batch' },
  ]
  const wizardStage = Math.max(0, wizardSteps.findIndex(step => step.id === captureWizardStep))
  const sourceReady = inputMode === 'scanner' || reviewPageCount > 0

  return <ProcessingAvailabilityContext.Provider value={availability}><AppShell pageTitle="Capture Workbench" showDocumentTools={false}>
    <section className="access-page capture-page">
      <div className="page-heading access-page__heading">
        <div><h1>Capture Workbench</h1><p>Acquire, index, review, and create documents from one persistent workspace</p></div>
        <button className="button" onClick={refresh}><RefreshCw size={15} />Refresh</button>
      </div>

      <ProcessingAvailabilityNotice />
      {!workstationActive && <><div className="capture-metrics">
        <Metric label="In progress" value={(health.data?.open || 0) + (health.data?.queued || 0) + (health.data?.processing || 0)} icon={LoaderCircle} tone="info" onClick={() => navigate('/processing-jobs?type=capture&status=active')} />
        <Metric label="Needs review" value={health.data?.needsReview || 0} icon={AlertTriangle} tone="warning" />
        <Metric label="Completed" value={health.data?.completed || 0} icon={CheckCircle2} tone="success" />
        <Metric label="Pages captured" value={health.data?.pagesCaptured || 0} icon={FileImage} />
      </div>
      </>}

      {!workstationActive && <div className="capture-layout">
        <section className="admin-panel capture-intake">
          <div className="capture-panel-heading"><span><ScanLine size={18} /></span><div><h2>New capture</h2><p>{captureWizardStep === 'source' ? 'Choose how documents enter Contentverse.' : `${captureSourceLabel(inputMode)} · ${wizardSteps[wizardStage].description}`}</p></div></div>
          <label className="field capture-source-select"><span>Source</span><select
            value={captureWizardStep === 'source' ? '' : inputMode}
            disabled={startCapture.isPending || startFolderImport.isPending || Boolean(progress)}
            onChange={event => {
              const value = event.target.value as CaptureInputMode | ''
              if (!value) { setCaptureWizardStep('source'); return }
              changeInputMode(value)
            }}>
            <option value="">Select a capture source</option>
            <option value="scanner">Connected scanner — scan and organize pages live</option>
            <option value="files">Upload files — images or PDF from this device</option>
            <option value="folder">Import folder — build documents from folder groups</option>
            <option value="manifest">Batch manifest — files with authoritative metadata</option>
          </select><small>Selecting a source displays only the steps and settings required for that intake.</small></label>

          {captureWizardStep !== 'source' && <nav className={`capture-wizard-steps${inputMode === 'scanner' ? ' capture-wizard-steps--compact' : ''}`} aria-label="Capture progress">
            {wizardSteps.map(({ id, label, description }, index) => {
              return <div key={id} className={`${index < wizardStage ? 'is-complete ' : ''}${index === wizardStage ? 'is-active' : ''}`} aria-current={index === wizardStage ? 'step' : undefined}>
                <i>{index < wizardStage ? <CheckCircle2 size={14} /> : index + 1}</i><span><strong>{label}</strong><small>{description}</small></span>
              </div>
            })}
          </nav>}

          {captureWizardStep === 'configure' && <section className="capture-stage-panel">
          <div className="capture-wizard-heading"><i>2</i><span><strong>Configure processing</strong><small>Choose reusable settings or configure only this intake.</small></span></div>
          <label className="field capture-setup-select"><span>Capture setup</span><select
            value={setupMode === 'quick' ? '__quick__' : profileId}
            disabled={profiles.isLoading || startCapture.isPending || startFolderImport.isPending}
            onChange={event => {
              const value = event.target.value
              if (value === '__quick__') setSetupMode('quick')
              else { setSetupMode('profile'); setProfileId(value) }
              setShowProfileForm(false)
              setEditingProfile(undefined)
              clearFolderGroups()
              clearManifest()
            }}>
            <option value="__quick__">Quick scan — configure this scan only</option>
            {enabledProfiles.length > 0 && <optgroup label="Saved profiles">{enabledProfiles.map(profile => <option key={profile.profileId} value={profile.profileId}>{profile.name}</option>)}</optgroup>}
          </select><small>{setupMode === 'quick'
            ? 'Adjust the settings below for this scan without saving a profile.'
            : currentProfile ? `${currentProfile.sourceKind.replace(/([a-z])([A-Z])/g, '$1 $2')} · ${(currentProfile.automaticProcessingThreshold * 100).toFixed(0)}% automatic threshold`
              : 'Select Quick scan or a saved profile.'}</small></label>

          {inputMode === 'scanner' && <div className={`capture-scanner-selection${scannerSelection ? ' is-ready' : ''}`}>
            <span><ScanLine size={20} /></span><div><small>Scanner device</small><strong>{scannerSelection?.displayName || 'No scanner selected'}</strong><p>{scannerSelection ? `${scannerSelection.dpi} DPI · ${scannerSelection.colorMode} · ${scannerSelection.useFeeder ? 'Feeder' : 'Flatbed'}${scannerSelection.duplex ? ' · Duplex' : ''}` : 'Open the local Capture Agent to find scanners connected to this workstation.'}</p></div>
            <button type="button" className="button" onClick={() => void discoverScanners()}>{scannerSelection ? 'Change scanner' : 'Find scanners'}</button>
          </div>}

          {setupMode === 'profile' && <>

          {!profiles.isLoading && !enabledProfiles.length && <div className="capture-empty-note"><Settings2 size={18} /><span><strong>No enabled profile for this room</strong><small>Create a starter profile below to test capture.</small></span></div>}
          <div className="capture-profile-actions">
            <button className="button capture-profile-toggle" onClick={() => { if (showProfileForm) { setShowProfileForm(false); setEditingProfile(undefined) } else { setEditingProfile(undefined); setShowProfileForm(true) } }}><Plus size={15} />{showProfileForm ? 'Close profile setup' : 'Create capture profile'}</button>
            {currentProfile && <button className="button" onClick={() => { setEditingProfile(currentProfile); setShowProfileForm(true) }}><Pencil size={14} />Edit profile</button>}
            {currentProfile && <button className="button" onClick={() => void printSeparatorSheet(currentProfile)}><FileText size={14} />Print QR separator</button>}
            {currentProfile?.sourceKind === 'WatchedFolder' && <button className="button" disabled={enrollWatch.isPending} onClick={() => enrollWatch.mutate(currentProfile)}><ScanLine size={14} />{currentWatch ? 'Re-enroll watched folder' : 'Start watched folder'}</button>}
            {currentProfile && <button className="button button--danger-link" onClick={() => setDeleteTarget(currentProfile)}><Trash2 size={14} />Delete profile</button>}
          </div>
          {currentProfile?.sourceKind === 'WatchedFolder' && currentWatch && <p className={currentWatch.lastError ? 'form-error' : 'form-success'}>{currentWatch.lastHeartbeatAt ? `Capture Agent last checked in ${formatDate(currentWatch.lastHeartbeatAt)}.` : 'Enrollment created; waiting for the Capture Agent.'}{currentWatch.lastError ? ` ${currentWatch.lastError}` : ''}</p>}
          {watchMessage && <p className="form-success">{watchMessage}</p>}
          {enrollWatch.error && <p className="form-error">{enrollWatch.error.message}</p>}
          {showProfileForm && <ProfileForm key={editingProfile?.profileId || 'new'} roomId={activeRoomId} profile={editingProfile} onSaved={async profile => {
            await queryClient.invalidateQueries({ queryKey: ['capture-profiles'] })
            setProfileId(profile.profileId)
            setShowProfileForm(false)
            setEditingProfile(undefined)
          }} />}</>}

          {setupMode === 'quick' && <div className="capture-quick-configuration">
            <div className="capture-quick-configuration__heading"><div><strong>Settings for this scan</strong><small>Nothing is added to your saved-profile list. The session keeps an immutable configuration snapshot.</small></div>{quickConfiguration && <span className="status status--success">Ready</span>}</div>
            <ProfileForm key={`quick-${inputMode}`} roomId={activeRoomId} mode="quick" inputMode={inputMode} onConfigured={configureQuickCapture} onSaved={() => undefined} />
          </div>}

          {!captureConfigurationStepReady && <p className="capture-required-note"><AlertTriangle size={14} /><span><strong>Required settings are missing</strong><small>{!captureConfigurationReady ? `Select a Document Type and complete every required setting before ${inputMode === 'scanner' ? 'starting the scan' : 'continuing'}.` : `Find and select a connected scanner before ${inputMode === 'scanner' ? 'starting the scan' : 'continuing'}.`}</small></span></p>}
          {intakeError && inputMode === 'scanner' && <p className="form-error">{intakeError}</p>}
          {inputMode === 'scanner' ? <>
            <div className="capture-wizard-actions"><span /><button type="button" className="button button--primary" disabled={!captureConfigurationStepReady || startDeviceScan.isPending || startCapture.isPending || startFolderImport.isPending} onClick={() => startDeviceScan.mutate()}>
              {startDeviceScan.isPending ? <><LoaderCircle className="spin" size={16} />Starting scanner...</> : <><ScanLine size={16} />Start scanning</>}
            </button></div>
            <p className="capture-agent-note">Connected scanning requires the locally registered Contentverse Capture Agent. The Scan Workstation opens automatically as pages arrive.</p>
            <p className="capture-integrity"><ShieldCheck size={14} />Original pages remain unchanged; normal encryption, Document Type validation, and workflow rules stay authoritative.</p>
          </> : <div className="capture-wizard-actions"><span /><button type="button" className="button button--primary" disabled={!captureConfigurationStepReady} onClick={() => setCaptureWizardStep('intake')}>Continue to {wizardSteps[2].label.toLowerCase()}<ChevronRight size={15} /></button></div>}
          </section>}

          {captureWizardStep === 'intake' && inputMode !== 'scanner' && <section className="capture-stage-panel">
          <div className="capture-wizard-heading"><i>3</i><span><strong>{inputMode === 'files' ? 'Select and order files' : inputMode === 'folder' ? 'Select a folder' : 'Add manifest and source files'}</strong><small>{inputMode === 'files' ? 'Only the selected files will be uploaded.' : inputMode === 'folder' ? 'Document groups are detected from the configured folder rules.' : 'Metadata and file references are validated before import.'}</small></span></div>

          {inputMode === 'files' && <label className={`capture-dropzone${files.length ? ' has-files' : ''}${!captureConfigurationReady ? ' is-disabled' : ''}`}>
            <FolderOpen size={27} />
            <strong>{files.length ? `${files.length} page${files.length === 1 ? '' : 's'} ready` : 'Choose scanned pages'}</strong>
            <span>{files.length ? `${formatBytes(files.reduce((total, file) => total + file.size, 0))} · ${files[0].name}${files.length > 1 ? ` to ${files.at(-1)?.name}` : ''}` : 'JPEG, PNG, TIFF, or PDF · up to 10,000 files'}</span>
            <input ref={fileInput} type="file" multiple accept=".jpg,.jpeg,.png,.tif,.tiff,.pdf,image/jpeg,image/png,image/tiff,application/pdf" disabled={!captureConfigurationReady || startCapture.isPending} onChange={selectFiles} />
          </label>}
          {inputMode === 'files' && files.length > 0 && <div className="capture-selected-files">
            <div className="capture-selected-files__heading"><span><strong>Selected pages</strong><small>{files.length} file{files.length === 1 ? '' : 's'} · {formatBytes(files.reduce((total, file) => total + file.size, 0))}</small></span><button type="button" className="button button--danger-link" disabled={startCapture.isPending} onClick={clearFiles}>Clear all</button></div>
            <ol>{files.map((file, index) => <li key={`${file.name}-${file.size}-${file.lastModified}-${index}`}><i>{index + 1}</i><span><strong title={file.name}>{file.name}</strong><small>{formatBytes(file.size)}</small></span><button type="button" className="icon-button icon-button--danger" aria-label={`Remove ${file.name}`} title={`Remove ${file.name}`} disabled={startCapture.isPending} onClick={() => removeFile(index)}><XCircle size={15} /></button></li>)}</ol>
          </div>}

          {inputMode === 'folder' && <label className={`capture-dropzone${folderGroups.length ? ' has-files' : ''}${!captureConfigurationReady ? ' is-disabled' : ''}`}>
            <FolderOpen size={27} />
            <strong>{folderGroups.length ? `${folderGroups.length} document folder${folderGroups.length === 1 ? '' : 's'} detected` : 'Choose a parent folder'}</strong>
            <span>{folderGroups.length ? `${folderGroups.reduce((total, group) => total + group.files.length, 0)} supported files · ${folderGroupingDescription(folderGroupingMode)}` : folderGroupingDescription(folderGroupingMode)}</span>
            <input ref={element => {
              folderInput.current = element
              if (element) element.setAttribute('webkitdirectory', '')
            }} type="file" multiple accept=".jpg,.jpeg,.png,.tif,.tiff,.pdf,.json,.xml,.csv,image/jpeg,image/png,image/tiff,application/pdf,application/json,text/xml,text/csv" disabled={!captureConfigurationReady || startFolderImport.isPending} onChange={selectFolder} />
          </label>}
          {inputMode === 'folder' && folderGroups.length > 0 && <div className="capture-folder-preview">
            <div className="capture-selected-files__heading"><span><strong>Folder import preview</strong><small>{folderGroups.length} document{folderGroups.length === 1 ? '' : 's'} · {folderGroups.reduce((total, group) => total + group.files.length, 0)} files</small></span><button type="button" className="button button--danger-link" disabled={startFolderImport.isPending} onClick={clearFolderGroups}>Clear all</button></div>
            <div className="capture-folder-preview__table"><table><thead><tr><th>Document name</th><th>Source folder</th><th>Files</th><th>Metadata source</th><th>Size</th><th><span className="visually-hidden">Actions</span></th></tr></thead><tbody>
              {folderGroups.map(group => <tr key={group.key}><td><strong>{group.name}</strong></td><td title={group.relativePath}>{group.relativePath}</td><td>{group.files.length}</td><td>{group.sidecarFiles.length ? group.sidecarFiles.map(file => file.name).join(', ') : 'OCR / profile'}</td><td>{formatBytes(group.files.reduce((total, file) => total + file.size, 0))}</td><td><button type="button" className="icon-button icon-button--danger" aria-label={`Exclude ${group.name}`} title={`Exclude ${group.name}`} disabled={startFolderImport.isPending} onClick={() => removeFolderGroup(group.key)}><XCircle size={15} /></button></td></tr>)}
            </tbody></table></div>
          </div>}

          {inputMode === 'manifest' && <div className="capture-manifest-intake">
            <div className="capture-manifest-intake__steps">
              <label className={`capture-manifest-picker${manifest ? ' has-files' : ''}${!captureConfigurationReady ? ' is-disabled' : ''}`}>
                <FileText size={22} /><span><strong>{manifest ? manifest.batchId : '1. Choose manifest'}</strong><small>{manifest ? `${manifest.documents.length} document records validated` : 'JSON/JSONL with local paths or governed HTTPS object references'}</small></span>
                <input ref={manifestInput} type="file" accept=".json,.jsonl,.ndjson,application/json,application/x-ndjson" disabled={!captureConfigurationReady || startFolderImport.isPending} onChange={event => void selectManifest(event)} />
              </label>
              <label className={`capture-manifest-picker${manifestGroups.length ? ' has-files' : ''}${!manifest ? ' is-disabled' : ''}`}>
                <FolderOpen size={22} /><span><strong>{manifestGroups.length ? 'Source references ready' : '2. Choose source folder'}</strong><small>{manifestGroups.length ? `${manifestGroups.reduce((total, group) => total + (group.pageSources?.length || group.files.length), 0)} files across ${manifestGroups.length} documents` : 'Not required when every manifest file uses an HTTPS uri'}</small></span>
                <input ref={element => {
                  manifestFolderInput.current = element
                  if (element) element.setAttribute('webkitdirectory', '')
                }} type="file" multiple accept=".jpg,.jpeg,.png,.tif,.tiff,.pdf,image/jpeg,image/png,image/tiff,application/pdf" disabled={!manifest || startFolderImport.isPending} onChange={selectManifestFolder} />
              </label>
            </div>
            {manifest && <p className="capture-integrity"><ShieldCheck size={14} />Manifest metadata is authoritative; OCR only fills fields that the manifest leaves empty.</p>}
          </div>}
          {inputMode === 'manifest' && manifestGroups.length > 0 && <div className="capture-folder-preview">
            <div className="capture-selected-files__heading"><span><strong>Batch manifest preview</strong><small>{manifest?.batchId} · {manifestGroups.length} ready documents</small></span><button type="button" className="button button--danger-link" disabled={startFolderImport.isPending} onClick={clearManifest}>Clear</button></div>
            <div className="capture-folder-preview__table"><table><thead><tr><th>External ID</th><th>Document name</th><th>Document Type</th><th>Files</th><th>Index fields</th><th>Size</th><th>Status</th></tr></thead><tbody>
              {manifestGroups.map(group => <tr key={group.key}><td><strong>{group.externalDocumentId}</strong></td><td>{group.name}</td><td>{group.documentTypeName}</td><td>{group.pageSources?.length || group.files.length}</td><td>{Object.keys(group.sourceMetadata || {}).length}</td><td>{group.files.length ? formatBytes(group.files.reduce((total, file) => total + file.size, 0)) : 'Remote'}</td><td><span className="status status--success">Ready</span></td></tr>)}
            </tbody></table></div>
          </div>}
          <div className="capture-wizard-actions"><button type="button" className="button" onClick={() => setCaptureWizardStep('configure')}><ChevronLeft size={15} />Back</button><button type="button" className="button button--primary" disabled={!sourceReady} onClick={() => setCaptureWizardStep('review')}>Review {inputMode === 'manifest' ? 'batch' : 'intake'}<ChevronRight size={15} /></button></div>
          </section>}

          {captureWizardStep === 'review' && inputMode !== 'scanner' && <section className="capture-stage-panel">
          <div className="capture-wizard-heading"><i>4</i><span><strong>Submit for processing</strong><small>Review the summary, then start secure intake.</small></span></div>
          <div className="capture-submit-summary">
            <div><small>Source</small><strong>{captureSourceLabel(inputMode)}</strong></div>
            <div><small>Documents</small><strong>{reviewDocumentCount || 'Not ready'}</strong></div>
            <div><small>Files / pages</small><strong>{reviewPageCount}</strong></div>
            <div><small>Total size</small><strong>{inputMode === 'manifest' && reviewFiles.length < reviewPageCount ? 'Verified during remote intake' : formatBytes(reviewFiles.reduce((total, file) => total + file.size, 0))}</strong></div>
            <div><small>Metadata</small><strong>{inputMode === 'manifest' ? 'Manifest authoritative' : inputMode === 'folder' ? 'Sidecar, rules, or OCR' : 'Profile, AI, or OCR'}</strong></div>
            <div><small>Validation</small><strong className={captureConfigurationReady && reviewPageCount ? 'is-ready' : ''}>{!captureConfigurationReady ? 'Configuration required' : !reviewPageCount ? 'Source files required' : 'Ready to submit'}</strong></div>
          </div>
          {intakeError && <p className="form-error">{intakeError}</p>}
          {folderImportSummary && <p className="form-success">{folderImportSummary}</p>}
          {progress && <div className="capture-progress"><div><span style={{ width: `${progress.total ? (progress.completed / progress.total) * 100 : 0}%` }} /></div><p><strong>{progressLabel(progress)}</strong><small>{progress.fileName || `${progress.completed} of ${progress.total} pages`}</small></p></div>}
          <label className="capture-inbox-option"><input type="checkbox" checked={holdForIndexing} onChange={event => setHoldForIndexing(event.target.checked)} /><span><strong>Stage for later indexing</strong><small>Acquire and encrypt these files now, then start OCR and indexing later from the Staged tab.</small></span></label>
          <div className="capture-start-actions">
            <button type="button" className="button" disabled={Boolean(progress)} onClick={() => setCaptureWizardStep('intake')}><ChevronLeft size={15} />Back</button>
            {inputMode === 'files' && <button className="button button--primary" disabled={!captureConfigurationReady || !files.length || startCapture.isPending || startDeviceScan.isPending} onClick={() => startCapture.mutate()}>
              {startCapture.isPending ? <><LoaderCircle className="spin" size={16} />Capturing pages...</> : <><Sparkles size={16} />Capture selected files</>}
            </button>}
            {inputMode === 'folder' && <button className="button button--primary" disabled={!captureConfigurationReady || !folderGroups.length || startFolderImport.isPending || startDeviceScan.isPending} onClick={() => startFolderImport.mutate()}>
              {startFolderImport.isPending ? <><LoaderCircle className="spin" size={16} />Importing folders...</> : <><Sparkles size={16} />Import detected documents</>}
            </button>}
            {inputMode === 'manifest' && <button className="button button--primary" disabled={!captureConfigurationReady || !manifestGroups.length || startFolderImport.isPending || startDeviceScan.isPending} onClick={() => startFolderImport.mutate()}>
              {startFolderImport.isPending ? <><LoaderCircle className="spin" size={16} />Creating manifest documents...</> : <><Sparkles size={16} />Import manifest documents</>}
            </button>}
          </div>
          <p className="capture-integrity"><ShieldCheck size={14} />Original pages remain unchanged; normal encryption, Document Type validation, and workflow rules stay authoritative.</p>
          </section>}
        </section>

        <section className="admin-panel capture-session-panel">
          <div className="capture-panel-heading"><span><FileText size={18} /></span><div><h2>Current session</h2><p>Processing updates automatically after intake.</p></div></div>
          {!sessionId && <div className="capture-session-empty"><ScanLine size={30} /><strong>No active session</strong><span>Choose a profile and pages to begin.</span></div>}
          {session.isLoading && <div className="capture-session-empty"><LoaderCircle className="spin" size={25} /><span>Loading capture session...</span></div>}
          {currentSession && <div className="capture-session-detail">
            <div className="capture-session-status"><Status status={currentSession.status} /><small>Session {shortId(currentSession.sessionId)}</small></div>
            <dl>
              <div><dt>Pages</dt><dd>{currentSession.pageCount}{currentSession.expectedPageCount ? ` / ${currentSession.expectedPageCount}` : ''}</dd></div>
              <div><dt>Captured</dt><dd>{formatBytes(currentSession.totalBytes)}</dd></div>
              <div><dt>OCR confidence</dt><dd>{currentSession.automationConfidence == null ? 'Pending' : `${(currentSession.automationConfidence * 100).toFixed(1)}%`}</dd></div>
              <div><dt>Updated</dt><dd>{formatDate(currentSession.updatedAt)}</dd></div>
            </dl>
            {currentProgress && availability === 'Available' && <div className="capture-current-progress"><LoaderCircle className="spin" size={16} /><span><strong>{currentProgress.stage}</strong><small>{currentProgress.currentItem || 'Waiting for the next processing step'}{currentProgress.totalItems > 0 ? ` · ${currentProgress.completedItems} of ${currentProgress.totalItems}` : ''}</small></span></div>}
            <SessionMessage session={currentSession} progress={currentProgress} />
            {currentSession.status === 'Completed' && Boolean(sessionCandidates.data?.some(candidate => candidate.documentId)) && <div className="capture-session-documents"><strong>{sessionCandidates.data?.filter(candidate => candidate.documentId).length} document{sessionCandidates.data?.filter(candidate => candidate.documentId).length === 1 ? '' : 's'} created</strong>{sessionCandidates.data?.filter(candidate => candidate.documentId).map(candidate => <button className="button button--full" key={candidate.candidateId} onClick={() => navigate(`/viewer/${candidate.documentId}`)}><FileText size={14} />Open document {candidate.ordinal}<span>{candidate.pageOrdinals.length} page{candidate.pageOrdinals.length === 1 ? '' : 's'}</span></button>)}</div>}
            {currentSession.documentId && !sessionCandidates.data?.some(candidate => candidate.documentId) && <button className="button button--primary button--full" onClick={() => navigate(`/viewer/${currentSession.documentId}`)}>Open created document</button>}
            {currentSession.status === 'NeedsReview' && <button className="button button--full" onClick={() => { setWorkbenchFilter('NeedsReview'); setReviewSessionId(currentSession.sessionId) }}>Review detected documents</button>}
          </div>}
          {session.error && <p className="form-error">{session.error.message}</p>}
        </section>
      </div>}

      {!workstationActive && <CaptureWorkbenchQueue
        items={workbench.data || []}
        loading={workbench.isLoading}
        error={workbench.error?.message || startWorkbenchIndexing.error?.message}
        filter={workbenchFilter}
        search={workbenchSearch}
        selectedId={reviewSessionId || workbenchDetailSessionId || sessionId}
        indexing={startWorkbenchIndexing.isPending}
        openingSessionId={workbenchOpeningSessionId}
        detailSessionId={workbenchDetailSessionId}
        detailPanel={workbenchDetailItem ? <CaptureWorkbenchDetail item={workbenchDetailItem}
          candidates={workbenchDetailCandidates} error={workbenchActionError}
          onClose={() => { setWorkbenchDetailSessionId(''); setWorkbenchDetailCandidates([]); setWorkbenchActionError('') }}
          onOpenDocument={documentId => navigate(`/viewer/${documentId}`)} /> : undefined}
        reviewWorkspace={reviewSessionId && reviewSession ? <CaptureReviewWorkspace
          session={reviewSession} candidates={candidates.data || []} candidatesLoading={candidates.isLoading}
          candidatesError={candidates.error?.message} pages={reviewPages.data || []}
          pagesLoading={reviewPages.isLoading} pagesError={reviewPages.error?.message}
          documentTypes={reviewDocumentTypes.data || []} documentTypesLoading={reviewDocumentTypes.isLoading}
          documentTypesError={reviewDocumentTypes.error?.message} documentTypeIds={reviewDocumentTypeIds}
          metadata={reviewMetadata} typesAvailable={reviewTypesAvailable} resolving={resolveReview.isPending}
          resolveError={resolveReview.error?.message} onDocumentTypeChange={changeReviewDocumentType}
          onMetadataChange={(candidateOrdinal, fieldKey, value) => setReviewMetadata(current => ({ ...current, [candidateOrdinal]: { ...current[candidateOrdinal], [fieldKey]: value } }))}
          onResolve={() => resolveReview.mutate()} /> : undefined}
        onFilter={value => {
          setWorkbenchFilter(value)
          if (value === 'NeedsReview' && !reviewSessionId) {
            const first = workbench.data?.find(item => item.session.status === 'NeedsReview')
            if (first) { setSessionId(first.session.sessionId); setReviewSessionId(first.session.sessionId) }
          }
        }}
        onSearch={setWorkbenchSearch}
        onOpen={item => void openWorkbenchItem(item)}
        onIndex={id => startWorkbenchIndexing.mutate(id)}
      />}

      {workstationActive && <section className="admin-panel capture-workstation capture-workstation--active">
        <div className="capture-workstation__heading"><div className="capture-workstation__title"><span><ScanLine size={18} /></span><div><h2>Scan workstation</h2><p>Session {shortId(currentSession!.sessionId)} &middot; Review, split, and organize pages before processing.</p></div></div><div className="capture-workstation__heading-actions"><div className="capture-workstation__counters"><span><small>Captured</small><strong>{workstationPages.length}</strong></span><span><small>Included</small><strong>{workstationPages.filter(page => !page.excluded).length}</strong></span><span><small>Documents</small><strong>{workstationDocumentCount(workstationPages)}</strong></span><span><small>Removed</small><strong>{workstationPages.filter(page => page.excluded).length}</strong></span></div><button type="button" className="button capture-workstation__close" onClick={() => setCloseWorkstationOpen(true)}><XCircle size={15} />Close</button></div></div>
        {!workstationPages.length && <div className="capture-workstation__empty">{capturedPages.isLoading ? <LoaderCircle className="spin" size={24} /> : <ScanLine size={26} />}<strong>{capturedPages.isLoading ? 'Waiting for scanned pages...' : 'No pages received yet'}</strong><span>Load pages into the feeder and start the connected scanner.</span></div>}
        {workstationPages.length > 0 && <div className="capture-workstation__body">
          <aside className="capture-workstation__pages" onDragLeave={event => { if (!event.currentTarget.contains(event.relatedTarget as Node)) setPageDropTarget(undefined) }}>
            {workstationPages.map((page, index) => <button type="button" draggable key={page.pageId} className={`${selectedPageId === page.pageId ? 'is-selected ' : ''}${page.excluded ? 'is-excluded ' : ''}${isDocumentStart(workstationPages, index) ? 'is-document-start ' : ''}${draggedPageId === page.pageId ? 'is-dragging ' : ''}${pageDropTarget?.pageId === page.pageId ? `is-drop-${pageDropTarget.position}` : ''}`} onClick={() => setSelectedPageId(page.pageId)}
              onDragStart={event => { setDraggedPageId(page.pageId); setSelectedPageId(page.pageId); event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', page.pageId) }}
              onDragOver={event => {
                if (!draggedPageId || draggedPageId === page.pageId) return
                const dragged = workstationPages.find(item => item.pageId === draggedPageId)
                if (workstationPages.some(item => item.documentGroup) && dragged?.documentGroup !== page.documentGroup) { event.dataTransfer.dropEffect = 'none'; return }
                event.preventDefault()
                event.dataTransfer.dropEffect = 'move'
                const bounds = event.currentTarget.getBoundingClientRect()
                setPageDropTarget({ pageId: page.pageId, position: event.clientY < bounds.top + bounds.height / 2 ? 'before' : 'after' })
              }}
              onDrop={event => {
                event.preventDefault()
                const bounds = event.currentTarget.getBoundingClientRect()
                const position = event.clientY < bounds.top + bounds.height / 2 ? 'before' : 'after'
                if (draggedPageId) reorderWorkstationPage(draggedPageId, page.pageId, position)
                setDraggedPageId('')
                setPageDropTarget(undefined)
              }}
              onDragEnd={() => { setDraggedPageId(''); setPageDropTarget(undefined) }}>
              <span className="capture-workstation__drag-handle" title="Drag to reorder"><GripVertical size={13} /></span>
              <CapturePageThumbnail sessionId={sessionId} page={page} />
              <span className="capture-workstation__page-label"><strong>Page {index + 1}</strong><small>{page.fileName}</small></span>
              {page.documentGroup && <b>Document {page.documentGroup}</b>}
              {page.excluded && <i>Removed</i>}
            </button>)}
          </aside>
          <div className="capture-workstation__preview">
            {selectedPreview.isLoading && <div className="capture-workstation__preview-empty"><LoaderCircle className="spin" size={24} />Loading preview...</div>}
            {selectedPreview.error && <div className="capture-workstation__preview-empty"><AlertTriangle size={24} />{selectedPreview.error.message}</div>}
            {selectedPreviewUrl && <img src={selectedPreviewUrl} alt={selectedWorkstationPage?.fileName || 'Scanned page'} style={{ transform: `rotate(${selectedWorkstationPage?.rotationDegrees || 0}deg)` }} />}
          </div>
          <aside className="capture-workstation__tools">
            <h3>Selected page</h3>
            {selectedWorkstationPage && <><strong title={selectedWorkstationPage.fileName}>{selectedWorkstationPage.fileName}</strong><small>{formatBytes(selectedWorkstationPage.sizeBytes)} · page {workstationPages.findIndex(page => page.pageId === selectedWorkstationPage.pageId) + 1}</small>
              <div className="capture-workstation__tool-groups">
                <section><h4>Page image</h4><div className="capture-workstation__tool-grid">
                  <button className="button" disabled={selectedWorkstationPage.excluded || selectedWorkstationPage.mediaType === 'application/pdf'} onClick={() => rotateWorkstationPage(selectedWorkstationPage.pageId)}><RotateCw size={14} />Rotate clockwise</button>
                  <button className="button" disabled={!acquisitionComplete || !scanLaunchUri || scanMore.isPending} onClick={() => rescanWorkstationPage(selectedWorkstationPage.pageId)}><ScanLine size={14} />Rescan and replace</button>
                </div></section>
                <section><h4>Page order</h4><div className="capture-workstation__tool-grid capture-workstation__tool-grid--pair">
                  <button className="button" disabled={!canMoveWorkstationPage(workstationPages, selectedWorkstationPage.pageId, -1)} onClick={() => moveWorkstationPage(selectedWorkstationPage.pageId, -1)}><ChevronLeft size={14} />Move left</button>
                  <button className="button" disabled={!canMoveWorkstationPage(workstationPages, selectedWorkstationPage.pageId, 1)} onClick={() => moveWorkstationPage(selectedWorkstationPage.pageId, 1)}>Move right<ChevronRight size={14} /></button>
                </div></section>
                <section><h4>Document boundary</h4><div className="capture-workstation__tool-grid">
                  <button className="button" disabled={selectedWorkstationPage.excluded || !workstationPages.slice(0, workstationPages.findIndex(page => page.pageId === selectedWorkstationPage.pageId)).some(page => !page.excluded)} onClick={() => splitBeforeWorkstationPage(selectedWorkstationPage.pageId)}><Plus size={14} />Start document here</button>
                  <button className="button" disabled={!selectedWorkstationPage.documentGroup || selectedWorkstationPage.documentGroup <= 1} onClick={() => mergeWithPreviousDocument(selectedWorkstationPage.pageId)}><Undo2 size={14} />Merge with previous</button>
                </div></section>
                <div className="capture-workstation__remove-action">{selectedWorkstationPage.excluded
                  ? <button className="button" onClick={() => excludeWorkstationPage(selectedWorkstationPage.pageId, false)}><Undo2 size={14} />Restore page</button>
                  : <button className="button button--danger-link" onClick={() => excludeWorkstationPage(selectedWorkstationPage.pageId, true)}><Trash2 size={14} />Remove page</button>}</div>
              </div>
              <p>Manual document boundaries override automatic splitting. Separator and blank pages are still removed. Encrypted acquisition originals remain unchanged.</p>
            </>}
          </aside>
        </div>}
        <div className="capture-workstation__actions">
          <span>{!acquisitionComplete ? 'Scanner acquisition in progress...' : capturedPages.isFetching ? 'Checking for new pages...' : workstationPages.some(page => page.documentGroup) ? `${workstationDocumentCount(workstationPages)} manual documents` : 'Automatic document boundaries enabled'}</span>
          {workstationPages.some(page => page.documentGroup) && <button className="button" onClick={useAutomaticBoundaries}><Undo2 size={15} />Use automatic boundaries</button>}
          <button className="button" disabled={!scanLaunchUri || !acquisitionComplete || scanMore.isPending || finishWorkstation.isPending} onClick={() => scanMore.mutate()}>{scanMore.isPending ? <LoaderCircle className="spin" size={15} /> : <ScanLine size={15} />}Scan more pages</button>
          <button className="button" disabled={!acquisitionComplete || !workstationPages.some(page => !page.excluded) || holdWorkstation.isPending || finishWorkstation.isPending} onClick={() => holdWorkstation.mutate()}>{holdWorkstation.isPending ? <LoaderCircle className="spin" size={15} /> : <Archive size={15} />}Save to Staged</button>
          <button className="button button--primary" disabled={!acquisitionComplete || !workstationPages.some(page => !page.excluded) || finishWorkstation.isPending} onClick={() => finishWorkstation.mutate()}>{finishWorkstation.isPending ? <><LoaderCircle className="spin" size={15} />Queuing...</> : <><Sparkles size={15} />Finish and process</>}</button>
        </div>
        {holdWorkstation.error && <p className="form-error">{holdWorkstation.error.message}</p>}
        {finishWorkstation.error && <p className="form-error">{finishWorkstation.error.message}</p>}
      </section>}

      <ScannerSelectionDialog open={scannerDialogOpen} state={scannerDiscoveryState} error={scannerDiscoveryError}
        devices={scannerDevices} selection={scannerDraft} onSelectionChange={setScannerDraft}
        onRefresh={() => void discoverScanners()} onOpenChange={setScannerDialogOpen}
        onConfirm={() => {
          if (!scannerDraft) return
          setScannerSelection(scannerDraft)
          saveScannerSelection(scannerDraft)
          setScannerDialogOpen(false)
        }} />
      <DeleteCaptureProfileDialog profile={deleteTarget} saving={deleteProfile.isPending} error={deleteProfile.error}
        onOpenChange={open => { if (!open && !deleteProfile.isPending) setDeleteTarget(undefined) }}
        onConfirm={() => deleteTarget && deleteProfile.mutate(deleteTarget)} />
      <CloseWorkstationDialog open={closeWorkstationOpen} pageCount={workstationPages.length}
        includedPageCount={workstationPages.filter(page => !page.excluded).length}
        saving={holdWorkstation.isPending} discarding={discardWorkstation.isPending}
        error={discardWorkstation.error || holdWorkstation.error}
        onOpenChange={open => { if (!holdWorkstation.isPending && !discardWorkstation.isPending) setCloseWorkstationOpen(open) }}
        onSave={() => holdWorkstation.mutate()} onDiscard={() => discardWorkstation.mutate()} />
    </section>
  </AppShell></ProcessingAvailabilityContext.Provider>
}

function CaptureReviewWorkspace({ session, candidates, candidatesLoading, candidatesError, pages, pagesLoading,
  pagesError, documentTypes, documentTypesLoading, documentTypesError, documentTypeIds, metadata,
  typesAvailable, resolving, resolveError, onDocumentTypeChange, onMetadataChange, onResolve }: {
  session: CaptureSession
  candidates: CaptureDocumentCandidate[]
  candidatesLoading: boolean
  candidatesError?: string
  pages: CaptureWorkstationPage[]
  pagesLoading: boolean
  pagesError?: string
  documentTypes: AvailableDocumentType[]
  documentTypesLoading: boolean
  documentTypesError?: string
  documentTypeIds: Record<number, string>
  metadata: Record<number, Record<string, unknown>>
  typesAvailable: boolean
  resolving: boolean
  resolveError?: string
  onDocumentTypeChange: (candidate: CaptureDocumentCandidate, documentTypeId: string) => void
  onMetadataChange: (candidateOrdinal: number, fieldKey: string, value: unknown) => void
  onResolve: () => void
}) {
  const workspace = useWorkspace()
  const [candidateOrdinal, setCandidateOrdinal] = useState(0)
  const [pageId, setPageId] = useState('')
  const [zoom, setZoom] = useState(1)
  const [rotation, setRotation] = useState(0)
  const candidate = candidates.find(item => item.ordinal === candidateOrdinal) || candidates[0]
  const candidatePages = candidate
    ? pages.filter(page => candidate.pageOrdinals.includes(page.ordinal)).sort((left, right) => left.ordinal - right.ordinal)
    : []
  const selectedPage = candidatePages.find(page => page.pageId === pageId) || candidatePages[0]
  const preview = useQuery({
    queryKey: ['capture-review-page-preview', session.sessionId, selectedPage?.pageId],
    queryFn: ({ signal }) => workspace.api.download(`/api/capture/sessions/${session.sessionId}/pages/${selectedPage?.pageId}/preview`, signal),
    enabled: Boolean(selectedPage?.pageId),
    staleTime: Infinity,
  })
  const previewUrl = useBlobUrl(preview.data)
  const candidateTypeId = candidate
    ? documentTypeIds[candidate.ordinal] || candidate.documentTypeId || session.documentTypeId || ''
    : ''
  const candidateType = documentTypes.find(type => type.documentTypeId === candidateTypeId)
  const pageIndex = selectedPage ? candidatePages.findIndex(page => page.pageId === selectedPage.pageId) : -1

  useEffect(() => {
    if (!candidates.length) { setCandidateOrdinal(0); return }
    if (!candidates.some(item => item.ordinal === candidateOrdinal)) setCandidateOrdinal(candidates[0].ordinal)
  }, [candidateOrdinal, candidates, session.sessionId])
  useEffect(() => {
    if (!candidatePages.length) { setPageId(''); return }
    if (!candidatePages.some(page => page.pageId === pageId)) setPageId(candidatePages[0].pageId)
  }, [candidate?.ordinal, candidatePages, pageId])
  useEffect(() => { setZoom(1); setRotation(0) }, [pageId, session.sessionId])

  return <div className="capture-review-workbench__review">
    <section className="capture-review-viewer">
      <header><div><strong>Document pages</strong><small>Session {shortId(session.sessionId)} · {candidate ? `Document ${candidate.ordinal}` : 'Loading document'}</small></div>{candidate && <span>{candidate.pageOrdinals.length} page{candidate.pageOrdinals.length === 1 ? '' : 's'}</span>}</header>
      {candidates.length > 1 && <div className="capture-review-documents" role="tablist" aria-label="Detected documents">{candidates.map(item => <button type="button" role="tab" aria-selected={candidate?.ordinal === item.ordinal} className={candidate?.ordinal === item.ordinal ? 'is-selected' : ''} key={item.candidateId} onClick={() => setCandidateOrdinal(item.ordinal)}>Document {item.ordinal}<small>{item.pageOrdinals.length} pages</small></button>)}</div>}
      <div className="capture-review-viewer__body">
        <aside className="capture-review-thumbnails">{pagesLoading && <LoaderCircle className="spin" size={20} />}{candidatePages.map((page, index) => <button type="button" key={page.pageId} className={selectedPage?.pageId === page.pageId ? 'is-selected' : ''} onClick={() => setPageId(page.pageId)}><CapturePageThumbnail sessionId={session.sessionId} page={{ ...page, rotationDegrees: 0, excluded: false }} /><span><strong>Page {index + 1}</strong><small title={page.fileName}>{page.fileName}</small></span></button>)}</aside>
        <div className="capture-review-preview">
          {(preview.isLoading || pagesLoading || candidatesLoading) && <div className="capture-review-preview__empty"><LoaderCircle className="spin" size={24} />Loading document pages...</div>}
          {(preview.error || pagesError || candidatesError) && <div className="capture-review-preview__empty is-error"><AlertTriangle size={24} />{preview.error?.message || pagesError || candidatesError}</div>}
          {!pagesLoading && candidate && !candidatePages.length && <div className="capture-review-preview__empty"><FileImage size={26} />No included pages were found for this document.</div>}
          {previewUrl && <img src={previewUrl} alt={selectedPage?.fileName || 'Captured document page'} style={{ transform: `scale(${zoom}) rotate(${rotation}deg)` }} />}
        </div>
      </div>
      <footer><span>{selectedPage ? `${selectedPage.fileName} · page ${pageIndex + 1} of ${candidatePages.length}` : 'No page selected'}</span><div><button type="button" className="icon-button" aria-label="Previous page" disabled={pageIndex <= 0} onClick={() => setPageId(candidatePages[pageIndex - 1].pageId)}><ChevronLeft size={15} /></button><button type="button" className="button button--small" onClick={() => setZoom(value => Math.max(.5, value - .25))}>−</button><strong>{Math.round(zoom * 100)}%</strong><button type="button" className="button button--small" onClick={() => setZoom(value => Math.min(2, value + .25))}>+</button><button type="button" className="icon-button" aria-label="Rotate preview" onClick={() => setRotation(value => (value + 90) % 360)}><RotateCw size={15} /></button><button type="button" className="icon-button" aria-label="Next page" disabled={pageIndex < 0 || pageIndex >= candidatePages.length - 1} onClick={() => setPageId(candidatePages[pageIndex + 1].pageId)}><ChevronRight size={15} /></button></div></footer>
    </section>
    <aside className="capture-review-fields">
      <header><div><strong>Index fields</strong><small>{candidate ? `Document ${candidate.ordinal} · pages ${ordinalSummary(candidate.pageOrdinals)}` : 'Select a document'}</small></div>{candidate && <i className="status status--warning">Needs review</i>}</header>
      <div className="capture-review-fields__form">
        {documentTypesError && <p className="form-error">{documentTypesError}</p>}
        {candidate && <label className="field"><span>Document Type <small>Confirm or correct</small></span><select value={candidateTypeId} disabled={documentTypesLoading} onChange={event => onDocumentTypeChange(candidate, event.target.value)}><option value="">Select type</option>{documentTypes.map(type => <option key={type.documentTypeId} value={type.documentTypeId}>{type.name} ({type.typeCode})</option>)}</select></label>}
        {candidate && <CaptureAiSuggestionPanel session={session} candidate={candidate} documentTypes={documentTypes}
          onDocumentTypeChange={documentTypeId => onDocumentTypeChange(candidate, documentTypeId)}
          onMetadataChange={(fieldKey, value) => onMetadataChange(candidate.ordinal, fieldKey, value)} />}
        {candidateType?.fields.map(field => <ReviewMetadataInput key={field.fieldKey} field={field} value={metadata[candidate!.ordinal]?.[field.fieldKey]} onChange={value => onMetadataChange(candidate!.ordinal, field.fieldKey, value)} />)}
        {candidate && !candidateType && !documentTypesLoading && <div className="capture-metadata-preview">{Object.entries({ ...candidate.extractedMetadata, ...candidate.metadataOverrides }).map(([key, value]) => <span key={key}><small>{key}</small><strong>{displayMetadata(value)}</strong></span>)}{!Object.keys(candidate.extractedMetadata).length && <em>No index values were extracted.</em>}</div>}
      </div>
      {!documentTypesLoading && candidates.length > 0 && !typesAvailable && <p className="form-error">Select an active Document Type and complete required fields for every detected document.</p>}
      {resolveError && <p className="form-error">{resolveError}</p>}
      <footer><small>Values are validated, audited, and used for routing.</small><button type="button" className="button button--primary" disabled={resolving || candidatesLoading || !typesAvailable} onClick={onResolve}>{resolving ? 'Validating...' : 'Validate and create'}</button></footer>
    </aside>
  </div>
}

function CaptureAiSuggestionPanel({ session, candidate, documentTypes, onDocumentTypeChange, onMetadataChange }: {
  session: CaptureSession
  candidate: CaptureDocumentCandidate
  documentTypes: AvailableDocumentType[]
  onDocumentTypeChange: (documentTypeId: string) => void
  onMetadataChange: (fieldKey: string, value: unknown) => void
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const aiMode = session.scannerSettings['contentverse.ai.processingMode'] || 'Manual'
  const canClassify = aiMode === 'OnDemand' && session.scannerSettings['contentverse.ai.classifyDocuments']?.toLowerCase() === 'true'
  const canExtract = aiMode === 'OnDemand' && session.scannerSettings['contentverse.ai.extractMetadata']?.toLowerCase() === 'true'
  const [startedJob, setStartedJob] = useState<{ sessionId: string, candidateOrdinal: number, jobId: string }>()
  const latestJob = useQuery({
    queryKey: ['capture-ai-latest-job', session.sessionId, candidate.ordinal],
    queryFn: ({ signal }) => workspace.api.get<{ jobId: string | null }>(`/api/capture/sessions/${session.sessionId}/ai/latest-job?candidateOrdinal=${candidate.ordinal}`, signal),
    enabled: canClassify || canExtract,
    refetchInterval: 5_000,
  })
  const jobId = startedJob?.sessionId === session.sessionId && startedJob.candidateOrdinal === candidate.ordinal
    ? startedJob.jobId : latestJob.data?.jobId || '' 
  const [selectedFields, setSelectedFields] = useState<Set<string>>(new Set())
  const start = useMutation({
    mutationFn: (capability: CaptureAiJobStarted['capability']) => workspace.api.postJson<CaptureAiJobStarted>(
      `/api/capture/sessions/${session.sessionId}/ai/jobs`, {
        candidateOrdinal: candidate.ordinal,
        capability,
        selectedPageOrdinals: session.scannerSettings['contentverse.ai.pageSelectionMode'] === 'SelectedPages'
          ? candidate.pageOrdinals
          : null,
      }),
    onSuccess: value => { setStartedJob({ sessionId: session.sessionId, candidateOrdinal: candidate.ordinal, jobId: value.jobId }); setSelectedFields(new Set()); void queryClient.invalidateQueries({ queryKey: ['capture-ai-latest-job', session.sessionId, candidate.ordinal] }) },
  })
  const job = useQuery({
    queryKey: ['capture-ai-job', jobId],
    queryFn: ({ signal }) => workspace.api.get<CaptureAiJobResult>(`/api/capture/ai/jobs/${jobId}`, signal),
    enabled: Boolean(jobId),
    refetchInterval: query => ['Queued', 'Processing'].includes((query.state.data as CaptureAiJobResult | undefined)?.status || '') ? 2_000 : false,
  })
  const parsed = parseCaptureAiSuggestion(job.data)
  const review = useMutation({
    mutationFn: ({ decision, acceptedFieldKeys }: { decision: 'Accept' | 'Reject', acceptedFieldKeys?: string[] }) =>
      workspace.api.postJson<CaptureAiJobResult>(`/api/capture/ai/jobs/${jobId}/review`, { decision, acceptedFieldKeys }),
    onSuccess: (reviewed, variables) => {
      if (variables.decision === 'Accept' && parsed?.kind === 'classification' && parsed.value.documentTypeId)
        onDocumentTypeChange(parsed.value.documentTypeId)
      if (variables.decision === 'Accept' && parsed?.kind === 'metadata')
        for (const key of variables.acceptedFieldKeys || []) onMetadataChange(key, parsed.value.values[key])
      void queryClient.invalidateQueries({ queryKey: ['capture-candidates', session.sessionId] })
      void queryClient.invalidateQueries({ queryKey: ['capture-session-candidates', session.sessionId] })
      queryClient.setQueryData(['capture-ai-job', jobId], reviewed)
    },
  })
  useEffect(() => { setSelectedFields(new Set()) }, [candidate.ordinal, session.sessionId, jobId])
  if (!canClassify && !canExtract) return null
  const pending = job.data?.status === 'Succeeded' && job.data.reviewStatus === 'Pending'
  const aiActive = ['Queued', 'Processing'].includes(job.data?.status || '')
  const aiFailed = ['Failed', 'DeadLettered'].includes(job.data?.status || '')
  const aiBusy = start.isPending || latestJob.isLoading || job.isLoading || aiActive
  const aiFailureMessage = job.data?.errorCode === 'AiProviderUnavailable'
    ? 'The previous AI request failed, but its provider error details were not recorded. Retry to get an updated result or a specific error message.'
    : job.data?.errorMessage
  const fieldEntries = parsed?.kind === 'metadata' ? Object.entries(parsed.value.values) : []
  const unresolvedFields = new Set(parsed?.kind === 'metadata' ? parsed.value.unresolvedFields || [] : [])
  const suggestionType = documentTypes.find(type => type.documentTypeId === (candidate.documentTypeId || session.documentTypeId))
  return <div className="capture-ai-suggestions">
    <header><strong>AI suggestions</strong><small>Review before applying</small></header>
    <p className="capture-ai-suggestions__help">Check suggested values against the document, then apply the fields you want to use.</p>
    <div className="capture-actions">
      {canClassify && <button type="button" className="button button--small" disabled={aiBusy} onClick={() => start.mutate('ClassifyDocument')}><Sparkles size={14} />Suggest type</button>}
      {canExtract && <button type="button" className="button button--small" disabled={aiBusy || !candidate.documentTypeId} title={!candidate.documentTypeId ? 'Select a document type first' : undefined} onClick={() => start.mutate('ExtractMetadata')}><Sparkles size={14} />{aiFailed ? 'Retry extraction' : parsed?.kind === 'metadata' ? 'Extract again' : 'Suggest fields'}</button>}
    </div>
    {!job.isError && (start.isPending || job.isLoading || aiActive) && <span role="status"><LoaderCircle className="spin" size={15} /><strong>{start.isPending ? 'Starting AI job...' : aiActive && job.data?.errorMessage ? (job.data.status === 'Queued' ? 'Waiting to retry automatically...' : 'Retrying AI extraction...') : job.data?.status === 'Queued' ? 'Waiting for AI processing...' : job.data?.status === 'Processing' ? 'Processing' : 'Loading AI status...'}</strong></span>}
    {aiFailed && !start.isPending && <p role="alert" className="form-error"><strong>AI extraction failed.</strong> {aiFailureMessage || 'No suggestions were returned. Please retry.'}</p>}
    {job.data?.status === 'Cancelled' && <p role="status">AI extraction was cancelled.</p>}
    {(start.error || latestJob.error || job.error || review.error) && <p className="form-error">{start.error?.message || latestJob.error?.message || job.error?.message || review.error?.message}</p>}
    {aiActive && aiFailureMessage && !start.isPending && <p className="form-error">Previous attempt: {aiFailureMessage}</p>}
    {parsed?.kind === 'classification' && <>
      <span><small>Suggested document type</small><strong>{documentTypes.find(type => type.documentTypeId === parsed.value.documentTypeId)?.name || parsed.value.documentTypeCode || parsed.value.documentTypeId || 'No match'}</strong></span>
      <span><small>Confidence</small><strong>{formatAiConfidence(parsed.value.confidence)}</strong></span>
      {parsed.value.reasoning && <em>{parsed.value.reasoning}</em>}
    </>}
    {parsed?.kind === 'metadata' && <>
      <p className="capture-ai-suggestions__confidence">Model confidence: <strong>{formatAiConfidence(parsed.value.confidence)}</strong><small>Model estimate; verify the values below.</small></p>
      {fieldEntries.map(([key, value]) => {
        const field = suggestionType?.fields.find(field => field.fieldKey === key)
        const displayValue = value == null ? '' : displayAiValue(value)
        const isoDate = field?.fieldType === 'Date' && /^\d{4}-\d{2}-\d{2}$/.test(displayValue)
        const readableValue = isoDate ? new Intl.DateTimeFormat('en-US', { month: 'long', day: 'numeric', year: 'numeric', timeZone: 'UTC' }).format(new Date(`${displayValue}T00:00:00Z`)) : displayValue
        return <label className="capture-ai-suggestions__field" key={key}>
          <span><input type="checkbox" checked={selectedFields.has(key)} disabled={!pending || unresolvedFields.has(key)} onChange={event => setSelectedFields(current => { const next = new Set(current); if (event.target.checked) next.add(key); else next.delete(key); return next })} /><strong>{field?.label || key}</strong></span>
          <input type="text" value={readableValue} placeholder="No value extracted" readOnly aria-label={`${field?.label || key} suggestion`} />
          {unresolvedFields.has(key) && <small className="form-error">Confirm this value in the document fields below.</small>}
        </label>
      })}
      {pending && fieldEntries.length > 0 && <button type="button" className="button button--small" onClick={() => setSelectedFields(new Set(fieldEntries.filter(([key]) => !unresolvedFields.has(key)).map(([key]) => key)))}>Select all suggestions</button>}
    </>}
    {job.data?.resultJson && !parsed && <p className="form-error">The AI provider returned an unsupported result format. Nothing can be applied.</p>}
    {pending && parsed && <div className="capture-actions">
      <button type="button" className="button button--small button--primary" disabled={review.isPending || (parsed.kind === 'metadata' && selectedFields.size === 0) || (parsed.kind === 'classification' && !parsed.value.documentTypeId)} onClick={() => review.mutate({ decision: 'Accept', acceptedFieldKeys: parsed.kind === 'metadata' ? [...selectedFields] : undefined })}>{review.isPending ? 'Applying...' : parsed.kind === 'metadata' ? 'Apply selected fields' : 'Accept suggestion'}</button>
      <button type="button" className="button button--small" disabled={review.isPending} onClick={() => review.mutate({ decision: 'Reject' })}>Reject</button>
    </div>}
    {job.data?.reviewStatus && job.data.reviewStatus !== 'Pending' && <span><small>Review decision</small><strong>{job.data.reviewStatus}</strong></span>}
  </div>
}

function CaptureWorkbenchDetail({ item, candidates, error, onClose, onOpenDocument }: {
  item: ActiveCaptureSession
  candidates: CaptureDocumentCandidate[]
  error?: string
  onClose: () => void
  onOpenDocument: (documentId: string) => void
}) {
  const workspace = useWorkspace()
  const state = workbenchState(item.session)
  const documents = candidates.filter(candidate => candidate.documentId)
  const aiMode = item.session.scannerSettings['contentverse.ai.processingMode'] || 'Manual'
  const aiClassification = state === 'NeedsReview' && aiMode === 'OnDemand' && item.session.scannerSettings['contentverse.ai.classifyDocuments']?.toLowerCase() === 'true'
  const aiExtraction = state === 'NeedsReview' && aiMode === 'OnDemand' && item.session.scannerSettings['contentverse.ai.extractMetadata']?.toLowerCase() === 'true'
  const aiQuestionAnswer = aiMode === 'OnDemand' && item.session.scannerSettings['contentverse.ai.createSemanticIndex']?.toLowerCase() === 'true'
  const [aiQuestion, setAiQuestion] = useState('')
  const [aiJobId, setAiJobId] = useState('')
  const [aiCandidateOrdinal, setAiCandidateOrdinal] = useState(0)
  const aiCandidate = candidates.find(candidate => candidate.ordinal === aiCandidateOrdinal) || candidates[0]
  const selectedPageOrdinals = aiCandidate?.pageOrdinals || []
  const startAi = useMutation({
    mutationFn: (capability: CaptureAiJobStarted['capability']) => workspace.api.postJson<CaptureAiJobStarted>(
      `/api/capture/sessions/${item.session.sessionId}/ai/jobs`, {
        candidateOrdinal: aiCandidate?.ordinal,
        capability,
        selectedPageOrdinals: item.session.scannerSettings['contentverse.ai.pageSelectionMode'] === 'SelectedPages'
          ? selectedPageOrdinals
          : null,
        question: capability === 'QuestionAnswer' ? aiQuestion.trim() : null,
      }),
    onSuccess: value => setAiJobId(value.jobId),
  })
  useEffect(() => {
    if (candidates.length && !candidates.some(candidate => candidate.ordinal === aiCandidateOrdinal)) setAiCandidateOrdinal(candidates[0].ordinal)
  }, [aiCandidateOrdinal, candidates])
  const aiJob = useQuery({
    queryKey: ['capture-ai-job', aiJobId],
    queryFn: ({ signal }) => workspace.api.get<CaptureAiJobResult>(`/api/capture/ai/jobs/${aiJobId}`, signal),
    enabled: Boolean(aiJobId),
    refetchInterval: query => ['Queued', 'Processing'].includes((query.state.data as CaptureAiJobResult | undefined)?.status || '') ? 2_000 : false,
  })
  const cancelAi = useMutation({
    mutationFn: () => workspace.api.delete(`/api/capture/ai/jobs/${aiJobId}`),
    onSuccess: () => void aiJob.refetch(),
  })
  useEffect(() => {
    const closeOnEscape = (event: KeyboardEvent) => { if (event.key === 'Escape') onClose() }
    document.addEventListener('keydown', closeOnEscape)
    return () => document.removeEventListener('keydown', closeOnEscape)
  }, [onClose])
  return <section className={`capture-workbench-detail is-${state.toLowerCase()}`}>
    <header><div><strong>{state === 'Completed' ? 'Created documents' : state === 'Failed' ? 'Failure details' : 'Capture details'}</strong><small>Session {item.session.sessionId}</small></div><button type="button" className="icon-button" aria-label="Close details" onClick={onClose}><X size={17} /></button></header>
    <div className="capture-workbench-detail__summary">
      <span><small>Status</small><Status status={item.session.status} /></span><span><small>Source</small><strong>{sourceLabel(item.session.sourceKind)}</strong></span>
      <span><small>Pages captured</small><strong>{item.session.pageCount}{item.session.expectedPageCount ? ` / ${item.session.expectedPageCount}` : ''}</strong></span><span><small>Captured size</small><strong>{formatBytes(item.session.totalBytes)}</strong></span>
      <span><small>Last stage</small><strong>{item.progress.stage || 'Not recorded'}</strong></span><span><small>Updated</small><strong>{formatDate(item.progress.updatedAt)}</strong></span>
      <span><small>Metadata policy</small><strong>{metadataModeLabel(item.session.scannerSettings['contentverse.metadataPopulationMode'])}</strong></span><span><small>Content search</small><strong>{contentSearchLabel(item.session.scannerSettings['contentverse.contentSearchMode'])}</strong></span>
    </div>
    {state === 'Completed' && <div className="capture-workbench-detail__documents">{documents.length > 0 ? documents.map(candidate => <button type="button" className="button" key={candidate.candidateId} onClick={() => onOpenDocument(candidate.documentId!)}><FileText size={16} /><span><strong>Document {candidate.ordinal}</strong><small>{candidate.pageOrdinals.length} page{candidate.pageOrdinals.length === 1 ? '' : 's'} · pages {ordinalSummary(candidate.pageOrdinals)}</small></span><ChevronRight size={15} /></button>) : <div className="capture-workbench-detail__notice"><AlertTriangle size={17} /><span><strong>No document link is available</strong><small>The session completed, but its created-document reference could not be loaded.</small></span></div>}</div>}
    {state === 'Failed' && <div className="capture-workbench-detail__failure"><AlertTriangle size={19} /><div><small>{item.session.failureCode || 'CaptureFailed'}</small><strong>{item.session.failureMessage || 'The capture session could not be completed.'}</strong><p>{captureFailureGuidance(item.session)}</p></div></div>}
    {(aiClassification || aiExtraction || aiQuestionAnswer) && <div className="capture-workbench-detail__documents">
      <div className="capture-workbench-detail__notice"><Sparkles size={17} /><span><strong>AI assistance</strong><small>Runs only when you choose an action. The server applies the profile's page and workload limits.</small></span></div>
      {candidates.length > 1 && <label className="field"><span>Document</span><select value={aiCandidate?.ordinal || ''} onChange={event => { setAiCandidateOrdinal(Number(event.target.value)); setAiJobId('') }}>{candidates.map(candidate => <option key={candidate.candidateId} value={candidate.ordinal}>Document {candidate.ordinal} ({candidate.pageOrdinals.length} pages)</option>)}</select></label>}
      <div className="capture-actions">
        {aiClassification && <button type="button" className="button button--small" disabled={startAi.isPending} onClick={() => startAi.mutate('ClassifyDocument')}><Sparkles size={14} />Classify with AI</button>}
        {aiExtraction && <button type="button" className="button button--small" disabled={startAi.isPending} onClick={() => startAi.mutate('ExtractMetadata')}><Sparkles size={14} />Extract fields with AI</button>}
      </div>
      {aiQuestionAnswer && <label className="field"><span>Ask this document</span><input value={aiQuestion} maxLength={2000} placeholder="What is the invoice total?" onChange={event => setAiQuestion(event.target.value)} /><button type="button" className="button button--small" disabled={startAi.isPending || !aiQuestion.trim()} onClick={() => startAi.mutate('QuestionAnswer')}><Sparkles size={14} />Ask AI</button></label>}
      {startAi.error && <p className="form-error">{startAi.error.message}</p>}
      {aiJob.isLoading && <div><LoaderCircle className="spin" size={16} /> Loading AI job...</div>}
      {aiJob.data && <div className="capture-metadata-preview"><span><small>AI status</small><strong>{aiJob.data.status}</strong></span><span><small>Model</small><strong>{aiJob.data.modelId || 'Waiting for worker'}</strong></span>{aiJob.data.errorMessage && <em>{aiJob.data.errorMessage}</em>}{aiJob.data.resultJson && <pre>{formatAiResult(aiJob.data.resultJson)}</pre>}{aiJob.data.status === 'Queued' && <button type="button" className="button button--small" disabled={cancelAi.isPending} onClick={() => cancelAi.mutate()}>Cancel queued job</button>}</div>}
    </div>}
    {error && <p className="form-error">{error}</p>}
    <footer><span>{state === 'Failed' ? 'Failed sessions remain immutable for audit integrity. Correct the source issue, then start a new capture.' : `${documents.length} document${documents.length === 1 ? '' : 's'} created by this session.`}</span></footer>
  </section>
}

function CaptureWorkbenchQueue({ items, loading, error, filter, search, selectedId, indexing, reviewWorkspace,
  detailPanel, detailSessionId, openingSessionId,
  onFilter, onSearch, onOpen, onIndex }: {
  items: ActiveCaptureSession[]
  loading: boolean
  error?: string
  filter: 'All' | 'Staged' | 'Indexing' | 'NeedsReview' | 'Completed' | 'Failed'
  search: string
  selectedId: string
  indexing: boolean
  reviewWorkspace?: ReactNode
  detailPanel?: ReactNode
  detailSessionId: string
  openingSessionId: string
  onFilter: (value: 'All' | 'Staged' | 'Indexing' | 'NeedsReview' | 'Completed' | 'Failed') => void
  onSearch: (value: string) => void
  onOpen: (item: ActiveCaptureSession) => void
  onIndex: (sessionId: string) => void
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const availability = useContext(ProcessingAvailabilityContext)
  const [stagedSelected, setStagedSelected] = useState<Set<string>>(new Set())
  const [stagedMessage, setStagedMessage] = useState('')
  const stagedInbox = useQuery({
    queryKey: ['capture-inbox', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureInboxItem[]>('/admin/capture/inbox?limit=500', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: 5_000,
  })
  const stagedAction = useMutation({
    mutationFn: async ({ kind, items }: { kind: 'index' | 'discard', items: CaptureInboxItem[] }) => {
      for (const item of items) {
        if (kind === 'index') await workspace.api.postJson(`/api/capture/sessions/${item.session.sessionId}/complete`, {})
        else await workspace.api.request(`/api/capture/sessions/${item.session.sessionId}/inbox`, { method: 'DELETE' })
      }
      return { kind, count: items.length }
    },
    onSuccess: async result => {
      setStagedSelected(new Set())
      setStagedMessage(`${result.count} staged capture${result.count === 1 ? '' : 's'} ${result.kind === 'index' ? 'sent for indexing' : 'discarded'}.`)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-inbox'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-workbench'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-active-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })
  const filters = ['All', 'Staged', 'Indexing', 'NeedsReview', 'Completed', 'Failed'] as const
  const counts = Object.fromEntries(filters.map(value => [value,
    value === 'All' ? items.length : value === 'Staged' ? (stagedInbox.data?.length ?? items.filter(item => workbenchState(item.session) === value).length) : items.filter(item => workbenchState(item.session) === value).length]))
  const term = search.trim().toLowerCase()
  const rows = items.filter(item => (filter === 'All' || workbenchState(item.session) === filter) &&
    (!term || [item.session.sessionId, item.session.initiatedBy, item.session.sourceKind,
      item.progress.stage, item.progress.currentItem, item.session.documentNamePattern]
      .some(value => value?.toLowerCase().includes(term))))
  const stagedRows = (stagedInbox.data || []).filter(item => !term || [item.sourceName, item.profileName,
    item.session.sourceKind, item.session.initiatedBy, ...item.pages.map(page => page.fileName)]
    .some(value => value.toLowerCase().includes(term)))
  const stagedSelectedRows = stagedRows.filter(item => stagedSelected.has(item.session.sessionId))
  const stagedReadySelected = stagedSelectedRows.filter(isStagedReady)
  const allStagedSelected = stagedRows.length > 0 && stagedRows.every(item => stagedSelected.has(item.session.sessionId))
  const toggleStaged = (id: string) => setStagedSelected(current => { const next = new Set(current); next.has(id) ? next.delete(id) : next.add(id); return next })
  const toggleAllStaged = () => setStagedSelected(allStagedSelected ? new Set() : new Set(stagedRows.map(item => item.session.sessionId)))
  const detailVisible = filter !== 'NeedsReview' && Boolean(detailPanel) && rows.some(item => item.session.sessionId === detailSessionId)
  return <section className="admin-panel capture-workbench-queue">
    <div className="capture-review-heading"><div><h2>Document work queue</h2><p>Every capture remains visible from secure staging through document creation.</p></div><span className="status status--info">Live</span></div>
    <div className="capture-workbench-tabs" role="group" aria-label="Filter Capture Workbench">
      {filters.map(value => <button type="button" key={value} className={filter === value ? 'is-active' : ''} aria-pressed={filter === value} onClick={() => onFilter(value)}>{workbenchFilterLabel(value)}<strong>{counts[value]}</strong></button>)}
    </div>
    {filter === 'Staged' ? <div className="capture-inbox-toolbar capture-workbench-staged-toolbar">
      <label className="processing-jobs-search"><Search size={15} /><input value={search} onChange={event => onSearch(event.target.value)} placeholder="Search source, profile, file, or user" /></label>
      <span>{stagedSelected.size} selected</span>
      <button className="button" disabled={!stagedReadySelected.length || stagedAction.isPending} onClick={() => stagedAction.mutate({ kind: 'index', items: stagedReadySelected })}>{stagedAction.isPending ? <LoaderCircle className="spin" size={15} /> : <Play size={15} />}Send to indexing</button>
      <button className="button button--danger-link" disabled={!stagedSelectedRows.length || stagedAction.isPending} onClick={() => { if (window.confirm(`Discard ${stagedSelectedRows.length} staged capture${stagedSelectedRows.length === 1 ? '' : 's'}? The encrypted staging objects will be removed by the retention worker.`)) stagedAction.mutate({ kind: 'discard', items: stagedSelectedRows }) }}><Trash2 size={15} />Discard</button>
      <small>{stagedRows.length} item{stagedRows.length === 1 ? '' : 's'}</small>
    </div> : <div className="capture-workbench-toolbar"><label className="processing-jobs-search"><Search size={15} /><input value={search} onChange={event => onSearch(event.target.value)} placeholder="Search session, source, stage, item, or user" /></label><span>{rows.length} item{rows.length === 1 ? '' : 's'}</span></div>}
    {error && <p className="form-error">Capture Workbench could not be updated: {error}</p>}
    {filter === 'Staged' && stagedInbox.error && <p className="form-error">Staged captures could not be loaded: {stagedInbox.error.message}</p>}
    {filter === 'Staged' && stagedAction.error && <p className="form-error">The staged-capture action failed: {stagedAction.error.message}</p>}
    {filter === 'Staged' && stagedMessage && <p className="form-success">{stagedMessage}</p>}
    {(filter === 'Staged' ? stagedInbox.isLoading : loading) && <div className="admin-loading"><LoaderCircle className="spin" size={18} /> Loading {filter === 'Staged' ? 'staged captures' : 'document work'}...</div>}
    {filter === 'Staged' && !stagedInbox.isLoading && !stagedRows.length && <div className="capture-review-empty"><Archive size={23} /><strong>{search ? 'No matching staged captures' : 'No documents are waiting for indexing'}</strong><span>{search ? 'Try another source, profile, file, or user.' : 'Captures held for later indexing appear here automatically.'}</span></div>}
    {filter !== 'Staged' && !loading && !rows.length && <div className="capture-review-empty"><CheckCircle2 size={23} /><strong>No documents in this view</strong><span>{search ? 'Try another search or status.' : 'New captures appear here automatically.'}</span></div>}
    {filter === 'NeedsReview' && rows.length > 0 && <div className="capture-review-workbench">
      <aside className="capture-review-workbench__queue"><header><strong>Review queue</strong><small>{rows.length} waiting</small></header>{rows.map(item => <button type="button" key={item.session.sessionId} className={selectedId === item.session.sessionId ? 'is-selected' : ''} onClick={() => onOpen(item)}><span><strong>Session {shortId(item.session.sessionId)}</strong><small>{sourceLabel(item.session.sourceKind)} · {item.session.pageCount} page{item.session.pageCount === 1 ? '' : 's'}</small></span><ChevronRight size={15} /></button>)}</aside>
      {reviewWorkspace || <div className="capture-review-workbench__select"><FileText size={28} /><strong>Select a document to review</strong><span>The pages and index fields will open here.</span></div>}
    </div>}
    {filter === 'Staged' && stagedRows.length > 0 && <div className="capture-active-table-wrap"><table className="capture-active-table capture-inbox-table capture-workbench-staged-table"><thead><tr><th><input aria-label="Select all staged captures" type="checkbox" checked={allStagedSelected} onChange={toggleAllStaged} /></th><th>Source</th><th>Files / pages</th><th>Profile</th><th>Acquired by</th><th>Size</th><th>State</th><th>Retained until</th><th>Action</th></tr></thead><tbody>{stagedRows.map(item => {
      const ready = isStagedReady(item)
      const names = item.pages.map(page => page.fileName)
      return <tr key={item.session.sessionId} className={stagedSelected.has(item.session.sessionId) ? 'is-selected' : ''}><td><input aria-label={`Select ${item.sourceName}`} type="checkbox" checked={stagedSelected.has(item.session.sessionId)} onChange={() => toggleStaged(item.session.sessionId)} /></td><td><strong>{item.sourceName}</strong><small>{sourceLabel(item.session.sourceKind)} · {shortId(item.session.sessionId)}</small></td><td title={names.join('\n')}><strong>{item.pages.length} page{item.pages.length === 1 ? '' : 's'}</strong><small>{names.slice(0, 2).join(', ')}{names.length > 2 ? ` +${names.length - 2}` : ''}</small></td><td>{item.profileName}</td><td title={item.session.initiatedBy}>{item.session.initiatedBy}</td><td>{formatBytes(item.session.totalBytes)}</td><td><i className={`status status--${ready ? 'success' : 'info'}`}>{item.isHeld ? 'Waiting for indexing' : ready ? 'Acquisition complete' : 'Acquiring'}</i></td><td>{new Date(item.retainUntil).toLocaleString()}</td><td><div className="capture-inbox-row-actions"><button className="button" onClick={() => navigate(`/capture?session=${item.session.sessionId}&filter=Staged`)}>Open</button><button className="button button--primary" disabled={!ready || stagedAction.isPending} onClick={() => stagedAction.mutate({ kind: 'index', items: [item] })}><Play size={14} />Index</button></div></td></tr>
    })}</tbody></table></div>}
    {filter !== 'NeedsReview' && filter !== 'Staged' && rows.length > 0 && <div className="capture-active-table-wrap"><table className="capture-active-table capture-workbench-table"><thead><tr><th>Capture</th><th>State</th><th>Current stage</th><th>Progress</th><th>Policies</th><th>Updated</th><th>Action</th></tr></thead><tbody>{rows.map(item => {
      const state = workbenchState(item.session)
      const readyToIndex = state === 'Staged' && (item.session.scannerSettings['contentverse.inboxHeld']?.toLowerCase() === 'true' || item.session.scannerSettings['contentverse.acquisitionComplete']?.toLowerCase() === 'true')
      const opening = openingSessionId === item.session.sessionId
      const expanded = detailVisible && detailSessionId === item.session.sessionId
      return <Fragment key={item.session.sessionId}>
        <tr className={selectedId === item.session.sessionId ? 'is-selected' : ''} onClick={() => onOpen(item)}><td><strong>Session {shortId(item.session.sessionId)}</strong><small>{sourceLabel(item.session.sourceKind)} · {item.session.pageCount} page{item.session.pageCount === 1 ? '' : 's'}</small></td><td><Status status={item.session.status} /></td><td><strong>{state === 'Indexing' && availability !== 'Available' ? availabilityLabel(availability) : state === 'Staged' ? 'Ready for indexing' : item.progress.stage}</strong><small>{state === 'Indexing' && availability !== 'Available' ? 'Documents retained; no need to upload again.' : item.progress.currentItem || workbenchStateDescription(state)}</small></td><td>{item.progress.totalItems > 0 ? `${item.progress.completedItems} / ${item.progress.totalItems}` : '—'}</td><td><strong>{metadataModeLabel(item.session.scannerSettings['contentverse.metadataPopulationMode'])}</strong><small>{contentSearchLabel(item.session.scannerSettings['contentverse.contentSearchMode'])}</small></td><td>{formatDate(item.progress.updatedAt)}</td><td>{readyToIndex ? <button className="button button--small button--primary" disabled={indexing} onClick={event => { event.stopPropagation(); onIndex(item.session.sessionId) }}><Play size={13} />Index</button> : <button className="button button--small" disabled={opening} onClick={event => { event.stopPropagation(); onOpen(item) }}>{opening && <LoaderCircle className="spin" size={13} />}{state === 'NeedsReview' ? 'Review' : state === 'Completed' ? 'Open' : 'Details'}</button>}</td></tr>
        {expanded && <tr className="capture-workbench-detail-row"><td colSpan={7}><div className="capture-workbench-inline-detail">{detailPanel}</div></td></tr>}
      </Fragment>
    })}</tbody></table></div>}
  </section>
}

function workbenchState(session: CaptureSession): 'Staged' | 'Indexing' | 'NeedsReview' | 'Completed' | 'Failed' {
  if (session.status === 'Open') return 'Staged'
  if (session.status === 'Queued' || session.status === 'Processing') return 'Indexing'
  if (session.status === 'NeedsReview') return 'NeedsReview'
  if (session.status === 'Completed') return 'Completed'
  return 'Failed'
}
function workbenchFilterLabel(value: string) { return value === 'NeedsReview' ? 'Needs review' : value }
function workbenchStateDescription(value: string) {
  return value === 'Staged' ? 'Securely staged' : value === 'NeedsReview' ? 'Waiting for confirmation' : value === 'Completed' ? 'Document created' : value === 'Failed' ? 'Attention required' : 'Waiting for worker'
}
function metadataModeLabel(value?: string) { return value === 'Manual' ? 'Manual fields' : value === 'Assisted' ? 'OCR assisted' : value === 'External' ? 'External metadata' : 'Automatic metadata' }
function contentSearchLabel(value?: string) { return value === 'Repository' ? 'Repository full-text' : value === 'Disabled' ? 'Index fields only' : 'Searchable PDF only' }
function sourceLabel(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function isStagedReady(item: CaptureInboxItem) { return item.isHeld || item.session.scannerSettings['contentverse.acquisitionComplete']?.toLowerCase() === 'true' }
function captureFailureGuidance(session: CaptureSession) {
  const code = (session.failureCode || '').toLowerCase()
  if (session.pageCount === 0 || code.includes('scanner')) return 'Check that pages are loaded, the scanner is connected, and the selected feeder or flatbed is available before starting a new capture.'
  if (code.includes('expired') || code.includes('token')) return 'The acquisition authorization expired. Start a new capture to obtain a fresh, short-lived scanner session.'
  if (code.includes('size')) return 'Reduce the batch or page size, or select a Document Type whose governed size policy accepts this document.'
  if (code.includes('type') || code.includes('metadata')) return 'Verify the Document Type and required index-field configuration before submitting the source again.'
  if (code.includes('ocr') || code.includes('raster')) return 'Verify OCR language and PDF rasterization support, then submit the retained source through a new capture.'
  return 'Review the recorded failure, correct the source or profile configuration, and start a new capture. The failed audit record is retained.'
}

function ScannerSelectionDialog({ open, state, error, devices, selection, onSelectionChange, onRefresh, onOpenChange, onConfirm }: {
  open: boolean
  state: 'idle' | 'launching' | 'loading' | 'ready' | 'error'
  error: string
  devices: LocalScannerDevice[]
  selection?: ScannerSelection
  onSelectionChange: (selection: ScannerSelection) => void
  onRefresh: () => void
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  const device = devices.find(item => item.deviceId === selection?.deviceId)
  return <Dialog.Root open={open} onOpenChange={onOpenChange}>
    <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog capture-scanner-dialog">
      <Dialog.Title>Select a scanner</Dialog.Title>
      <Dialog.Description>Choose the scanner and page settings for this workstation. Contentverse remembers this selection for future scans.</Dialog.Description>
      {(state === 'launching' || state === 'loading') && <div className="capture-scanner-dialog__loading"><LoaderCircle className="spin" size={22} /><span><strong>{state === 'launching' ? 'Opening Capture Agent…' : 'Discovering scanners…'}</strong><small>Approve the browser prompt if it appears. Discovery closes automatically after the device list is returned.</small></span></div>}
      {state === 'error' && <div className="capture-required-note"><AlertTriangle size={15} /><span><strong>Scanner discovery failed</strong><small>{error}</small></span></div>}
      {state === 'ready' && device && selection && <div className="capture-scanner-dialog__form">
        <label className="field capture-scanner-dialog__wide"><span>Scanner</span><select value={selection.deviceId} onChange={event => {
          const next = devices.find(item => item.deviceId === event.target.value)
          if (next) onSelectionChange(scannerSelectionForDevice(next, selection))
        }}>{devices.map(item => <option key={item.deviceId} value={item.deviceId}>{item.displayName}</option>)}</select><small>{device.adapterType} · {device.hasFeeder ? 'Feeder available' : 'Flatbed only'} · {device.supportsDuplex ? 'Duplex available' : 'Simplex only'}</small></label>
        <label className="field"><span>Resolution</span><select value={selection.dpi} onChange={event => onSelectionChange({ ...selection, dpi: Number(event.target.value) })}>{device.resolutions.map(value => <option key={value} value={value}>{value} DPI</option>)}</select></label>
        <label className="field"><span>Color mode</span><select value={selection.colorMode} onChange={event => onSelectionChange({ ...selection, colorMode: event.target.value })}>{device.colorModes.map(value => <option key={value} value={value}>{scannerColorModeLabel(value)}</option>)}</select></label>
        <label className="field"><span>Paper source</span><select value={selection.useFeeder ? 'feeder' : 'flatbed'} disabled={!device.hasFeeder} onChange={event => onSelectionChange({ ...selection, useFeeder: event.target.value === 'feeder', duplex: event.target.value === 'feeder' ? selection.duplex : false })}><option value="flatbed">Flatbed</option>{device.hasFeeder && <option value="feeder">Automatic document feeder</option>}</select></label>
        <label className="capture-profile-processing__toggle"><input type="checkbox" checked={selection.duplex} disabled={!device.hasFeeder || !device.supportsDuplex || !selection.useFeeder} onChange={event => onSelectionChange({ ...selection, duplex: event.target.checked })} /><span><strong>Duplex scanning</strong><small>Scan both sides of each feeder page.</small></span></label>
      </div>}
      <div className="dialog__actions"><button type="button" className="button" onClick={() => onOpenChange(false)}>Cancel</button>{state === 'error' && <button type="button" className="button" onClick={onRefresh}><RefreshCw size={14} />Retry discovery</button>}<button type="button" className="button button--primary" disabled={state !== 'ready' || !selection} onClick={onConfirm}>Use this scanner</button></div>
    </Dialog.Content></Dialog.Portal>
  </Dialog.Root>
}

function DeleteCaptureProfileDialog({ profile, saving, error, onOpenChange, onConfirm }: {
  profile?: CaptureProfile
  saving: boolean
  error: Error | null
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  return <Dialog.Root open={Boolean(profile)} onOpenChange={onOpenChange}>
    <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog capture-profile-delete-dialog">
      <Dialog.Title>Delete capture profile?</Dialog.Title>
      <Dialog.Description><strong>{profile?.name}</strong> will no longer be available for new scans. Existing capture sessions, documents, and audit history will remain unchanged.</Dialog.Description>
      {error && <p className="form-error">{error.message}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button className="button" disabled={saving}>Cancel</button></Dialog.Close><button className="button button--danger" disabled={saving} onClick={onConfirm}><Trash2 size={15} />{saving ? 'Deleting...' : 'Delete profile'}</button></div>
    </Dialog.Content></Dialog.Portal>
  </Dialog.Root>
}

function CloseWorkstationDialog({ open, pageCount, includedPageCount, saving, discarding, error, onOpenChange, onSave, onDiscard }: {
  open: boolean
  pageCount: number
  includedPageCount: number
  saving: boolean
  discarding: boolean
  error: Error | null
  onOpenChange: (open: boolean) => void
  onSave: () => void
  onDiscard: () => void
}) {
  const busy = saving || discarding
  return <Dialog.Root open={open} onOpenChange={onOpenChange}>
    <Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog capture-workstation-close-dialog">
      <Dialog.Title>Close scan workstation?</Dialog.Title>
      <Dialog.Description>Choose what should happen to the {pageCount} captured page{pageCount === 1 ? '' : 's'} before this workstation closes.</Dialog.Description>
      <div className="capture-workstation-close-dialog__notice"><AlertTriangle size={17} /><span><strong>These pages have not been submitted.</strong><small>Save them to Staged to continue indexing later, or discard the session if they are no longer needed.</small></span></div>
      {error && <p className="form-error">{error.message}</p>}
      <div className="dialog__actions capture-workstation-close-dialog__actions">
        <Dialog.Close asChild><button type="button" className="button" disabled={busy}>Keep working</button></Dialog.Close>
        <div className="capture-workstation-close-dialog__commit-actions">
          <button type="button" className="button button--danger" disabled={busy} onClick={onDiscard}><Trash2 size={15} />{discarding ? 'Discarding...' : 'Discard and close'}</button>
          <button type="button" className="button button--primary" disabled={busy || includedPageCount === 0} onClick={onSave}><Archive size={15} />{saving ? 'Saving...' : 'Save to Staged and close'}</button>
        </div>
      </div>
    </Dialog.Content></Dialog.Portal>
  </Dialog.Root>
}

function ProfileForm({ roomId, profile, mode = 'profile', inputMode, onSaved, onConfigured }: {
  roomId?: string
  profile?: CaptureProfile
  mode?: CaptureSetupMode
  inputMode?: CaptureInputMode
  onSaved: (profile: CaptureProfile) => void
  onConfigured?: (configuration?: CaptureConfigurationRequest) => void
}) {
  const workspace = useWorkspace()
  const [name, setName] = useState(profile?.name || 'Desktop scanning')
  const [sourceKind, setSourceKind] = useState<CaptureProfile['sourceKind']>(profile?.sourceKind || 'DesktopAgent')
  const [documentTypeId, setDocumentTypeId] = useState(profile?.documentTypeId || '')
  const [workflowId, setWorkflowId] = useState(profile?.workflowId || '')
  const [threshold, setThreshold] = useState(profile ? profile.automaticProcessingThreshold * 100 : 95)
  const [pattern, setPattern] = useState(profile?.documentNamePattern || 'Scanned {date} - {candidate}')
  const [folderId, setFolderId] = useState(profile?.folderId || '')
  const [destinationPathPattern, setDestinationPathPattern] = useState(profile?.destinationPathPattern || '')
  const [metadataPopulationMode, setMetadataPopulationMode] = useState<'Automatic' | 'Assisted' | 'Manual' | 'External'>(
    (profile?.scannerSettings['contentverse.metadataPopulationMode'] as 'Automatic' | 'Assisted' | 'Manual' | 'External') || 'Manual')
  const [contentSearchMode, setContentSearchMode] = useState<'Disabled' | 'ViewerOnly' | 'Repository'>(
    (profile?.scannerSettings['contentverse.contentSearchMode'] as 'Disabled' | 'ViewerOnly' | 'Repository') || 'ViewerOnly')
  const [aiProcessingMode, setAiProcessingMode] = useState<'Manual' | 'OnDemand' | 'Automatic'>(
    (profile?.scannerSettings['contentverse.ai.processingMode'] as 'Manual' | 'OnDemand' | 'Automatic') || 'Manual')
  const [aiPageSelectionMode, setAiPageSelectionMode] = useState<'FirstPage' | 'RelevantPages' | 'SelectedPages' | 'EntireDocument'>(
    (profile?.scannerSettings['contentverse.ai.pageSelectionMode'] as 'FirstPage' | 'RelevantPages' | 'SelectedPages' | 'EntireDocument') || 'RelevantPages')
  const [aiClassifyDocuments, setAiClassifyDocuments] = useState(settingBoolean(profile, 'contentverse.ai.classifyDocuments', false))
  const [aiExtractMetadata, setAiExtractMetadata] = useState(settingBoolean(profile, 'contentverse.ai.extractMetadata', false))
  const [aiCreateSemanticIndex, setAiCreateSemanticIndex] = useState(settingBoolean(profile, 'contentverse.ai.createSemanticIndex', false))
  const [aiMaximumPages, setAiMaximumPages] = useState(Number(profile?.scannerSettings['contentverse.ai.maximumPagesPerRequest'] || '20'))
  const [autoDeskew, setAutoDeskew] = useState(settingBoolean(profile, 'contentverse.autoDeskew', true))
  const [autoCrop, setAutoCrop] = useState(settingBoolean(profile, 'contentverse.autoCrop', false))
  const [autoContrast, setAutoContrast] = useState(settingBoolean(profile, 'contentverse.autoContrast', false))
  const [despeckle, setDespeckle] = useState(settingBoolean(profile, 'contentverse.despeckle', false))
  const [removeBlankPages, setRemoveBlankPages] = useState(settingBoolean(profile, 'contentverse.removeBlankPages', true))
  const [blankPageInkThreshold, setBlankPageInkThreshold] = useState(Number(profile?.scannerSettings['contentverse.blankPageInkThresholdPercent'] || '0.5'))
  const [fixedPagesPerDocument, setFixedPagesPerDocument] = useState(Number(profile?.scannerSettings['contentverse.fixedPagesPerDocument'] || '0'))
  const [requireCompleteFixedBatch, setRequireCompleteFixedBatch] = useState(settingBoolean(profile, 'contentverse.requireCompleteFixedBatch', true))
  const [blankPageSeparators, setBlankPageSeparators] = useState(settingBoolean(profile, 'contentverse.blankPageSeparators', false))
  const [barcodeSeparators, setBarcodeSeparators] = useState(fixedPagesPerDocument > 0 || blankPageSeparators ? false : settingBoolean(profile, 'contentverse.barcodeSeparators', true))
  const [mixedDocumentTypes, setMixedDocumentTypes] = useState(settingBoolean(profile, 'contentverse.mixedDocumentTypes', false))
  const [classificationThreshold, setClassificationThreshold] = useState(Number(profile?.scannerSettings['contentverse.documentClassificationThreshold'] || '0.8') * 100)
  const [folderGroupingMode, setFolderGroupingMode] = useState<FolderGroupingMode>(profileFolderGroupingMode(profile))
  const [folderMetadataMappings, setFolderMetadataMappings] = useState<Record<string, number>>(settingFolderMappings(profile))
  const [watchInputPath, setWatchInputPath] = useState(profile?.scannerSettings['contentverse.watchInputPath'] || '')
  const [watchProcessedFolder, setWatchProcessedFolder] = useState(profile?.scannerSettings['contentverse.watchProcessedFolder'] || '_processed')
  const [watchErrorFolder, setWatchErrorFolder] = useState(profile?.scannerSettings['contentverse.watchErrorFolder'] || '_error')
  const [watchStabilitySeconds, setWatchStabilitySeconds] = useState(Number(profile?.scannerSettings['contentverse.watchStabilitySeconds'] || '30'))
  const [watchPollSeconds, setWatchPollSeconds] = useState(Number(profile?.scannerSettings['contentverse.watchPollSeconds'] || '5'))
  const [watchRetryCount, setWatchRetryCount] = useState(Number(profile?.scannerSettings['contentverse.watchRetryCount'] || '3'))
  const documentTypes = useQuery({
    queryKey: ['capture-document-types', roomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(`/api/document-types?roomId=${roomId}`, signal),
    enabled: Boolean(roomId),
  })
  const selectedType = documentTypes.data?.find(type => type.documentTypeId === documentTypeId)
  const mappableFolderFields = (selectedType?.fields || []).filter(field => field.fieldType !== 'AutoSequence' &&
    (!(mixedDocumentTypes || (aiProcessingMode === 'Automatic' && aiClassifyDocuments)) || documentTypes.data?.every(type => type.fields.some(candidate =>
      candidate.fieldKey === field.fieldKey && candidate.fieldType === field.fieldType))))
  const folders = useQuery({
    queryKey: ['repository-folder-options', roomId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(`/api/repository/folders?roomId=${roomId}`, signal),
    enabled: Boolean(roomId),
  })
  const configuration = useMemo<CaptureConfigurationRequest>(() => ({
    profileId: null, expectedRowVersion: null,
    name: mode === 'quick' ? 'Quick scan' : name.trim(), sourceKind, roomId: roomId || '',
    documentTypeId, folderId: folderId || null, workflowId: workflowId || null,
    documentNamePattern: pattern.trim(), destinationPathPattern: destinationPathPattern.trim() || null,
    defaultMetadata: profile?.defaultMetadata || {}, scannerSettings: {
      ...(profile?.scannerSettings || { dpi: '300', colorMode: 'Auto', duplex: 'true' }),
      'contentverse.autoDeskew': String(autoDeskew),
      'contentverse.autoCrop': String(autoCrop),
      'contentverse.autoContrast': String(autoContrast),
      'contentverse.despeckle': String(despeckle),
      'contentverse.removeBlankPages': String(removeBlankPages),
      'contentverse.blankPageInkThresholdPercent': String(blankPageInkThreshold),
      'contentverse.blankPageSeparators': String(blankPageSeparators),
      'contentverse.barcodeSeparators': String(barcodeSeparators),
      'contentverse.fixedPagesPerDocument': String(fixedPagesPerDocument),
      'contentverse.requireCompleteFixedBatch': String(requireCompleteFixedBatch),
      'contentverse.mixedDocumentTypes': String(mixedDocumentTypes),
      'contentverse.documentClassificationThreshold': String(classificationThreshold / 100),
      'contentverse.folderGroupingMode': folderGroupingMode,
      'contentverse.folderMetadataMappings': JSON.stringify(folderMetadataMappings),
      'contentverse.watchInputPath': watchInputPath.trim(),
      'contentverse.watchProcessedFolder': watchProcessedFolder.trim(),
      'contentverse.watchErrorFolder': watchErrorFolder.trim(),
      'contentverse.watchStabilitySeconds': String(watchStabilitySeconds),
      'contentverse.watchPollSeconds': String(watchPollSeconds),
      'contentverse.watchRetryCount': String(watchRetryCount),
      'contentverse.metadataPopulationMode': metadataPopulationMode,
      'contentverse.contentSearchMode': contentSearchMode,
      'contentverse.ai.processingMode': aiProcessingMode,
      'contentverse.ai.pageSelectionMode': aiPageSelectionMode,
      'contentverse.ai.classifyDocuments': String(aiClassifyDocuments),
      'contentverse.ai.extractMetadata': String(aiExtractMetadata),
      'contentverse.ai.createSemanticIndex': String(aiCreateSemanticIndex),
      'contentverse.ai.maximumPagesPerRequest': String(aiMaximumPages),
    },
    automaticProcessingThreshold: threshold / 100, isEnabled: true,
  }), [aiClassifyDocuments, aiCreateSemanticIndex, aiExtractMetadata, aiMaximumPages, aiPageSelectionMode,
    aiProcessingMode, autoContrast, autoCrop, autoDeskew, barcodeSeparators, blankPageInkThreshold,
    blankPageSeparators, classificationThreshold, despeckle, destinationPathPattern,
    documentTypeId, fixedPagesPerDocument, folderGroupingMode, folderId,
    folderMetadataMappings, metadataPopulationMode, contentSearchMode, mixedDocumentTypes, mode, name, pattern, profile,
    removeBlankPages, requireCompleteFixedBatch, roomId, sourceKind, threshold,
    watchErrorFolder, watchInputPath, watchPollSeconds, watchProcessedFolder,
    watchRetryCount, watchStabilitySeconds, workflowId])
  const quickConfigurationValid = Boolean(roomId && documentTypeId && pattern.trim())
  useEffect(() => {
    if (mode === 'quick') onConfigured?.(quickConfigurationValid ? configuration : undefined)
  }, [configuration, mode, onConfigured, quickConfigurationValid])
  const save = useMutation({
    mutationFn: () => {
      if (!roomId) throw new Error('Select one room before creating a capture profile.')
      return workspace.api.postJson<CaptureProfile>('/admin/capture/profiles', {
        ...configuration, profileId: profile?.profileId || null,
        expectedRowVersion: profile?.rowVersion || null, name: name.trim(), isEnabled: profile?.isEnabled ?? true,
      })
    },
    onSuccess: onSaved,
  })
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (mode === 'quick') return
    save.mutate()
  }
  return <form className="capture-profile-form" onSubmit={submit}>
    <div className="capture-profile-form__grid">
      {mode === 'profile' && <label className="field"><span>Profile name</span><input value={name} maxLength={120} required onChange={event => setName(event.target.value)} /></label>}
      {mode === 'profile' && <label className="field"><span>Input source</span><select value={sourceKind} onChange={event => setSourceKind(event.target.value as CaptureProfile['sourceKind'])}><option value="DesktopAgent">Desktop scanner or upload</option><option value="NetworkScanner">Network scanner</option><option value="WatchedFolder">Watched folder automation</option></select></label>}
      <label className="field"><span>{mixedDocumentTypes || (aiProcessingMode === 'Automatic' && aiClassifyDocuments) ? 'Fallback Document Type' : 'Document Type'}</span><select value={documentTypeId} required disabled={!roomId || documentTypes.isLoading} onChange={event => { const nextId = event.target.value; const nextType = documentTypes.data?.find(type => type.documentTypeId === nextId); setDocumentTypeId(nextId); setWorkflowId(''); setFolderMetadataMappings(current => Object.fromEntries(Object.entries(current).filter(([key]) => nextType?.fields.some(field => field.fieldKey === key)))) }}><option value="">{documentTypes.isLoading ? 'Loading...' : 'Select type'}</option>{documentTypes.data?.map(type => <option key={type.documentTypeId} value={type.documentTypeId}>{type.name}</option>)}</select>{mixedDocumentTypes && <small>Used when OCR cannot confidently distinguish a document.</small>}</label>
      <label className="field"><span>Workflow</span><select value={workflowId} disabled={!selectedType} onChange={event => setWorkflowId(event.target.value)}><option value="">No workflow</option>{selectedType?.workflows.map(workflow => <option key={workflow.workflowId} value={workflow.workflowId}>{workflow.workflowName}</option>)}</select></label>
      <fieldset className="capture-profile-policy capture-profile-form__pattern">
        <legend>Indexing and document search</legend>
        <p>OCR reads text for PDF and repository search. Automatic AI can extract index fields directly from page images.</p>
        <div>
          <label className="field"><span>Index-field population without Automatic AI</span><select value={metadataPopulationMode} onChange={event => { const value = event.target.value as typeof metadataPopulationMode; setMetadataPopulationMode(value); if (value === 'Manual' || value === 'External') setMixedDocumentTypes(false) }}><option value="Manual">Manual entry only (default)</option><option value="Assisted">OCR suggestions with confirmation</option><option value="Automatic">Automatic OCR</option><option value="External">Manifest or external metadata</option></select><small>{metadataPopulationMode === 'Manual' ? 'OCR field extraction is skipped. Fields open directly for manual entry.' : metadataPopulationMode === 'External' ? 'Manifest, sidecar, folder mapping, or integration values are authoritative.' : metadataPopulationMode === 'Assisted' ? 'Suggested values always pause for confirmation.' : 'High-confidence OCR values continue automatically.'}</small></label>
          <label className="field"><span>Document-content search</span><select value={contentSearchMode} onChange={event => setContentSearchMode(event.target.value as typeof contentSearchMode)}><option value="Disabled">Disabled — index fields only</option><option value="ViewerOnly">Viewer only — searchable PDF</option><option value="Repository">Repository full-text search</option></select><small>{contentSearchMode === 'Disabled' ? 'Recognized text is not retained or added to repository search.' : contentSearchMode === 'ViewerOnly' ? 'Users can search inside the PDF, but repository search excludes page text.' : 'Recognized page text is permission-scoped and available in Advanced Search.'}</small></label>
        </div>
      </fieldset>
      <fieldset className="capture-profile-policy capture-profile-form__pattern">
        <legend>AI assistance</legend>
        <p>AI interprets page images to classify documents and extract fields. OCR remains available for searchable PDFs and keyword search. AI is off by default.</p>
        <div>
          <label className="field"><span>AI processing</span><select value={aiProcessingMode} onChange={event => { const value = event.target.value as typeof aiProcessingMode; setAiProcessingMode(value); if (value === 'Automatic' && aiPageSelectionMode === 'SelectedPages') setAiPageSelectionMode('FirstPage') }}><option value="Manual">AI off (default)</option><option value="OnDemand">AI assist — run only when requested</option><option value="Automatic">Automatic AI during capture</option></select><small>{aiProcessingMode === 'Manual' ? 'No document pages are sent to an AI provider.' : aiProcessingMode === 'OnDemand' ? 'A user must explicitly start each AI operation.' : 'Enabled AI steps run during capture. High-confidence valid results proceed; exceptions go to review.'}</small></label>
          <label className="field"><span>AI page scope</span><select value={aiPageSelectionMode} disabled={aiProcessingMode === 'Manual'} onChange={event => setAiPageSelectionMode(event.target.value as typeof aiPageSelectionMode)}><option value="RelevantPages">First pages within limit</option><option value="FirstPage">First page only</option><option value="SelectedPages" disabled={aiProcessingMode === 'Automatic'}>User-selected pages (on demand only)</option><option value="EntireDocument">Entire document or background job</option></select><small>Entire-document requests exceeding the page limit must use a separately governed background job.</small></label>
        </div>
        <div className="capture-profile-processing__options">
          <ProcessingToggle checked={aiClassifyDocuments} onChange={setAiClassifyDocuments} disabled={aiProcessingMode === 'Manual'} title="AI document classification" description="Automatic mode selects from frozen eligible Document Types. Low confidence requires review." />
          <ProcessingToggle checked={aiExtractMetadata} onChange={setAiExtractMetadata} disabled={aiProcessingMode === 'Manual'} title="AI metadata extraction" description="Automatic mode replaces OCR field extraction. Supplied metadata and reviewer corrections retain priority." />
          <ProcessingToggle checked={aiCreateSemanticIndex} onChange={setAiCreateSemanticIndex} disabled={aiProcessingMode === 'Manual'} title="Semantic Q&A index" description="Create embeddings for permission-aware document questions and semantic search." />
        </div>
        <label className="field capture-profile-processing__threshold"><span>Maximum AI pages per request</span><input type="number" min="1" max="100" value={aiMaximumPages} disabled={aiProcessingMode === 'Manual'} onChange={event => setAiMaximumPages(Math.max(1, Math.min(100, Number(event.target.value) || 20)))} /><small>The server enforces this limit even if a client attempts to submit more pages. Default: 20.</small></label>
      </fieldset>
      {aiProcessingMode === 'Automatic' && <p className="capture-integrity">Enabled AI steps run automatically during indexing. {aiExtractMetadata && (metadataPopulationMode === 'Assisted' ? 'The selected indexing policy still requires confirmation.' : 'AI fills missing fields automatically, including when the non-AI policy is Manual.')} OCR remains separate for searchable text.</p>}
      <label className="field"><span>Automatic threshold</span><input type="number" min="50" max="100" value={threshold} disabled={(metadataPopulationMode === 'Manual' || metadataPopulationMode === 'External') && !(aiProcessingMode === 'Automatic' && aiExtractMetadata)} onChange={event => setThreshold(Number(event.target.value))} /><small>Percent confidence required for automatic creation.</small></label>
      <label className="field"><span>Base destination folder</span><select value={folderId} disabled={!roomId || folders.isLoading} onChange={event => setFolderId(event.target.value)}><option value="">Room root</option>{folders.data?.map(folder => <option key={folder.folderId} value={folder.folderId}>{folder.path}</option>)}</select><small>The dynamic path is created below this folder.</small></label>
      <label className="field capture-profile-form__pattern"><span>Document name pattern</span><input value={pattern} required maxLength={255} onChange={event => setPattern(event.target.value)} /><small>Available: {'{date}'}, {'{sessionId}'}, {'{pageCount}'}, {'{candidate}'}, {'{sourceFolderName}'}</small></label>
      <label className="field capture-profile-form__pattern"><span>Destination folder pattern <small>Optional</small></span><input value={destinationPathPattern} maxLength={1000} placeholder="Finance/Asd/{personName}/Reports" onChange={event => setDestinationPathPattern(event.target.value)} /><small>Use index field keys: {selectedType?.fields.length ? selectedType.fields.map(field => `{${field.fieldKey}}`).join(', ') : 'select a Document Type'}. Missing routing values require review.</small></label>
      <details className="capture-advanced-settings" open={mode === 'profile' ? true : undefined}>
        <summary><span><strong>Advanced automation</strong><small>Page cleanup, separators, classification, and document boundaries</small></span><ChevronRight size={16} /></summary>
      <fieldset className="capture-profile-processing">
        <legend>Automatic page processing</legend>
        <p>These operations use working copies. Encrypted acquisition originals are never modified.</p>
        <div className="capture-profile-processing__options">
          <ProcessingToggle checked={autoDeskew} onChange={setAutoDeskew} title="Deskew pages" description="Straighten slightly rotated scans." />
          <ProcessingToggle checked={removeBlankPages} onChange={value => { setRemoveBlankPages(value); if (!value) setBlankPageSeparators(false) }} title="Remove blank pages" description="Exclude reliably blank feeder pages." />
          <ProcessingToggle checked={despeckle} onChange={setDespeckle} title="Remove speckles" description="Clean isolated scanner noise." />
          <ProcessingToggle checked={autoContrast} onChange={setAutoContrast} title="Improve contrast" description="Strengthen faded text and backgrounds." />
          <ProcessingToggle checked={autoCrop} onChange={setAutoCrop} title="Crop page edges" description="Trim uniform scanner borders." />
          <ProcessingToggle checked={blankPageSeparators} onChange={value => { setBlankPageSeparators(value); if (value) { setRemoveBlankPages(true); setBarcodeSeparators(false); setFixedPagesPerDocument(0) } }} title="Blank-page separators" description="Start a new document after each reliably blank sheet and exclude that sheet." />
          <ProcessingToggle checked={barcodeSeparators} onChange={value => { setBarcodeSeparators(value); if (value) { setBlankPageSeparators(false); setFixedPagesPerDocument(0) } }} title="Barcode separators" description="Split on QR, Code 128, Data Matrix, or PDF417 containing CV-SEPARATOR." />
          <ProcessingToggle checked={mixedDocumentTypes} onChange={setMixedDocumentTypes} title="Mixed Document Types" description={metadataPopulationMode === 'Manual' || metadataPopulationMode === 'External' ? 'Unavailable when Document Type selection is manual or metadata-driven.' : 'Classify every separated document against all active types available in this room.'} disabled={metadataPopulationMode === 'Manual' || metadataPopulationMode === 'External'} />
        </div>
        <label className="field capture-profile-processing__threshold"><span>Blank-page maximum ink</span><input type="number" min="0.05" max="5" step="0.05" value={blankPageInkThreshold} disabled={!removeBlankPages && !blankPageSeparators} onChange={event => setBlankPageInkThreshold(Number(event.target.value))} /><small>Pages at or below this ink percentage are treated as blank. 0.50% is conservative.</small></label>
        <label className="field capture-profile-processing__threshold"><span>Document Type confidence</span><input type="number" min="50" max="100" step="1" value={classificationThreshold} disabled={!mixedDocumentTypes && !(aiProcessingMode === 'Automatic' && aiClassifyDocuments)} onChange={event => setClassificationThreshold(Number(event.target.value))} /><small>Lower-confidence classifications stop in review instead of creating a document under the wrong type.</small></label>
        <label className="field capture-profile-processing__threshold"><span>Fixed pages per document <small>Optional</small></span><input type="number" min="0" max="1000" step="1" value={fixedPagesPerDocument} onChange={event => { const value = Math.max(0, Math.min(1000, Number(event.target.value) || 0)); setFixedPagesPerDocument(value); if (value > 0) { setBarcodeSeparators(false); setBlankPageSeparators(false) } }} /><small>Set 0 for automatic or separator-based boundaries. Example: 3 creates one document for every three included pages.</small></label>
        <ProcessingToggle checked={requireCompleteFixedBatch} onChange={setRequireCompleteFixedBatch} title="Review incomplete final group" description="Stop for confirmation when the last document contains fewer pages than the fixed count." />
      </fieldset>
      {(mode === 'profile' || inputMode === 'folder') && <fieldset className="capture-profile-processing">
        <legend>Folder import rules</legend>
        <p>Control how a selected folder becomes documents and optionally map path segments into governed index fields.</p>
        <label className="field capture-profile-processing__threshold"><span>Grouping</span><select value={folderGroupingMode} onChange={event => setFolderGroupingMode(event.target.value as FolderGroupingMode)}><option value="FirstLevelFolder">One document per first-level folder</option><option value="LeafFolder">One document per leaf folder</option><option value="File">One document per file</option></select><small>Files inside each selected group are ordered naturally by filename.</small></label>
        {mappableFolderFields.length > 0 && <div className="capture-folder-mappings"><strong>Folder path → index fields</strong><small>Segment 1 is the selected root folder, segment 2 is the next folder, and so on. Leave blank for OCR/AI extraction.</small>{mappableFolderFields.map(field => <label className="field" key={field.fieldKey}><span>{field.label}</span><input type="number" min="1" max="32" placeholder="Segment" value={folderMetadataMappings[field.fieldKey] || ''} onChange={event => { const value = Number(event.target.value); setFolderMetadataMappings(current => { const next = { ...current }; if (value >= 1 && value <= 32) next[field.fieldKey] = value; else delete next[field.fieldKey]; return next }) }} /></label>)}</div>}
        {mixedDocumentTypes && <small>Only index fields shared by every eligible Document Type can receive folder-path values.</small>}
      </fieldset>}
      </details>
      {mode === 'profile' && sourceKind === 'WatchedFolder' && <fieldset className="capture-profile-processing">
        <legend>Continuous watched folder</legend>
        <p>The enrolled Capture Agent monitors this local or UNC network path. Stable batches enter the normal governed capture pipeline automatically.</p>
        <label className="field capture-profile-form__pattern"><span>Input path</span><input required value={watchInputPath} placeholder="C:\\Scans\\Incoming or \\\\server\\scans\\incoming" onChange={event => setWatchInputPath(event.target.value)} /><small>Use an absolute path accessible by the Windows account running the Capture Agent.</small></label>
        <div className="capture-profile-form__grid"><label className="field"><span>Processed folder</span><input value={watchProcessedFolder} required maxLength={128} onChange={event => setWatchProcessedFolder(event.target.value)} /></label><label className="field"><span>Error folder</span><input value={watchErrorFolder} required maxLength={128} onChange={event => setWatchErrorFolder(event.target.value)} /></label><label className="field"><span>File stability</span><input type="number" min="5" max="3600" value={watchStabilitySeconds} onChange={event => setWatchStabilitySeconds(Number(event.target.value))} /><small>Seconds a batch must remain unchanged before intake.</small></label><label className="field"><span>Polling interval</span><input type="number" min="1" max="300" value={watchPollSeconds} onChange={event => setWatchPollSeconds(Number(event.target.value))} /><small>Seconds between folder checks.</small></label><label className="field"><span>Automatic retries</span><input type="number" min="0" max="10" value={watchRetryCount} onChange={event => setWatchRetryCount(Number(event.target.value))} /><small>Failed batches move to the error folder after these retries.</small></label></div>
      </fieldset>}
    </div>
    {documentTypes.error && <p className="form-error">{documentTypes.error.message}</p>}
    {!documentTypes.isLoading && documentTypes.data?.length === 0 && <p className="form-error">Activate a Document Type for this room first.</p>}
    {mode === 'profile' && save.error && <p className="form-error">{save.error.message}</p>}
    {mode === 'profile' && <button className="button button--primary" type="submit" disabled={!roomId || !name.trim() || !documentTypeId || !pattern.trim() || (sourceKind === 'WatchedFolder' && !watchInputPath.trim()) || save.isPending}>{save.isPending ? 'Saving...' : profile ? 'Update profile' : 'Create profile'}</button>}
  </form>
}

function ProcessingToggle({ checked, onChange, title, description, disabled = false }: {
  checked: boolean
  onChange: (checked: boolean) => void
  title: string
  description: string
  disabled?: boolean
}) {
  return <label className="capture-profile-processing__toggle"><input type="checkbox" checked={checked} disabled={disabled} onChange={event => onChange(event.target.checked)} /><span><strong>{title}</strong><small>{description}</small></span></label>
}

function settingBoolean(profile: CaptureProfile | undefined, key: string, fallback: boolean) {
  const value = profile?.scannerSettings[key]
  return value == null ? fallback : value.toLowerCase() === 'true'
}

function profileFolderGroupingMode(profile?: CaptureProfile): FolderGroupingMode {
  return folderGroupingModeFromSettings(profile?.scannerSettings)
}

function folderGroupingModeFromSettings(settings?: Record<string, string>): FolderGroupingMode {
  const value = settings?.['contentverse.folderGroupingMode']
  return value === 'LeafFolder' || value === 'File' ? value : 'FirstLevelFolder'
}

const scannerSelectionStorageKey = 'contentverse.capture.scannerSelection'

function loadScannerSelection(): ScannerSelection | undefined {
  try {
    const value = JSON.parse(localStorage.getItem(scannerSelectionStorageKey) || 'null') as Partial<ScannerSelection> | null
    if (!value || typeof value.deviceId !== 'string' || typeof value.displayName !== 'string' ||
        typeof value.dpi !== 'number' || typeof value.colorMode !== 'string') return undefined
    return { deviceId: value.deviceId, displayName: value.displayName, dpi: value.dpi,
      colorMode: value.colorMode, useFeeder: Boolean(value.useFeeder), duplex: Boolean(value.duplex) }
  } catch { return undefined }
}

function saveScannerSelection(selection: ScannerSelection) {
  try { localStorage.setItem(scannerSelectionStorageKey, JSON.stringify(selection)) } catch { /* Browser storage is optional. */ }
}

function scannerSelectionForDevice(device: LocalScannerDevice, previous?: ScannerSelection): ScannerSelection {
  const preferredDpi = previous?.dpi || 300
  const dpi = device.resolutions.includes(preferredDpi) ? preferredDpi
    : device.resolutions.includes(300) ? 300 : device.resolutions[0] || 300
  const preferredColor = previous?.colorMode || 'Color'
  const colorMode = device.colorModes.includes(preferredColor) ? preferredColor : device.colorModes[0] || 'Color'
  const useFeeder = device.hasFeeder && (previous?.useFeeder ?? true)
  return { deviceId: device.deviceId, displayName: device.displayName, dpi, colorMode, useFeeder,
    duplex: useFeeder && device.supportsDuplex && Boolean(previous?.duplex) }
}

function scannerColorModeLabel(value: string) {
  return value === 'BlackAndWhite' ? 'Black and white' : value
}

function delay(milliseconds: number) {
  return new Promise(resolve => window.setTimeout(resolve, milliseconds))
}

function settingFolderMappings(profile?: CaptureProfile): Record<string, number> {
  const value = profile?.scannerSettings['contentverse.folderMetadataMappings']
  if (!value) return {}
  try {
    const parsed = JSON.parse(value) as Record<string, unknown>
    return Object.fromEntries(Object.entries(parsed).filter((entry): entry is [string, number] =>
      Number.isInteger(entry[1]) && Number(entry[1]) >= 1 && Number(entry[1]) <= 32))
  } catch { return {} }
}

function ReviewMetadataInput({ field, value, onChange }: {
  field: Omit<DocumentMetadataFieldDefinition, 'isRetired'>
  value: unknown
  onChange: (value: unknown) => void
}) {
  const label = <span><span className="metadata-label-name">{field.label}{field.isRequired && <b aria-label="Required">*</b>}</span><small>{field.isRequired ? 'Required' : 'Optional'}</small></span>
  if (field.fieldType === 'AutoSequence')
    return <label className="field capture-review-field">{label}<input value="Generated automatically" disabled /></label>
  if (field.fieldType === 'Checkbox')
    return <label className="capture-review-checkbox"><input type="checkbox" checked={Boolean(value)} onChange={event => onChange(event.target.checked)} /><span><strong>{field.label}</strong>{field.helpText && <small>{field.helpText}</small>}</span></label>
  if (field.fieldType === 'Select')
    return <label className="field capture-review-field">{label}<select value={String(value ?? '')} onChange={event => onChange(event.target.value)}><option value="">Select</option>{field.options.map(option => <option key={option}>{option}</option>)}</select>{field.helpText && <small>{field.helpText}</small>}</label>
  if (field.fieldType === 'MultiSelect') {
    const selected = Array.isArray(value) ? value.map(String) : []
    return <label className="field capture-review-field">{label}<select multiple value={selected} onChange={event => onChange(Array.from(event.target.selectedOptions, option => option.value))}>{field.options.map(option => <option key={option}>{option}</option>)}</select>{field.helpText && <small>{field.helpText}</small>}</label>
  }
  if (field.fieldType === 'MultilineText')
    return <label className="field capture-review-field capture-review-field--wide">{label}<textarea rows={3} value={String(value ?? '')} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
  const type = field.isSensitive ? 'password'
    : field.fieldType === 'Number' || field.fieldType === 'Currency' ? 'number'
      : field.fieldType === 'Date' ? 'date'
        : field.fieldType === 'DateTime' ? 'datetime-local'
          : field.fieldType === 'Email' ? 'email' : 'text'
  return <label className="field capture-review-field">{label}<input type={type} step={field.fieldType === 'Number' || field.fieldType === 'Currency' ? 'any' : undefined} value={String(value ?? '')} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
}

function parseMetadataValue(value: string | null) {
  if (value == null || value === '') return undefined
  try { return JSON.parse(value) as unknown } catch { return value }
}

function initialMetadataValue(field: Omit<DocumentMetadataFieldDefinition, 'isRetired'>) {
  if (field.defaultValue == null) return field.fieldType === 'Checkbox' ? false : undefined
  if (field.fieldType === 'Checkbox') return field.defaultValue.toLowerCase() === 'true'
  if (field.fieldType === 'MultiSelect') return field.defaultValue.split(',').map(value => value.trim()).filter(Boolean)
  return field.defaultValue
}

function metadataValueJson(field: Omit<DocumentMetadataFieldDefinition, 'isRetired'>, value: unknown): string | null {
  if (isEmptyMetadataValue(value)) return null
  if (field.fieldType === 'Number' || field.fieldType === 'Currency') return String(value)
  return JSON.stringify(value)
}

function isEmptyMetadataValue(value: unknown) {
  return value == null || (typeof value === 'string' && !value.trim()) || (Array.isArray(value) && value.length === 0)
}

function Metric({ label, value, icon: Icon, tone, onClick }: { label: string; value: number; icon: typeof FileImage; tone?: string; onClick?: () => void }) {
  const content = <><i><Icon size={18} /></i><small>{label}</small><strong>{value.toLocaleString()}</strong></>
  return onClick
    ? <button type="button" className={`${tone ? `is-${tone} ` : ''}is-link`} onClick={onClick} title={`Open ${label.toLowerCase()} processing jobs`}>{content}</button>
    : <span className={tone ? `is-${tone}` : ''}>{content}</span>
}

function Status({ status }: { status: CaptureSession['status'] }) {
  const availability = useContext(ProcessingAvailabilityContext)
  if (isIndexing(status) && availability !== 'Available') return <i className="status status--warning">{availability === 'Offline' ? 'Paused — service offline' : 'Availability unconfirmed'}</i>
  const tone = status === 'Completed' ? 'success' : status === 'NeedsReview' || status === 'Duplicate' ? 'warning' : status === 'Failed' || status === 'Expired' ? 'danger' : 'info'
  return <i className={`status status--${tone}`}>{status.replace(/([a-z])([A-Z])/g, '$1 $2')}</i>
}

function SessionMessage({ session, progress }: { session: CaptureSession; progress?: CaptureProcessingProgress }) {
  const availability = useContext(ProcessingAvailabilityContext)
  if (isIndexing(session.status) && availability !== 'Available') return <ProcessingAvailabilityNotice />
  if (session.status === 'Queued') return <div className="capture-session-message is-info"><Archive size={17} /><span><strong>Waiting to start indexing</strong><small>Your documents are queued. Processing will start when a worker is available.</small></span></div>
  if (session.status === 'Open' && session.scannerSettings['contentverse.inboxHeld']?.toLowerCase() === 'true') return <div className="capture-session-message is-info"><Archive size={17} /><span><strong>Securely staged</strong><small>This encrypted acquisition is waiting in the Staged tab for an authorized user to start indexing.</small></span></div>
  if (session.status === 'Open' && CaptureSessionUsesWorkstation(session)) return <div className="capture-session-message is-info"><ScanLine size={17} /><span><strong>Workstation review active</strong><small>Scanned pages remain open for review until you finish and process the batch.</small></span></div>
  if (session.status === 'Completed') return <div className="capture-session-message is-success"><CheckCircle2 size={17} /><span><strong>Documents created</strong><small>The governed capture workflow completed successfully.</small></span></div>
  if (session.status === 'NeedsReview') return <div className="capture-session-message is-warning"><AlertTriangle size={17} /><span><strong>Review required</strong><small>{session.failureMessage || 'Confidence or extracted index values require confirmation.'}</small></span></div>
  if (session.status === 'Duplicate') return <div className="capture-session-message is-warning"><ShieldCheck size={17} /><span><strong>Duplicate skipped</strong><small>The same folder source was already accepted by this Capture Profile, so no duplicate document was created.</small></span></div>
  if (session.status === 'Failed' || session.status === 'Expired') return <div className="capture-session-message is-danger"><XCircle size={17} /><span><strong>{session.failureCode || session.status}</strong><small>{session.failureMessage || 'The session could not be completed.'}</small></span></div>
  const isReviewResume = progress?.stage === 'Restoring source files' || progress?.stage === 'Resuming review' || progress?.stage === 'Validating reviewed fields'
  return <div className="capture-session-message is-info"><LoaderCircle className="spin" size={17} /><span><strong>{isReviewResume ? 'Applying approved review' : 'Automation running'}</strong><small>{isReviewResume ? 'Reusing completed OCR and separation results; only reviewed values and document rules are being validated.' : 'OCR, separation, index extraction, and validation are in progress.'}</small></span></div>
}

function CapturePageThumbnail({ sessionId, page }: { sessionId: string; page: WorkstationPage }) {
  const workspace = useWorkspace()
  const thumbnail = useQuery({
    queryKey: ['capture-page-thumbnail', 'content-shaped-v2', sessionId, page.pageId],
    queryFn: ({ signal }) => workspace.api.download(`/api/capture/sessions/${sessionId}/pages/${page.pageId}/thumbnail`, signal),
    staleTime: Infinity,
  })
  const url = useBlobUrl(thumbnail.data)
  if (thumbnail.isLoading) return <span className="capture-workstation__thumb-placeholder"><LoaderCircle className="spin" size={17} /></span>
  if (!url) return <span className="capture-workstation__thumb-placeholder"><FileImage size={17} /></span>
  return <span className="capture-workstation__thumb"><img src={url} alt="" style={{ transform: `rotate(${page.rotationDegrees}deg)` }} /></span>
}

function useBlobUrl(blob?: Blob) {
  const [url, setUrl] = useState('')
  useEffect(() => {
    if (!blob) { setUrl(''); return }
    const next = URL.createObjectURL(blob)
    setUrl(next)
    return () => URL.revokeObjectURL(next)
  }, [blob])
  return url
}

function CaptureSessionUsesWorkstation(session: CaptureSession) {
  return session.scannerSettings['contentverse.interactiveReview']?.toLowerCase() === 'true'
}

function normalizeDocumentGroups(pages: WorkstationPage[]) {
  const groupMap = new Map<number, number>()
  let nextGroup = 1
  return pages.map(page => {
    if (page.excluded) return page
    const sourceGroup = page.documentGroup || 1
    if (!groupMap.has(sourceGroup)) groupMap.set(sourceGroup, nextGroup++)
    return { ...page, documentGroup: groupMap.get(sourceGroup)! }
  })
}

function workstationDocumentCount(pages: WorkstationPage[]) {
  const included = pages.filter(page => !page.excluded)
  if (!included.length) return 0
  return new Set(included.map(page => page.documentGroup || 1)).size
}

function isDocumentStart(pages: WorkstationPage[], index: number) {
  const page = pages[index]
  if (!page?.documentGroup || page.excluded) return false
  const previous = pages.slice(0, index).reverse().find(item => !item.excluded)
  return !previous || previous.documentGroup !== page.documentGroup
}

function canMoveWorkstationPage(pages: WorkstationPage[], pageId: string, direction: -1 | 1) {
  const from = pages.findIndex(page => page.pageId === pageId)
  const to = from + direction
  if (from < 0 || to < 0 || to >= pages.length) return false
  if (!pages.some(page => page.documentGroup)) return true
  return pages[from].documentGroup === pages[to].documentGroup
}

function invalidCaptureFile(files: File[]) {
  return files.find(file =>
    !isCapturePage(file.name) ||
    file.size > 64 * 1024 * 1024)
}

function groupFolderFiles(files: File[], groupingMode: FolderGroupingMode): FolderImportGroup[] {
  const groups = new Map<string, FolderImportGroup>()
  for (const file of files.filter(item => isCapturePage(item.name))) {
    const relativePath = (file.webkitRelativePath || file.name).replace(/\\/g, '/')
    const segments = relativePath.split('/').filter(Boolean)
    const rootName = segments.length > 1 ? segments[0] : 'Selected folder'
    const directorySegments = segments.slice(0, -1)
    const isRootFile = directorySegments.length <= 1
    const fileNameWithoutExtension = file.name.replace(/\.[^.]+$/, '')
    const groupName = groupingMode === 'File' ? fileNameWithoutExtension
      : groupingMode === 'LeafFolder' ? (directorySegments.at(-1) || rootName)
        : isRootFile ? rootName : segments[1]
    const groupPath = groupingMode === 'File' || groupingMode === 'LeafFolder'
      ? (directorySegments.join('/') || rootName)
      : isRootFile ? rootName : `${rootName}/${groupName}`
    const key = groupingMode === 'File' ? relativePath
      : groupingMode === 'LeafFolder' ? groupPath
        : isRootFile ? `${rootName}/.` : groupPath
    const existing = groups.get(key)
    if (existing) existing.files.push(file)
    else groups.set(key, { key, name: groupName, relativePath: groupPath, files: [file], sidecarFiles: [] })
  }
  const sidecars = files.filter(item => isSidecar(item.name))
  for (const sidecar of sidecars) {
    const sidecarPath = (sidecar.webkitRelativePath || sidecar.name).replace(/\\/g, '/')
    const sidecarDirectory = sidecarPath.split('/').slice(0, -1).join('/')
    const sidecarStem = fileStem(sidecar.name)
    const matches = Array.from(groups.values()).filter(group => {
      if (groupingMode === 'File') {
        const page = group.files[0]
        const pagePath = (page.webkitRelativePath || page.name).replace(/\\/g, '/')
        return pagePath.split('/').slice(0, -1).join('/') === sidecarDirectory &&
          fileStem(page.name).toLocaleLowerCase() === sidecarStem.toLocaleLowerCase()
      }
      return (sidecarStem.toLocaleLowerCase() === 'metadata' || sidecarStem.toLocaleLowerCase() === 'index') &&
        group.relativePath === sidecarDirectory
    })
    if (matches.length !== 1)
      throw new Error(`${sidecar.name} could not be matched to exactly one document. Use metadata.json, metadata.xml, or metadata.csv inside a document folder; in file grouping, use the same base name as the page file.`)
    matches[0].sidecarFiles.push(sidecar)
  }
  return Array.from(groups.values())
    .map(group => ({
      ...group,
      files: group.files.sort((left, right) =>
        (left.webkitRelativePath || left.name).localeCompare(
          right.webkitRelativePath || right.name, undefined, { numeric: true })),
      sidecarFiles: group.sidecarFiles.sort((left, right) => left.name.localeCompare(right.name)),
    }))
    .sort((left, right) => left.relativePath.localeCompare(right.relativePath, undefined, { numeric: true }))
}

function isCapturePage(fileName: string) {
  return supportedExtensions.some(extension => fileName.toLowerCase().endsWith(extension))
}

function isSidecar(fileName: string) {
  return supportedSidecarExtensions.some(extension => fileName.toLowerCase().endsWith(extension))
}

function fileStem(fileName: string) {
  return fileName.replace(/\.[^.]+$/, '')
}

async function readSourceMetadata(files: File[]) {
  const merged: Record<string, string | null> = {}
  for (const file of files) {
    if (file.size > 1024 * 1024) throw new Error(`${file.name} exceeds the 1 MB metadata sidecar limit.`)
    const values = parseSidecar(file.name, await file.text())
    for (const [key, value] of Object.entries(values)) {
      if (Object.keys(merged).some(existing => existing.toLocaleLowerCase() === key.toLocaleLowerCase()))
        throw new Error(`Metadata field '${key}' is supplied by more than one sidecar.`)
      merged[key] = value === null ? null : JSON.stringify(value)
    }
  }
  return merged
}

function parseSidecar(fileName: string, content: string): Record<string, unknown> {
  const extension = fileName.toLowerCase().slice(fileName.lastIndexOf('.'))
  let values: Record<string, unknown>
  if (extension === '.json') {
    const parsed: unknown = JSON.parse(content)
    if (!parsed || Array.isArray(parsed) || typeof parsed !== 'object') throw new Error(`${fileName} must contain one JSON object.`)
    values = parsed as Record<string, unknown>
    for (const [key, value] of Object.entries(values))
      if (value !== null && typeof value === 'object' && (!Array.isArray(value) || value.some(item => item !== null && typeof item === 'object')))
        throw new Error(`Metadata field '${key}' contains a nested value.`)
  } else if (extension === '.xml') {
    const document = new DOMParser().parseFromString(content, 'application/xml')
    if (document.querySelector('parsererror') || !document.documentElement) throw new Error(`${fileName} is malformed XML.`)
    values = {}
    for (const child of Array.from(document.documentElement.children)) {
      if (child.children.length || child.attributes.length) throw new Error(`Metadata field '${child.localName}' must contain plain text only.`)
      if (hasKey(values, child.localName)) throw new Error(`Metadata field '${child.localName}' is duplicated.`)
      values[child.localName] = child.textContent?.trim() || ''
    }
  } else if (extension === '.csv') {
    const rows = parseCsv(content).filter(row => row.some(value => value.length))
    if (rows.length !== 2 || rows[0].length !== rows[1].length)
      throw new Error(`${fileName} must contain one header row and one data row.`)
    values = {}
    rows[0].forEach((header, index) => {
      const key = header.trim()
      if (hasKey(values, key)) throw new Error(`Metadata field '${key}' is duplicated.`)
      values[key] = rows[1][index].trim()
    })
  } else throw new Error(`${fileName} is not a supported metadata sidecar.`)
  if (!Object.keys(values).length || Object.keys(values).length > 100) throw new Error(`${fileName} must contain between 1 and 100 metadata fields.`)
  return values
}

function hasKey(values: Record<string, unknown>, key: string) {
  return Object.keys(values).some(existing => existing.toLocaleLowerCase() === key.toLocaleLowerCase())
}

function parseCsv(content: string) {
  const rows: string[][] = []
  let row: string[] = []
  let value = ''
  let quoted = false
  for (let index = 0; index < content.length; index += 1) {
    const character = content[index]
    if (quoted) {
      if (character === '"' && content[index + 1] === '"') { value += '"'; index += 1 }
      else if (character === '"') quoted = false
      else value += character
    } else if (character === '"' && !value) quoted = true
    else if (character === ',') { row.push(value); value = '' }
    else if (character === '\r' || character === '\n') {
      if (character === '\r' && content[index + 1] === '\n') index += 1
      row.push(value); value = ''; rows.push(row); row = []
    } else value += character
  }
  if (quoted) throw new Error('CSV metadata contains an unterminated quoted value.')
  if (value || row.length) { row.push(value); rows.push(row) }
  return rows
}

function folderGroupingDescription(mode: FolderGroupingMode) {
  if (mode === 'File') return 'each file becomes one document named from the filename'
  if (mode === 'LeafFolder') return 'each leaf folder becomes one document'
  return 'each first-level folder becomes one document'
}

function captureSourceLabel(mode: CaptureInputMode) {
  if (mode === 'scanner') return 'Connected scanner'
  if (mode === 'folder') return 'Folder import'
  if (mode === 'manifest') return 'Batch manifest'
  return 'Local files'
}

function mediaType(file: File) {
  const lower = file.name.toLowerCase()
  if (lower.endsWith('.pdf')) return 'application/pdf'
  if (lower.endsWith('.png')) return 'image/png'
  if (lower.endsWith('.tif') || lower.endsWith('.tiff')) return 'image/tiff'
  return 'image/jpeg'
}

function fileSelectionIdentity(files: File[]) {
  return JSON.stringify(files.map(file => [file.name, file.size, file.lastModified, file.type]))
}

function encodeFileNameHeader(fileName: string) {
  const bytes = new TextEncoder().encode(fileName)
  let binary = ''
  for (const value of bytes) binary += String.fromCharCode(value)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '')
}

function progressLabel(progress: IntakeProgress) {
  const group = progress.groupName
    ? ` · ${progress.groupName}${progress.groupTotal ? ` (${Math.min((progress.groupsCompleted || 0) + 1, progress.groupTotal)} of ${progress.groupTotal})` : ''}`
    : ''
  if (progress.phase === 'creating') return `Creating secure session${group}`
  if (progress.phase === 'queuing') return `Starting automation${group}`
  return `Uploading page ${Math.min(progress.completed + 1, progress.total)} of ${progress.total}`
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`
  return `${(value / 1024 / 1024 / 1024).toFixed(1)} GB`
}


function formatDate(value: string) { return new Date(value).toLocaleString() }
function shortId(value: string) { return value.slice(0, 8).toUpperCase() }
function ordinalSummary(values: number[]) { return values.length > 5 ? `${values.slice(0, 4).join(', ')}, ... ${values.at(-1)}` : values.join(', ') }
function displayMetadata(value: string | null) { if (value == null || value === '') return 'Not detected'; try { return String(JSON.parse(value)) } catch { return value } }
function formatAiResult(value: string) { try { return JSON.stringify(JSON.parse(value), null, 2) } catch { return value } }
function formatAiConfidence(value: number) { return Number.isFinite(value) ? `${Math.round(value * 100)}%` : 'Not provided' }
function displayAiValue(value: unknown) {
  if (value == null) return ''
  if (typeof value === 'string') return value
  return JSON.stringify(value)
}
function parseCaptureAiSuggestion(job?: CaptureAiJobResult):
  | { kind: 'classification', value: CaptureAiClassificationSuggestion }
  | { kind: 'metadata', value: CaptureAiMetadataSuggestion }
  | undefined {
  if (!job?.resultJson) return undefined
  try {
    const value = JSON.parse(job.resultJson) as Record<string, unknown>
    if (job.capability === 'ClassifyDocument' && typeof value.confidence === 'number')
      return { kind: 'classification', value: value as unknown as CaptureAiClassificationSuggestion }
    if (job.capability === 'ExtractMetadata' && typeof value.confidence === 'number' && value.values && typeof value.values === 'object' && !Array.isArray(value.values))
      return { kind: 'metadata', value: value as unknown as CaptureAiMetadataSuggestion }
  } catch { /* The API will keep malformed output non-applicable. */ }
  return undefined
}
