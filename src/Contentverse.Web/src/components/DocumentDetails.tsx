import {
  Download,
  Eye,
  ExternalLink,
  FileText,
  History,
  LoaderCircle,
  Play,
  RefreshCw,
  Workflow,
  X,
} from 'lucide-react'
import { useCallback, useEffect, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import type {
  DocumentCapabilityDecision,
  DocumentContentItemPage,
  DocumentListItem,
  DocumentManifest,
  DocumentVersionHistoryItem,
  DocumentVersionHistoryPage,
  UnifiedDocumentWorkflowWork,
  WorkflowInstance,
  WorkflowInstanceDetails,
  WorkflowStartEligibility,
} from '../types'
import { PreviewMetadataEditor } from './PreviewMetadataEditor'
import { useWorkspace } from '../workspace/workspace-context'

type DetailTab = 'overview' | 'workflow' | 'versions' | 'files'
const detailTabs: DetailTab[] = ['overview', 'workflow', 'versions', 'files']

interface DocumentDetailsProps {
  item: DocumentListItem
  manifest?: DocumentManifest
  loading: boolean
  capabilities?: DocumentCapabilityDecision
  capabilitiesLoading: boolean
  onClose: () => void
  onRestored?: () => void
}

export function DocumentDetails({
  item,
  manifest: suppliedManifest,
  loading,
  capabilities,
  capabilitiesLoading,
  onClose,
  onRestored,
}: DocumentDetailsProps) {
  const [savedManifest, setSavedManifest] = useState<DocumentManifest>()
  const manifest = savedManifest?.document.documentId === item.documentId ? savedManifest : suppliedManifest
  useEffect(() => { setSavedManifest(undefined) }, [suppliedManifest, item.documentId])
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [tab, setTab] = useState<DetailTab>('overview')
  const [actionError, setActionError] = useState('')
  const [workflow, setWorkflow] = useState<WorkflowInstanceDetails | null>()
  const [workflowLoading, setWorkflowLoading] = useState(false)
  const [workflowError, setWorkflowError] = useState('')
  const [workflowStart, setWorkflowStart] = useState<WorkflowStartEligibility | null>()
  const [workflowWork, setWorkflowWork] = useState<UnifiedDocumentWorkflowWork>()
  const [workflowWorkError, setWorkflowWorkError] = useState('')
  const [startingWorkflow, setStartingWorkflow] = useState(false)
  const [contentPage, setContentPage] = useState<DocumentContentItemPage>()
  const [filesLoading, setFilesLoading] = useState(false)
  const [filesError, setFilesError] = useState('')
  const [history, setHistory] = useState<DocumentVersionHistoryPage>()
  const [historyLoading, setHistoryLoading] = useState(false)
  const [historyError, setHistoryError] = useState('')
  const previewAllowed = capabilities?.actions.preview.allowed === true
  const previewReason = capabilityReason(capabilities?.actions.preview.reasonCode)
  const downloadAllowed = capabilities?.actions.download.allowed === true

  const loadFiles = useCallback(async () => {
    setFilesLoading(true)
    setFilesError('')
    try {
      const page = await workspace.api.get<DocumentContentItemPage>(
        `/api/documents/${item.documentId}/content-items?take=100`,
      )
      setContentPage(page)
    } catch (error) {
      setFilesError(error instanceof Error ? error.message : 'Document files could not be loaded.')
    } finally {
      setFilesLoading(false)
    }
  }, [item.documentId, workspace.api])

  const loadHistory = useCallback(async () => {
    setHistoryLoading(true)
    setHistoryError('')
    try {
      setHistory(await workspace.api.get<DocumentVersionHistoryPage>(
        `/api/documents/${item.documentId}/versions?skip=0&take=100`,
      ))
    } catch (error) {
      setHistoryError(error instanceof Error ? error.message : 'Document version history could not be loaded.')
    } finally {
      setHistoryLoading(false)
    }
  }, [item.documentId, workspace.api])

  useEffect(() => {
    setTab('overview')
    setWorkflow(undefined)
    setWorkflowStart(undefined)
    setWorkflowWork(undefined)
    setWorkflowError('')
    setWorkflowWorkError('')
    setContentPage(undefined)
    setHistory(undefined)
    setFilesError('')
    setHistoryError('')
    void loadFiles()
  }, [item.documentId, loadFiles])

  useEffect(() => {
    if (tab !== 'workflow' || (workflow !== undefined && workflowStart !== undefined) || workflowLoading) return
    setWorkflowLoading(true)
    setWorkflowError('')
    void Promise.all([
      workspace.api.get<WorkflowInstanceDetails | undefined>(`/api/documents/${item.documentId}/workflow`),
      workspace.api.get<WorkflowStartEligibility | undefined>(`/api/documents/${item.documentId}/workflow-start`),
    ])
      .then(([instance, eligibility]) => { setWorkflow(instance || null); setWorkflowStart(eligibility || null) })
      .catch(error => setWorkflowError(error instanceof Error ? error.message : 'Workflow status could not be loaded.'))
      .finally(() => setWorkflowLoading(false))
    void workspace.api.get<UnifiedDocumentWorkflowWork | undefined>(`/api/documents/${item.documentId}/workflow-work`)
      .then(setWorkflowWork)
      .catch(error => setWorkflowWorkError(error instanceof Error ? error.message : 'Workflow participants and evidence could not be loaded.'))
  }, [item.documentId, tab, workflow, workflowLoading, workflowStart, workspace.api])

  useEffect(() => {
    if (tab === 'versions' && !history && !historyLoading) void loadHistory()
  }, [history, historyLoading, loadHistory, tab])

  const startManualWorkflow = async () => {
    if (startingWorkflow) return
    setStartingWorkflow(true)
    setWorkflowError('')
    try {
      const instance = await workspace.api.postJson<WorkflowInstance>(`/api/documents/${item.documentId}/workflow-start`, {})
      setWorkflowStart(current => current ? {
        ...current,
        hasStarted: true,
        workflowInstanceId: instance.workflowInstanceId,
        canStartManually: false,
      } : current)
      const [details, work] = await Promise.all([
        workspace.api.get<WorkflowInstanceDetails>(`/api/documents/${item.documentId}/workflow`),
        workspace.api.get<UnifiedDocumentWorkflowWork | undefined>(`/api/documents/${item.documentId}/workflow-work`),
      ])
      setWorkflow(details)
      setWorkflowWork(work || undefined)
    } catch (error) {
      setWorkflowError(error instanceof Error ? error.message : 'The workflow could not be started.')
    } finally {
      setStartingWorkflow(false)
    }
  }

  const downloadArtifact = async (artifactId: string, fileName: string) => {
    setActionError('')
    try {
      const blob = await workspace.api.download(`/api/documents/${item.documentId}/artifacts/${artifactId}/content`)
      const url = URL.createObjectURL(blob)
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = fileName
      anchor.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'File download failed.')
    }
  }

  const previewVersion = (version: DocumentVersionHistoryItem) => {
    const query = new URLSearchParams({
      documentVersionId: version.versionId,
      readonly: '1',
    })
    if (workspace.selection?.tenantId) {
      query.set('tenantId', workspace.selection.tenantId)
      query.set('tenantName', workspace.selection.tenantName)
      if (workspace.selection.roomId) query.set('roomId', workspace.selection.roomId)
    }
    const preview = window.open(new URL(`/viewer/${item.documentId}/standalone?${query}`, window.location.origin), '_blank')
    if (preview) preview.opener = null
  }

  const downloadVersion = async (version: DocumentVersionHistoryItem) => {
    setActionError('')
    try {
      const historicalManifest = await workspace.api.get<DocumentManifest>(`/api/documents/${item.documentId}?versionId=${version.versionId}`)
      const artifact = historicalManifest.artifacts.find(value => value.artifactType === 'Original') || historicalManifest.artifacts[0]
      if (!artifact) throw new Error('This document version has no downloadable file.')
      await downloadArtifact(artifact.artifactId, artifact.originalFileName)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Document version download failed.')
    }
  }

  const documentType = manifest?.classification?.documentTypeName || item.documentTypeName || 'Legacy / unclassified'
  const status = manifest?.document.status || item.status

  return <aside className="document-details" aria-label="Document preview">
    <header className="document-details__header">
      <span className="file-icon file-icon--large"><FileText size={20} /></span>
      <div><strong title={item.name}>{item.name}</strong><small>{documentType} · {status}</small></div>
      <button className="icon-button" onClick={onClose} aria-label="Close preview"><X size={18} /></button>
    </header>
    <div className="document-details__actions document-details__actions--single">
      <button className="button button--primary" onClick={() => navigate(`/viewer/${item.documentId}`)} disabled={loading || capabilitiesLoading || !previewAllowed} title={!previewAllowed && !capabilitiesLoading ? previewReason : undefined}><ExternalLink size={16} />Open document</button>
    </div>
    {actionError && <p className="form-error document-details__error">{actionError}</p>}
    <div className="tabs app-tabs" role="tablist" aria-label="Document preview sections">
      <DetailTabButton tab="overview" selected={tab} label="Overview" onSelect={setTab} />
      <DetailTabButton tab="workflow" selected={tab} label="Workflow" onSelect={setTab} />
      <DetailTabButton tab="versions" selected={tab} label="Versions" onSelect={setTab} />
      <DetailTabButton tab="files" selected={tab} label={`Files${contentPage ? ` ${contentPage.total}` : ''}`} onSelect={setTab} />
    </div>
    <div className="document-details__body" role="tabpanel" id={`document-preview-${tab}-panel`} aria-labelledby={`document-preview-${tab}-tab`} tabIndex={0}>
      {loading && <DetailsSkeleton />}
      {!loading && <div hidden={tab !== 'overview'} className="document-preview-overview document-inspector__details" key={item.documentId}>
        <section className="document-inspector__document-type">
          <div className="document-inspector__section-heading"><div><strong>Document type</strong></div></div>
          <p>{documentType}</p>
        </section>
        {manifest && <PreviewMetadataEditor key={item.documentId} manifest={manifest} onSaved={saved => { setSavedManifest(saved); onRestored?.() }} />}
        <details className="document-inspector__technical">
          <summary>Document information</summary>
          <dl className="metadata-list">
            <Row label="Status" value={status} />
            <Row label="Last updated" value={formatDate(item.modifiedAt)} />
            <Row label="Files" value={filesLoading ? 'Loading' : String(contentPage?.total ?? manifest?.artifacts.length ?? 0)} />
            <Row label="Total size" value={formatBytes(manifest?.document.sizeBytes ?? item.sizeBytes)} />
          </dl>
        </details>
        <details className="document-inspector__technical">
          <summary>More information</summary>
          <dl className="metadata-list">
            {manifest && <Row label="Content type" value={manifest.document.contentType} />}
            <Row label="Document ID" value={item.documentId} mono />
          </dl>
        </details>
      </div>}
      {!loading && tab === 'workflow' && <div className="document-workflow">
        {workflowLoading && <DetailsSkeleton />}
        {workflowError && <p className="form-error">{workflowError}</p>}
        {workflowWorkError && <p className="form-error">{workflowWorkError}</p>}
        {!workflowLoading && !workflow && !workflowStart && !workflowError && <div className="document-workflow__empty"><Workflow size={22} /><strong>No workflow assigned</strong><span>This Document Type has no workflow assignment.</span></div>}
        {!workflowLoading && !workflow && workflowStart && !workflowError && <div className="document-workflow__pending">
          <div className="document-workflow__summary"><span><Workflow size={18} /></span><div><strong>{workflowStart.workflowName}</strong><small>{workflowStart.triggerSummary}</small></div><i className="status status--info">{workflowStart.triggerMode}</i></div>
          {workflowStart.triggerMode === 'Manual' && <><p>This workflow starts when an authorized user requests it.</p><button className="button button--primary" disabled={!workflowStart.canStartManually || startingWorkflow} onClick={() => void startManualWorkflow()}>{startingWorkflow ? <LoaderCircle className="spin" size={15} /> : <Play size={15} />}{startingWorkflow ? 'Starting workflow' : 'Start workflow'}</button></>}
          {workflowStart.triggerMode === 'Conditional' && <p>The start condition was evaluated when this document was created and was not met.</p>}
          {workflowStart.triggerMode === 'Automatic' && <p>The workflow is queued to start automatically.</p>}
        </div>}
        {workflow && <><div className="document-workflow__summary"><span><Workflow size={18} /></span><div><strong>{workflow.instance.workflowName}</strong><small>{workflow.instance.currentNodeName || 'Workflow complete'}</small></div><i className={`status ${workflow.instance.status === 'Completed' ? 'status--success' : workflow.instance.status === 'Failed' ? 'status--danger' : 'status--warning'}`}>{workflow.instance.status}</i></div><dl className="metadata-list"><Row label="Current step" value={workflow.instance.currentNodeName || 'Completed'} /><Row label="Started" value={formatDate(workflow.instance.startedAt)} /><Row label="Open tasks" value={String(workflow.workItems.filter(task => task.status === 'Open').length)} /></dl></>}
        {workflowWork?.projection && <section className="document-workflow__work-summary"><h4>Work summary</h4><dl className="metadata-list"><Row label="Stage" value={workflowWork.projection.workflowStageName || workflow?.instance.currentNodeName || 'Not set'} /><Row label="Owner" value={workflowWork.projection.ownerUserId || 'Unassigned'} /><Row label="Current assignee" value={workflowWork.projection.currentAssignee || 'Unassigned'} /><Row label="Due" value={workflowWork.projection.dueAt ? formatDate(workflowWork.projection.dueAt) : 'Not set'} /><Row label="SLA" value={workflowWork.projection.slaState || 'Not set'} /><Row label="Evidence" value={`${workflowWork.projection.evidenceAccepted} of ${workflowWork.projection.evidenceTotal} accepted`} /></dl></section>}
        {workflowWork && <section className="document-workflow__related"><div><h4>Participants</h4><span className="status status--neutral">{workflowWork.participants.filter(value => value.isActive).length}</span></div>{workflowWork.participants.length ? workflowWork.participants.map(participant => <article key={participant.participantId}><span><strong>{participant.displayName}</strong><small>{participant.roleName} · {participant.preferredChannel}</small></span><i className={`status ${participant.verificationStatus === 'Verified' ? 'status--success' : 'status--neutral'}`}>{participant.verificationStatus}</i></article>) : <p className="muted">No participants have been resolved.</p>}</section>}
        {workflowWork && <section className="document-workflow__related"><div><h4>Evidence</h4><span className="status status--neutral">{workflowWork.evidenceRequirements.length}</span></div>{workflowWork.evidenceRequirements.length ? workflowWork.evidenceRequirements.map(evidence => <article key={evidence.evidenceRequirementId}><span><strong>{evidence.label}</strong><small>{evidence.files.length} file{evidence.files.length === 1 ? '' : 's'}{evidence.dueAt ? ` · Due ${formatDate(evidence.dueAt)}` : ''}</small></span><i className={`status ${evidence.state === 'Accepted' || evidence.state === 'Waived' ? 'status--success' : evidence.state === 'Rejected' ? 'status--danger' : 'status--warning'}`}>{evidence.state}</i></article>) : <p className="muted">No evidence is required.</p>}</section>}
        {workflowWork && (workflowWork.externalRequests.length > 0 || workflowWork.communications.length > 0) && <section className="document-workflow__related"><div><h4>External coordination</h4><span className="status status--neutral">{workflowWork.externalRequests.length + workflowWork.communications.length}</span></div>{workflowWork.externalRequests.map(request => <article key={request.externalRequestId}><span><strong>{request.requestKind}</strong><small>{request.reminderCount} of {request.maximumReminders} reminders used</small></span><i className="status status--info">{request.state}</i></article>)}{workflowWork.communications.slice(0, 5).map(delivery => <article key={delivery.communicationDeliveryId}><span><strong>{delivery.channel} delivery</strong><small>{formatDate(delivery.createdAt)} · {delivery.attemptCount} attempt{delivery.attemptCount === 1 ? '' : 's'}</small></span><i className={`status ${delivery.state === 'Delivered' ? 'status--success' : delivery.state === 'Failed' || delivery.state === 'DeadLettered' ? 'status--danger' : 'status--neutral'}`}>{delivery.state}</i></article>)}</section>}
        {workflowWork?.supportingFiles.length ? <section className="document-workflow__related"><div><h4>Workflow file routing</h4><span className="status status--neutral">{workflowWork.supportingFiles.length}</span></div>{workflowWork.supportingFiles.map(file => <article key={file.supportingFileLinkId}><span><strong>{file.name}</strong><small>{file.sourceKind} · {file.destination} · immutable version {file.itemVersionId.slice(0, 8)}</small></span><i className="status status--info">Linked</i></article>)}</section> : null}
      </div>}
      {!loading && tab === 'versions' && <div className="version-history">
        <div className="version-history__summary"><span className="version-panel__icon"><History size={18} /></span><span><strong>Document versions & revisions</strong><small>{history ? `${history.total} immutable entries` : 'Document-level history'}</small></span><button className="icon-button" onClick={() => void loadHistory()} disabled={historyLoading} aria-label="Refresh document versions">{historyLoading ? <LoaderCircle className="spin" size={14} /> : <RefreshCw size={14} />}</button></div>
        {historyLoading && !history && <DetailsSkeleton />}
        {historyError && <p className="form-error">{historyError}</p>}
        {history?.items.map(version => <article className="version-history__item" key={version.versionId}><div className="version-history__item-heading"><span><strong>Version {version.versionNumber}.{version.revisionNumber}</strong>{version.isCurrent && <span className="status status--success">Current</span>}</span><small>{formatDate(version.createdAt)}</small></div><p>{version.comment || 'No version comment'}</p><dl><div><dt>Created by</dt><dd>{version.createdBy}</dd></div><div><dt>Files</dt><dd>{version.contentItemCount}</dd></div><div><dt>Size</dt><dd>{formatBytes(version.sizeBytes)}</dd></div></dl><div className="version-history__actions"><button className="button" onClick={() => previewVersion(version)}><Eye size={12} />Preview</button>{downloadAllowed && <button className="button" onClick={() => void downloadVersion(version)}><Download size={12} />Download</button>}</div></article>)}
      </div>}
      {!loading && tab === 'files' && <div className="document-preview-files">
        <div className="document-inspector__section-heading"><div><strong>Document files</strong><small>Preview a file in the document viewer</small></div><button className="icon-button" onClick={() => void loadFiles()} disabled={filesLoading} aria-label="Refresh files">{filesLoading ? <LoaderCircle className="spin" size={14} /> : <RefreshCw size={14} />}</button></div>
        {filesError && <p className="form-error">{filesError}</p>}
        {!filesLoading && contentPage?.items.length === 0 && <p className="muted">No available document files.</p>}
        <div className="artifact-list">{contentPage?.items.map(file => <button key={file.contentItemId} onClick={() => navigate(`/viewer/${item.documentId}?contentItemId=${file.contentItemId}`)}><span className="file-icon"><FileText size={16} /></span><span><strong>{file.name}</strong><small>Revision {file.versionNumber} · {formatBytes(file.sizeBytes)}</small></span><Eye size={15} aria-label="Preview" /></button>)}</div>
      </div>}
    </div>
  </aside>
}

