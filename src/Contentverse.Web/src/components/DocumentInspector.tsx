import { useMutation, useQuery } from '@tanstack/react-query'
import {
  CheckCircle2, Download, FileClock, History, Info,
  ListTodo, LoaderCircle, RefreshCw, RotateCcw, Sparkles, XCircle,
} from 'lucide-react'
import { useEffect, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent, PointerEvent as ReactPointerEvent, ReactNode } from 'react'
import type {
  AuditEventRecord,
  AvailableDocumentType,
  DocumentContentItem,
  DocumentContentItemVersionHistoryPage,
  DocumentContentItemVersionHistoryItem,
  DocumentManifest,
  DocumentWorkPanelData,
  WorkflowSignatureFieldSnapshot,
  WorkflowWorkItem,
  WorkflowStageBehavior,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { DocumentWorkPanel } from './DocumentWorkPanel'
import type { WorkflowSignatureSaveResult } from './DocumentWorkPanel'

export interface MetadataDraft { values: Record<string, unknown>; submittedValues: Record<string, unknown>; changed: boolean }
export type DocumentInspectorTab = 'work' | 'details' | 'revisions' | 'activity'
type ActivityFilter = 'all' | 'workflow' | 'document'
const documentInspectorTabs: DocumentInspectorTab[] = ['work', 'details', 'revisions', 'activity']

export function DocumentInspector({
  documentId,
  tab,
  onTabChange,
  onResizeStart,
  width,
  onWidthChange,
  manifest,
  selectedItem,
  loading,
  fileHistory,
  fileHistoryLoading,
  fileHistoryError,
  onRefreshVersions,
  onPreviewVersion,
  onDownloadVersion,
  onRestoreVersion,
  canRestoreVersions,
  canEditMetadata,
  metadataDisabled, onBeginMetadataUpdate, onCancelMetadataUpdate, metadataDraft, onMetadataDraftChange,
  onDocumentChanged,
  onSaveSignature,
  onSaveBeforeTaskCompletion,
  hasUnsavedDocumentChanges,
  onTaskCompleted,
  signatureFields,
  onNavigateSignatureField,
  onApplySignatureProfile,
  onActiveTaskChange,
  onWorkAvailabilityChange,
}: {
  documentId: string
  tab: DocumentInspectorTab
  onTabChange: (tab: DocumentInspectorTab) => void
  onResizeStart: (event: ReactPointerEvent<HTMLDivElement>) => void
  width: number
  onWidthChange: (width: number) => void
  manifest?: DocumentManifest
  selectedItem?: DocumentContentItem
  loading: boolean
  fileHistory?: DocumentContentItemVersionHistoryPage
  fileHistoryLoading: boolean
  fileHistoryError: string
  onRefreshVersions: () => void | Promise<void>
  onPreviewVersion: (version: DocumentContentItemVersionHistoryItem) => void
  onDownloadVersion: (version: DocumentContentItemVersionHistoryItem) => void | Promise<void>
  onRestoreVersion: (version: DocumentContentItemVersionHistoryItem) => void
  canRestoreVersions: boolean
  canEditMetadata: boolean
  metadataDisabled: boolean
  onBeginMetadataUpdate: () => Promise<boolean>
  onCancelMetadataUpdate: () => Promise<void>
  metadataDraft?: MetadataDraft
  onMetadataDraftChange: (draft?: MetadataDraft) => void
  onDocumentChanged?: () => void | Promise<void>
  onSaveSignature?: (task: WorkflowWorkItem) => Promise<WorkflowSignatureSaveResult>
  onSaveBeforeTaskCompletion?: () => Promise<boolean>
  hasUnsavedDocumentChanges?: boolean
  onTaskCompleted?: () => void | Promise<void>
  signatureFields?: WorkflowSignatureFieldSnapshot[]
  onNavigateSignatureField?: (fieldName: string) => void
  onApplySignatureProfile?: (task: WorkflowWorkItem, fieldName: string, kind: 'signature' | 'initials') => Promise<void>
  onActiveTaskChange?: (task?: WorkflowWorkItem) => void
  onWorkAvailabilityChange?: (hasActiveTask: boolean, loaded: boolean) => void
}) {
  const workspace = useWorkspace()
  const [activityFilter, setActivityFilter] = useState<ActivityFilter>('all')
  const workSummary = useQuery({
    queryKey: ['document-work-panel', documentId],
    queryFn: async ({ signal }) =>
      (await workspace.api.get<DocumentWorkPanelData | undefined>(`/api/documents/${documentId}/work-panel`, signal)) ?? null,
  })
  const activity = useQuery({
    queryKey: ['document-activity', documentId],
    queryFn: ({ signal }) => workspace.api.get<AuditEventRecord[]>(`/api/documents/${documentId}/activity?limit=100`, signal),
    enabled: tab === 'activity',
  })

  useEffect(() => {
    onWorkAvailabilityChange?.(Boolean(workSummary.data?.activeTask), workSummary.isFetched)
  }, [onWorkAvailabilityChange, workSummary.data?.activeTask, workSummary.isFetched])

  const filteredActivity = activity.data?.filter(event => activityFilter === 'all'
    || (activityFilter === 'workflow' ? event.action.startsWith('workflow.') : !event.action.startsWith('workflow.')))
  const tabId = (value: DocumentInspectorTab) => `document-inspector-${documentId}-tab-${value}`
  const panelId = (value: DocumentInspectorTab) => `document-inspector-${documentId}-panel-${value}`
  const moveTabFocus = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return
    event.preventDefault()
    const current = documentInspectorTabs.indexOf(tab)
    const next = event.key === 'Home' ? 0
      : event.key === 'End' ? documentInspectorTabs.length - 1
        : (current + (event.key === 'ArrowRight' ? 1 : -1) + documentInspectorTabs.length)
          % documentInspectorTabs.length
    const nextTab = documentInspectorTabs[next]
    onTabChange(nextTab)
    window.requestAnimationFrame(() => document.getElementById(tabId(nextTab))?.focus())
  }

  return <aside className="document-inspector" aria-label="Document inspector">
    <div className="document-inspector__resize-handle" role="separator" tabIndex={0} aria-label="Resize document inspector" aria-orientation="vertical" aria-valuemin={320} aria-valuemax={560} aria-valuenow={Math.round(width)} onPointerDown={onResizeStart} onKeyDown={event => { if (event.key === 'ArrowLeft') { event.preventDefault(); onWidthChange(Math.min(560, width + 16)) } else if (event.key === 'ArrowRight') { event.preventDefault(); onWidthChange(Math.max(320, width - 16)) } }} />
    <div className="document-inspector__tabs app-tabs" role="tablist" aria-label="Document information" onKeyDown={moveTabFocus}>
      <InspectorTab tab="work" active={tab === 'work'} icon={<ListTodo size={14} />} label="Work" badge={workSummary.data?.activeTask ? '1' : undefined} tabId={tabId('work')} panelId={panelId('work')} onClick={() => onTabChange('work')} />
      <InspectorTab tab="details" active={tab === 'details'} icon={<Info size={14} />} label="Details" tabId={tabId('details')} panelId={panelId('details')} onClick={() => onTabChange('details')} />
      <InspectorTab tab="revisions" active={tab === 'revisions'} icon={<FileClock size={14} />} label="Revisions" tabId={tabId('revisions')} panelId={panelId('revisions')} onClick={() => onTabChange('revisions')} />
      <InspectorTab tab="activity" active={tab === 'activity'} icon={<History size={14} />} label="Activity" tabId={tabId('activity')} panelId={panelId('activity')} onClick={() => onTabChange('activity')} />
    </div>
    <div className={`document-inspector__body document-inspector__body--${tab}`} role="tabpanel" id={panelId(tab)} aria-labelledby={tabId(tab)} tabIndex={0}>
      {tab === 'work' && <DocumentWorkPanel
        documentId={documentId}
        onDocumentChanged={onDocumentChanged}
        onSaveSignature={onSaveSignature}
        onSaveBeforeTaskCompletion={onSaveBeforeTaskCompletion}
        hasUnsavedDocumentChanges={hasUnsavedDocumentChanges}
        onTaskCompleted={onTaskCompleted}
        signatureFields={signatureFields}
        onNavigateSignatureField={onNavigateSignatureField}
        onApplySignatureProfile={onApplySignatureProfile}
        onActiveTaskChange={onActiveTaskChange}
        showTimeline />}

      {tab === 'details' && <DocumentDetailsContent documentId={documentId} manifest={manifest} selectedItem={selectedItem} loading={loading} canEdit={canEditMetadata} disabled={metadataDisabled} onBegin={onBeginMetadataUpdate} onCancel={onCancelMetadataUpdate} draft={metadataDraft} onDraft={onMetadataDraftChange} />}

      {tab === 'activity' && <div className="document-inspector__activity">
        <div className="document-inspector__section-heading"><div><strong>Audit history</strong><small>Document and workflow events</small></div><button className="icon-button" disabled={activity.isFetching} onClick={() => void activity.refetch()} aria-label="Refresh audit history">{activity.isFetching ? <LoaderCircle className="spin" size={14} /> : <RefreshCw size={14} />}</button></div>
        <div className="document-inspector__filters" role="group" aria-label="Activity filters">{(['all', 'workflow', 'document'] as const).map(value => <button key={value} className={activityFilter === value ? 'is-active' : ''} onClick={() => setActivityFilter(value)}>{value === 'all' ? 'All' : value === 'workflow' ? 'Workflow' : 'Document'}</button>)}</div>
        {activity.isLoading && <InspectorLoading label="Loading audit activity" />}
        {activity.error && <p className="form-error">{activity.error.message}</p>}
        {!activity.isLoading && filteredActivity?.length === 0 && <InspectorEmpty icon={<History size={20} />} title="No matching activity" detail="New document and workflow actions will appear here." />}
        {filteredActivity && filteredActivity.length > 0 && <ActivityTable events={filteredActivity} />}
      </div>}

      {tab === 'revisions' && <div className="document-inspector__revisions">
        <div className="document-inspector__section-heading"><div><strong>Selected file revisions</strong><small title={selectedItem?.name}>{selectedItem ? `${selectedItem.name} · Current revision ${selectedItem.versionNumber}` : 'Select a file from the thumbnail strip'}</small></div><button className="icon-button" disabled={!selectedItem || fileHistoryLoading} onClick={() => void onRefreshVersions()} aria-label="Refresh selected file revisions">{fileHistoryLoading ? <LoaderCircle className="spin" size={14} /> : <RefreshCw size={14} />}</button></div>
        {!selectedItem && <InspectorEmpty icon={<FileClock size={20} />} title="Select a file" detail="Choose a file from the thumbnail strip to inspect its revision history." />}
        {selectedItem && fileHistoryLoading && !fileHistory && <InspectorLoading label="Loading file revisions" />}
        {fileHistoryError && <p className="form-error">{fileHistoryError}</p>}
        {selectedItem && !fileHistoryLoading && fileHistory?.items.length === 0 && <InspectorEmpty icon={<FileClock size={20} />} title="No earlier revisions" detail="Earlier revisions will appear after this file is updated." />}
        {fileHistory?.items.map(version => <FileVersion key={version.contentItemVersionId} version={version} canRestore={canRestoreVersions} onPreview={onPreviewVersion} onDownload={onDownloadVersion} onRestore={onRestoreVersion} />)}
      </div>}
    </div>
  </aside>
}