function DetailTabButton({ tab, selected, label, onSelect }: { tab: DetailTab; selected: DetailTab; label: string; onSelect: (value: DetailTab) => void }) {
  const onKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
    const current = detailTabs.indexOf(tab)
    const next = event.key === 'Home' ? 0
      : event.key === 'End' ? detailTabs.length - 1
        : event.key === 'ArrowRight' ? (current + 1) % detailTabs.length
          : event.key === 'ArrowLeft' ? (current - 1 + detailTabs.length) % detailTabs.length
            : -1
    if (next < 0) return
    event.preventDefault()
    const nextTab = detailTabs[next]
    onSelect(nextTab)
    document.getElementById(`document-preview-${nextTab}-tab`)?.focus()
  }
  return <button type="button" id={`document-preview-${tab}-tab`} role="tab" aria-selected={selected === tab} aria-controls={`document-preview-${tab}-panel`} tabIndex={selected === tab ? 0 : -1} className={selected === tab ? 'is-active' : ''} onKeyDown={onKeyDown} onClick={() => onSelect(tab)}>{label}</button>
}

function Row({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) { return <div><dt>{label}</dt><dd className={mono ? 'mono' : ''}>{value}</dd></div> }
function DetailsSkeleton() { return <div className="details-skeleton">{Array.from({ length: 6 }, (_, index) => <span key={index} />)}</div> }
function formatBytes(value: number) { if (value < 1024) return `${value} B`; if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`; if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`; return `${(value / 1024 / 1024 / 1024).toFixed(1)} GB` }
function formatDate(value: string) { return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) }
function capabilityReason(value?: string) { switch (value) { case 'FormatNotSupported': return 'Preview is not available for this file format.'; case 'DisabledByTenantPolicy': return 'This action is disabled by organization policy.'; case 'DisabledByRoomPolicy': return 'This action is disabled by room policy.'; case 'DocumentPermissionRequired': return 'Document management permission is required.'; case 'FileTooLarge': return 'The file exceeds the configured size limit.'; default: return value || 'This action is unavailable.' } }