interface DocumentSemanticIndexState {
  enabled: boolean
  embeddingModelId: string
  status: 'NotIndexed' | 'Queued' | 'Processing' | 'Ready' | 'Failed'
  chunkCount: number
  errorCode?: string
  errorMessage?: string
  updatedAt?: string
  documentVersionId: string
}

interface DocumentQuestionJob {
  jobId: string
  documentId: string
  versionId: string
  status: string
  question: string
  modelId: string
  answerJson?: string
  errorCode?: string
  errorMessage?: string
  createdAt: string
  completedAt?: string
}

interface DocumentAiAnswer {
  answer: string
  confidence: number
  citations: Array<{ page: number, evidence: string }>
}

export function DocumentAiPanel({ documentId, versionId, canManageAi, onNavigatePage }: {
  documentId: string
  versionId?: string
  canManageAi: boolean
  onNavigatePage?: (pageNumber: number) => void
}) {
  const workspace = useWorkspace()
  const [question, setQuestion] = useState('')
  const [jobId, setJobId] = useState('')
  const index = useQuery({
    queryKey: ['document-semantic-index', documentId, versionId],
    queryFn: ({ signal }) => workspace.api.get<DocumentSemanticIndexState>(
      `/api/documents/${documentId}/ai/index${versionId ? `?versionId=${versionId}` : ''}`, signal),
    enabled: Boolean(versionId),
    refetchInterval: query => ['Queued', 'Processing'].includes((query.state.data as DocumentSemanticIndexState | undefined)?.status || '') ? 2_000 : false,
  })
  const buildIndex = useMutation({
    mutationFn: () => workspace.api.postJson<{ jobId?: string, status: string }>(`/api/documents/${documentId}/ai/index`, {}),
    onSuccess: () => void index.refetch(),
  })
  const ask = useMutation({
    mutationFn: () => workspace.api.postJson<{ jobId: string, status: string }>(
      `/api/documents/${documentId}/ai/questions`, { question: question.trim() }),
    onSuccess: value => setJobId(value.jobId),
  })
  const answerJob = useQuery({
    queryKey: ['document-ai-question', documentId, jobId],
    queryFn: ({ signal }) => workspace.api.get<DocumentQuestionJob>(
      `/api/documents/${documentId}/ai/questions/${jobId}`, signal),
    enabled: Boolean(jobId),
    refetchInterval: query => ['Queued', 'Processing'].includes((query.state.data as DocumentQuestionJob | undefined)?.status || '') ? 2_000 : false,
  })
  const answer = parseDocumentAiAnswer(answerJob.data?.answerJson)
  useEffect(() => { setJobId(''); setQuestion('') }, [documentId, versionId])
  return <div className="document-inspector__details document-ai-panel">
    <section>
      <div className="document-inspector__section-heading"><div><strong>Ask this document</strong><small>AI answers from retrieved page evidence</small></div>{index.isFetching && <LoaderCircle className="spin" size={14} />}</div>
      {!index.data?.enabled && !index.isLoading && <InspectorEmpty icon={<Sparkles size={20} />} title="AI assistance is disabled" detail="An administrator must enable the private AI services." />}
      {index.data?.enabled && index.data.status !== 'Ready' && <div className="document-inspector__empty"><Sparkles size={20} /><strong>{index.data.status === 'NotIndexed' ? 'Semantic index required' : index.data.status === 'Failed' ? 'Indexing failed' : 'Building semantic index'}</strong><span>{index.data.errorMessage || (index.data.status === 'NotIndexed' ? 'Index this version before asking questions. This is always a manual action unless enabled by its capture profile.' : 'The background worker is embedding bounded OCR text chunks.')}</span>{canManageAi && !['Queued', 'Processing'].includes(index.data.status) && <button type="button" className="button button--small" disabled={buildIndex.isPending} onClick={() => buildIndex.mutate()}>{buildIndex.isPending ? 'Queuing...' : index.data.status === 'Failed' ? 'Retry indexing' : 'Build semantic index'}</button>}{!canManageAi && index.data.status === 'NotIndexed' && <small>A Document Manager can build the index.</small>}</div>}
      {(index.error || buildIndex.error) && <p className="form-error">{index.error?.message || buildIndex.error?.message}</p>}
      {index.data?.status === 'Ready' && <>
        <div className="capture-metadata-preview"><span><small>Index status</small><strong>Ready · {index.data.chunkCount} passages</strong></span><span><small>Embedding model</small><strong>{index.data.embeddingModelId}</strong></span></div>
        <label className="field"><span>Question</span><textarea rows={3} maxLength={2000} value={question} placeholder="What payment terms are stated in this document?" onChange={event => setQuestion(event.target.value)} /></label>
        <button type="button" className="button button--primary button--full" disabled={ask.isPending || !question.trim()} onClick={() => ask.mutate()}><Sparkles size={14} />{ask.isPending ? 'Queuing question...' : 'Ask AI'}</button>
      </>}
      {(ask.error || answerJob.error) && <p className="form-error">{ask.error?.message || answerJob.error?.message}</p>}
      {answerJob.data && ['Queued', 'Processing'].includes(answerJob.data.status) && <div className="document-inspector__loading"><LoaderCircle className="spin" size={16} /><span>{answerJob.data.status === 'Queued' ? 'Question queued...' : 'Retrieving evidence and generating answer...'}</span></div>}
      {answerJob.data?.errorMessage && <p className="form-error">{answerJob.data.errorMessage}</p>}
      {answer && <article className="document-ai-answer"><div><small>AI answer · {Math.round(answer.confidence * 100)}% confidence</small><p>{answer.answer}</p></div><strong>Page evidence</strong>{answer.citations.map((citation, index) => <button type="button" className="document-ai-citation" key={`${citation.page}-${index}`} onClick={() => onNavigatePage?.(citation.page)}><span>Page {citation.page}</span><q>{citation.evidence}</q></button>)}</article>}
    </section>
  </div>
}

function parseDocumentAiAnswer(value?: string): DocumentAiAnswer | undefined {
  if (!value) return undefined
  try {
    const parsed = JSON.parse(value) as DocumentAiAnswer
    return typeof parsed.answer === 'string' && typeof parsed.confidence === 'number' && Array.isArray(parsed.citations) ? parsed : undefined
  } catch { return undefined }
}

function InspectorTab({ tab, active, icon, label, badge, tabId, panelId, onClick }: {
  tab: DocumentInspectorTab
  active: boolean
  icon: ReactNode
  label: string
  badge?: string
  tabId: string
  panelId: string
  onClick: () => void
}) {
  return <button type="button" role="tab" id={tabId} aria-controls={panelId} aria-selected={active}
    aria-label={badge ? `${label}, ${badge} action required` : label} tabIndex={active ? 0 : -1}
    data-inspector-tab={tab} className={active ? 'is-active' : ''} onClick={onClick}>
    {icon}<span>{label}</span>{badge && <i aria-hidden="true">{badge}</i>}
  </button>
}

export function DocumentDetailsContent({ documentId, manifest, selectedItem, loading, canEdit, disabled, onBegin, onCancel, draft, onDraft, metadataOnly = false, saveAction }: {
  saveAction?: ReactNode
  metadataOnly?: boolean
  documentId: string
  manifest?: DocumentManifest
  selectedItem?: DocumentContentItem
  loading: boolean
  canEdit: boolean
  disabled: boolean
  onBegin: () => Promise<boolean>
  onCancel: () => Promise<void>
  draft?: MetadataDraft
  onDraft: (draft?: MetadataDraft) => void
}) {
  const workspace = useWorkspace()
  const [metadataExpanded, setMetadataExpanded] = useState(true)
  const [cancelError, setCancelError] = useState('')
  const editing = Boolean(draft)
  const values = draft?.values ?? {}
  const availableTypes = useQuery({
    queryKey: ['available-document-types', manifest?.document.roomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(
      `/api/document-types?roomId=${manifest!.document.roomId}`, signal),
    enabled: Boolean(manifest?.document.roomId && manifest?.classification),
  })
  const stage = useQuery({
    queryKey: ['workflow-stage-fields', documentId],
    queryFn: async ({ signal }) => (await workspace.api.get<WorkflowStageBehavior | undefined>(
      `/api/documents/${documentId}/workflow-stage-fields`, signal)) ?? null,
  })
  const definition = availableTypes.data?.find(item =>
    item.documentTypeId === manifest?.classification?.documentTypeId)
  const policies = new Map(stage.data?.fieldPolicies.map(item => [item.fieldKey.toLowerCase(), item]) || [])
  const fields = definition?.fields.filter(field => policies.get(field.fieldKey.toLowerCase())?.visible !== false) || []
  const updateValues = (values: Record<string, unknown>, changed: boolean) => onDraft({ values, changed,
    submittedValues: Object.fromEntries(fields.filter(field => field.fieldType !== 'AutoSequence' && !field.isSensitive && policies.get(field.fieldKey.toLowerCase())?.editable !== false)
      .map(field => [field.fieldKey, metadataInputValue(field.fieldType, values[field.fieldKey])])) })
  const beginEdit = async () => {
    setCancelError('')
    if (!await onBegin()) return
    setMetadataExpanded(true)
    const current = new Map(manifest?.classification?.metadata.map(item => [item.fieldKey.toLowerCase(), item.valueJson]))
    updateValues(Object.fromEntries(fields.map(field => {
      const policy = policies.get(field.fieldKey.toLowerCase())
      return [field.fieldKey, metadataEditorValue(current.get(field.fieldKey.toLowerCase()), policy?.defaultValue ?? field.defaultValue, field.fieldType)]
    })), false)
  }
  if (loading && !manifest) return <InspectorLoading label="Loading document details" />
  if (!manifest) return <InspectorEmpty icon={<Info size={20} />} title="Details unavailable" detail="Refresh the document to load its information." />
  const classification = manifest.classification
  return <div className="document-inspector__details">
    {!metadataOnly && <section className="document-inspector__document-type">
      <div className="document-inspector__section-heading"><div><strong>Document type</strong></div></div>
      <p>{classification?.documentTypeName || manifest.document.documentTypeName || 'Legacy / unclassified'}</p>
    </section>}
    <section className="document-inspector__metadata-section">
      {editing && <div className="document-metadata-actions">{saveAction}<button type="button" className="button button--small document-metadata-update" disabled={disabled} onClick={async () => {
        setCancelError('')
        try { await onCancel() } catch (error) { setCancelError(error instanceof Error ? error.message : 'Could not cancel the update. Please try again.') }
      }}>Cancel</button></div>}
      {canEdit && classification && !editing && <button type="button" className="button button--small document-metadata-update" disabled={disabled || availableTypes.isLoading || stage.isLoading || !definition || Boolean(stage.error)} onClick={() => void beginEdit()}>Update</button>}
      <details className="document-inspector__technical document-inspector__metadata" open={metadataExpanded} onToggle={event => setMetadataExpanded(event.currentTarget.open)}>
        <summary><span>Metadata<small>{stage.data?.stageName ? `${stage.data.stageName} Workflow stage` : `${classification?.metadata.length || 0} indexed fields`}{draft?.changed && ' · Unsaved changes'}</small></span></summary>
      {cancelError && <p className="form-error" role="alert">{cancelError}</p>}
      {(availableTypes.error || stage.error) && <p className="form-error">{availableTypes.error?.message || stage.error?.message}</p>}
      {editing ? <div className="document-metadata-editor">{fields.map(field => {
        const policy = policies.get(field.fieldKey.toLowerCase())
        const readOnly = disabled || !canEdit || field.fieldType === 'AutoSequence' || field.isSensitive || policy?.editable === false
        return <MetadataEditorField key={field.fieldKey} field={field} value={values[field.fieldKey]} required={policy?.required ?? field.isRequired} readOnly={readOnly} onChange={value => updateValues({ ...values, [field.fieldKey]: value }, true)} />
      })}<small>Use Save above to save your changes.</small></div>
        : classification?.metadata.length ? <dl className="metadata-list">{classification.metadata.map(field => <DetailRow key={field.fieldId} label={field.label} value={field.isSensitive ? 'Sensitive value' : formatMetadataValue(field.valueJson)} />)}</dl> : <p className="muted">This document has no configured metadata fields.</p>}
      </details>
    </section>
    {!metadataOnly && <><details className="document-inspector__technical"><summary>Document information</summary><dl className="metadata-list">
      <DetailRow label="Name" value={manifest.document.name} />
      <DetailRow label="Status" value={manifest.document.status} />
      <DetailRow label="Format" value={manifest.document.contentType === 'application/vnd.contentverse.compound-document+json' ? 'Compound document' : friendlyMediaType(selectedItem?.mediaType || manifest.document.contentType)} />
      <DetailRow label="Size" value={formatBytes(manifest.document.sizeBytes)} />
      <DetailRow label="Created" value={formatDate(manifest.document.createdAt)} />
    </dl></details>
    <details className="document-inspector__technical"><summary>More information</summary><dl className="metadata-list"><DetailRow label="Content type" value={manifest.document.contentType} /><DetailRow label="Document ID" value={manifest.document.documentId} mono />{selectedItem && <DetailRow label="Selected file ID" value={selectedItem.contentItemId} mono />}</dl></details></>}
  </div>
}

function MetadataEditorField({ field, value, required, readOnly, onChange }: {
  field: Omit<import('../types').DocumentMetadataFieldDefinition, 'isRetired'>
  value: unknown
  required: boolean
  readOnly: boolean
  onChange: (value: unknown) => void
}) {
  const label = <span>{field.label}{required && <em> Required</em>}</span>
  if (field.isSensitive) return <div className="field">{label}<small>Sensitive value is protected and cannot be edited here.</small></div>
  if (field.fieldType === 'Checkbox') return <label className="field">{label}<input type="checkbox" checked={value === true} disabled={readOnly} onChange={event => onChange(event.target.checked)} />{field.helpText && <small>{field.helpText}</small>}</label>
  if (field.fieldType === 'Select') return <label className="field">{label}<select value={String(value ?? '')} disabled={readOnly} required={required} onChange={event => onChange(event.target.value)}><option value="">Select</option>{field.options.map(option => <option key={option}>{option}</option>)}</select>{field.helpText && <small>{field.helpText}</small>}</label>
  if (field.fieldType === 'MultilineText') return <label className="field">{label}<textarea rows={3} value={String(value ?? '')} disabled={readOnly} required={required} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
  return <label className="field">{label}<input type={field.fieldType === 'Date' ? 'date' : field.fieldType === 'DateTime' ? 'datetime-local' : field.fieldType === 'Number' || field.fieldType === 'Currency' ? 'number' : field.fieldType === 'Email' ? 'email' : 'text'} value={Array.isArray(value) ? value.join(', ') : String(value ?? '')} disabled={readOnly} required={required} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
}

function metadataEditorValue(valueJson: string | undefined, fallback: string | undefined, fieldType: string): unknown {
  if (valueJson) try { return JSON.parse(valueJson) as unknown } catch { return valueJson }
  if (!fallback) return fieldType === 'Checkbox' ? false : ''
  if (fieldType === 'Checkbox') return fallback.toLowerCase() === 'true'
  if (fieldType === 'MultiSelect') return fallback.split(',').map(value => value.trim()).filter(Boolean)
  return fallback
}

function metadataInputValue(fieldType: string, value: unknown): unknown {
  if (fieldType === 'Checkbox') return value === true
  if (fieldType === 'Number' || fieldType === 'Currency') return value === '' || value == null ? null : Number(value)
  if (fieldType === 'MultiSelect') return Array.isArray(value) ? value : String(value ?? '').split(',').map(item => item.trim()).filter(Boolean)
  return String(value ?? '').trim() || null
}

function ActivityTable({ events }: { events: AuditEventRecord[] }) {
  return <div className="document-inspector__audit-table-wrap"><table className="document-inspector__audit-table" aria-label="Document audit history">
    <colgroup><col className="audit-result-column" /><col /><col className="audit-actor-column" /><col className="audit-time-column" /></colgroup>
    <thead><tr><th><span className="visually-hidden">Result</span></th><th>Activity</th><th>Actor</th><th>When</th></tr></thead>
    <tbody>{events.map(event => <ActivityRow key={event.auditEventId} event={event} />)}</tbody>
  </table></div>
}

function ActivityRow({ event }: { event: AuditEventRecord }) {
  const occurredAt = new Date(event.occurredAt)
  const actor = event.userId || 'System'
  return <tr>
    <td><span className={`audit-result${event.succeeded ? ' is-success' : ' is-error'}`} title={event.succeeded ? 'Succeeded' : 'Failed'}>{event.succeeded ? <CheckCircle2 size={13} /> : <XCircle size={13} />}</span></td>
    <td><strong>{activityLabel(event.action)}</strong><small>{event.metadata.outcome || event.failureReason || event.entityType}</small></td>
    <td><span title={actor}>{compactActor(actor)}</span></td>
    <td><time dateTime={event.occurredAt} title={formatDate(event.occurredAt)}><span>{occurredAt.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })}</span><small>{occurredAt.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}</small></time></td>
  </tr>
}

function FileVersion({ version, canRestore, onPreview, onDownload, onRestore }: { version: DocumentContentItemVersionHistoryItem; canRestore: boolean; onPreview: (value: DocumentContentItemVersionHistoryItem) => void; onDownload: (value: DocumentContentItemVersionHistoryItem) => void | Promise<void>; onRestore: (value: DocumentContentItemVersionHistoryItem) => void }) {
  return <article className="file-version-item"><div className="file-version-item__heading"><span><strong>Revision {version.versionNumber}</strong>{version.isCurrent && <span className="status status--success">Current</span>}</span><small>{formatDate(version.createdAt)}</small></div><p>{version.comment || 'No revision comment'}</p><dl><div><dt>Created by</dt><dd>{version.createdBy}</dd></div><div><dt>Size</dt><dd>{formatBytes(version.sizeBytes)}</dd></div></dl><div className="file-version-item__actions"><button className="button" onClick={() => onPreview(version)}>Preview</button><button className="button" onClick={() => void onDownload(version)}><Download size={12} />Download</button>{canRestore && !version.isCurrent && <button className="button" onClick={() => onRestore(version)}><RotateCcw size={12} />Restore</button>}</div></article>
}

function DetailRow({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) { return <div><dt>{label}</dt><dd className={mono ? 'mono' : ''}>{value}</dd></div> }
function InspectorLoading({ label }: { label: string }) { return <div className="document-inspector__loading"><LoaderCircle className="spin" size={17} /><span>{label}</span></div> }
function InspectorEmpty({ icon, title, detail }: { icon: ReactNode; title: string; detail: string }) { return <div className="document-inspector__empty">{icon}<strong>{title}</strong><span>{detail}</span></div> }

function activityLabel(action: string) { return action.split('.').map(value => value.replaceAll('_', ' ')).map(value => value.charAt(0).toUpperCase() + value.slice(1)).join(' · ') }
function compactActor(value: string) { return value === 'System' || value.length <= 12 ? value : `${value.slice(0, 8)}…` }
function friendlyMediaType(value: string) { if (value === 'application/pdf') return 'PDF'; if (value.startsWith('image/')) return 'Image'; if (value.includes('word')) return 'Word'; if (value.includes('spreadsheet') || value.includes('excel')) return 'Spreadsheet'; return value || 'File' }
function formatMetadataValue(value?: string) { if (!value) return '-'; try { const parsed = JSON.parse(value) as unknown; if (Array.isArray(parsed)) return parsed.join(', '); if (typeof parsed === 'boolean') return parsed ? 'Yes' : 'No'; return String(parsed) } catch { return value } }
function formatBytes(value: number) { if (value < 1024) return `${value} B`; if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`; if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`; return `${(value / 1024 / 1024 / 1024).toFixed(1)} GB` }
function formatDate(value: string) { return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) }
