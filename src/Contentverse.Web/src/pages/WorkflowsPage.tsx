import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Background, BaseEdge, Controls, EdgeLabelRenderer, Handle, MarkerType, Position, ReactFlow, ReactFlowProvider,
  addEdge, applyNodeChanges, getBezierPath, reconnectEdge, useReactFlow,
} from '@xyflow/react'
import type { Connection, Edge, EdgeProps, Node, NodeChange, NodeProps } from '@xyflow/react'
import '@xyflow/react/dist/style.css'
import {
  AlertTriangle, Archive, ArrowLeft, Boxes, Check, CheckCircle2, ChevronRight,
  CircleDot, Clock3, GitBranch, GitFork, GitMerge, Hand, Link2, Mail, MousePointer2,
  FileCheck2, FolderInput, Plus, Redo2, RefreshCw, Save, Search, ShieldCheck, Sparkles, Split, Tags, Trash2, Undo2, UserRoundCheck, UserRoundCog,
  Workflow, X,
} from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import type { ComponentType, DragEvent, KeyboardEvent as ReactKeyboardEvent, PointerEvent as ReactPointerEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { WorkflowRequirementsPanel } from '../components/workflows/WorkflowRequirementsPanel'
import { RepeatConditionConfiguration } from '../components/workflows/RepeatConditionConfiguration'
import { IntegrationBusinessResultConfiguration } from '../components/workflows/IntegrationBusinessResultConfiguration'
import { compileRepeatCondition, repeatConditionKey, repeatRoutes, setRepeatRoute } from '../components/workflows/repeat-condition-setup'
import { InternalWorkConfiguration } from '../components/workflows/InternalWorkConfiguration'
import { addInternalWork, internalWorkStages, internalWorkType } from '../components/workflows/internal-work-setup'
import { ExternalRequestConfiguration } from '../components/workflows/ExternalRequestConfiguration'
import { externalSetupKey, newExternalRequestSetup } from '../components/workflows/external-request-setup'
import { normalizeWorkflowGraph, requirementsAreDraftOnly } from '../components/workflows/requirement-authoring'
import type {
  DocumentTypeSummary,
  DocumentTypeWorkflowAssignment,
  GuidedWorkflowGenerationRequest,
  GuidedWorkflowGenerationResult,
  IntegrationConnection,
  InsuranceClaimDecisionPolicy,
  RepositoryGroupRecord,
  SaasMemberRecord,
  SaveWorkflowDraftRequest,
  WorkflowDefinition,
  WorkflowBlockInstance,
  WorkflowBlockTemplate,
  WorkflowEdgeDefinition,
  WorkflowNodeDefinition,
  WorkflowNodeType,
  WorkflowRoomScope,
  WorkflowSafetyWarning,
  WorkflowSimulationResult,
  WorkflowSummary,
  WorkflowValidationResult,
  WorkflowVersionSummary,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type EditorSection = 'details' | 'rooms' | 'designer' | 'requirements' | 'review'
const editorSections: EditorSection[] = ['details', 'rooms', 'designer', 'requirements', 'review']
type Draft = SaveWorkflowDraftRequest
type WorkflowGenerationTemplate = {
  templateId: string
  templateCode: string
  name: string
  hasPdfTemplate: boolean
}
const nodeCatalog: {
  type: WorkflowNodeType
  label: string
  detail: string
  icon: ComponentType<{ size?: number }>
  category: 'Core' | 'Participants' | 'Requests and submissions' | 'Communication' | 'Content and integrations'
  hidden?: boolean
}[] = [
  { type: 'Start', label: 'Start', detail: 'Entry point', icon: CircleDot, category: 'Core' },
  { type: 'HumanTask', label: 'Human task', detail: 'Assigned work', icon: Hand, category: 'Core' },
  { type: 'Approval', label: 'Approval', detail: 'Approve or reject', icon: UserRoundCheck, category: 'Core' },
  { type: 'Decision', label: 'Decision', detail: 'Conditional routing', icon: Split, category: 'Core' },
  { type: 'RepeatUntil', label: 'Condition with repeat', detail: 'Ask a question and safely repeat earlier work', icon: RefreshCw, category: 'Core' },
  { type: 'InsuranceClaimDecision', label: 'Legacy insurance claim decision', detail: 'Preserved for existing workflows', icon: ShieldCheck, category: 'Content and integrations', hidden: true },
  { type: 'ParallelSplit', label: 'Parallel split', detail: 'Start concurrent branches', icon: GitFork, category: 'Core' },
  { type: 'ParallelJoin', label: 'Parallel join', detail: 'Synchronize branches', icon: GitMerge, category: 'Core' },
  { type: 'SetMetadata', label: 'Set metadata', detail: 'Update an indexed value', icon: Tags, category: 'Core' },
  { type: 'ChangeDocumentStatus', label: 'Change status', detail: 'Govern document lifecycle', icon: FileCheck2, category: 'Core' },
  { type: 'MoveDocument', label: 'Move document', detail: 'Move to a folder', icon: FolderInput, category: 'Core' },
  { type: 'AssignOwner', label: 'Assign owner', detail: 'Set document responsibility', icon: UserRoundCog, category: 'Core' },
  { type: 'Notification', label: 'Notification', detail: 'Send a message', icon: Mail, category: 'Core' },
  { type: 'Timer', label: 'Timer', detail: 'Wait for a duration', icon: Clock3, category: 'Core' },
  { type: 'Escalation', label: 'Escalation', detail: 'Escalate overdue work', icon: AlertTriangle, category: 'Core' },
  { type: 'End', label: 'End', detail: 'Completion point', icon: CheckCircle2, category: 'Core' },
  { type: 'ResolveParticipant', label: 'Resolve participant', detail: 'Resolve a role from governed data', icon: UserRoundCheck, category: 'Participants' },
  { type: 'UpdateParticipant', label: 'Update participant', detail: 'Map governed participant values', icon: UserRoundCog, category: 'Participants' },
  { type: 'ExternalRequest', label: 'External request', detail: 'Request a bounded external response', icon: Link2, category: 'Participants' },
  { type: 'EvidenceRequirement', label: 'Submission requirement', detail: 'Define required supporting content', icon: FileCheck2, category: 'Requests and submissions' },
  { type: 'WaitForEvidence', label: 'Wait for submission', detail: 'Pause until required content arrives', icon: Clock3, category: 'Requests and submissions' },
  { type: 'ValidateEvidence', label: 'Validate submission', detail: 'Run a governed content validation policy', icon: ShieldCheck, category: 'Requests and submissions' },
  { type: 'RequestCorrection', label: 'Request correction', detail: 'Ask for changes to a submitted response', icon: RefreshCw, category: 'Requests and submissions' },
  { type: 'SendEmail', label: 'Send email', detail: 'Send a participant email', icon: Mail, category: 'Communication' },
  { type: 'SendSms', label: 'Send SMS', detail: 'Send a participant text message', icon: Mail, category: 'Communication' },
  { type: 'GenerateDocument', label: 'Generate document', detail: 'Generate from a governed template', icon: FileCheck2, category: 'Content and integrations' },
  { type: 'OcrClassificationExtraction', label: 'OCR and extraction', detail: 'Run governed document processing', icon: Search, category: 'Content and integrations' },
  { type: 'RequestSignature', label: 'Request signature', detail: 'Use a configured signing provider', icon: UserRoundCheck, category: 'Content and integrations' },
  { type: 'IntegrationAction', label: 'Integration action', detail: 'Run an allowlisted adapter action', icon: Boxes, category: 'Content and integrations' },
  { type: 'WebhookApiCall', label: 'Webhook/API call', detail: 'Run an allowlisted connection operation', icon: Link2, category: 'Content and integrations' },
  { type: 'SlaGate', label: 'SLA gate', detail: 'Apply a governed deadline', icon: Clock3, category: 'Content and integrations' },
  { type: 'AddSupportingFile', label: 'Add supporting file', detail: 'Attach a governed content item', icon: FolderInput, category: 'Content and integrations' },
]

const advancedNodeCategories = ['Participants', 'Requests and submissions', 'Communication', 'Content and integrations'] as const

const emptyDraft = (): Draft => ({
  workflowCode: '',
  name: '',
  description: '',
  roomScope: 'AllRooms',
  roomIds: [],
  graph: { nodes: [], edges: [] },
})

const workflowTemplates = [
  { id: 'blank', name: 'Blank workflow', description: 'Start with an empty canvas', icon: Workflow },
  { id: 'approval', name: 'Single approval', description: 'Route to one governed approval', icon: UserRoundCheck },
  { id: 'parallel', name: 'Parallel review', description: 'Collect two reviews before continuing', icon: GitFork },
  { id: 'routing', name: 'Conditional routing', description: 'Route documents using metadata', icon: Split },
] as const
type WorkflowTemplateId = typeof workflowTemplates[number]['id'] | 'insurance'

export function WorkflowsPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [searchParams, setSearchParams] = useSearchParams()
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState('All')
  const [selectedId, setSelectedId] = useState<string>()
  const [creating, setCreating] = useState(false)
  const [section, setSection] = useState<EditorSection>('details')
  const [draft, setDraft] = useState<Draft>(emptyDraft)
  const [activationTarget, setActivationTarget] = useState<WorkflowDefinition>()
  const [archiveTarget, setArchiveTarget] = useState<WorkflowDefinition>()
  const [guidedOpen, setGuidedOpen] = useState(false)

  useEffect(() => {
    const workflowId = searchParams.get('workflow') || undefined
    if (workflowId && workflowId !== selectedId) {
      setCreating(false)
      setSelectedId(workflowId)
      setSection('details')
    }
  }, [searchParams, selectedId])

  const workflows = useQuery({
    queryKey: ['workflows', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowSummary[]>('/admin/workflows', signal),
  })
  const definition = useQuery({
    queryKey: ['workflow', selectedId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowDefinition>(`/admin/workflows/${selectedId}`, signal),
    enabled: Boolean(selectedId),
  })
  const versions = useQuery({
    queryKey: ['workflow-versions', selectedId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowVersionSummary[]>(`/admin/workflows/${selectedId}/versions`, signal),
    enabled: Boolean(selectedId),
  })

  useEffect(() => {
    if (definition.data) setDraft(toDraft(definition.data))
  }, [definition.data])

  const invalidate = async (workflowId?: string) => {
    await queryClient.invalidateQueries({ queryKey: ['workflows'] })
    if (!workflowId) return
    await queryClient.invalidateQueries({ queryKey: ['workflow', workflowId] })
    await queryClient.invalidateQueries({ queryKey: ['workflow-versions', workflowId] })
  }
  const save = useMutation({
    mutationFn: (value: Draft) => selectedId
      ? workspace.api.putJson<WorkflowDefinition>(`/admin/workflows/${selectedId}/draft`, value)
      : workspace.api.postJson<WorkflowDefinition>('/admin/workflows', value),
    onSuccess: async saved => {
      setSelectedId(saved.workflowId)
      setSearchParams(current => {
        const next = new URLSearchParams(current)
        next.set('workflow', saved.workflowId)
        return next
      }, { replace: true })
      setCreating(false)
      setDraft(toDraft(saved))
      await invalidate(saved.workflowId)
    },
  })
  const activate = useMutation({
    mutationFn: (value: WorkflowDefinition) =>
      workspace.api.postJson<WorkflowDefinition>(
         `/admin/workflows/${value.workflowId}/activate`,
         { rowVersion: value.rowVersion, confirmInFlightInstancesRetainVersion: true, confirmPermissionsAndDataExposure: true }),
    onSuccess: async saved => {
      setActivationTarget(undefined)
      setDraft(toDraft(saved))
      await invalidate(saved.workflowId)
    },
  })
  const archive = useMutation({
    mutationFn: (value: WorkflowDefinition) =>
      workspace.api.postJson<WorkflowDefinition>(
        `/admin/workflows/${value.workflowId}/archive`,
        { rowVersion: value.rowVersion }),
    onSuccess: async saved => {
      setArchiveTarget(undefined)
      setDraft(toDraft(saved))
      await invalidate(saved.workflowId)
    },
  })

  const filtered = useMemo(() => {
    const value = search.trim().toLowerCase()
    return (workflows.data || []).filter(item => {
      const matchesStatus = status === 'All'
        || (status === 'Draft' ? item.draftVersion != null : item.lifecycleStatus === status)
      const matchesSearch = !value || [item.name, item.workflowCode, item.description]
        .some(field => field?.toLowerCase().includes(value))
      return matchesStatus && matchesSearch
    })
  }, [search, status, workflows.data])

  const openNew = () => {
    setSearchParams(current => {
      const next = new URLSearchParams(current)
      next.delete('workflow')
      return next
    }, { replace: true })
    setSelectedId(undefined)
    setCreating(true)
    setDraft(emptyDraft())
    setSection('details')
    save.reset()
  }
  const openTemplate = (templateId: WorkflowTemplateId) => {
    setSearchParams(current => {
      const next = new URLSearchParams(current)
      next.delete('workflow')
      return next
    }, { replace: true })
    setSelectedId(undefined)
    setCreating(true)
    setDraft(createTemplateDraft(templateId))
    setSection(templateId === 'blank' ? 'details' : 'designer')
    save.reset()
  }
  const openExisting = (workflowId: string) => {
    setSearchParams(current => {
      const next = new URLSearchParams(current)
      next.set('workflow', workflowId)
      return next
    }, { replace: true })
    setCreating(false)
    setSelectedId(workflowId)
    setSection('details')
    save.reset()
  }
  const closeEditor = () => {
    setSearchParams(current => {
      const next = new URLSearchParams(current)
      next.delete('workflow')
      return next
    }, { replace: true })
    setCreating(false)
    setSelectedId(undefined)
    setDraft(emptyDraft())
    setSection('details')
  }

  const editing = creating || Boolean(selectedId)
  const saved = definition.data
  const localValidation = validateDraft(draft)
  const isArchived = saved?.lifecycleStatus === 'Archived'
  const hasUnsavedChanges = !saved
    || JSON.stringify(normalizeDraft(draft)) !== JSON.stringify(normalizeDraft(toDraft(saved)))
  const assistantContext = useMemo(() => ({
    scope: selectedId ? 'WorkflowDefinition' : 'WorkflowDesigner',
    label: selectedId ? `Workflow: ${saved?.name || draft.name || 'Loading'}` : 'Workflow designer',
    entities: filtered.slice(0, 50).map(item => ({
      kind: 'Workflow' as const,
      id: item.workflowId,
      name: item.name,
      description: item.description || `${item.lifecycleStatus} · ${item.workflowCode}`,
      selected: item.workflowId === selectedId,
    })),
  }), [draft.name, filtered, saved?.name, selectedId])

  return <AppShell pageTitle="Workflows" showDocumentTools={false} assistantContext={assistantContext}>
    <section className="access-page document-types-page workflows-page">
      {!editing ? <>
        <div className="page-heading access-page__heading">
          <div><h1>Workflows</h1><p>Build governed routing, approvals, tasks, notifications, and timers</p></div>
          <div className="heading-actions">
            <button className="button" onClick={() => void workflows.refetch()} disabled={workflows.isFetching}><RefreshCw size={16} className={workflows.isFetching ? 'spin' : ''} />Refresh</button>
            <button className="button button--primary" onClick={() => setGuidedOpen(true)}><Sparkles size={16} />Guided setup</button>
            <button className="button button--primary" onClick={openNew}><Plus size={16} />New workflow</button>
          </div>
        </div>

        <section className="room-summary-strip" aria-label="Workflow overview">
          <Metric icon={Workflow} label="Workflows" value={workflows.data?.length} />
          <Metric icon={CheckCircle2} label="Active" value={workflows.data?.filter(item => item.lifecycleStatus === 'Active').length} />
          <Metric icon={GitBranch} label="Drafts" value={workflows.data?.filter(item => item.draftVersion != null).length} />
          <Metric icon={Archive} label="Archived" value={workflows.data?.filter(item => item.lifecycleStatus === 'Archived').length} />
        </section>

        <section className="workflow-template-gallery" aria-labelledby="workflow-templates-title">
          <div className="workflow-template-gallery__heading"><div><h2 id="workflow-templates-title">Start from a template</h2><p>Use a proven starting point, then tailor it to your process.</p></div></div>
          <div className="workflow-template-gallery__grid">
            {workflowTemplates.map(template => {
              const Icon = template.icon
              return <button key={template.id} onClick={() => openTemplate(template.id)}><i><Icon size={17} /></i><span><strong>{template.name}</strong><small>{template.description}</small></span><ChevronRight size={15} /></button>
            })}
          </div>
        </section>

        <section className="admin-panel document-type-list-panel">
          <div className="admin-panel__header workflow-list-header">
            <div><h2>Organization workflows</h2><p>Activated revisions remain stable for audit and future execution.</p></div>
            <div className="workflow-list-tools">
              <label className="compact-select"><span>Status</span><select value={status} onChange={event => setStatus(event.target.value)}><option>All</option><option>Active</option><option>Draft</option><option>Archived</option></select></label>
              <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search workflows" aria-label="Search workflows" /></label>
            </div>
          </div>
          {workflows.error && <div className="inline-error">{workflows.error.message}</div>}
          <div className="document-type-table workflow-table">
            <div className="document-type-table__head">
              <span>Workflow</span><span>Availability</span><span>Active revision</span><span>Status</span><span>Updated</span><span />
            </div>
            {workflows.isLoading
              ? <div className="admin-loading">Loading workflows...</div>
              : filtered.length
                ? filtered.map(item => <button className="document-type-table__row" key={item.workflowId} onClick={() => openExisting(item.workflowId)}>
                    <span className="document-type-name"><i><Workflow size={17} /></i><span><strong>{item.name}</strong><small>{item.description || item.workflowCode}</small></span></span>
                    <span>{scopeLabel(item.roomScope)}</span>
                    <span>{item.activeVersion ? `Revision ${item.activeVersion}` : '-'}</span>
                    <span><i className={`status ${statusClass(item.lifecycleStatus)}`}>{lifecycleLabel(item.lifecycleStatus)}</i></span>
                    <span>{formatDate(item.updatedAt)}</span>
                    <span><ChevronRight size={16} /></span>
                  </button>)
                : <div className="admin-empty document-type-empty"><Workflow size={25} /><strong>{search ? 'No workflows match your filters' : 'No workflows yet'}</strong><span>{search ? 'Try another name, code, or status.' : 'Create a workflow to route documents and human tasks.'}</span>{!search && <button className="button button--primary" onClick={openNew}><Plus size={15} />New workflow</button>}</div>}
          </div>
        </section>
      </> : <>
        <div className="page-heading document-type-editor-heading">
          <div className="document-type-title">
            <button className="icon-button" onClick={closeEditor} aria-label="Back to workflows"><ArrowLeft size={18} /></button>
            <div><h1>{draft.name || 'New workflow'}</h1><p>{saved ? `${saved.workflowCode} - ${lifecycleLabel(saved.lifecycleStatus)}` : 'Create a governed workflow definition'}</p></div>
          </div>
          <div className="heading-actions">
            {!isArchived && <button className="button" onClick={() => setGuidedOpen(true)}><Sparkles size={15} />{draft.graph.authoring?.guidedAnswers.length ? 'Modify guided setup' : 'Guided setup'}</button>}
            {!isArchived && saved && <button className="button" onClick={() => setArchiveTarget(saved)}><Archive size={15} />Archive</button>}
            <button className="button" disabled={isArchived || save.isPending || Boolean(localValidation) || !hasUnsavedChanges} onClick={() => save.mutate(normalizeDraft(draft))}><Save size={15} />{selectedId ? 'Save changes' : 'Save'}</button>
            <button className="button button--primary" disabled={isArchived || !saved?.draftVersion || hasUnsavedChanges || activate.isPending || save.isPending || requirementsAreDraftOnly(draft.graph)} onClick={() => saved && setActivationTarget(saved)}><Check size={15} />Activate</button>
          </div>
        </div>

        {(save.error || activate.error) && <div className="inline-error">{(save.error || activate.error)?.message}</div>}
        {isArchived && <div className="inline-notice">This workflow is archived and retained as a read-only audited record.</div>}
        {requirementsAreDraftOnly(draft.graph) && <div className="inline-notice">Finish the collection and review selections before activation. Configure external collection inside the External request card. Unsupported requirement bindings remain draft-only. Existing active revisions remain unchanged. <button type="button" className="button button--small" onClick={() => setSection('requirements')}>Open requirements</button></div>}
        <nav className="document-type-steps app-tabs" aria-label="Workflow editor" role="tablist">
          <Step section="details" active={section === 'details'} complete={Boolean(draft.name && draft.workflowCode)} label="Details" icon={Workflow} onClick={() => setSection('details')} />
          <Step section="rooms" active={section === 'rooms'} complete={draft.roomScope !== 'SelectedRooms' || draft.roomIds.length > 0} label="Room availability" icon={Boxes} onClick={() => setSection('rooms')} />
          <Step section="designer" active={section === 'designer'} complete={!validateGraphLocally(draft)} label="Designer" icon={GitBranch} onClick={() => setSection('designer')} />
          <Step section="requirements" active={section === 'requirements'} complete={false} label="Requirements (optional)" icon={FileCheck2} onClick={() => setSection('requirements')} />
          <Step section="review" active={section === 'review'} complete={!localValidation} label="Review & assign" icon={ShieldCheck} onClick={() => setSection('review')} />
        </nav>

        <section className="admin-panel document-type-editor workflow-editor" id={`workflow-editor-${section}-panel`} role="tabpanel" aria-labelledby={`workflow-editor-${section}-tab`}>
          {selectedId && definition.isLoading
            ? <div className="admin-loading">Loading workflow...</div>
            : <>
                {section === 'details' && <WorkflowDetails value={draft} codeLocked={Boolean(selectedId)} onChange={setDraft} />}
                {section === 'rooms' && <WorkflowRooms value={draft} rooms={workspace.bootstrap?.rooms || []} onChange={setDraft} />}
                {section === 'designer' && <WorkflowDesigner value={draft} readOnly={Boolean(isArchived)} onChange={setDraft} />}
                {section === 'requirements' && <WorkflowRequirementsPanel value={draft} readOnly={Boolean(isArchived)} onChange={setDraft} />}
                {section === 'review' && <WorkflowReview value={draft} definition={saved} versions={versions.data || []} localValidation={localValidation} />}
              </>}
        </section>
      </>}
    </section>

    <ActivationDialog
      definition={activationTarget}
      warnings={activationTarget ? workflowSafetyWarnings(activationTarget.roomScope, activationTarget.graph.nodes) : []}
      saving={activate.isPending}
      error={activate.error?.message}
      onOpenChange={open => { if (!open) setActivationTarget(undefined) }}
      onConfirm={() => activationTarget && activate.mutate(activationTarget)}
    />
    <ArchiveDialog
      definition={archiveTarget}
      saving={archive.isPending}
      error={archive.error?.message}
      onOpenChange={open => { if (!open) setArchiveTarget(undefined) }}
      onConfirm={() => archiveTarget && archive.mutate(archiveTarget)}
    />
    <GuidedWorkflowDialog open={guidedOpen} existingGraph={editing ? draft.graph : undefined} onOpenChange={setGuidedOpen} onAccept={(answers, result) => {
      if (!editing) {
        setSearchParams(current => { const next = new URLSearchParams(current); next.delete('workflow'); return next }, { replace: true })
        setSelectedId(undefined)
        setCreating(true)
      }
      setDraft(current => ({ ...current, workflowCode: selectedId ? current.workflowCode : codeFrom(answers.name), name: answers.name, description: result.plainLanguageSummary, graph: result.graph }))
      setSection('designer')
      setGuidedOpen(false)
      save.reset()
    }} />
  </AppShell>
}

const defaultGuidedAnswers = (): GuidedWorkflowGenerationRequest => ({
  version: 1,
  name: 'New approval workflow',
  triggerDescription: 'a document is created',
  collectionDescription: 'Collect and validate the required information',
  assignmentMode: 'Initiator',
  userIds: [],
  completionRule: 'AnyOne',
  approvalRequired: true,
  repeatWhenUnsuccessful: true,
  maximumIterations: 3,
  overallDeadline: 'P7D',
  maximumReminders: 0,
  incompleteAction: 'RequestCorrection',
  rejectedAction: 'HumanResolution',
  limitReachedAction: 'HumanResolution',
  completionDescription: 'Mark the workflow as complete',
})

type GuidedChoiceOption = { value: string; label: string }
const workflowNameChoices: GuidedChoiceOption[] = [
  { value: 'Document approval', label: 'Document approval' },
  { value: 'Information review and correction', label: 'Information review and correction' },
  { value: 'Document collection', label: 'Document collection' },
  { value: 'Request and response', label: 'Request and response' },
  { value: 'External status review', label: 'External status review' },
]
const triggerChoices: GuidedChoiceOption[] = [
  { value: 'a document is created', label: 'A document is created' },
  { value: 'an authorized person starts it manually', label: 'An authorized person starts it manually' },
]
const collectionChoices: GuidedChoiceOption[] = [
  { value: 'Collect and validate the required information', label: 'Collect and validate information' },
  { value: 'Collect and validate the required documents', label: 'Collect and validate documents' },
  { value: 'Review submitted work and request corrections', label: 'Review and correct submitted work' },
]
const completionChoices: GuidedChoiceOption[] = [
  { value: 'Mark the workflow as complete', label: 'Mark the Workflow complete' },
  { value: 'Mark the document as approved', label: 'Mark the document approved' },
  { value: 'Notify the person who started the workflow', label: 'Notify the person who started it' },
  { value: 'Send the completed work to the next process', label: 'Send the work to the next process' },
]

function GuidedWorkflowDialog({ open, existingGraph, onOpenChange, onAccept }: {
  open: boolean
  existingGraph?: Draft['graph']
  onOpenChange: (open: boolean) => void
  onAccept: (answers: GuidedWorkflowGenerationRequest, result: GuidedWorkflowGenerationResult) => void
}) {
  const workspace = useWorkspace()
  const [answers, setAnswers] = useState<GuidedWorkflowGenerationRequest>(defaultGuidedAnswers)
  const groups = useQuery({
    queryKey: ['guided-workflow-groups', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryGroupRecord[]>('/api/admin/repository-permissions/groups', signal),
    enabled: open,
  })
  const participants = useQuery({
    queryKey: ['guided-workflow-participants', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<SaasMemberRecord[]>('/admin/workflows/participants', signal),
    enabled: open,
  })
  const blocks = useQuery({
    queryKey: ['guided-workflow-blocks', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowBlockTemplate[]>('/admin/workflows/block-templates', signal),
    enabled: open,
  })
  const connections = useQuery({
    queryKey: ['guided-workflow-connections', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<IntegrationConnection[]>('/admin/integrations/connections', signal),
    enabled: open,
  })
  const generate = useMutation({
    mutationFn: (value: GuidedWorkflowGenerationRequest) => workspace.api.postJson<GuidedWorkflowGenerationResult>('/admin/workflows/guided-preview', { answers: value, existingGraph }),
  })
  const generateRef = useRef(generate)
  generateRef.current = generate
  useEffect(() => {
    if (!open) return
    const saved = existingGraph?.authoring?.guidedAnswers.find(answer => answer.questionKey === 'guided-setup')?.answerJson
    if (!saved) { setAnswers(defaultGuidedAnswers()); generateRef.current.reset(); return }
    try {
      const raw = JSON.parse(saved) as Record<string, unknown>
      const defaults = defaultGuidedAnswers()
      const restored = Object.fromEntries(Object.keys(defaults).map(key => [key, raw[key] ?? raw[key[0].toUpperCase() + key.slice(1)] ?? defaults[key as keyof GuidedWorkflowGenerationRequest]])) as unknown as GuidedWorkflowGenerationRequest
      setAnswers(restored)
    } catch { setAnswers(defaultGuidedAnswers()) }
    generateRef.current.reset()
  }, [open, existingGraph])
  const update = <K extends keyof GuidedWorkflowGenerationRequest,>(key: K, value: GuidedWorkflowGenerationRequest[K]) => {
    setAnswers(current => ({ ...current, [key]: value }))
    generate.reset()
  }
  const assignmentValue = answers.assignmentMode === 'Group' && answers.groupId
    ? `group:${answers.groupId}`
    : answers.assignmentMode === 'Users' && answers.userIds.length
      ? `user:${answers.userIds[0]}` : 'initiator'
  const updateAssignment = (value: string) => {
    if (value.startsWith('group:')) setAnswers(current => ({ ...current, assignmentMode: 'Group', groupId: value.slice(6), userIds: [], completionRule: 'AnyOne' }))
    else if (value.startsWith('user:')) setAnswers(current => ({ ...current, assignmentMode: 'Users', groupId: undefined, userIds: [value.slice(5)], completionRule: 'AnyOne' }))
    else setAnswers(current => ({ ...current, assignmentMode: 'Initiator', groupId: undefined, userIds: [], completionRule: 'AnyOne' }))
    generate.reset()
  }
  const collectionValue = answers.reusableBlockTemplateId ? `block:${answers.reusableBlockTemplateId}` : answers.collectionDescription
  const updateCollection = (value: string) => {
    if (value.startsWith('block:')) {
      const template = blocks.data?.find(block => block.templateId === value.slice(6))
      setAnswers(current => ({ ...current, reusableBlockTemplateId: template?.templateId, collectionDescription: template?.name || current.collectionDescription }))
    } else setAnswers(current => ({ ...current, reusableBlockTemplateId: undefined, collectionDescription: value }))
    generate.reset()
  }
  const selectedConnection = connections.data?.find(connection => connection.connectionId === answers.integrationConnectionId)
  const configuredOperations = selectedConnection
    ? Object.entries(((selectedConnection.settings as { workflowOperations?: Record<string, { displayName?: string }> }).workflowOperations || {}))
        .map(([key, operation]) => ({ key, label: operation?.displayName || key.split(/[._-]/).filter(Boolean).map(word => word[0].toUpperCase() + word.slice(1)).join(' ') }))
    : []
  const updateConnection = (connectionId: string) => {
    const connection = connections.data?.find(item => item.connectionId === connectionId)
    setAnswers(current => ({ ...current, integrationConnectionId: connectionId || undefined, integrationOperationKey: undefined, integrationDescription: connection?.displayName }))
    generate.reset()
  }
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog guided-workflow-dialog"><div className="dialog__title-row"><div><Dialog.Title>Describe your Workflow</Dialog.Title><Dialog.Description className="dialog__description">Answer familiar business questions. Contentverse will create a normal editable Workflow draft.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {!generate.data ? <div className="guided-question-list">
      <GuidedChoice question="1. What kind of Workflow do you want to create?" value={answers.name} options={workflowNameChoices} onChange={value => update('name', value)} />
      <GuidedChoice question="2. What starts this Workflow?" value={answers.triggerDescription} options={triggerChoices} onChange={value => update('triggerDescription', value)} />
      <label className="field"><span>3. What needs to happen first?</span><select value={collectionValue} onChange={event => updateCollection(event.target.value)}>{collectionChoices.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}{(blocks.data || []).length > 0 && <optgroup label="Your reusable blocks">{blocks.data!.map(block => <option key={block.templateId} value={`block:${block.templateId}`}>{block.name} ({block.content.nodes.length} steps)</option>)}</optgroup>}</select><small>Select a common action or one of your organization’s reusable blocks.</small></label>
      <label className="field"><span>4. Who should perform this action?</span><select value={assignmentValue} onChange={event => updateAssignment(event.target.value)}><option value="initiator">The person who starts the Workflow</option>{(groups.isLoading || participants.isLoading) && <option disabled>Loading tenant people and groups…</option>}<optgroup label="Groups">{(groups.data || []).filter(group => group.isActive).map(group => <option key={group.groupId} value={`group:${group.groupId}`}>{group.displayName}</option>)}</optgroup><optgroup label="People">{(participants.data || []).filter(person => person.status === 'Active').map(person => <option key={person.userId} value={`user:${person.userId}`}>{person.displayName} — {person.email}</option>)}</optgroup></select><small>{groups.error || participants.error ? 'Tenant people or groups could not be loaded. You may use the Workflow initiator now and change the assignment later.' : !groups.isLoading && !participants.isLoading && !(groups.data || []).some(group => group.isActive) && !(participants.data || []).some(person => person.status === 'Active') ? 'No active tenant people or groups are available. Add them in tenant administration, or assign this action to the Workflow initiator.' : 'Choose an actual tenant person or group. Contentverse stores its stable identifier.'}</small></label>
      {answers.assignmentMode === 'Group' && <label className="field"><span>5. How should this group complete the action?</span><select value={answers.completionRule} onChange={event => update('completionRule', event.target.value)}><option value="AnyOne">Anyone in the group can complete</option><option value="Everyone">Everyone in the group must complete</option><option value="Minimum">At least a selected number of people</option><option value="Percentage">A selected percentage of the group</option><option value="Sequential">Everyone, one person after another</option></select></label>}
      {answers.assignmentMode === 'Group' && answers.completionRule === 'Minimum' && <label className="field"><span>Minimum people</span><input type="number" min="1" value={answers.minimumCompletions || 1} onChange={event => update('minimumCompletions', Number(event.target.value))} /></label>}
      {answers.assignmentMode === 'Group' && answers.completionRule === 'Percentage' && <label className="field"><span>Required percentage</span><select value={answers.requiredPercentage || 50} onChange={event => update('requiredPercentage', Number(event.target.value))}><option value={25}>25%</option><option value={50}>50%</option><option value={67}>Two thirds (67%)</option><option value={75}>75%</option><option value={100}>100%</option></select></label>}
      <label className="field"><span>6. Is approval required?</span><select value={answers.approvalRequired ? 'yes' : 'no'} onChange={event => update('approvalRequired', event.target.value === 'yes')}><option value="yes">Yes — create Approved and Rejected routes</option><option value="no">No — continue after the action is completed</option></select></label>
      {answers.approvalRequired && <label className="field"><span>What should happen when approval is rejected?</span><select value={answers.rejectedAction} onChange={event => update('rejectedAction', event.target.value)}><option value="HumanResolution">Assign it for human resolution</option><option value="NotifyAndEnd">Notify the requester and end the Workflow</option></select></label>}
      <label className="field"><span>7. Should incomplete or unsuccessful work repeat?</span><select value={answers.repeatWhenUnsuccessful ? 'yes' : 'no'} onChange={event => update('repeatWhenUnsuccessful', event.target.value === 'yes')}><option value="yes">Yes — repeat safely with limits</option><option value="no">No — do not repeat</option></select></label>
      {answers.repeatWhenUnsuccessful && <><label className="field"><span>What should happen when work is incomplete?</span><select value={answers.incompleteAction} onChange={event => update('incompleteAction', event.target.value)}><option value="RequestCorrection">Request missing or corrected information</option><option value="AssignReview">Assign the incomplete work for review</option></select></label><label className="field"><span>8. How many repeat attempts are allowed?</span><select value={answers.maximumIterations} onChange={event => update('maximumIterations', Number(event.target.value))}><option value={1}>1 attempt</option><option value={2}>2 attempts</option><option value={3}>3 attempts (recommended)</option><option value={5}>5 attempts</option><option value={10}>10 attempts</option></select></label><label className="field"><span>9. When must repeating stop?</span><select value={answers.overallDeadline} onChange={event => update('overallDeadline', event.target.value)}><option value="P1D">After 1 day</option><option value="P3D">After 3 days</option><option value="P7D">After 7 days (recommended)</option><option value="P14D">After 14 days</option><option value="P30D">After 30 days</option></select></label><label className="field"><span>Wait between attempts</span><select value={answers.delayBetweenIterations || ''} onChange={event => update('delayBetweenIterations', event.target.value || undefined)}><option value="">Do not wait</option><option value="PT1H">1 hour</option><option value="PT4H">4 hours</option><option value="P1D">1 day</option><option value="P3D">3 days</option></select></label><label className="field"><span>10. When should reminders be sent?</span><select value={answers.reminderInterval || ''} onChange={event => { const value = event.target.value; setAnswers(current => ({ ...current, reminderInterval: value || undefined, maximumReminders: value ? Math.max(current.maximumReminders, 3) : 0 })); generate.reset() }}><option value="">Do not send reminders</option><option value="PT4H">Every 4 hours</option><option value="P1D">Every day</option><option value="P3D">Every 3 days</option><option value="P7D">Every week</option></select></label>{answers.reminderInterval && <label className="field"><span>Maximum reminders</span><select value={answers.maximumReminders} onChange={event => update('maximumReminders', Number(event.target.value))}><option value={1}>1 reminder</option><option value={2}>2 reminders</option><option value={3}>3 reminders</option><option value={5}>5 reminders</option><option value={10}>10 reminders</option></select></label>}<label className="field"><span>What happens when the repeat limit or deadline is reached?</span><select value={answers.limitReachedAction} onChange={event => update('limitReachedAction', event.target.value)}><option value="HumanResolution">Assign it for human resolution</option><option value="Escalate">Escalate unresolved work</option></select></label></>}
      <label className="field"><span>11. What integration is required?</span><select value={answers.integrationConnectionId || ''} onChange={event => updateConnection(event.target.value)}><option value="">No external system</option>{(connections.data || []).filter(connection => connection.status === 'Active').map(connection => <option key={connection.connectionId} value={connection.connectionId}>{connection.displayName} ({connection.providerCode})</option>)}</select><small>Only active connections from this organization are shown.</small></label>
      {answers.integrationConnectionId && <label className="field"><span>What should the integration do?</span><select value={answers.integrationOperationKey || ''} onChange={event => update('integrationOperationKey', event.target.value || undefined)}><option value="">Choose a configured operation</option>{configuredOperations.map(operation => <option key={operation.key} value={operation.key}>{operation.label}</option>)}</select>{configuredOperations.length === 0 && <small>This connection has no configured Workflow operations. Configure one under Integrations before using it here.</small>}</label>}
      <GuidedChoice question="12. What marks the Workflow as complete?" value={answers.completionDescription} options={completionChoices} onChange={value => update('completionDescription', value)} />
    </div> : <section className="guided-workflow-preview"><div className="marketplace-update-preservation"><ShieldCheck size={18} /><span><strong>What will happen?</strong><pre>{generate.data.plainLanguageSummary}</pre></span></div>{generate.data.validationErrors.length > 0 && <div className="workflow-validation-list"><span>Settings that need attention</span>{generate.data.validationErrors.map(error => <div key={`${error.code}:${error.path}`}><AlertTriangle size={14} /><p><strong>{error.message}</strong><small>{error.path}</small></p></div>)}</div>}</section>}
    {generate.error && <p className="form-error">{generate.error.message}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close>{generate.data ? <><button className="button" onClick={() => generate.reset()}>Modify answers</button><button className="button button--primary" disabled={generate.data.validationErrors.length > 0} onClick={() => onAccept(answers, generate.data!)}>{existingGraph?.authoring?.guidedAnswers.length ? 'Apply regenerated draft' : 'Use this Workflow'}</button></> : <button className="button button--primary" disabled={generate.isPending || !answers.name.trim() || !answers.triggerDescription.trim() || !answers.collectionDescription.trim() || !answers.completionDescription.trim() || (answers.assignmentMode === 'Group' && !answers.groupId) || (answers.assignmentMode === 'Users' && !answers.userIds.length) || (Boolean(answers.integrationConnectionId) && !answers.integrationOperationKey)} onClick={() => generate.mutate(answers)}>{generate.isPending ? 'Generating...' : existingGraph?.authoring?.guidedAnswers.length ? 'Regenerate preview' : 'Generate draft'}</button>}</div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function GuidedChoice({ question, value, options, onChange }: {
  question: string
  value: string
  options: GuidedChoiceOption[]
  onChange: (value: string) => void
}) {
  return <label className="field"><span>{question}</span><select value={options.some(option => option.value === value) ? value : options[0]?.value} onChange={event => onChange(event.target.value)}>{options.map(option => <option key={`${question}:${option.value}`} value={option.value}>{option.label}</option>)}</select><small>Choose the closest option. You can rename and fine-tune the generated steps in the Designer.</small></label>
}

function WorkflowDetails({ value, codeLocked, onChange }: { value: Draft; codeLocked: boolean; onChange: (value: Draft) => void }) {
  return <div className="document-type-section">
    <SectionHeading icon={Workflow} title="Basic details" detail="Name the workflow and set its permanent integration code." />
    <div className="document-type-form">
      <div className="form-grid">
        <label className="field"><span>Name</span><input value={value.name} onChange={event => onChange({ ...value, name: event.target.value })} placeholder="Invoice approval" maxLength={160} /></label>
        <label className="field"><span>Permanent workflow code</span><input value={value.workflowCode} disabled={codeLocked} onChange={event => onChange({ ...value, workflowCode: codeFrom(event.target.value) })} placeholder="invoice-approval" maxLength={80} /><small>Used by integrations and cannot change after creation.</small></label>
      </div>
      <label className="field"><span>Description <small>Optional</small></span><textarea value={value.description || ''} onChange={event => onChange({ ...value, description: event.target.value })} placeholder="Routes invoices through review and approval based on amount" maxLength={1000} /></label>
    </div>
  </div>
}

function TriggerConfiguration({ node, readOnly, onChange }: { node: WorkflowNodeDefinition; readOnly: boolean; onChange: (node: WorkflowNodeDefinition) => void }) {
  const config = node.configuration
  const mode = config.triggerMode || 'Automatic'
  const updateMode = (triggerMode: string) => onChange({ ...node, configuration: {
    ...config, triggerMode, triggerEvent: 'DocumentCreated',
    ...(triggerMode === 'Conditional' ? { triggerCondition: config.triggerCondition || serializeCondition(newConditionGroup()) } : { triggerCondition: '' }),
    ...(triggerMode === 'Manual' ? { manualStartPermission: config.manualStartPermission || 'RoomMembers' } : {}),
  } })
  return <div className="workflow-trigger-configuration">
    <div className="workflow-trigger-options">
      <ScopeOption checked={mode === 'Automatic'} title="Automatic start" detail="Start immediately after a document using the assigned Document Type is created." onChange={() => { if (!readOnly) updateMode('Automatic') }} />
      <ScopeOption checked={mode === 'Conditional'} title="Conditional start" detail="Evaluate administrator-defined metadata and document rules after creation." onChange={() => { if (!readOnly) updateMode('Conditional') }} />
      <ScopeOption checked={mode === 'Manual'} title="Manual start" detail="Create the document without starting; an authorized user starts it later." onChange={() => { if (!readOnly) updateMode('Manual') }} />
    </div>
    {mode === 'Conditional' && <section className="workflow-trigger-condition"><div><strong>Start only when</strong><small>The document creator enters normal metadata; Contentverse evaluates these rules internally after the document is saved.</small></div><ConditionEditor value={config.triggerCondition} readOnly={readOnly} allowDefault={false} onChange={triggerCondition => onChange({ ...node, configuration: { ...config, triggerMode: mode, triggerEvent: 'DocumentCreated', triggerCondition } })} /></section>}
{mode === 'Manual' && <label className="field workflow-trigger-permission"><span>Who can start this workflow?</span><select disabled={readOnly} value={config.manualStartPermission || 'RoomMembers'} onChange={event => onChange({ ...node, configuration: { ...config, triggerMode: mode, triggerEvent: 'DocumentCreated', manualStartPermission: event.target.value } })}><option value="RoomMembers">Any member with document access</option><option value="DocumentManagers">Document managers</option>{config.manualStartPermission === 'TenantAdministrators' && <option value="TenantAdministrators" disabled>Previous policy — choose a new option</option>}</select><small>The user must also have access to the document's room.</small></label>}
    <label className="field"><span>Who can terminate a running workflow?</span><select disabled={readOnly} value={config.terminationPolicy || 'TenantAdministrators'} onChange={event => onChange({ ...node, configuration: { ...config, terminationPolicy: event.target.value } })}><option value="Disabled">Nobody</option><option value="Initiator">Workflow initiator</option><option value="Participants">Initiator and workflow participants</option>{(config.terminationPolicy || 'TenantAdministrators') === 'TenantAdministrators' && <option value="TenantAdministrators" disabled>Previous policy — choose a new option</option>}</select><small>Termination is permission-checked by the API and retained in audit history.</small></label>
    {(config.terminationPolicy || 'TenantAdministrators') !== 'Disabled' && <label className="field"><span>Termination reason</span><select disabled={readOnly} value={config.terminationReasonRequirement || 'Required'} onChange={event => onChange({ ...node, configuration: { ...config, terminationReasonRequirement: event.target.value } })}><option value="Required">Required</option><option value="Optional">Optional</option></select></label>}
    <div className="workflow-trigger-summary"><CircleDot size={15} /><span><strong>Document created</strong><small>{triggerSummaryFromNode(node)}</small></span></div>
  </div>
}

function WorkflowRooms({ value, rooms, onChange }: { value: Draft; rooms: { roomId: string; displayName: string; status: string }[]; onChange: (value: Draft) => void }) {
  const setScope = (roomScope: WorkflowRoomScope) => onChange({ ...value, roomScope, roomIds: roomScope === 'SelectedRooms' ? value.roomIds : [] })
  const toggle = (roomId: string) => onChange({ ...value, roomIds: value.roomIds.includes(roomId) ? value.roomIds.filter(id => id !== roomId) : [...value.roomIds, roomId] })
  return <div className="document-type-section">
    <SectionHeading icon={Boxes} title="Room availability" detail="Choose where this workflow can be assigned to document types." />
    <div className="document-type-form"><div className="scope-options">
      <ScopeOption checked={value.roomScope === 'AllRooms'} title="All current and future rooms" detail="The workflow can be assigned to document types available throughout the organization." onChange={() => setScope('AllRooms')} />
      <div className={`scope-option-group${value.roomScope === 'SelectedRooms' ? ' is-selected' : ''}`}>
        <ScopeOption checked={value.roomScope === 'SelectedRooms'} title="Selected rooms" detail="The workflow can be used only where all selected rooms are covered." onChange={() => setScope('SelectedRooms')} />
        {value.roomScope === 'SelectedRooms' && <div className="room-scope-list">
          <div className="room-scope-list__header"><strong>Select rooms</strong><small>{value.roomIds.length} selected</small></div>
          {rooms.filter(room => room.status === 'Active').map(room => <label key={room.roomId}><input type="checkbox" checked={value.roomIds.includes(room.roomId)} onChange={() => toggle(room.roomId)} /><span>{room.displayName}</span></label>)}
          {!rooms.some(room => room.status === 'Active') && <p className="field-empty">Create an active room before selecting this scope.</p>}
        </div>}
      </div>
      <ScopeOption checked={value.roomScope === 'OrganizationTemplate'} title="Organization template only" detail="Keep the workflow centrally managed without allowing document type assignment." onChange={() => setScope('OrganizationTemplate')} />
    </div></div>
  </div>
}

type WorkflowFlowData = Record<string, unknown> & {
  definition: WorkflowNodeDefinition
  label: string
  icon: ComponentType<{ size?: number }>
  readOnly: boolean
  pending: boolean
  onSourceClick: (nodeId: string, route?: string) => void
  onTargetClick: (nodeId: string) => void
  onQuickAdd: (nodeId: string) => void
  block?: WorkflowBlockInstance
  onExpandBlock?: (blockId: string) => void
}
type WorkflowFlowNode = Node<WorkflowFlowData, 'workflow'>
const workflowNodeTypes = { workflow: WorkflowCanvasNode }

type WorkflowRouteEdgeData = Record<string, unknown> & {
  waypoints: { x: number; y: number }[]
  readOnly: boolean
  onChangeWaypoints: (waypoints: { x: number; y: number }[], remember?: boolean) => void
}
type WorkflowRouteEdge = Edge<WorkflowRouteEdgeData, 'workflowRoute'>
const workflowEdgeTypes = { workflowRoute: WorkflowRoutedEdge }

function smoothRoutePath(points: { x: number; y: number }[]) {
  if (points.length < 2) return ''
  let path = `M ${points[0].x},${points[0].y}`
  for (let index = 0; index < points.length - 1; index++) {
    const previous = points[Math.max(0, index - 1)]
    const current = points[index]
    const next = points[index + 1]
    const following = points[Math.min(points.length - 1, index + 2)]
    const first = { x: current.x + (next.x - previous.x) / 6, y: current.y + (next.y - previous.y) / 6 }
    const second = { x: next.x - (following.x - current.x) / 6, y: next.y - (following.y - current.y) / 6 }
    path += ` C ${first.x},${first.y} ${second.x},${second.y} ${next.x},${next.y}`
  }
  return path
}

function WorkflowRoutedEdge({ id, sourceX, sourceY, targetX, targetY, sourcePosition, targetPosition, markerEnd, style, label, selected, data }: EdgeProps<WorkflowRouteEdge>) {
  const { screenToFlowPosition } = useReactFlow()
  const waypoints = data?.waypoints || []
  const automatic = getBezierPath({ sourceX, sourceY, targetX, targetY, sourcePosition, targetPosition })
  const route = [{ x: sourceX, y: sourceY }, ...waypoints, { x: targetX, y: targetY }]
  const path = waypoints.length ? smoothRoutePath(route) : automatic[0]
  const middle = waypoints.length ? route[Math.floor(route.length / 2)] : { x: automatic[1], y: automatic[2] }
  const beginDrag = (index: number, event: ReactPointerEvent<HTMLButtonElement>) => {
    if (data?.readOnly) return
    event.preventDefault()
    event.stopPropagation()
    const move = (pointer: PointerEvent) => {
      const position = screenToFlowPosition({ x: pointer.clientX, y: pointer.clientY })
      data?.onChangeWaypoints(waypoints.map((point, pointIndex) => pointIndex === index ? position : point), false)
    }
    const finish = () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', finish)
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', finish)
  }
  const beginRouteDrag = (event: ReactPointerEvent<SVGPathElement>) => {
    if (!data || data.readOnly) return
    const origin = { x: event.clientX, y: event.clientY }
    let activeIndex = -1
    let working = [...waypoints]
    let moved = false
    const move = (pointer: PointerEvent) => {
      if (!moved && Math.hypot(pointer.clientX - origin.x, pointer.clientY - origin.y) < 4) return
      const position = screenToFlowPosition({ x: pointer.clientX, y: pointer.clientY })
      if (!moved) {
        moved = true
        const nearest = working.reduce((best, point, index) => {
          const distance = Math.hypot(point.x - position.x, point.y - position.y)
          return distance < best.distance ? { index, distance } : best
        }, { index: -1, distance: Number.POSITIVE_INFINITY })
        if (nearest.distance <= 28) activeIndex = nearest.index
        else if (working.length < 8) { working = [...working, position]; activeIndex = working.length - 1 }
        else activeIndex = nearest.index
      }
      if (activeIndex < 0) return
      working = working.map((point, index) => index === activeIndex ? position : point)
      data.onChangeWaypoints(working, false)
    }
    const finish = () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', finish)
      if (moved && activeIndex >= 0) data.onChangeWaypoints(working, true)
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', finish)
  }
  return <>
    <BaseEdge id={id} path={path} markerEnd={markerEnd} style={style} />
    <path d={path} className="workflow-edge-drag-path" onPointerDown={beginRouteDrag} />
    <EdgeLabelRenderer>
      {label && <div className="workflow-edge-label nopan nodrag" style={{ transform: `translate(-50%, -50%) translate(${middle.x}px,${middle.y}px)` }}>{label}</div>}
      {selected && !data?.readOnly && <div className="workflow-edge-routing-tools nopan nodrag" style={{ transform: `translate(-50%, -50%) translate(${middle.x}px,${middle.y + 24}px)` }}><span>Drag the line to reroute</span>{waypoints.length > 0 && <button onClick={event => { event.stopPropagation(); data?.onChangeWaypoints([], true) }}>Reset</button>}</div>}
      {selected && waypoints.map((point, index) => <button key={`${id}:waypoint:${index}`} className="workflow-edge-waypoint nopan nodrag" style={{ transform: `translate(-50%, -50%) translate(${point.x}px,${point.y}px)` }} onPointerDown={event => beginDrag(index, event)} aria-label={`Move edge bend ${index + 1}`} title="Drag to reroute this connection" />)}
    </EdgeLabelRenderer>
  </>
}

function WorkflowCanvasNode({ data, selected }: NodeProps<WorkflowFlowNode>) {
  const Icon = data.icon
  const node = data.definition
  if (data.block?.blockType === internalWorkType) return <div className={`workflow-node workflow-condition-node${selected ? ' is-selected' : ''}`}>
    <Handle type="target" position={Position.Left} className="workflow-handle workflow-handle--target" onClick={event => { event.stopPropagation(); data.onTargetClick(`block:${data.block!.blockInstanceId}`) }} />
    <div className="workflow-condition-node__type"><span><Hand size={14} />Internal work</span><b>{data.block.configuration.mode}</b></div>
    <strong>{data.block.name}</strong><small>{data.block.configuration.summary}</small>
    <button className="button button--small nodrag" onClick={event => { event.stopPropagation(); data.onExpandBlock?.(data.block!.blockInstanceId) }}>Expand steps</button>
    <div className="workflow-condition-node__routes">{(data.block.configuration.mode === 'Task' ? ['Completed'] : ['Approved', 'Rejected']).map(route => <div className="workflow-route-wrap" key={route}><button className="workflow-route nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(`block:${data.block!.blockInstanceId}`, route) }}>{route === 'Completed' ? 'When complete' : route === 'Approved' ? 'If approved' : 'If rejected'}</button><Handle id={`repeat-${route}`} type="source" position={Position.Right} className="workflow-route-handle" /></div>)}</div>
  </div>
  if (data.block) return <div className={`workflow-node workflow-block-node${selected ? ' is-selected' : ''}`}>
    <Handle type="target" position={Position.Left} className="workflow-handle workflow-handle--target" onClick={event => { event.stopPropagation(); data.onTargetClick(`block:${data.block!.blockInstanceId}`) }} />
    <span><Boxes size={18} /></span><span><strong>{data.block.name}</strong><small>{data.block.configuration.summary || `${data.block.nodeIds.length} reusable steps`}</small><em>{data.block.nodeIds.length} editable steps inside</em></span>
    <button className="button button--small nodrag" onClick={event => { event.stopPropagation(); data.onExpandBlock?.(data.block!.blockInstanceId) }}>Expand</button>
    <Handle type="source" position={Position.Right} className="workflow-handle workflow-handle--source" onClick={event => { event.stopPropagation(); data.onSourceClick(`block:${data.block!.blockInstanceId}`) }} />
  </div>
  const isDecision = node.nodeType === 'Decision' || node.nodeType === 'RepeatUntil'
  if (isDecision) {
    const repeat = node.nodeType === 'RepeatUntil'
    const attempts = node.configuration.maximumIterations || '3'
    const deadline = friendlyDuration(node.configuration.overallDeadline || 'P7D')
    return <div className={`workflow-node workflow-condition-node${repeat ? ' workflow-condition-node--repeat' : ''}${selected ? ' is-selected' : ''}${data.pending ? ' is-connecting' : ''}`}>
      <Handle id="condition-input" type="target" position={Position.Left} className="workflow-handle workflow-handle--target" onClick={event => { event.stopPropagation(); data.onTargetClick(node.nodeId) }} />
      {repeat && <Handle id="condition-return" type="target" position={Position.Left} className="workflow-handle workflow-handle--return" onClick={event => { event.stopPropagation(); data.onTargetClick(node.nodeId) }} />}
      <div className="workflow-condition-node__type"><span><Icon size={14} />Condition</span>{repeat && <b>Safe repeat</b>}</div>
      <strong>{node.name}</strong>
      <small>{repeat ? 'Choose what happens when the answer is Yes or No.' : node.configuration.description || 'Routes work using plain-language conditions.'}</small>
      {repeat ? <>
        <div className="workflow-condition-node__routes">
          <div className="workflow-route-wrap workflow-route-wrap--yes"><button className="workflow-route workflow-route--yes nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId, 'Satisfied') }}><b>Yes</b><span>Continue forward</span></button><Handle id="repeat-Satisfied" type="source" position={Position.Right} className="workflow-route-handle workflow-route-handle--satisfied" /></div>
          <div className="workflow-route-wrap workflow-route-wrap--no"><button className="workflow-route workflow-route--no nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId, 'Repeat') }}><b>No</b><span>Start repeat steps</span></button><Handle id="repeat-Repeat" type="source" position={Position.Right} className="workflow-route-handle workflow-route-handle--repeat" /></div>
        </div>
        <div className="workflow-condition-node__policy"><RefreshCw size={11} /><span>Up to {attempts} attempts · {deadline}</span></div>
        <div className="workflow-condition-node__exceptions">
          <div><button className="nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId, 'LimitReached') }}>Maximum attempts reached</button><Handle id="repeat-LimitReached" type="source" position={Position.Right} className="workflow-route-handle" /></div>
          <div><button className="nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId, 'TimedOut') }}>Time ran out</button><Handle id="repeat-TimedOut" type="source" position={Position.Right} className="workflow-route-handle" /></div>
          <div><button className="nodrag" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId, 'NeedsAttention') }}>Something went wrong</button><Handle id="repeat-NeedsAttention" type="source" position={Position.Right} className="workflow-route-handle" /></div>
        </div>
        <div className="workflow-condition-node__return"><span>↩ Return input — connect the last repeat step here</span></div>
      </> : <>
        <div className="workflow-condition-node__policy"><Split size={11} /><span>Named conditional routes</span></div>
        <Handle type="source" position={Position.Right} className="workflow-handle workflow-handle--source" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId) }} />
      </>}
    </div>
  }
  return <div className={`workflow-node workflow-node--${node.nodeType.toLowerCase()}${selected ? ' is-selected' : ''}${data.pending ? ' is-connecting' : ''}`}>
    {node.nodeType !== 'Start' && <Handle type="target" position={Position.Left} className="workflow-handle workflow-handle--target" onClick={event => { event.stopPropagation(); data.onTargetClick(node.nodeId) }} />}
    <span><Icon size={16} /></span><span><strong>{node.name}</strong><small>{data.label}</small></span>
    {node.nodeType !== 'End' && <>
      <Handle type="source" position={Position.Right} className="workflow-handle workflow-handle--source" onClick={event => { event.stopPropagation(); data.onSourceClick(node.nodeId) }} />
      {!data.readOnly && <button className="workflow-node-quick-add nodrag" onClick={event => { event.stopPropagation(); data.onQuickAdd(node.nodeId) }} aria-label={`Add a step after ${node.name}`}><Plus size={11} /></button>}
    </>}
  </div>
}

function PaletteNode({ item, readOnly, onAdd }: {
  item: typeof nodeCatalog[number]
  readOnly: boolean
  onAdd: (type: WorkflowNodeType) => void
}) {
  return <button draggable={!readOnly} disabled={readOnly} onDragStart={event => {
    event.dataTransfer.setData('application/contentverse-workflow-node', item.type)
    event.dataTransfer.effectAllowed = 'move'
  }} onClick={() => onAdd(item.type)}><span><item.icon size={16} /></span><span><strong>{item.label}</strong><small>{item.detail}</small></span><Plus size={13} /></button>
}

function advancedNodeDefaults(type: WorkflowNodeType): Record<string, string> {
  switch (type) {
    case 'ExternalRequest': return { [externalSetupKey]: JSON.stringify(newExternalRequestSetup()) }
    case 'EvidenceRequirement': return { minimumFileCount: '1', maximumFileCount: '1' }
    case 'RequestCorrection': return { maximumReminders: '3', maximumCorrectionRounds: '2' }
    case 'SlaGate': return { dueDuration: 'P3D' }
    default: return {}
  }
}

function WorkflowDesigner({ value, readOnly, onChange }: { value: Draft; readOnly: boolean; onChange: (value: Draft) => void }) {
  return <ReactFlowProvider><WorkflowDesignerInner value={value} readOnly={readOnly} onChange={onChange} /></ReactFlowProvider>
}

function WorkflowDesignerInner({ value, readOnly, onChange }: { value: Draft; readOnly: boolean; onChange: (value: Draft) => void }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [selectedNodeId, setSelectedNodeId] = useState<string>()
  const [selectedEdgeId, setSelectedEdgeId] = useState<string>()
  const [connectFrom, setConnectFrom] = useState<{ nodeId: string; route?: string }>()
  const [keyboardTargetId, setKeyboardTargetId] = useState<string>()
  const [simulationJson, setSimulationJson] = useState('{\n  "metadata.amount": "1250",\n  "task.outcome": "Approved",\n  "insurance.decision.outcome": "ManualReview"\n}')
  const [simulationInputError, setSimulationInputError] = useState<string>()
  const [requirementScenario, setRequirementScenario] = useState('AcceptAll')
  const [expandedBlockIds, setExpandedBlockIds] = useState<Set<string>>(new Set())
  const [saveBlockOpen, setSaveBlockOpen] = useState(false)
  const [blockName, setBlockName] = useState('')
  const [blockDescription, setBlockDescription] = useState('')
  const [blockNodeIds, setBlockNodeIds] = useState<Set<string>>(new Set())
  const undoStack = useRef<Draft['graph'][]>([])
  const redoStack = useRef<Draft['graph'][]>([])
  const dragStart = useRef<Draft['graph'] | undefined>(undefined)
  const [, refreshHistory] = useState(0)
  const { screenToFlowPosition, fitView } = useReactFlow()
  const participants = useQuery({
    queryKey: ['workflow-participants', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<SaasMemberRecord[]>('/admin/workflows/participants', signal),
  })
  const blockTemplates = useQuery({
    queryKey: ['workflow-block-templates', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowBlockTemplate[]>('/admin/workflows/block-templates', signal),
  })
  const assignmentGroups = useQuery({
    queryKey: ['workflow-assignment-groups', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryGroupRecord[]>('/api/admin/repository-permissions/groups', signal),
  })
  const generationTemplates = useQuery({
    queryKey: ['workflow-generation-templates', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowGenerationTemplate[]>('/api/forms/templates', signal),
    enabled: value.graph.nodes.some(node => node.nodeType === 'GenerateDocument'),
  })
  const integrationConnections = useQuery({
    queryKey: ['workflow-integration-connections', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<IntegrationConnection[]>('/admin/integrations/connections', signal),
    enabled: value.graph.nodes.some(node => ['RequestSignature', 'IntegrationAction', 'WebhookApiCall'].includes(node.nodeType)),
  })
  const insuranceDecisionPolicies = useQuery({
    queryKey: ['workflow-insurance-decision-policies', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceClaimDecisionPolicy[]>(
      '/admin/integrations/insurance-claim-decisions/policies', signal),
    enabled: value.graph.nodes.some(node => node.nodeType === 'InsuranceClaimDecision'),
  })
  const simulate = useMutation({
    mutationFn: (context: Record<string, string | null>) => workspace.api.postJson<WorkflowSimulationResult>('/admin/workflows/simulate', { graph: value.graph, context, requirementScenario }),
  })
  const problems = designerProblems(value).map(problem => { const block = value.graph.authoring?.blocks.find(b => b.nodeIds.includes(problem.nodeId || '')); return block?.blockType === internalWorkType && !expandedBlockIds.has(block.blockInstanceId) ? { ...problem, nodeId: `block:${block.blockInstanceId}` } : problem })
  const runSimulation = () => {
    try {
      const context = JSON.parse(simulationJson) as Record<string, string | null>
      setSimulationInputError(undefined)
      simulate.mutate(context)
    } catch { setSimulationInputError('Enter a valid JSON object with simulation field values.') }
  }
  const selected = value.graph.nodes.find(node => node.nodeId === selectedNodeId)
  const selectedInternalBlock = value.graph.authoring?.blocks.find(block => block.blockType === internalWorkType && `block:${block.blockInstanceId}` === selectedNodeId)
  const incoming = selected ? value.graph.edges.filter(edge => edge.targetNodeId === selected.nodeId) : []
  const outgoing = selected ? value.graph.edges.filter(edge => edge.sourceNodeId === selected.nodeId) : []

  const setGraph = (graph: Draft['graph'], remember = true) => {
    if (remember) { undoStack.current.push(structuredClone(value.graph)); redoStack.current = []; refreshHistory(item => item + 1) }
    onChange({ ...value, graph })
  }
  const blocks = value.graph.authoring?.blocks || []
  const selectedBlockNodes = value.graph.nodes.filter(node => blockNodeIds.has(node.nodeId))
  const selectedBlockEdges = value.graph.edges.filter(edge => blockNodeIds.has(edge.sourceNodeId) && blockNodeIds.has(edge.targetNodeId))
  const blockEntryCandidates = selectedBlockNodes.filter(node => value.graph.edges.some(edge => edge.targetNodeId === node.nodeId && !blockNodeIds.has(edge.sourceNodeId)) || !selectedBlockEdges.some(edge => edge.targetNodeId === node.nodeId))
  const blockExitCandidates = selectedBlockNodes.filter(node => value.graph.edges.some(edge => edge.sourceNodeId === node.nodeId && !blockNodeIds.has(edge.targetNodeId)) || !selectedBlockEdges.some(edge => edge.sourceNodeId === node.nodeId))
  const saveBlock = useMutation({
    mutationFn: () => workspace.api.postJson<WorkflowBlockTemplate>('/admin/workflows/block-templates', {
      templateCode: `${codeFrom(blockName)}-${Date.now().toString(36)}`,
      name: blockName,
      description: blockDescription || undefined,
      content: { nodes: selectedBlockNodes, edges: selectedBlockEdges, entryNodeId: blockEntryCandidates[0]?.nodeId, exitNodeIds: blockExitCandidates.map(node => node.nodeId) },
    }),
    onSuccess: async template => {
      const block: WorkflowBlockInstance = {
        blockInstanceId: crypto.randomUUID(), blockType: `tenant-template:${template.templateId}`,
        blockVersion: template.version, name: template.name, nodeIds: selectedBlockNodes.map(node => node.nodeId),
        entryNodeId: template.content.entryNodeId, exitNodeIds: template.content.exitNodeIds,
        configuration: { templateId: template.templateId, templateCode: template.templateCode },
      }
      const authoring = value.graph.authoring || { version: 1, guidedAnswers: [], blocks: [], generatedFingerprints: {} }
      setGraph({ ...value.graph, authoring: { ...authoring, blocks: [...authoring.blocks, block] } })
      setSaveBlockOpen(false); setBlockName(''); setBlockDescription(''); setBlockNodeIds(new Set())
      await queryClient.invalidateQueries({ queryKey: ['workflow-block-templates'] })
    },
  })
  const resolveSource = (nodeId: string) => blocks.find(block => `block:${block.blockInstanceId}` === nodeId)?.exitNodeIds[0] || nodeId
  const resolveTarget = (nodeId: string) => blocks.find(block => `block:${block.blockInstanceId}` === nodeId)?.entryNodeId || nodeId
  const connect = (source: string, target: string, route?: string) => {
    source = resolveSource(source)
    target = resolveTarget(target)
    if (readOnly || source === target || value.graph.edges.some(edge => edge.sourceNodeId === source && edge.targetNodeId === target && (!route || edge.label === route))) return
    const flowEdges = toFlowEdges(value.graph.edges, value.graph.nodes)
    const next = addEdge({ source, target, sourceHandle: route ? `repeat-${route}` : null, targetHandle: null }, flowEdges)
    const added = next.find(edge => !flowEdges.some(current => current.id === edge.id))
    if (added) setGraph(value.graph.nodes.find(n => n.nodeId === source)?.nodeType === 'RepeatUntil' && route ? setRepeatRoute(value.graph, source, route, target) : { ...value.graph, edges: [...value.graph.edges, { edgeId: crypto.randomUUID(), sourceNodeId: source, targetNodeId: target, label: route }] })
    setConnectFrom(undefined)
  }
  const insertInternalWork = (position = { x: 100 + (value.graph.nodes.length % 4) * 250, y: 100 + Math.floor(value.graph.nodes.length / 4) * 150 }) => {
    if (readOnly) return
    const result = addInternalWork(value.graph, position)
    setGraph(result.graph); setSelectedNodeId(`block:${result.block.blockInstanceId}`)
  }
  const addNode = (type: WorkflowNodeType, position?: { x: number; y: number }, sourceNodeId?: string) => {
    if (readOnly) return
    const number = value.graph.nodes.filter(node => node.nodeType === type).length + 1
    const source = sourceNodeId ? value.graph.nodes.find(node => node.nodeId === sourceNodeId) : undefined
    const catalogItem = nodeCatalog.find(item => item.type === type)
    const keyBase = codeFrom(catalogItem?.label || type)
    const node: WorkflowNodeDefinition = {
      nodeId: crypto.randomUUID(), nodeKey: `${keyBase}-${number}`,
      name: type === 'RepeatUntil' ? 'Is the work complete?' : catalogItem?.label || type, nodeType: type,
      positionX: position?.x ?? (source ? source.positionX + 220 : 70 + (value.graph.nodes.length % 5) * 175),
      positionY: position?.y ?? (source ? source.positionY : 70 + Math.floor(value.graph.nodes.length / 5) * 115),
      configuration: type === 'HumanTask' || type === 'Approval'
        ? { assignmentMode: 'Initiator', completionRule: 'AnyOne', rejectionRule: 'AnyRejects' }
        : type === 'ParallelJoin' ? { joinRule: 'Everyone' }
          : type === 'RepeatUntil' ? { successCondition: compileRepeatCondition({ version: 1, kind: 'Requirements' }), [repeatConditionKey]: '{"version":1,"kind":"Requirements"}', automaticDeadlineVersion: '1', maximumIterations: '3', overallDeadline: 'P7D', delayBetweenIterations: 'PT0S', maximumReminders: '0', idempotencyPolicy: 'PerIteration' }
          : type === 'Start' ? { triggerMode: 'Automatic', triggerEvent: 'DocumentCreated', terminationPolicy: 'Initiator' }
            : advancedNodeDefaults(type),
    }
    const edge = sourceNodeId ? { edgeId: crypto.randomUUID(), sourceNodeId, targetNodeId: node.nodeId } : undefined
    setGraph({ ...value.graph, nodes: [...value.graph.nodes, node], edges: edge ? [...value.graph.edges, edge] : value.graph.edges })
    setSelectedNodeId(node.nodeId)
  }
  const updateNode = (node: WorkflowNodeDefinition) => setGraph({ ...value.graph, nodes: value.graph.nodes.map(item => item.nodeId === node.nodeId ? node : item) })
  const removeNode = (nodeId: string) => {
    setGraph({ ...value.graph, nodes: value.graph.nodes.filter(node => node.nodeId !== nodeId), edges: value.graph.edges.filter(edge => edge.sourceNodeId !== nodeId && edge.targetNodeId !== nodeId), authoring: value.graph.authoring ? { ...value.graph.authoring, blocks: blocks.filter(block => block.blockType !== internalWorkType || !block.nodeIds.includes(nodeId)).map(block => ({ ...block, nodeIds: block.nodeIds.filter(id => id !== nodeId), exitNodeIds: block.exitNodeIds.filter(id => id !== nodeId) })).filter(block => block.nodeIds.length && block.entryNodeId !== nodeId) } : undefined })
    setSelectedNodeId(undefined)
    if (connectFrom?.nodeId === nodeId) setConnectFrom(undefined)
  }
  const updateEdge = (edge: WorkflowEdgeDefinition) => setGraph({ ...value.graph, edges: value.graph.edges.map(item => item.edgeId === edge.edgeId ? edge : item) })
  const removeEdge = (edgeId: string) => setGraph({ ...value.graph, edges: value.graph.edges.filter(edge => edge.edgeId !== edgeId) })
  const undo = () => {
    const previous = undoStack.current.pop(); if (!previous) return
    redoStack.current.push(structuredClone(value.graph)); onChange({ ...value, graph: previous }); refreshHistory(item => item + 1)
  }
  const redo = () => {
    const next = redoStack.current.pop(); if (!next) return
    undoStack.current.push(structuredClone(value.graph)); onChange({ ...value, graph: next }); refreshHistory(item => item + 1)
  }
  const duplicateNode = (nodeId: string) => {
    if (readOnly) return
    const source = value.graph.nodes.find(node => node.nodeId === nodeId)
    if (!source) return
    const usedKeys = new Set(value.graph.nodes.map(node => node.nodeKey))
    let copyNumber = 1
    let nodeKey = `${source.nodeKey}-copy`
    while (usedKeys.has(nodeKey)) nodeKey = `${source.nodeKey}-copy-${++copyNumber}`
    const copy: WorkflowNodeDefinition = {
      ...structuredClone(source), nodeId: crypto.randomUUID(), nodeKey,
      name: `${source.name} copy`, positionX: source.positionX + 32, positionY: source.positionY + 32,
    }
    setGraph({ ...value.graph, nodes: [...value.graph.nodes, copy] })
    setSelectedNodeId(copy.nodeId)
    setSelectedEdgeId(undefined)
  }
  const insertBlock = (template: WorkflowBlockTemplate) => {
    if (readOnly) return
    const idMap = new Map(template.content.nodes.map(node => [node.nodeId, crypto.randomUUID()]))
    const minX = Math.min(...template.content.nodes.map(node => node.positionX))
    const minY = Math.min(...template.content.nodes.map(node => node.positionY))
    const anchor = { x: 120 + (value.graph.nodes.length % 4) * 220, y: 100 + Math.floor(value.graph.nodes.length / 4) * 150 }
    const suffix = crypto.randomUUID().slice(0, 6)
    const nodes = template.content.nodes.map(node => ({ ...structuredClone(node), nodeId: idMap.get(node.nodeId)!, nodeKey: `${node.nodeKey}-${suffix}`, positionX: anchor.x + node.positionX - minX, positionY: anchor.y + node.positionY - minY }))
    const edges = template.content.edges.map(edge => ({ ...structuredClone(edge), edgeId: crypto.randomUUID(), sourceNodeId: idMap.get(edge.sourceNodeId)!, targetNodeId: idMap.get(edge.targetNodeId)!, waypoints: edge.waypoints?.map(point => ({ x: anchor.x + point.x - minX, y: anchor.y + point.y - minY })) }))
    const instance: WorkflowBlockInstance = { blockInstanceId: crypto.randomUUID(), blockType: `tenant-template:${template.templateId}`, blockVersion: template.version, name: template.name, nodeIds: nodes.map(node => node.nodeId), entryNodeId: idMap.get(template.content.entryNodeId)!, exitNodeIds: template.content.exitNodeIds.map(id => idMap.get(id)!), configuration: { templateId: template.templateId, templateCode: template.templateCode } }
    const authoring = value.graph.authoring || { version: 1, guidedAnswers: [], blocks: [], generatedFingerprints: {} }
    setGraph({ ...value.graph, nodes: [...value.graph.nodes, ...nodes], edges: [...value.graph.edges, ...edges], authoring: { ...authoring, blocks: [...authoring.blocks, instance] } })
  }
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement | null
      if (target?.matches('input, textarea, select, [contenteditable="true"]')) return
      const modifier = event.ctrlKey || event.metaKey
      const key = event.key.toLowerCase()
      if (modifier && key === 'z') { event.preventDefault(); if (event.shiftKey) redo(); else undo(); return }
      if (modifier && key === 'y') { event.preventDefault(); redo(); return }
      if (modifier && key === 'd' && selectedNodeId && !readOnly) { event.preventDefault(); duplicateNode(selectedNodeId); return }
      if (modifier && (event.key === '0' || event.code === 'Digit0')) { event.preventDefault(); void fitView({ padding: .2, duration: 250 }); return }
      if (event.key === 'Escape') { event.preventDefault(); setConnectFrom(undefined); setSelectedNodeId(undefined); setSelectedEdgeId(undefined); return }
      if ((event.key === 'Delete' || event.key === 'Backspace') && !readOnly) {
        if (selectedNodeId) { event.preventDefault(); removeNode(selectedNodeId); return }
        if (selectedEdgeId) { event.preventDefault(); removeEdge(selectedEdgeId); setSelectedEdgeId(undefined); return }
      }
      if (selectedNodeId && !readOnly && ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(event.key)) {
        event.preventDefault()
        const distance = event.shiftKey ? 24 : 8
        const x = event.key === 'ArrowLeft' ? -distance : event.key === 'ArrowRight' ? distance : 0
        const y = event.key === 'ArrowUp' ? -distance : event.key === 'ArrowDown' ? distance : 0
        setGraph({ ...value.graph, nodes: value.graph.nodes.map(node => node.nodeId === selectedNodeId ? { ...node, positionX: node.positionX + x, positionY: node.positionY + y } : node) }, !event.repeat)
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  })
  const collapsedBlocks = blocks.filter(block => !expandedBlockIds.has(block.blockInstanceId))
  const collapsedMember = new Map(collapsedBlocks.flatMap(block => block.nodeIds.map(id => [id, block] as const)))
  const visibleNodes = value.graph.nodes.filter(node => !collapsedMember.has(node.nodeId))
  const flowNodes: WorkflowFlowNode[] = visibleNodes.map(node => {
    const catalog = nodeCatalog.find(item => item.type === node.nodeType)!
    const condition = node.nodeType === 'Decision' || node.nodeType === 'RepeatUntil'
    return { id: node.nodeId, type: 'workflow', className: condition ? 'workflow-flow-node--condition' : undefined, selected: selectedNodeId === node.nodeId, position: { x: node.positionX, y: node.positionY }, data: {
      definition: node, label: catalog.label, icon: catalog.icon, readOnly, pending: connectFrom?.nodeId === node.nodeId,
      onSourceClick: (nodeId, route) => setConnectFrom(current => current?.nodeId === nodeId && current.route === route ? undefined : { nodeId, route }),
      onTargetClick: nodeId => { if (connectFrom) connect(connectFrom.nodeId, nodeId, connectFrom.route) },
      onQuickAdd: nodeId => addNode('HumanTask', undefined, nodeId),
    } }
  })
  for (const block of collapsedBlocks) {
    const entry = value.graph.nodes.find(node => node.nodeId === block.entryNodeId)
    if (!entry) continue
    flowNodes.push({ id: `block:${block.blockInstanceId}`, type: 'workflow', selected: selectedNodeId === `block:${block.blockInstanceId}`, className: block.blockType === internalWorkType ? 'workflow-flow-node--condition' : undefined, deletable: false, position: { x: entry.positionX, y: entry.positionY }, data: { definition: entry, block, label: 'Reusable block', icon: Boxes, readOnly, pending: false, onSourceClick: (nodeId, route) => setConnectFrom({ nodeId, route }), onTargetClick: nodeId => { if (connectFrom) connect(connectFrom.nodeId, nodeId, connectFrom.route) }, onQuickAdd: () => {}, onExpandBlock: blockId => setExpandedBlockIds(current => new Set([...current, blockId])) } })
  }
  const displayedEdges = value.graph.edges.map(edge => ({ ...edge, sourceNodeId: collapsedMember.has(edge.sourceNodeId) ? `block:${collapsedMember.get(edge.sourceNodeId)!.blockInstanceId}` : edge.sourceNodeId, targetNodeId: collapsedMember.has(edge.targetNodeId) ? `block:${collapsedMember.get(edge.targetNodeId)!.blockInstanceId}` : edge.targetNodeId })).filter(edge => edge.sourceNodeId !== edge.targetNodeId)
  const displayDefinitions = [...visibleNodes, ...collapsedBlocks.map(block => { const entry = value.graph.nodes.find(node => node.nodeId === block.entryNodeId)!; return { ...entry, nodeId: `block:${block.blockInstanceId}`, nodeType: block.blockType === internalWorkType ? (internalWorkStages(value.graph, block).approval ? 'Approval' : 'HumanTask') : 'HumanTask' as WorkflowNodeType } })]
  const flowEdges: Edge[] = toFlowEdges(displayedEdges, displayDefinitions).map(edge => {
    const edgeIds = ((edge.data as { workflowEdgeIds?: string[] } | undefined)?.workflowEdgeIds || [edge.id])
    const definition = value.graph.edges.find(candidate => candidate.edgeId === edge.id)
    return { ...edge, selected: selectedEdgeId === edge.id, data: {
      ...edge.data, waypoints: definition?.waypoints || [], readOnly,
      onChangeWaypoints: (waypoints: { x: number; y: number }[], remember = true) => setGraph({ ...value.graph, edges: value.graph.edges.map(candidate => edgeIds.includes(candidate.edgeId) ? { ...candidate, waypoints: waypoints.length ? waypoints : undefined } : candidate) }, remember),
    } }
  })
  const onNodesChange = (changes: NodeChange<WorkflowFlowNode>[]) => {
    if (readOnly) return
    const changed = applyNodeChanges(changes, flowNodes)
    const positions = new Map(changed.map(node => [node.id, node.position]))
    if (changes.some(change => change.type === 'position')) setGraph({ ...value.graph, nodes: value.graph.nodes.map(node => {
      const direct = positions.get(node.nodeId)
      if (direct) return { ...node, positionX: direct.x, positionY: direct.y }
      const block = collapsedMember.get(node.nodeId); if (!block) return node
      const entry = value.graph.nodes.find(item => item.nodeId === block.entryNodeId); const moved = positions.get(`block:${block.blockInstanceId}`)
      return entry && moved ? { ...node, positionX: node.positionX + moved.x - entry.positionX, positionY: node.positionY + moved.y - entry.positionY } : node
    }) }, false)
  }
  const onDrop = (event: DragEvent) => {
    event.preventDefault(); const type = event.dataTransfer.getData('application/contentverse-workflow-node') as WorkflowNodeType
    if (type as string === 'InternalWork') { insertInternalWork(screenToFlowPosition({ x: event.clientX, y: event.clientY })); return }
    if (nodeCatalog.some(item => item.type === type)) addNode(type, screenToFlowPosition({ x: event.clientX, y: event.clientY }))
  }

  return <div className="workflow-designer">
    <aside className="workflow-palette"><div className="workflow-pane-heading"><strong>Nodes</strong><small>Click or drag onto the canvas</small></div><div className="workflow-palette__list">
      <button disabled={readOnly} draggable={!readOnly} onDragStart={event => { event.dataTransfer.setData('application/contentverse-workflow-node', 'InternalWork'); event.dataTransfer.effectAllowed = 'move' }} onClick={() => insertInternalWork()}><span><Hand size={16} /></span><span><strong>Internal work</strong><small>Task, approval, or both</small></span><Plus size={13} /></button>
      <details className="workflow-palette__group"><summary>Advanced internal steps <span>2</span></summary>{nodeCatalog.filter(item => item.type === 'HumanTask' || item.type === 'Approval').map(item => <PaletteNode key={item.type} item={item} readOnly={readOnly} onAdd={addNode} />)}</details>
      {nodeCatalog.filter(item => item.category === 'Core' && !item.hidden && item.type !== 'HumanTask' && item.type !== 'Approval').map(item => <PaletteNode key={item.type} item={item} readOnly={readOnly} onAdd={addNode} />)}
      <div className="workflow-palette__advanced-label">Your reusable blocks</div>
      {blockTemplates.data?.map(template => <button key={template.templateId} disabled={readOnly} onClick={() => insertBlock(template)}><span><Boxes size={16} /></span><span><strong>{template.name}</strong><small>{template.content.nodes.length} steps · inserts an editable copy</small></span><Plus size={13} /></button>)}
      {!blockTemplates.isLoading && !blockTemplates.data?.length && <small className="workflow-block-empty">Save connected steps as a block to reuse them here.</small>}
      {blocks.length > 0 && <details className="workflow-palette__group" open><summary>Blocks on this canvas<span>{blocks.length}</span></summary>{blocks.map(block => <button key={block.blockInstanceId} onClick={() => setExpandedBlockIds(current => { const next = new Set(current); if (next.has(block.blockInstanceId)) next.delete(block.blockInstanceId); else next.add(block.blockInstanceId); return next })}><span><Boxes size={16} /></span><span><strong>{block.name}</strong><small>{expandedBlockIds.has(block.blockInstanceId) ? 'Collapse to one card' : 'Expand and edit steps'}</small></span><ChevronRight size={13} /></button>)}</details>}
      <div className="workflow-palette__advanced-label">Advanced capabilities</div>
      {advancedNodeCategories.map(category => <details className="workflow-palette__group" key={category}><summary>{category}<span>{nodeCatalog.filter(item => item.category === category && !item.hidden).length}</span></summary>{nodeCatalog.filter(item => item.category === category && !item.hidden).map(item => <PaletteNode key={item.type} item={item} readOnly={readOnly} onAdd={addNode} />)}</details>)}
    </div></aside>
    <section className="workflow-canvas-panel">
      <div className="workflow-canvas-toolbar"><span><MousePointer2 size={15} />Drag between node dots to connect</span><span className="workflow-shortcut-hint"><kbd>Ctrl Z</kbd> Undo <kbd>Del</kbd> Remove <kbd>Ctrl D</kbd> Duplicate</span><div><button className="button button--small" disabled={readOnly || value.graph.nodes.filter(node => node.nodeType !== 'Start' && node.nodeType !== 'End').length === 0} onClick={() => setSaveBlockOpen(true)}><Boxes size={14} />Save reusable block</button><button className="icon-button" disabled={!undoStack.current.length || readOnly} onClick={undo} aria-label="Undo" title="Undo (Ctrl+Z)"><Undo2 size={14} /></button><button className="icon-button" disabled={!redoStack.current.length || readOnly} onClick={redo} aria-label="Redo" title="Redo (Ctrl+Y)"><Redo2 size={14} /></button><button className="button button--small" onClick={() => void fitView({ padding: .2, duration: 250 })} title="Fit view (Ctrl+0)">Fit view</button></div>{connectFrom && <span className="connection-mode"><Link2 size={14} />Connect the {friendlyRepeatRoute(connectFrom.route) || 'selected'} route to a node input<button onClick={() => setConnectFrom(undefined)}>Cancel</button></span>}</div>
      <div className="workflow-flow-canvas"><ReactFlow aria-label="Workflow graph canvas" nodes={flowNodes} edges={flowEdges} nodeTypes={workflowNodeTypes} edgeTypes={workflowEdgeTypes} onNodesChange={onNodesChange} onNodeClick={(_, node) => { setSelectedNodeId(node.id); setSelectedEdgeId(undefined); setKeyboardTargetId(undefined) }} onEdgeClick={(_, edge) => { setSelectedEdgeId(edge.id); setSelectedNodeId(undefined); setKeyboardTargetId(undefined) }} onPaneClick={() => { setSelectedNodeId(undefined); setSelectedEdgeId(undefined); setKeyboardTargetId(undefined) }} onNodeDragStart={() => { dragStart.current = structuredClone(value.graph) }} onNodeDragStop={() => { if (dragStart.current) { undoStack.current.push(dragStart.current); redoStack.current = []; dragStart.current = undefined; refreshHistory(item => item + 1) } }} onConnect={(connection: Connection) => connection.source && connection.target && connect(connection.source, connection.target, repeatRouteFromHandle(connection.sourceHandle))} onReconnect={(oldEdge, connection) => { const changed = reconnectEdge(oldEdge, connection, flowEdges); const replacement = changed.find(edge => edge.id === oldEdge.id); if (replacement) { const sourceId = resolveSource(replacement.source), targetId = resolveTarget(replacement.target); const route = repeatRouteFromHandle(replacement.sourceHandle) || value.graph.edges.find(e => e.edgeId === oldEdge.id)?.label; const changedGraph = { ...value.graph, edges: value.graph.edges.map(edge => edge.edgeId === oldEdge.id ? { ...edge, sourceNodeId: sourceId, targetNodeId: targetId, label: route, waypoints: undefined } : edge) }; setGraph(value.graph.nodes.some(n => n.nodeId === sourceId && n.nodeType === 'RepeatUntil') && route ? setRepeatRoute(changedGraph, sourceId, route, targetId) : changedGraph) } }} onEdgesDelete={edges => { if (!readOnly && edges.length) { const ids = new Set(edges.flatMap(edge => ((edge.data as { workflowEdgeIds?: string[] } | undefined)?.workflowEdgeIds || [edge.id]))); setGraph({ ...value.graph, edges: value.graph.edges.filter(edge => !ids.has(edge.edgeId)) }) } }} onNodesDelete={nodes => { if (!readOnly && nodes.length) { const ids = new Set(nodes.map(node => node.id).filter(id => !id.startsWith('block:'))); setGraph({ ...value.graph, nodes: value.graph.nodes.filter(node => !ids.has(node.nodeId)), edges: value.graph.edges.filter(edge => !ids.has(edge.sourceNodeId) && !ids.has(edge.targetNodeId)), authoring: value.graph.authoring ? { ...value.graph.authoring, blocks: blocks.filter(block => block.blockType !== internalWorkType || !block.nodeIds.some(id => ids.has(id))).map(block => ({ ...block, nodeIds: block.nodeIds.filter(id => !ids.has(id)), exitNodeIds: block.exitNodeIds.filter(id => !ids.has(id)) })).filter(block => block.nodeIds.length && !ids.has(block.entryNodeId)) } : undefined }) } }} deleteKeyCode={null} nodesDraggable={!readOnly} nodesConnectable={!readOnly} edgesReconnectable={!readOnly} elementsSelectable snapToGrid snapGrid={[16, 16]} fitView minZoom={.35} maxZoom={1.7} onDrop={onDrop} onDragOver={event => { event.preventDefault(); event.dataTransfer.dropEffect = 'move' }}><Background gap={16} size={1} /><Controls showInteractive={false} /></ReactFlow>{!value.graph.nodes.length && <div className="workflow-canvas-empty"><GitBranch size={26} /><strong>Start building your workflow</strong><span>Drag a Start node here, then connect steps using the node dots.</span></div>}</div>
      <section className="workflow-designer-tools"><details open={problems.length > 0}><summary><span><AlertTriangle size={14} />Problems</span><i className={problems.length ? 'status status--warning' : 'status status--success'}>{problems.length || 'None'}</i></summary><div className="workflow-problems">{problems.length ? problems.map(problem => <button key={problem.nodeId + problem.message} onClick={() => problem.nodeId && setSelectedNodeId(problem.nodeId)}><AlertTriangle size={13} /><span>{problem.message}</span></button>) : <p><CheckCircle2 size={14} />No local graph problems detected.</p>}</div></details><details open={Boolean(simulate.data || simulate.error || simulate.isPending)}><summary><span><CircleDot size={14} />Simulation</span><i className="status status--neutral">Test draft</i></summary><div className="workflow-simulator">{Boolean(value.graph.requirements?.lists.length) && <label className="field"><span>What should happen to the requirements?</span><select value={requirementScenario} onChange={event => setRequirementScenario(event.target.value)}><option value="AcceptAll">Everything is supplied and accepted</option><option value="CorrectOnce">Corrections are requested, then accepted</option><option value="LimitReached">Corrections never succeed — reach the attempt limit</option><option value="TimedOut">The deadline expires</option><option value="NeedsAttention">Something fails — needs attention</option></select><small>Hypothetical preview only. No tasks, messages or document changes are created.</small></label>}<details><summary>Advanced simulation inputs</summary><label className="field"><span>Test values (JSON)</span><textarea value={simulationJson} onChange={event => setSimulationJson(event.target.value)} /></label></details><button className="button button--primary button--small" disabled={simulate.isPending || problems.length > 0} onClick={runSimulation}>Run simulation</button>{(simulationInputError || simulate.error) && <p className="form-error">{simulationInputError || simulate.error?.message}</p>}{simulate.data && <div className="workflow-simulation-result"><strong>{simulate.data.completed ? 'Simulation completed' : 'Simulation stopped'}</strong>{simulate.data.steps.map(step => <div key={`${step.sequence}-${step.nodeId}`}><b>{step.sequence}</b><span><strong>{step.nodeName}</strong><small>{step.detail}</small></span></div>)}{simulate.data.problems.map(problem => <p key={problem}><AlertTriangle size={12} />{problem}</p>)}</div>}</div></details></section>
    </section>
    <aside className="workflow-properties">{selectedInternalBlock && <div className="workflow-properties__body"><InternalWorkConfiguration key={selectedInternalBlock.blockInstanceId} block={selectedInternalBlock} workflow={value} members={participants.data || []} groups={(assignmentGroups.data || []).filter(g => g.isActive)} readOnly={readOnly} onChange={setGraph} onExpand={() => { setExpandedBlockIds(current => new Set([...current, selectedInternalBlock.blockInstanceId])); setSelectedNodeId(selectedInternalBlock.entryNodeId) }} renderAdvanced={node => <><StageBehaviorConfiguration node={node} readOnly={readOnly} onChange={updateNode} /><NodeConfiguration node={node} workflow={value} members={participants.data || []} groups={(assignmentGroups.data || []).filter(g => g.isActive)} generationTemplates={generationTemplates.data || []} integrationConnections={integrationConnections.data || []} insuranceDecisionPolicies={insuranceDecisionPolicies.data || []} readOnly={readOnly} onChange={updateNode} onWorkflowChange={draft => setGraph(draft.graph)} /></>} /></div>}{selected && blocks.some(b => b.blockType === internalWorkType && b.nodeIds.includes(selected.nodeId)) && <div className="workflow-properties__body">{blocks.filter(b => b.blockType === internalWorkType && b.nodeIds.includes(selected.nodeId)).map(b => <div key={b.blockInstanceId}><button className="button button--small" onClick={() => { setExpandedBlockIds(current => { const next = new Set(current); next.delete(b.blockInstanceId); return next }); setSelectedNodeId(`block:${b.blockInstanceId}`) }}>Back to Internal work card</button><button className="button button--small" disabled={readOnly} onClick={() => setGraph({ ...value.graph, authoring: { ...value.graph.authoring!, blocks: blocks.filter(item => item.blockInstanceId !== b.blockInstanceId) } })}>Ungroup — keep all steps</button></div>)}</div>}<div className="workflow-pane-heading"><strong>Properties</strong><small>{selected ? 'Configure the selected node' : 'Select a node to configure it'}</small></div>{selected ? <div className="workflow-properties__body"><div className="node-type-badge">{nodeCatalog.find(item => item.type === selected.nodeType)?.label}</div><label className="field"><span>{selected.nodeType === 'Decision' || selected.nodeType === 'RepeatUntil' ? 'Question shown on the canvas' : 'Name'}</span><input disabled={readOnly} value={selected.name} onChange={event => updateNode({ ...selected, name: event.target.value })} /></label>{(selected.configuration[externalSetupKey] || selected.nodeType === 'RepeatUntil') ? <details className="workflow-advanced-settings"><summary>Advanced step settings</summary><div><label className="field"><span>Node key</span><input disabled={readOnly} value={selected.nodeKey} onChange={event => updateNode({ ...selected, nodeKey: codeFrom(event.target.value) })} /></label><StageBehaviorConfiguration node={selected} readOnly={readOnly} onChange={updateNode} /></div></details> : <><label className="field"><span>Node key</span><input disabled={readOnly} value={selected.nodeKey} onChange={event => updateNode({ ...selected, nodeKey: codeFrom(event.target.value) })} /></label><StageBehaviorConfiguration node={selected} readOnly={readOnly} onChange={updateNode} /></>}<NodeConfiguration onWorkflowChange={draft => setGraph(draft.graph)} onRepeatPreview={(node, route) => simulate.mutate(route === "TimedOut" && node.configuration.automaticDeadlineVersion === "1" ? { [`repeat.${node.nodeKey}.timeoutWhileWaiting`]: "true", "task.outcome": "Approved" } : { [`repeat.${node.nodeKey}.outcome`]: route, "task.outcome": "Approved" })} node={selected} workflow={value} members={participants.data || []} groups={(assignmentGroups.data || []).filter(group => group.isActive)} generationTemplates={generationTemplates.data || []} integrationConnections={integrationConnections.data || []} insuranceDecisionPolicies={insuranceDecisionPolicies.data || []} readOnly={readOnly} onChange={updateNode} /><div className="workflow-property-actions"><button className="button button--danger-link" disabled={readOnly} onClick={() => removeNode(selected.nodeId)}><Trash2 size={14} />Remove</button></div><div className="workflow-connections"><strong>Connections</strong>{!incoming.length && !outgoing.length && <small>No connections yet. Add one below or use the canvas node dots.</small>}{!readOnly && selected.nodeType !== 'End' && <div className="workflow-assignment-options"><label className="field"><span>Add outgoing connection</span><select value={keyboardTargetId || ''} onChange={event => setKeyboardTargetId(event.target.value || undefined)}><option value="">Choose a target node</option>{value.graph.nodes.filter(candidate => candidate.nodeId !== selected.nodeId && candidate.nodeType !== 'Start' && !outgoing.some(edge => edge.targetNodeId === candidate.nodeId)).map(candidate => <option key={candidate.nodeId} value={candidate.nodeId}>{candidate.name} ({nodeCatalog.find(item => item.type === candidate.nodeType)?.label})</option>)}</select></label><button className="button button--small" disabled={!keyboardTargetId} onClick={() => { if (keyboardTargetId) { connect(selected.nodeId, keyboardTargetId); setKeyboardTargetId(undefined) } }}>Add connection</button></div>}{outgoing.map(edge => <EdgeEditor key={edge.edgeId} edge={edge} direction="To" other={value.graph.nodes.find(node => node.nodeId === edge.targetNodeId)?.name || 'Missing node'} decision={selected.nodeType === 'Decision'} repeatDecision={selected.nodeType === 'RepeatUntil'} insuranceDecision={selected.nodeType === 'InsuranceClaimDecision'} readOnly={readOnly} onChange={updateEdge} onRemove={() => removeEdge(edge.edgeId)} />)}{incoming.map(edge => <EdgeEditor key={edge.edgeId} edge={edge} direction="From" other={value.graph.nodes.find(node => node.nodeId === edge.sourceNodeId)?.name || 'Missing node'} decision={false} repeatDecision={false} insuranceDecision={false} readOnly={readOnly} onChange={updateEdge} onRemove={() => removeEdge(edge.edgeId)} />)}</div></div> : !selectedInternalBlock ? <div className="workflow-properties-empty"><MousePointer2 size={22} /><span>Select a node on the canvas.</span></div> : null}</aside>
    <Dialog.Root open={saveBlockOpen} onOpenChange={setSaveBlockOpen}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog-content workflow-block-dialog"><div className="dialog-heading"><div><Dialog.Title>Save reusable block</Dialog.Title><Dialog.Description>Choose connected steps. Start and End stay outside the block.</Dialog.Description></div><Dialog.Close className="icon-button" aria-label="Close"><X size={17} /></Dialog.Close></div><div className="dialog-body"><label className="field"><span>Block name</span><input value={blockName} onChange={event => setBlockName(event.target.value)} placeholder="Collect and validate documents" /></label><label className="field"><span>Description (optional)</span><input value={blockDescription} onChange={event => setBlockDescription(event.target.value)} placeholder="Explain when customers should use this block" /></label><fieldset className="workflow-block-node-picker"><legend>Steps in this block</legend>{value.graph.nodes.filter(node => node.nodeType !== 'Start' && node.nodeType !== 'End').map(node => { const inAnother = blocks.some(block => block.nodeIds.includes(node.nodeId)); return <label key={node.nodeId}><input type="checkbox" disabled={inAnother} checked={blockNodeIds.has(node.nodeId)} onChange={() => setBlockNodeIds(current => { const next = new Set(current); if (next.has(node.nodeId)) next.delete(node.nodeId); else next.add(node.nodeId); return next })} /><span><strong>{node.name}</strong><small>{inAnother ? 'Already belongs to a block' : nodeCatalog.find(item => item.type === node.nodeType)?.label}</small></span></label>})}</fieldset>{blockNodeIds.size > 0 && blockEntryCandidates.length !== 1 && <p className="form-error">Choose one connected sequence with a single first step.</p>}{blockNodeIds.size > 0 && blockExitCandidates.length === 0 && <p className="form-error">The selected steps need at least one final step.</p>}{saveBlock.error && <p className="form-error">{saveBlock.error.message}</p>}</div><div className="dialog-actions"><Dialog.Close className="button">Cancel</Dialog.Close><button className="button button--primary" disabled={saveBlock.isPending || !blockName.trim() || blockNodeIds.size === 0 || blockEntryCandidates.length !== 1 || blockExitCandidates.length === 0} onClick={() => saveBlock.mutate()}>{saveBlock.isPending ? 'Saving…' : 'Save and collapse'}</button></div></Dialog.Content></Dialog.Portal></Dialog.Root>
  </div>
}

function repeatRouteFromHandle(handle?: string | null) {
  return handle?.startsWith('repeat-') ? handle.slice('repeat-'.length) : undefined
}

function friendlyRepeatRoute(route?: string) {
  return repeatRoutes.find(([key]) => key === route)?.[1] || route
}

function friendlyDuration(value: string) {
  const match = /^P(\d+)D$/i.exec(value)
  if (match) return `${match[1]} ${match[1] === '1' ? 'day' : 'days'}`
  return value
}

function toFlowEdge(edge: WorkflowEdgeDefinition, nodes: WorkflowNodeDefinition[]): Edge {
  const source = nodes.find(node => node.nodeId === edge.sourceNodeId)
  const target = nodes.find(node => node.nodeId === edge.targetNodeId)
  const repeatRoute = source?.nodeType === 'RepeatUntil' || source?.nodeId.startsWith('block:') && ['Approval', 'HumanTask'].includes(source.nodeType) ? edge.label?.trim() : undefined
  const returnsToCondition = target?.nodeType === 'RepeatUntil' && source?.nodeType !== 'Start'
  const label = repeatRoute ? friendlyRepeatRoute(repeatRoute) : edge.label || conditionSummary(edge.condition) || (returnsToCondition ? `Return to ${target?.name}` : undefined)
  return {
    id: edge.edgeId, source: edge.sourceNodeId, target: edge.targetNodeId, label,
    type: 'workflowRoute', sourceHandle: repeatRoute ? `repeat-${repeatRoute}` : undefined,
    targetHandle: returnsToCondition ? 'condition-return' : target?.nodeType === 'RepeatUntil' ? 'condition-input' : undefined,
    className: returnsToCondition ? 'workflow-edge--return' : repeatRoute ? `workflow-edge--${repeatRoute.toLowerCase()}` : undefined,
    markerEnd: { type: MarkerType.ArrowClosed }, data: { waypoints: edge.waypoints || [] },
  }
}

function toFlowEdges(edges: WorkflowEdgeDefinition[], nodes: WorkflowNodeDefinition[]): Edge[] {
  const byId = new Map(nodes.map(node => [node.nodeId, node]))
  const returnGroups = new Map<string, WorkflowEdgeDefinition[]>()
  const visible: Edge[] = []
  for (const edge of edges) {
    const source = byId.get(edge.sourceNodeId)
    const target = byId.get(edge.targetNodeId)
    if (target?.nodeType === 'RepeatUntil' && source?.nodeType !== 'Start' && source?.nodeType !== 'Approval') {
      const key = `${edge.sourceNodeId}:${edge.targetNodeId}`
      returnGroups.set(key, [...(returnGroups.get(key) || []), edge])
    } else visible.push(toFlowEdge(edge, nodes))
  }
  for (const group of returnGroups.values()) {
    const representative = toFlowEdge(group[0], nodes)
    const target = byId.get(group[0].targetNodeId)
    visible.push({ ...representative, label: `Return to ${target?.name || 'condition'}`, data: { ...representative.data, workflowEdgeIds: group.map(edge => edge.edgeId) } })
  }
  return visible
}

type AdvancedConfigurationField = { key: string; label: string; placeholder: string; detail?: string; kind?: 'number' | 'json' | 'boolean' }
const advancedConfigurationFields: Partial<Record<WorkflowNodeType, AdvancedConfigurationField[]>> = {
  ResolveParticipant: [
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'resolutionSource', label: 'Resolution source', placeholder: 'DocumentField, FormSubmission, PortalIdentity, Api, or Integration' },
  ],
  UpdateParticipant: [
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'mappingJson', label: 'Participant mapping', placeholder: '{"displayName":"metadata.customer_name"}', kind: 'json' },
  ],
  ExternalRequest: [
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'requestKind', label: 'Request kind', placeholder: 'Information or supporting content', detail: 'Use the dedicated Request correction or Request signature node for those governed outcomes.' },
    { key: 'requirementCode', label: 'Submission requirement code', placeholder: 'supporting_documents' },
    { key: 'informationFieldsJson', label: 'Information fields', placeholder: '{"fields":[{"key":"reference_number","label":"Reference number","type":"Text","required":true,"maximumLength":100,"targetFieldKey":"reference_number"}]}', kind: 'json' },
    { key: 'requestTemplateKey', label: 'Request template key', placeholder: 'information-request' },
    { key: 'dueDuration', label: 'Due duration', placeholder: 'P5D' },
    { key: 'reminderInterval', label: 'Reminder interval', placeholder: 'P2D' },
    { key: 'capabilityLifetime', label: 'Capability lifetime', placeholder: 'P7D' },
    { key: 'maximumReminders', label: 'Maximum reminders', placeholder: '3', kind: 'number' },
    { key: 'maximumCorrectionRounds', label: 'Maximum correction rounds', placeholder: '2', kind: 'number' },
  ],
  EvidenceRequirement: [
    { key: 'requirementCode', label: 'Requirement code', placeholder: 'supporting_documents' },
    { key: 'requirementLabel', label: 'Requirement label', placeholder: 'Supporting documents' },
    { key: 'minimumFileCount', label: 'Minimum files', placeholder: '1', kind: 'number' },
    { key: 'maximumFileCount', label: 'Maximum files', placeholder: '8', kind: 'number' },
    { key: 'acceptedMediaTypes', label: 'Accepted media types', placeholder: 'application/pdf,image/jpeg' },
    { key: 'maximumFileSizeBytes', label: 'Maximum file size (bytes)', placeholder: '52428800', kind: 'number' },
    { key: 'dueDuration', label: 'Due duration', placeholder: 'P5D' },
    { key: 'requirementRuleJson', label: 'Conditional requirement rule', placeholder: '{"logic":"And","rules":[{"field":"metadata.document_type","operator":"Equals","value":"Contract"}]}', kind: 'json' },
    { key: 'destinationJson', label: 'Destination policy', placeholder: '{"folder":"Supporting documents"}', kind: 'json' },
    { key: 'verificationPolicyJson', label: 'Verification policy', placeholder: '{"malwareScan":true,"analysisProfile":"default","fieldMappings":{"invoiceNumber":"invoice_number"},"allowSensitiveFieldMappings":false}', kind: 'json', detail: 'Analyzer-to-Document mappings are typed and unique-targeted. Sensitive fields require an explicit true policy.' },
    { key: 'reminderPolicyJson', label: 'Reminder policy', placeholder: '{"interval":"P2D","maximum":2}', kind: 'json' },
    { key: 'correctionPolicyJson', label: 'Correction policy', placeholder: '{"maximumRounds":2}', kind: 'json' },
  ],
  WaitForEvidence: [{ key: 'gateRuleJson', label: 'Submission gate rule', placeholder: '{"allRequiredAccepted":true}', kind: 'json' }],
  ValidateEvidence: [
    { key: 'requirementCode', label: 'Requirement code', placeholder: 'supporting_documents' },
    { key: 'validationPolicyKey', label: 'Validation policy key', placeholder: 'content-validation-default' },
  ],
  RequestCorrection: [
    { key: 'requirementCode', label: 'Requirement code', placeholder: 'supporting_documents' },
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'correctionTemplateKey', label: 'Correction template key', placeholder: 'submission-correction' },
    { key: 'dueDuration', label: 'Due duration', placeholder: 'P3D' },
    { key: 'reminderInterval', label: 'Reminder interval', placeholder: 'P1D' },
    { key: 'capabilityLifetime', label: 'Capability lifetime', placeholder: 'P5D' },
    { key: 'maximumReminders', label: 'Maximum reminders', placeholder: '3', kind: 'number' },
    { key: 'maximumCorrectionRounds', label: 'Maximum correction rounds', placeholder: '2', kind: 'number' },
  ],
  SendEmail: [
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'messageTemplateKey', label: 'Message template key', placeholder: 'workflow-update' },
  ],
  SendSms: [
    { key: 'participantRoleCode', label: 'Participant role code', placeholder: 'requester' },
    { key: 'messageTemplateKey', label: 'Message template key', placeholder: 'workflow-update-sms' },
  ],
  GenerateDocument: [
    { key: 'templateId', label: 'Template ID', placeholder: 'Choose or enter a governed template ID', detail: 'Available tenant templates are suggested; activation verifies current tenant ownership.' },
    { key: 'destination', label: 'Content destination', placeholder: 'SupportingDocuments' },
    { key: 'outputName', label: 'Output file name', placeholder: 'Decision letter.pdf' },
    { key: 'maximumAttempts', label: 'Maximum attempts', placeholder: '5', kind: 'number' },
  ],
  OcrClassificationExtraction: [{ key: 'processingProfileKey', label: 'Processing profile key', placeholder: 'standard-document-processing' }],
  InsuranceClaimDecision: [
    { key: 'policyCode', label: 'Active claim decision policy', placeholder: 'Choose an active insurer policy', detail: 'Activation verifies that this tenant still has the selected policy active.' },
    { key: 'claimIdFieldKey', label: 'Claim ID field', placeholder: 'insurance.claimId' },
    { key: 'policyInForceFieldKey', label: 'Policy-in-force field', placeholder: 'insurance.policyInForce' },
    { key: 'coverageConfirmedFieldKey', label: 'Coverage-confirmed field', placeholder: 'insurance.coverageConfirmed' },
    { key: 'duplicateScoreFieldKey', label: 'Duplicate score field', placeholder: 'insurance.duplicateScore' },
    { key: 'fraudScoreFieldKey', label: 'Fraud-risk score field', placeholder: 'insurance.fraudRiskScore' },
    { key: 'requestedReserveAmountFieldKey', label: 'Requested reserve field', placeholder: 'insurance.requestedReserve' },
    { key: 'reserveAuthorityAmountFieldKey', label: 'Reserve authority field', placeholder: 'insurance.reserveAuthority' },
    { key: 'requestedPaymentAmountFieldKey', label: 'Requested payment field', placeholder: 'insurance.requestedPayment' },
    { key: 'paymentAuthorityAmountFieldKey', label: 'Payment authority field', placeholder: 'insurance.paymentAuthority' },
    { key: 'currencyFieldKey', label: 'Currency field', placeholder: 'insurance.currency' },
    { key: 'claimStatusFieldKey', label: 'Claim status field', placeholder: 'insurance.claimStatus' },
    { key: 'businessApprovalReferenceFieldKey', label: 'Business approval reference field', placeholder: 'insurance.businessApprovalReference' },
  ],
  RequestSignature: [
    { key: 'participantRoleCode', label: 'Signer participant role', placeholder: 'signer' },
    { key: 'providerConnectionId', label: 'Provider connection ID', placeholder: 'Choose or enter a signing connection ID', detail: 'Only active DocuSign and Adobe Acrobat Sign connections are suggested.' },
    { key: 'source', label: 'Content source', placeholder: 'PrimaryContent, GeneratedDocument, or ExistingContent', detail: 'GeneratedDocument binds to the exact immutable output of sourceNodeKey. ExistingContent uses contentItemOrdinal.' },
    { key: 'sourceNodeKey', label: 'Generate Document node key', placeholder: 'generate-decision', detail: 'Required only when Content source is GeneratedDocument.' },
    { key: 'contentItemOrdinal', label: 'Existing content ordinal', placeholder: '1', kind: 'number', detail: 'Required only when Content source is ExistingContent.' },
    { key: 'maximumAttempts', label: 'Maximum attempts', placeholder: '5', kind: 'number' },
  ],
  IntegrationAction: [
    { key: 'connectionId', label: 'Connection ID', placeholder: 'Choose or enter an integration connection ID', detail: 'Active tenant connections are suggested; activation also validates the allowlisted operation.' },
    { key: 'actionKey', label: 'Allowlisted action', placeholder: 'sync-business-record' },
    { key: 'maximumAttempts', label: 'Maximum attempts', placeholder: '5', kind: 'number' },
  ],
  WebhookApiCall: [
    { key: 'connectionId', label: 'Connection ID', placeholder: 'Choose or enter an API connection ID', detail: 'Active tenant connections are suggested; activation also validates the allowlisted operation.' },
    { key: 'operationKey', label: 'Allowlisted operation', placeholder: 'notify-external-system' },
    { key: 'maximumAttempts', label: 'Maximum attempts', placeholder: '5', kind: 'number' },
  ],
  SlaGate: [{ key: 'dueDuration', label: 'SLA duration', placeholder: 'P3D', detail: 'Use an ISO 8601 duration such as PT24H or P3D.' }],
  AddSupportingFile: [
    { key: 'source', label: 'Governed source', placeholder: 'GeneratedDocument, Evidence, or ExistingContent' },
    { key: 'destination', label: 'Content destination', placeholder: 'SupportingEvidence' },
    { key: 'contentItemOrdinal', label: 'Existing content ordinal', placeholder: '1', kind: 'number', detail: 'Required only when the source is ExistingContent.' },
  ],
}

const insuranceIntegrationMappingFields: Record<string, AdvancedConfigurationField[]> = {
  'insurance.policy.find': [
    { key: 'policyNumberFieldKey', label: 'Policy number field', placeholder: 'insurance.policyNumber' },
    { key: 'insuredExternalIdFieldKey', label: 'Insured external ID field (optional)', placeholder: 'insurance.insuredExternalId' },
    { key: 'claimantExternalIdFieldKey', label: 'Claimant external ID field (optional)', placeholder: 'insurance.claimantExternalId' },
    { key: 'lossDateFieldKey', label: 'Loss date field', placeholder: 'insurance.lossDate' },
  ],
  'insurance.policy.coverage.validate': [
    { key: 'policyIdFieldKey', label: 'Policy ID field', placeholder: 'insurance.policyId' },
    { key: 'lossDateFieldKey', label: 'Loss date field', placeholder: 'insurance.lossDate' },
    { key: 'lossTypeFieldKey', label: 'Loss type field', placeholder: 'insurance.lossType' },
    { key: 'jurisdictionFieldKey', label: 'Jurisdiction field (optional)', placeholder: 'insurance.jurisdiction' },
  ],
  'insurance.claim.duplicates.find': [
    { key: 'policyIdFieldKey', label: 'Policy ID field', placeholder: 'insurance.policyId' },
    { key: 'lossDateFieldKey', label: 'Loss date field', placeholder: 'insurance.lossDate' },
    { key: 'lossTypeFieldKey', label: 'Loss type field', placeholder: 'insurance.lossType' },
    { key: 'partyReferenceRoleCodesJson', label: 'External-reference participant roles', placeholder: '["claimant","insured"]', kind: 'json', detail: 'Optional. Only active, verified, consented participants with an explicit API, portal, or integration source reference are eligible.' },
    { key: 'partyReferenceDisclosureConfirmed', label: 'Authorize selected external references', placeholder: '', kind: 'boolean', detail: 'Required when roles are selected. Activation presents a separate destination disclosure warning.' },
  ],
  'insurance.claim.financials.get': [
    { key: 'claimIdFieldKey', label: 'Claim ID field', placeholder: 'insurance.claimId' },
  ],
  'insurance.claim.create': [
    { key: 'policyIdFieldKey', label: 'Policy ID field', placeholder: 'insurance.policyId' },
    { key: 'lossDateFieldKey', label: 'Loss date field', placeholder: 'insurance.lossDate' },
    { key: 'lossTypeFieldKey', label: 'Loss type field', placeholder: 'insurance.lossType' },
    { key: 'jurisdictionFieldKey', label: 'Jurisdiction field (optional)', placeholder: 'insurance.jurisdiction' },
    { key: 'partyReferenceRoleCodesJson', label: 'External-reference participant roles', placeholder: '["claimant","insured"]', kind: 'json', detail: 'Optional. Only active, verified, consented participants with an explicit API, portal, or integration source reference are eligible.' },
    { key: 'partyReferenceDisclosureConfirmed', label: 'Authorize selected external references', placeholder: '', kind: 'boolean', detail: 'Required when roles are selected. Activation presents a separate destination disclosure warning.' },
  ],
  'insurance.claim.status.update': [
    { key: 'claimIdFieldKey', label: 'Claim ID field', placeholder: 'insurance.claimId' },
    { key: 'currentStatusFieldKey', label: 'Current status field', placeholder: 'insurance.claimStatus' },
    { key: 'targetStatusFieldKey', label: 'Target status field', placeholder: 'insurance.targetClaimStatus' },
    { key: 'approvalReferenceFieldKey', label: 'Approval reference field (optional override)', placeholder: 'insurance.businessApprovalReference', detail: 'When omitted, Contentverse uses the current Proceed policy decision or the approved human review that followed a ManualReview decision.' },
  ],
  'insurance.payment.approved.submit': [
    { key: 'claimIdFieldKey', label: 'Claim ID field', placeholder: 'insurance.claimId' },
    { key: 'approvalReferenceFieldKey', label: 'Approval reference field', placeholder: 'insurance.businessApprovalReference' },
    { key: 'amountFieldKey', label: 'Payment amount field', placeholder: 'insurance.requestedPayment' },
    { key: 'currencyFieldKey', label: 'Currency field', placeholder: 'insurance.currency' },
    { key: 'payeeExternalIdFieldKey', label: 'Payee external ID field', placeholder: 'insurance.payeeExternalId' },
    { key: 'paymentMethodCodeFieldKey', label: 'Payment method field', placeholder: 'insurance.paymentMethodCode' },
  ],
  'insurance.payment.status.get': [
    { key: 'claimIdFieldKey', label: 'Claim ID field', placeholder: 'insurance.claimId' },
    { key: 'paymentIdFieldKey', label: 'Payment ID field', placeholder: 'insurance.paymentId' },
  ],
}

function StageBehaviorConfiguration({ node, readOnly, onChange }: {
  node: WorkflowNodeDefinition
  readOnly: boolean
  onChange: (node: WorkflowNodeDefinition) => void
}) {
  const config = node.configuration
  const policies = config.fieldPoliciesJson || ''
  let policyCount = 0
  let policyError = ''
  if (policies) {
    try {
      const parsed = JSON.parse(policies)
      if (!Array.isArray(parsed)) policyError = 'Policies must be a JSON array.'
      else policyCount = parsed.length
    } catch { policyError = 'Policies are not valid JSON.' }
  }
  const update = (key: string, value: string) => onChange({ ...node, configuration: { ...config, [key]: value } })
  return <details className="workflow-stage-behavior"><summary><span>Stage field behavior</span><i className={`status ${policyError ? 'status--danger' : policyCount ? 'status--info' : 'status--neutral'}`}>{policyError ? 'Invalid' : `${policyCount} rules`}</i></summary><div>
    <label className="field"><span>Stage key <em>Optional</em></span><input disabled={readOnly} value={config.stageKey || ''} placeholder={node.nodeKey} onChange={event => update('stageKey', codeFrom(event.target.value))} /><small>Defaults to the node key and remains stable in search and APIs.</small></label>
    <label className="field"><span>Field policies (JSON) <em>Optional</em></span><textarea disabled={readOnly} rows={7} value={policies} placeholder={'[{"fieldKey":"approval_amount","visible":true,"required":true,"editable":true,"allowedRoles":["Reviewer"]}]'} onChange={event => update('fieldPoliciesJson', event.target.value)} /><small>Configure visibility, required/editable state, defaults, role restrictions, and validationPattern. Field keys remain owned by the Document Type.</small></label>
    {policyError && <p className="form-error">{policyError}</p>}
  </div></details>
}

function NodeConfiguration({ node, workflow, members, groups, generationTemplates, integrationConnections, insuranceDecisionPolicies, readOnly, onChange, onWorkflowChange, onRepeatPreview }: {
  node: WorkflowNodeDefinition
  workflow: Draft
  members: SaasMemberRecord[]
  groups: RepositoryGroupRecord[]
  generationTemplates: WorkflowGenerationTemplate[]
  integrationConnections: IntegrationConnection[]
  insuranceDecisionPolicies: InsuranceClaimDecisionPolicy[]
  readOnly: boolean
  onChange: (node: WorkflowNodeDefinition) => void
  onWorkflowChange: (workflow: Draft) => void
  onRepeatPreview?: (node: WorkflowNodeDefinition, route: string) => void
}) {
  const config = node.configuration
  if (node.nodeType === 'ExternalRequest' && config[externalSetupKey]) return <ExternalRequestConfiguration node={node} workflow={workflow} members={members} groups={groups} readOnly={readOnly} onChange={onWorkflowChange} />
  if (node.nodeType === 'Start') return <TriggerConfiguration node={node} readOnly={readOnly} onChange={onChange} />
  const assignmentNode = node.nodeType === 'HumanTask' || node.nodeType === 'Approval'
  if (assignmentNode) {
    const legacyAssignee = config.assignee || ''
    const mode = config.assignmentMode || (legacyAssignee.startsWith('user:') ? 'Users' : legacyAssignee ? 'Role' : 'Initiator')
    const completionRule = config.completionRule || 'AnyOne'
    const rejectionRule = config.rejectionRule || 'AnyRejects'
    const rejectionReasonRequirement = config.rejectionReasonRequirement || 'Optional'
    const signatureRequirement = config.signatureRequirement || 'None'
    const signatureRequiredOutcomes = config.signatureRequiredOutcomes || (node.nodeType === 'Approval' ? 'Approved' : 'Completed')
    const requestChangesEnabled = config.requestChangesEnabled === 'true'
    const defaultActions = node.nodeType === 'Approval'
      ? ['Approved', 'Rejected', ...(requestChangesEnabled ? ['ChangesRequested'] : []), 'Comment']
      : ['Completed', 'Comment']
    const allowedActions = (config.allowedActions || defaultActions.join(',')).split(',').filter(Boolean)
    const requestChangesTarget = config.requestChangesTarget || 'Originator'
    const overdueAction = config.overdueAction || (config.escalationAfter ? (config.escalationRole ? 'Reassign' : 'Escalation') : '')
    const overdueAfter = config.overdueAfter || config.escalationAfter || ''
    const overdueRecipient = config.overdueRecipient || config.escalationRecipient || 'initiator'

    const automaticOverdueAction = ['AutoApprove', 'AutoReject', 'Terminate'].includes(overdueAction)
    const requestChangesTargets = workflow.graph.nodes.filter(candidate => candidate.nodeId !== node.nodeId && ['HumanTask', 'Approval'].includes(candidate.nodeType))
    const selectedIds = (config.participantUserIds || (legacyAssignee.startsWith('user:') ? legacyAssignee.slice(5) : ''))
      .split(',').map(value => value.trim()).filter(Boolean)
    const activeMembers = members.filter(member => member.status === 'Active')
    const eligibleMembers = activeMembers.filter(member => {
      if (member.roomAccessScope === 'AllCurrentAndFuture') return true
      if (workflow.roomScope === 'OrganizationTemplate') return true
      if (workflow.roomScope === 'AllRooms') return false
      const accessibleRooms = new Set(member.rooms.map(room => room.roomId))
      return workflow.roomIds.length > 0 && workflow.roomIds.every(roomId => accessibleRooms.has(roomId))
    })
    const selectedGroup = groups.find(group => group.groupId === config.participantGroupId)
    const updateConfig = (changes: Record<string, string | undefined>) => {
      const next: Record<string, string | undefined> = { ...config, ...changes }
      delete next.assignee
      Object.keys(next).forEach(key => next[key] === undefined && delete next[key])
      onChange({ ...node, configuration: Object.fromEntries(Object.entries(next).filter((entry): entry is [string, string] => entry[1] !== undefined)) })
    }
    const toggleParticipant = (userId: string) => {
      const next = selectedIds.includes(userId) ? selectedIds.filter(id => id !== userId) : [...selectedIds, userId]
      updateConfig({ participantUserIds: next.join(',') })
    }
    const toggleAction = (action: string) => updateConfig({ allowedActions: (allowedActions.includes(action) ? allowedActions.filter(value => value !== action) : [...allowedActions, action]).join(',') })
    return <div className="workflow-assignment-options">
      <label className="field"><span>Who should perform this action?</span><select disabled={readOnly} value={mode} onChange={event => updateConfig({ assignmentMode: event.target.value, participantUserIds: undefined, participantGroupId: undefined, assigneeRole: undefined })}>
        <option value="Initiator">Workflow initiator</option><option value="Users">Specific users</option><option value="Group">A tenant group</option>{!['Initiator', 'Users', 'Group'].includes(mode) && <option value={mode} disabled>Choose users or a group to replace the previous assignment</option>}
      </select><small>Assignments are resolved against the document room when the workflow starts. Specific-user choices require workflow task participation permission.</small></label>
      {mode === 'Users' && <div className="workflow-participant-picker"><div className="workflow-participant-picker__header"><strong>Eligible workflow participants</strong><small>{selectedIds.length} selected</small></div>
        {eligibleMembers.map(member => <label key={member.userId} className={selectedIds.includes(member.userId) ? 'is-selected' : ''}><input type="checkbox" disabled={readOnly} checked={selectedIds.includes(member.userId)} onChange={() => toggleParticipant(member.userId)} /><span><strong>{member.displayName}</strong><small>{member.email}</small></span>{completionRule === 'Sequential' && selectedIds.includes(member.userId) && <b>{selectedIds.indexOf(member.userId) + 1}</b>}</label>)}
        {!eligibleMembers.length && <p className="field-empty">No active workflow participants are eligible for every room in this workflow scope.</p>}
      </div>}
      {mode === 'Group' && <label className="field"><span>Group</span><select disabled={readOnly} value={config.participantGroupId || ''} onChange={event => updateConfig({ participantGroupId: event.target.value })}><option value="">Choose a tenant group</option>{groups.map(group => <option key={group.groupId} value={group.groupId}>{group.displayName} ({group.memberUserIds.length})</option>)}</select><small>{selectedGroup ? `${completionRule === 'AnyOne' ? 'Anyone' : completionRule === 'Everyone' ? 'Everyone' : completionRule === 'Sequential' ? 'Each person in sequence' : completionRule === 'Percentage' ? `${config.requiredPercentage || 50}%` : config.minimumCompletions || 1} in ${selectedGroup.displayName} can complete this action.` : 'Groups are stored by stable tenant identifier, not by editable display name.'}</small></label>}
      {!["Initiator", "Users", "Group"].includes(mode) && <p className="form-error">Replace the previous assignment with specific users or a group. Existing running versions are not changed.</p>}
      <label className="field"><span>Completion rule</span><select disabled={readOnly} value={completionRule} onChange={event => updateConfig({ completionRule: event.target.value })}><option value="AnyOne">Anyone can complete</option><option value="Everyone">Everyone must complete</option><option value="Minimum">At least N people</option><option value="Percentage">A configured percentage</option><option value="Sequential">Sequentially, in configured order</option></select></label>
      {completionRule === 'Minimum' && <label className="field"><span>Minimum completions</span><input type="number" min="1" disabled={readOnly} value={config.minimumCompletions || '1'} onChange={event => updateConfig({ minimumCompletions: event.target.value })} /></label>}
      {completionRule === 'Percentage' && <label className="field"><span>Required percentage</span><input type="number" min="1" max="100" disabled={readOnly} value={config.requiredPercentage || '50'} onChange={event => updateConfig({ requiredPercentage: event.target.value })} /><small>The required count is rounded up from the participant snapshot.</small></label>}
      {node.nodeType === 'Approval' && <><label className="field"><span>Rejection rule</span><select disabled={readOnly} value={rejectionRule} onChange={event => updateConfig({ rejectionRule: event.target.value })}><option value="AnyRejects">Any rejection ends the approval</option><option value="WaitForAll">Wait for all responses</option><option value="MinimumRejects">Minimum number of rejections</option></select></label>{rejectionRule === 'MinimumRejects' && <label className="field"><span>Minimum rejections</span><input type="number" min="1" disabled={readOnly} value={config.minimumRejections || '1'} onChange={event => updateConfig({ minimumRejections: event.target.value })} /></label>}<label className="field"><span>Rejection reason</span><select disabled={readOnly} value={rejectionReasonRequirement} onChange={event => updateConfig({ rejectionReasonRequirement: event.target.value })}><option value="Optional">Optional</option><option value="Required">Required</option></select><small>A required reason is validated by the API and retained in workflow history.</small></label><label className="field"><span>Request changes</span><select disabled={readOnly} value={requestChangesEnabled ? 'Enabled' : 'Disabled'} onChange={event => updateConfig({ requestChangesEnabled: event.target.value === 'Enabled' ? 'true' : undefined, requestChangesTarget: event.target.value === 'Enabled' ? requestChangesTarget : undefined, requestChangesTargetNodeId: event.target.value === 'Enabled' ? config.requestChangesTargetNodeId : undefined })}><option value="Disabled">Not available</option><option value="Enabled">Allow reviewers to request changes</option></select><small>Instructions are always required and each resubmission creates a preserved workflow iteration.</small></label>{requestChangesEnabled && <label className="field"><span>Send changes to</span><select disabled={readOnly} value={requestChangesTarget} onChange={event => updateConfig({ requestChangesTarget: event.target.value, requestChangesTargetNodeId: event.target.value === 'Node' ? config.requestChangesTargetNodeId : undefined })}><option value="Originator">Workflow originator</option><option value="Node">Configured earlier stage</option></select></label>}{requestChangesEnabled && requestChangesTarget === 'Node' && <label className="field"><span>Earlier stage</span><select disabled={readOnly} value={config.requestChangesTargetNodeId || ''} onChange={event => updateConfig({ requestChangesTargetNodeId: event.target.value })}><option value="">Select a stage</option>{requestChangesTargets.map(candidate => <option key={candidate.nodeId} value={candidate.nodeId}>{candidate.name}</option>)}</select><small>The selected stage must lead forward to this approval.</small></label>}</>}
      <fieldset className="workflow-action-policy"><legend>Allowed task actions</legend>{(node.nodeType === 'Approval' ? ['Approved', 'Rejected', ...(requestChangesEnabled ? ['ChangesRequested'] : []), 'Comment'] : ['Completed', 'Comment']).map(action => <label key={action}><input type="checkbox" disabled={readOnly} checked={allowedActions.includes(action)} onChange={() => toggleAction(action)} /><span>{action === 'ChangesRequested' ? 'Request changes' : action}</span></label>)}</fieldset>
      <div className="workflow-assignment-options"><label className="field"><span>Comment visibility</span><select disabled={readOnly} value={config.commentVisibility || 'ParticipantsAndAdministrators'} onChange={event => updateConfig({ commentVisibility: event.target.value })}><option value="Participants">Participants only</option><option value="ParticipantsAndAdministrators">Participants and administrators</option><option value="AllDocumentUsers">All users with document access</option><option value="AdministratorsOnly">Administrators only</option></select></label><label className="field"><span>Notify previous participants</span><select disabled={readOnly} value={config.previousParticipantNotifications || 'OnResubmission'} onChange={event => updateConfig({ previousParticipantNotifications: event.target.value })}><option value="Never">Never</option><option value="OnResubmission">When changes are resubmitted</option><option value="OnEveryDecision">After every completed decision</option></select></label></div>
      {node.nodeType === 'Approval' && <div className="workflow-assignment-options">{allowedActions.includes('Approved') && <label className="field"><span>Approve label</span><input disabled={readOnly} maxLength={80} value={config.approvedActionLabel || ''} placeholder="Approve" onChange={event => updateConfig({ approvedActionLabel: event.target.value || undefined })} /></label>}{allowedActions.includes('Rejected') && <label className="field"><span>Reject label</span><input disabled={readOnly} maxLength={80} value={config.rejectedActionLabel || ''} placeholder="Reject" onChange={event => updateConfig({ rejectedActionLabel: event.target.value || undefined })} /></label>}{allowedActions.includes('ChangesRequested') && <label className="field"><span>Request changes label</span><input disabled={readOnly} maxLength={80} value={config.requestChangesActionLabel || ''} placeholder="Request changes" onChange={event => updateConfig({ requestChangesActionLabel: event.target.value || undefined })} /></label>}</div>}
      {node.nodeType === 'HumanTask' && allowedActions.includes('Completed') && <label className="field"><span>Complete label</span><input disabled={readOnly} maxLength={80} value={config.completedActionLabel || ''} placeholder="Complete" onChange={event => updateConfig({ completedActionLabel: event.target.value || undefined })} /></label>}
      <label className="field"><span>Document signature</span><select disabled={readOnly} value={signatureRequirement} onChange={event => updateConfig({ signatureRequirement: event.target.value, signatureFieldNames: event.target.value === 'Required' ? config.signatureFieldNames : undefined, signatureRequiredOutcomes: event.target.value === 'Required' ? signatureRequiredOutcomes : undefined })}><option value="None">No signature required</option><option value="Required">Require governed PDF signature</option></select><small>The configured outcome cannot complete until its signer saves a new document version and audit evidence.</small></label>
      {signatureRequirement === 'Required' && node.nodeType === 'Approval' && <label className="field"><span>Signature required when</span><select disabled={readOnly} value={signatureRequiredOutcomes} onChange={event => updateConfig({ signatureRequiredOutcomes: event.target.value })}><option value="Approved">Approving only</option><option value="Rejected">Rejecting only</option><option value="Approved,Rejected">Approving or rejecting</option></select><small>Approval signatures and rejection acknowledgements use outcome-specific intent text.</small></label>}
      {signatureRequirement === 'Required' && <label className="field"><span>PDF signature field names <em>Optional</em></span><input disabled={readOnly} value={config.signatureFieldNames || ''} placeholder="Approver signature, Manager initials" onChange={event => updateConfig({ signatureFieldNames: event.target.value })} /><small>Enter exact, unique PDF signature or initial field names separated by commas. The signer must complete every named field; leave empty when any PDF signature is acceptable.</small></label>}
      <label className="field"><span>Due duration <em>Optional</em></span><input disabled={readOnly} value={config.dueDuration || ''} placeholder="PT24H" onChange={event => updateConfig({ dueDuration: event.target.value })} /><small>Use an ISO 8601 duration, for example PT24H or P3D.</small></label>
      <label className="field"><span>Reminder before due <em>Optional</em></span><input disabled={readOnly} value={config.reminderBefore || ''} placeholder="PT4H" onChange={event => updateConfig({ reminderBefore: event.target.value })} /><small>Sends a governed reminder while the task remains active.</small></label>
      {config.reminderBefore && <label className="field"><span>Reminder recipient</span><select disabled={readOnly} value={config.reminderRecipient || "initiator"} onChange={event => updateConfig({ reminderRecipient: event.target.value })}><option value="initiator">Workflow initiator</option>{config.reminderRecipient && config.reminderRecipient !== "initiator" && <option value={config.reminderRecipient} disabled>Previous recipient — choose a new option</option>}</select></label>}
      <label className="field"><span>When this task is overdue <em>Optional</em></span><select disabled={readOnly} value={overdueAction} onChange={event => updateConfig({ overdueAction: event.target.value || undefined, overdueAfter: event.target.value ? overdueAfter || 'PT0S' : undefined, overdueRecipient: event.target.value ? overdueRecipient : undefined, overdueRole: undefined, overdueReason: undefined, automaticDecisionConfirmed: undefined, escalationAfter: undefined, escalationRecipient: undefined, escalationRole: undefined })}><option value="">Take no automatic action</option><option value="Notify">Notify only</option>{overdueAction === "Reassign" && <option value="Reassign" disabled>Previous reassignment policy — choose another action</option>}<option value="Escalation">Escalate</option>{node.nodeType === 'Approval' && <><option value="AutoApprove">Auto-approve</option><option value="AutoReject">Auto-reject</option></>}<option value="Terminate">Terminate workflow</option></select><small>The action runs only while this task and workflow iteration remain active.</small></label>
      {overdueAction && <label className="field"><span>Run after overdue by</span><input disabled={readOnly} value={overdueAfter} placeholder="PT2H" onChange={event => updateConfig({ overdueAfter: event.target.value, escalationAfter: undefined })} /><small>Use an ISO 8601 duration. PT0S runs as soon as the task becomes overdue.</small></label>}
      {overdueAction && overdueAction !== 'Reassign' && <label className="field"><span>Notification recipient</span><select disabled={readOnly} value={overdueRecipient} onChange={event => updateConfig({ overdueRecipient: event.target.value, escalationRecipient: undefined })}><option value="initiator">Workflow initiator</option>{overdueRecipient !== "initiator" && <option value={overdueRecipient} disabled>Previous recipient — choose a new option</option>}</select><small>The configured action and its outcome are sent to this recipient.</small></label>}
      {overdueAction === "Reassign" && <p className="form-error">This older policy uses role reassignment. Choose another overdue action and use an explicitly assigned Internal work step for human resolution.</p>}
      {automaticOverdueAction && <><label className="field"><span>Governance reason</span><textarea disabled={readOnly} rows={3} maxLength={1000} value={config.overdueReason || ''} placeholder="Explain why this automatic decision is authorized" onChange={event => updateConfig({ overdueReason: event.target.value })} /><small>This reason is stored with every automatic SLA decision.</small></label><label className="workflow-confirmation"><input type="checkbox" disabled={readOnly} checked={config.automaticDecisionConfirmed === 'true'} onChange={event => updateConfig({ automaticDecisionConfirmed: event.target.checked ? 'true' : undefined })} /><span><strong>I authorize this automatic workflow decision</strong><small>Only a tenant administrator can save and activate this configuration. Every execution is retained in audit history.</small></span></label></>}
    </div>
  }
  if (node.nodeType === 'End') return <label className="field"><span>Final outcome</span><select disabled={readOnly} value={config.finalOutcome || ''} onChange={event => onChange({ ...node, configuration: { ...config, finalOutcome: event.target.value } })}><option value="">Infer from the latest decision</option><option value="Completed">Completed</option><option value="Approved">Approved</option><option value="Rejected">Rejected</option><option value="ChangesRequested">Changes requested</option></select><small>This business outcome is displayed separately from the workflow lifecycle status.</small></label>
  if (node.nodeType === 'RepeatUntil') return <RepeatConditionConfiguration node={node} workflow={workflow} readOnly={readOnly} onChange={graph => onWorkflowChange({ ...workflow, graph })} onPreview={onRepeatPreview ? route => onRepeatPreview(node, route) : undefined} advanced={<>
    <label className="field"><span>Custom condition</span><ConditionEditor value={config.successCondition} readOnly={readOnly || Boolean(config[repeatConditionKey])} allowDefault={false} onChange={successCondition => onChange({ ...node, configuration: { ...config, successCondition } })} /><small>Choose Advanced condition as the source to edit this expression. Presets are compiled automatically.</small></label>
    <label className="field"><span>Repeated external actions</span><select disabled={readOnly} value={config.idempotencyPolicy || 'PerIteration'} onChange={event => onChange({ ...node, configuration: { ...config, idempotencyPolicy: event.target.value } })}><option value="PerIteration">One external action per attempt</option><option value="ExternalKeyRequired">Require an external idempotency key</option></select><small>Existing idempotency safeguards still apply to repeated actions.</small></label>
    {Number(config.maximumReminders || 0) > 0 && <p>Saved repeat reminder metadata is retained, but does not send reminders from this condition. Configure delivery schedules on Internal work or External request.</p>}
  </>} />
  if (node.nodeType === 'ParallelJoin') {
    const joinRule = config.joinRule || 'Everyone'
    return <div className="workflow-assignment-options">
      <label className="field"><span>Join rule</span><select disabled={readOnly} value={joinRule} onChange={event => onChange({ ...node, configuration: { ...config, joinRule: event.target.value } })}><option value="Everyone">Wait for every branch</option><option value="Any">Continue after any branch</option><option value="Minimum">Wait for a minimum number</option></select><small>Branches that are still waiting are cancelled when an Any or Minimum join releases.</small></label>
      {joinRule === 'Minimum' && <label className="field"><span>Minimum branches</span><input type="number" min="1" disabled={readOnly} value={config.minimumBranches || '1'} onChange={event => onChange({ ...node, configuration: { ...config, minimumBranches: event.target.value } })} /></label>}
    </div>
  }
  if (node.nodeType === 'SetMetadata') {
    const expressionMode = Object.prototype.hasOwnProperty.call(config, 'fieldExpressionJson')
    const changeMode = (mode: 'Literal' | 'Expression') => {
      const next = { ...config }
      if (mode === 'Expression') {
        delete next.fieldValue
        next.fieldExpressionJson = next.fieldExpressionJson || ''
      } else {
        delete next.fieldExpressionJson
        next.fieldValue = next.fieldValue || ''
      }
      onChange({ ...node, configuration: next })
    }
    return <div className="workflow-assignment-options">
      <label className="field"><span>Metadata field key</span><input disabled={readOnly} value={config.fieldKey || ''} placeholder="invoice_status" onChange={event => onChange({ ...node, configuration: { ...config, fieldKey: event.target.value } })} /><small>The field must exist on the document's active Document Type.</small></label>
      <label className="field"><span>Value source</span><select disabled={readOnly} value={expressionMode ? 'Expression' : 'Literal'} onChange={event => changeMode(event.target.value as 'Literal' | 'Expression')}><option value="Literal">Fixed value</option><option value="Expression">Deterministic calculation</option></select><small>Calculations use only bounded decimal fields and operators stored in this immutable Workflow version.</small></label>
      {expressionMode
        ? <label className="field"><span>Expression JSON</span><textarea disabled={readOnly} rows={7} value={config.fieldExpressionJson || ''} placeholder={'{"operator":"Maximum","operands":[{"value":0},{"operator":"Subtract","operands":[{"field":"submitted_amount"},{"field":"deductible"}]}]}'} onChange={event => onChange({ ...node, configuration: { ...config, fieldExpressionJson: event.target.value } })} /><small>Supported operators: Add, Subtract, Minimum, and Maximum. Values use invariant decimals.</small></label>
        : <label className="field"><span>Value</span><input disabled={readOnly} value={config.fieldValue || ''} placeholder="Approved" onChange={event => onChange({ ...node, configuration: { ...config, fieldValue: event.target.value } })} /></label>}
    </div>
  }
  if (node.nodeType === 'ChangeDocumentStatus') return <label className="field"><span>Document status</span><select disabled={readOnly} value={config.documentStatus || ''} onChange={event => onChange({ ...node, configuration: { ...config, documentStatus: event.target.value } })}><option value="">Select status</option><option value="Active">Active</option><option value="Archived">Archived</option><option value="Quarantined">Quarantined</option></select><small>Permanent deletion is intentionally unavailable to automated workflows.</small></label>
  if (node.nodeType === 'MoveDocument') return <label className="field"><span>Destination folder ID <em>Optional</em></span><input disabled={readOnly} value={config.folderId || ''} placeholder="Leave empty for room root" onChange={event => onChange({ ...node, configuration: { ...config, folderId: event.target.value } })} /><small>The runtime verifies that the folder belongs to the document's room.</small></label>
  if (node.nodeType === 'AssignOwner') {
    const ownerSource = config.ownerSource || 'Initiator'
    return <div className="workflow-assignment-options"><label className="field"><span>Owner source</span><select disabled={readOnly} value={ownerSource} onChange={event => onChange({ ...node, configuration: { ...config, ownerSource: event.target.value, ownerUserId: '' } })}><option value="Initiator">Workflow initiator</option><option value="User">Specific user</option></select></label>{ownerSource === 'User' && <label className="field"><span>Document owner</span><select disabled={readOnly} value={config.ownerUserId || ''} onChange={event => onChange({ ...node, configuration: { ...config, ownerUserId: event.target.value } })}><option value="">Select an active user</option>{members.filter(member => member.status === 'Active').map(member => <option key={member.userId} value={member.userId}>{member.displayName} ({member.email})</option>)}</select></label>}</div>
  }
  const operationKey = node.nodeType === 'IntegrationAction' ? config.actionKey
    : node.nodeType === 'WebhookApiCall' ? config.operationKey : undefined
  const advancedFields = advancedConfigurationFields[node.nodeType]
    ? [...advancedConfigurationFields[node.nodeType]!, ...(operationKey ? insuranceIntegrationMappingFields[operationKey] || [] : [])]
    : undefined
  if (advancedFields) {
    const updateAdvancedField = (field: AdvancedConfigurationField, value: string) => {
      const next = { ...config, [field.key]: value }
      if (['actionKey','operationKey','connectionId'].includes(field.key) && value !== config[field.key]) delete next.businessResultMappingJson
      if ((field.key === 'actionKey' || field.key === 'operationKey') && value !== config[field.key]) {
        delete next.partyReferenceRoleCodesJson
        delete next.partyReferenceDisclosureConfirmed
      }
      onChange({ ...node, configuration: next })
    }
    const listId = (field: AdvancedConfigurationField) => field.key === 'templateId'
      ? 'workflow-generation-template-options'
      : field.key === 'providerConnectionId' ? 'workflow-signature-connection-options'
        : field.key === 'connectionId' ? 'workflow-integration-connection-options'
          : field.key === 'policyCode' ? 'workflow-insurance-decision-policy-options' : undefined
    return <div className="workflow-assignment-options">{['IntegrationAction','WebhookApiCall'].includes(node.nodeType) && <IntegrationBusinessResultConfiguration node={node} readOnly={readOnly} onChange={onChange} />}{advancedFields.map(field => <label className="field" key={field.key}><span>{field.label}</span>{field.kind === 'json'
    ? <textarea disabled={readOnly} rows={4} value={config[field.key] || ''} placeholder={field.placeholder} onChange={event => updateAdvancedField(field, event.target.value)} />
    : field.kind === 'boolean' ? <input disabled={readOnly} type="checkbox" checked={config[field.key] === 'true'} onChange={event => updateAdvancedField(field, event.target.checked ? 'true' : '')} />
    : <input disabled={readOnly} list={listId(field)} type={field.kind === 'number' ? 'number' : 'text'} min={field.kind === 'number' ? 0 : undefined} value={config[field.key] || ''} placeholder={field.placeholder} onChange={event => updateAdvancedField(field, event.target.value)} />}{field.detail && <small>{field.detail}</small>}</label>)}
      <datalist id="workflow-generation-template-options">{generationTemplates.map(template => <option key={template.templateId} value={template.templateId}>{template.name} ({template.templateCode})</option>)}</datalist>
      <datalist id="workflow-signature-connection-options">{integrationConnections.filter(connection => connection.status === 'Active' && ['docusign', 'adobe-sign'].includes(connection.providerCode.toLowerCase())).map(connection => <option key={connection.connectionId} value={connection.connectionId}>{connection.displayName} ({connection.providerCode})</option>)}</datalist>
      <datalist id="workflow-integration-connection-options">{integrationConnections.filter(connection => connection.status === 'Active').map(connection => <option key={connection.connectionId} value={connection.connectionId}>{connection.displayName} ({connection.providerCode})</option>)}</datalist>
      <datalist id="workflow-insurance-decision-policy-options">{insuranceDecisionPolicies.filter(policy => policy.status === 'Active').map(policy => <option key={policy.policyId} value={policy.policyCode}>{policy.name} (version {policy.versionNumber})</option>)}</datalist>
      {node.nodeType === 'UpdateParticipant' && <label className="workflow-confirmation"><input type="checkbox" disabled={readOnly} checked={config.allowTrustStateMappings === 'true'} onChange={event => onChange({ ...node, configuration: { ...config, allowTrustStateMappings: event.target.checked ? 'true' : '' } })} /><span><strong>Allow automatic trust-state mappings</strong><small>Required only when the mapping changes consentStatus or verificationStatus. The change remains governed and audited.</small></span></label>}</div>
  }
  const field = node.nodeType === 'Notification'
      ? { key: 'template', label: 'Message template', placeholder: 'invoice-approved' }
      : node.nodeType === 'Timer' || node.nodeType === 'Escalation'
        ? { key: 'duration', label: 'Duration', placeholder: 'PT24H' }
        : node.nodeType === 'Decision'
          ? { key: 'description', label: 'Decision description', placeholder: 'Route by invoice amount' }
          : undefined
  if (!field) return null
  return <>
    <label className="field"><span>{field.label}</span><input disabled={readOnly} value={config[field.key] || ''} placeholder={field.placeholder} onChange={event => onChange({ ...node, configuration: { ...config, [field.key]: event.target.value } })} /></label>
    {node.nodeType === 'Notification' && <label className="field"><span>Recipient</span><input disabled={readOnly} value={config.recipient || ''} placeholder="initiator, role:Member, or email@example.com" onChange={event => onChange({ ...node, configuration: { ...config, recipient: event.target.value } })} /><small>Defaults to the workflow initiator. A role resolves all active users in that role.</small></label>}
  </>
}

type VisualConditionRule = { id: string; field: string; operator: string; value: string; valueField?: string }
type VisualConditionGroup = { id: string; logic: 'And' | 'Or'; rules: VisualConditionRule[]; groups: VisualConditionGroup[] }
type ParsedCondition = { kind: 'visual'; group: VisualConditionGroup } | { kind: 'default' } | { kind: 'legacy'; expression: string }

const conditionFields = ['document.name', 'document.roomName', 'document.roomId', 'document.typeId', 'workflow.startedBy', 'task.outcome', 'metadata.']
const conditionOperators = [
  ['Equals', 'Is'], ['NotEquals', 'Is not'], ['Contains', 'Contains'], ['NotContains', 'Does not contain'],
  ['StartsWith', 'Starts with'], ['EndsWith', 'Ends with'], ['GreaterThan', 'Greater than'],
  ['GreaterThanOrEqual', 'Greater than or equal'], ['LessThan', 'Less than'], ['LessThanOrEqual', 'Less than or equal'],
  ['In', 'Is in list'], ['NotIn', 'Is not in list'], ['IsEmpty', 'Is empty'], ['IsNotEmpty', 'Is not empty'],
  ['IsTrue', 'Is true'], ['IsFalse', 'Is false'],
]
const valuelessConditionOperators = new Set(['IsEmpty', 'IsNotEmpty', 'IsTrue', 'IsFalse'])

function newConditionGroup(): VisualConditionGroup {
  return { id: crypto.randomUUID(), logic: 'And', rules: [{ id: crypto.randomUUID(), field: 'metadata.', operator: 'Equals', value: '' }], groups: [] }
}

function parseCondition(expression?: string): ParsedCondition {
  const value = expression?.trim() || ''
  if (value.toLowerCase() === 'default' || value.toLowerCase() === 'else') return { kind: 'default' }
  if (!value.startsWith('{')) return value ? { kind: 'legacy', expression: value } : { kind: 'visual', group: newConditionGroup() }
  try {
    const parsed = JSON.parse(value) as { default?: boolean; id?: string; logic?: 'And' | 'Or'; rules?: Partial<VisualConditionRule>[]; groups?: unknown[] }
    if (parsed.default) return { kind: 'default' }
    const hydrate = (group: typeof parsed): VisualConditionGroup => ({
      id: group.id || crypto.randomUUID(), logic: group.logic === 'Or' ? 'Or' : 'And',
      rules: (group.rules || []).map(rule => ({ id: rule.id || crypto.randomUUID(), field: rule.field || '', operator: rule.operator || 'Equals', value: rule.value || '', valueField: rule.valueField || undefined })),
      groups: (group.groups || []).map(child => hydrate(child as typeof parsed)),
    })
    return { kind: 'visual', group: hydrate(parsed) }
  } catch { return { kind: 'legacy', expression: value } }
}

function serializeCondition(group: VisualConditionGroup): string {
  return JSON.stringify({ version: 1, ...group })
}

function conditionSummary(expression?: string): string {
  const parsed = parseCondition(expression)
  if (parsed.kind === 'default') return 'Otherwise'
  if (parsed.kind === 'legacy') return parsed.expression
  const describe = (group: VisualConditionGroup): string => {
    const parts = [
      ...group.rules.map(rule => valuelessConditionOperators.has(rule.operator) ? `${rule.field} ${rule.operator.replace(/([A-Z])/g, ' $1').trim().toLowerCase()}` : `${rule.field} ${conditionOperators.find(item => item[0] === rule.operator)?.[1]?.toLowerCase() || 'is'} ${rule.valueField ? `field ${rule.valueField}` : rule.value}`),
      ...group.groups.map(child => `(${describe(child)})`),
    ]
    return parts.join(` ${group.logic.toUpperCase()} `)
  }
  return describe(parsed.group)
}

function ConditionEditor({ value, readOnly, allowDefault = true, onChange }: { value?: string; readOnly: boolean; allowDefault?: boolean; onChange: (value: string) => void }) {
  const parsed = parseCondition(value)
  if (parsed.kind === 'legacy') return <div className="condition-builder condition-builder--legacy"><div><strong>Legacy condition</strong><small>This expression remains supported. Convert it when you are ready to use visual rules.</small></div><input disabled={readOnly} value={parsed.expression} onChange={event => onChange(event.target.value)} /><button className="button button--small" disabled={readOnly} onClick={() => onChange(serializeCondition(newConditionGroup()))}>Use visual builder</button></div>
  const otherwise = parsed.kind === 'default'
  const group = parsed.kind === 'visual' ? parsed.group : newConditionGroup()
  return <div className="condition-builder">
    {allowDefault && <label className="condition-otherwise"><input type="checkbox" disabled={readOnly} checked={otherwise} onChange={event => onChange(event.target.checked ? JSON.stringify({ version: 1, default: true }) : serializeCondition(newConditionGroup()))} /><span><strong>Otherwise</strong><small>Use when no earlier branch matches.</small></span></label>}
    {!otherwise && <ConditionGroupEditor group={group} depth={0} readOnly={readOnly} onChange={next => onChange(serializeCondition(next))} />}
  </div>
}

function ConditionGroupEditor({ group, depth, readOnly, onChange }: { group: VisualConditionGroup; depth: number; readOnly: boolean; onChange: (group: VisualConditionGroup) => void }) {
  const updateRule = (id: string, changes: Partial<VisualConditionRule>) => onChange({ ...group, rules: group.rules.map(rule => rule.id === id ? { ...rule, ...changes } : rule) })
  return <div className={`condition-group condition-group--depth-${Math.min(depth, 2)}`}>
    <div className="condition-group__header"><span>{depth ? 'Nested group' : 'Match'}</span><select disabled={readOnly} value={group.logic} onChange={event => onChange({ ...group, logic: event.target.value as 'And' | 'Or' })}><option value="And">All rules (AND)</option><option value="Or">Any rule (OR)</option></select></div>
    {group.rules.map(rule => <div className="condition-rule" key={rule.id}><input list="workflow-condition-fields" disabled={readOnly} value={rule.field} placeholder="metadata.field_key" onChange={event => updateRule(rule.id, { field: event.target.value })} /><select disabled={readOnly} value={rule.operator} onChange={event => updateRule(rule.id, { operator: event.target.value })}>{conditionOperators.map(([code, label]) => <option key={code} value={code}>{label}</option>)}</select>{!valuelessConditionOperators.has(rule.operator) && <><select aria-label="Comparison source" disabled={readOnly} value={rule.valueField === undefined ? 'Value' : 'Field'} onChange={event => updateRule(rule.id, event.target.value === 'Field' ? { valueField: 'metadata.', value: '' } : { valueField: undefined })}><option value="Value">Value</option><option value="Field">Another field</option></select><input list={rule.valueField === undefined ? undefined : 'workflow-condition-fields'} disabled={readOnly} value={rule.valueField ?? rule.value} placeholder={rule.valueField === undefined ? (rule.operator === 'In' || rule.operator === 'NotIn' ? 'One, Two, Three' : 'Value') : 'metadata.other_field'} onChange={event => updateRule(rule.id, rule.valueField === undefined ? { value: event.target.value } : { valueField: event.target.value })} /></>}<button className="icon-button" disabled={readOnly || group.rules.length + group.groups.length <= 1} onClick={() => onChange({ ...group, rules: group.rules.filter(item => item.id !== rule.id) })} aria-label="Remove condition"><Trash2 size={12} /></button></div>)}
    {group.groups.map(child => <div className="condition-nested" key={child.id}><ConditionGroupEditor group={child} depth={depth + 1} readOnly={readOnly} onChange={next => onChange({ ...group, groups: group.groups.map(item => item.id === child.id ? next : item) })} /><button className="button button--danger-link button--small" disabled={readOnly} onClick={() => onChange({ ...group, groups: group.groups.filter(item => item.id !== child.id) })}>Remove group</button></div>)}
    <div className="condition-group__actions"><button className="button button--small" disabled={readOnly} onClick={() => onChange({ ...group, rules: [...group.rules, { id: crypto.randomUUID(), field: 'metadata.', operator: 'Equals', value: '' }] })}><Plus size={11} />Rule</button>{depth < 2 && <button className="button button--small" disabled={readOnly} onClick={() => onChange({ ...group, groups: [...group.groups, newConditionGroup()] })}><Plus size={11} />AND/OR group</button>}</div>
    {depth === 0 && <datalist id="workflow-condition-fields">{conditionFields.map(field => <option key={field} value={field} />)}</datalist>}
  </div>
}

function EdgeEditor({ edge, direction, other, decision, repeatDecision, insuranceDecision, readOnly, onChange, onRemove }: {
  edge: WorkflowEdgeDefinition
  direction: 'To' | 'From'
  other: string
  decision: boolean
  repeatDecision: boolean
  insuranceDecision: boolean
  readOnly: boolean
  onChange: (edge: WorkflowEdgeDefinition) => void
  onRemove: () => void
}) {
  return <div className="workflow-connection-row">
    <div><span>{direction}</span><strong>{other}</strong></div>
    {direction === 'To' && (decision
      ? <ConditionEditor value={edge.condition} readOnly={readOnly} onChange={condition => onChange({ ...edge, condition })} />
      : repeatDecision
        ? <label className="field"><span>Outcome</span><select disabled={readOnly} value={edge.label || ''} onChange={event => onChange({ ...edge, label: event.target.value || undefined })}><option value="">Choose outcome</option><option value="Satisfied">Yes — condition is satisfied</option><option value="Repeat">No — repeat the configured steps</option><option value="LimitReached">Maximum attempts reached</option><option value="TimedOut">Time ran out</option><option value="NeedsAttention">Something went wrong</option></select></label>
      : insuranceDecision
        ? <select disabled={readOnly} value={edge.label || ''} onChange={event => onChange({ ...edge, label: event.target.value, condition: undefined })}><option value="">Choose outcome</option><option value="Proceed">Proceed</option><option value="ManualReview">Manual review</option><option value="Reject">Reject</option></select>
        : <input disabled={readOnly} value={edge.label || ''} placeholder="Optional label" onChange={event => onChange({ ...edge, label: event.target.value })} />)}
    <button className="icon-button" disabled={readOnly} onClick={onRemove} aria-label={`Remove connection ${direction.toLowerCase()} ${other}`}><Trash2 size={13} /></button>
  </div>
}

function WorkflowReview({ value, definition, versions, localValidation }: {
  value: Draft
  definition?: WorkflowDefinition
  versions: WorkflowVersionSummary[]
  localValidation?: string
}) {
  const workspace = useWorkspace()
  const [serverValidation, setServerValidation] = useState<WorkflowValidationResult>()
  const [validationError, setValidationError] = useState<string>()
  const [documentTypeId, setDocumentTypeId] = useState('')
  const documentTypes = useQuery({
    queryKey: ['document-types', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<DocumentTypeSummary[]>('/admin/document-types', signal),
  })
  const assignment = useQuery({
    queryKey: ['document-type-workflows', documentTypeId],
    queryFn: ({ signal }) => workspace.api.get<DocumentTypeWorkflowAssignment[]>(`/admin/document-types/${documentTypeId}/workflows`, signal),
    enabled: Boolean(documentTypeId),
    retry: false,
  })
  const assign = useMutation({
    mutationFn: () => workspace.api.putJson<DocumentTypeWorkflowAssignment>(
      `/admin/document-types/${documentTypeId}/workflow`,
      { workflowId: definition?.workflowId, workflowVersionNumber: definition?.activeVersion }),
    onSuccess: async () => { await assignment.refetch() },
  })

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setValidationError(undefined)
      void workspace.api.postJson<WorkflowValidationResult>('/admin/workflows/validate', normalizeDraft({ ...value, rowVersion: undefined }))
        .then(setServerValidation)
        .catch(error => setValidationError(error instanceof Error ? error.message : 'Validation could not be completed.'))
    }, 350)
    return () => window.clearTimeout(timer)
  }, [value, workspace.api])

  const validation = localValidation || serverValidation?.errors[0]?.message || (requirementsAreDraftOnly(value.graph) ? 'Choose compatible collection and review steps before activation. Configure external collection in its request card. Unsupported bindings can still be saved as drafts.' : undefined)
  const startNode = value.graph.nodes.find(node => node.nodeType === 'Start')
  const assignableTypes = (documentTypes.data || []).filter(item => item.lifecycleStatus === 'Active')
  return <div className="document-type-section">
    <SectionHeading icon={ShieldCheck} title="Review, activate, and assign" detail="Resolve validation issues before activating this workflow revision." />
    <div className="definition-review workflow-review">
      {validation || validationError
        ? <div className="review-warning"><AlertTriangle size={17} /><span><strong>Workflow needs attention</strong><small>{validation || validationError}</small></span></div>
        : <div className="review-ready"><CheckCircle2 size={17} /><span><strong>Workflow is ready</strong><small>Save the draft, then activate it when the definition is complete.</small></span></div>}
      <dl>
        <div><dt>Name</dt><dd>{value.name || '-'}</dd></div>
        <div><dt>Permanent code</dt><dd><code>{value.workflowCode || '-'}</code></dd></div>
        <div><dt>Availability</dt><dd>{scopeLabel(value.roomScope, value.roomIds.length)}</dd></div>
        <div><dt>Trigger</dt><dd>{startNode ? triggerSummaryFromNode(startNode) : '-'}</dd></div>
        <div><dt>Nodes</dt><dd>{value.graph.nodes.length}</dd></div>
        <div><dt>Connections</dt><dd>{value.graph.edges.length}</dd></div>
        <div><dt>Current revision</dt><dd>{definition ? `${definition.versionStatus} ${definition.versionNumber}` : 'Unsaved draft'}</dd></div>
      </dl>

      {serverValidation?.errors.length ? <section className="workflow-validation-list"><span>Validation details</span>{serverValidation.errors.map(error => <div key={`${error.path}-${error.code}`}><AlertTriangle size={14} /><p><strong>{error.message}</strong><small>{error.path}</small></p></div>)}</section> : null}

      {serverValidation?.warnings.length ? <section className="workflow-validation-list"><span>Permissions and data exposure</span>{serverValidation.warnings.map(warning => <div key={`${warning.path}-${warning.code}`}><ShieldCheck size={14} /><p><strong>{warning.message}</strong><small>{warning.path}</small></p></div>)}</section> : null}

      <section className="workflow-assignment-panel">
        <span>Document Type assignment</span>
        <strong>Assign the active revision</strong>
        <small>A Document Type may offer multiple workflows. During document creation, the user chooses one workflow or explicitly chooses no workflow; the selected workflow keeps its administrator-controlled Start trigger.</small>
        <div className="workflow-assignment-form">
          <label className="field"><span>Document Type</span><select value={documentTypeId} onChange={event => setDocumentTypeId(event.target.value)}><option value="">Select an active Document Type</option>{assignableTypes.map(item => <option key={item.documentTypeId} value={item.documentTypeId}>{item.name}</option>)}</select></label>
          <button className="button button--primary" disabled={!documentTypeId || !definition?.activeVersion || assign.isPending} onClick={() => assign.mutate()}><Link2 size={14} />Assign</button>
        </div>
        {documentTypeId && assignment.data?.some(item => item.workflowId === definition?.workflowId) && <div className="assignment-current"><CheckCircle2 size={14} /><span><strong>{definition?.name}</strong> is available for this Document Type. Document creators can select it alongside the other assigned workflows.</span></div>}
        {assign.error && <p className="form-error">{assign.error.message}</p>}
        {!definition?.activeVersion && <p className="field-empty">Activate this workflow before assigning it.</p>}
      </section>

      <section className="document-type-history">
        <div><strong>Revision history</strong><small>Activated revisions are immutable so future workflow instances can reference an exact definition.</small></div>
        {versions.length
          ? versions.map(version => <div className="document-type-history__row" key={version.versionNumber}><span><strong>Revision {version.versionNumber}</strong><small>{formatDate(version.updatedAt)}</small></span><i className={`status ${version.versionStatus === 'Active' ? 'status--success' : version.versionStatus === 'Draft' ? 'status--warning' : 'status--neutral'}`}>{version.versionStatus}</i></div>)
          : <p className="field-empty">Save the workflow to begin its revision history.</p>}
      </section>
    </div>
  </div>
}

function SectionHeading({ icon: Icon, title, detail }: { icon: ComponentType<{ size?: number }>; title: string; detail: string }) {
  return <div className="document-type-section__heading"><span><Icon size={19} /></span><div><h2>{title}</h2><p>{detail}</p></div></div>
}

function ScopeOption({ checked, title, detail, onChange }: { checked: boolean; title: string; detail: string; onChange: () => void }) {
  return <label className={`scope-option${checked ? ' is-selected' : ''}`}><input type="radio" checked={checked} onChange={onChange} /><span><strong>{title}</strong><small>{detail}</small></span></label>
}

function Step({ section, active, complete, label, icon: Icon, onClick }: { section: EditorSection; active: boolean; complete: boolean; label: string; icon: ComponentType<{ size?: number }>; onClick: () => void }) {
  const onKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
    const current = editorSections.indexOf(section)
    const next = event.key === 'Home' ? 0
      : event.key === 'End' ? editorSections.length - 1
        : event.key === 'ArrowRight' ? (current + 1) % editorSections.length
          : event.key === 'ArrowLeft' ? (current - 1 + editorSections.length) % editorSections.length
            : -1
    if (next < 0) return
    event.preventDefault()
    const nextSection = editorSections[next]
    document.getElementById(`workflow-editor-${nextSection}-tab`)?.focus()
    document.getElementById(`workflow-editor-${nextSection}-tab`)?.click()
  }
  return <button type="button" id={`workflow-editor-${section}-tab`} role="tab" aria-selected={active} aria-controls={`workflow-editor-${section}-panel`} tabIndex={active ? 0 : -1} className={`${active ? 'is-active' : ''}${complete ? ' is-complete' : ''}`} onKeyDown={onKeyDown} onClick={onClick}><Icon size={16} /><span>{label}</span>{complete && <Check size={13} aria-hidden="true" />}</button>
}

function Metric({ icon: Icon, label, value }: { icon: ComponentType<{ size?: number }>; label: string; value?: number }) {
  return <div><span><Icon size={17} /></span><p>{label}<strong>{value ?? '-'}</strong></p></div>
}

function ActivationDialog({ definition, warnings, saving, error, onOpenChange, onConfirm }: {
  definition?: WorkflowDefinition
  warnings: WorkflowSafetyWarning[]
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  const [confirmed, setConfirmed] = useState(false)
  const [safetyConfirmed, setSafetyConfirmed] = useState(false)
  useEffect(() => { if (definition) { setConfirmed(false); setSafetyConfirmed(false) } }, [definition])
  return <Dialog.Root open={Boolean(definition)} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Activate workflow revision?</Dialog.Title><Dialog.Description className="dialog__description">The new immutable revision will be used only for future workflow starts.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <label className="check-row"><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)} /><span>I understand that every running instance keeps its exact activated revision and is not migrated automatically.</span></label>
    {warnings.length > 0 && <><section className="workflow-validation-list"><span>Permissions and data exposure</span>{warnings.map(warning => <div key={`${warning.path}-${warning.code}`}><AlertTriangle size={14} /><p><strong>{warning.message}</strong><small>{warning.path}</small></p></div>)}</section><label className="check-row"><input type="checkbox" checked={safetyConfirmed} onChange={event => setSafetyConfirmed(event.target.checked)} /><span>I reviewed these permissions, destinations, and minimum-data mappings.</span></label></>}
    {error && <p className="form-error">{error}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || !confirmed || (warnings.length > 0 && !safetyConfirmed)} onClick={onConfirm}><Check size={15} />{saving ? 'Activating' : 'Activate revision'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function ArchiveDialog({ definition, saving, error, onOpenChange, onConfirm }: {
  definition?: WorkflowDefinition
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  return <Dialog.Root open={Boolean(definition)} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Archive workflow?</Dialog.Title><Dialog.Description className="dialog__description">{definition?.name} will no longer accept edits, activation, or new assignments. Audit records and existing assignments are retained.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {error && <p className="form-error">{error}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--danger" disabled={saving} onClick={onConfirm}><Archive size={15} />Archive workflow</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function createTemplateDraft(templateId: WorkflowTemplateId): Draft {
  if (templateId === 'blank') return emptyDraft()
  const draft = emptyDraft()
  const node = (nodeType: WorkflowNodeType, nodeKey: string, name: string, positionX: number, positionY: number, configuration: Record<string, string> = {}): WorkflowNodeDefinition => ({
    nodeId: crypto.randomUUID(), nodeType, nodeKey, name, positionX, positionY,
    configuration: nodeType === 'Start' ? { triggerMode: 'Automatic', triggerEvent: 'DocumentCreated', terminationPolicy: 'Initiator', ...configuration } : configuration,
  })
  const edge = (source: WorkflowNodeDefinition, target: WorkflowNodeDefinition, label?: string, condition?: string): WorkflowEdgeDefinition => ({
    edgeId: crypto.randomUUID(), sourceNodeId: source.nodeId, targetNodeId: target.nodeId, label, condition,
  })
  if (templateId === 'approval') {
    const start = node('Start', 'start', 'Start', 80, 180)
    const approval = node('Approval', 'manager-approval', 'Manager approval', 330, 180, {
      assignmentMode: 'Initiator', completionRule: 'AnyOne', rejectionRule: 'AnyRejects', dueDuration: 'P1D', reminderBefore: 'PT4H',
    })
    const approved = node('End', 'approved', 'Approved', 600, 100, { finalOutcome: 'Approved' })
    const rejected = node('End', 'rejected', 'Rejected', 600, 270, { finalOutcome: 'Rejected' })
    return { ...draft, name: 'Single approval', workflowCode: 'single-approval', description: 'A governed document approval with a due-date reminder.', graph: { nodes: [start, approval, approved, rejected], edges: [edge(start, approval), edge(approval, approved, 'Approved'), edge(approval, rejected, 'Rejected')] } }
  }
  if (templateId === 'parallel') {
    const start = node('Start', 'start', 'Start', 40, 220)
    const split = node('ParallelSplit', 'parallel-review', 'Parallel review', 230, 220)
    const business = node('HumanTask', 'business-review', 'Business review', 450, 100, { assignmentMode: 'RoomMembers', completionRule: 'AnyOne', dueDuration: 'P2D' })
    const compliance = node('HumanTask', 'compliance-review', 'Compliance review', 450, 340, { assignmentMode: 'RoomMembers', completionRule: 'AnyOne', dueDuration: 'P2D' })
    const join = node('ParallelJoin', 'reviews-complete', 'Reviews complete', 690, 220, { joinRule: 'Everyone' })
    const end = node('End', 'end', 'End', 900, 220)
    return { ...draft, name: 'Parallel review', workflowCode: 'parallel-review', description: 'Run business and compliance reviews concurrently, then wait for both.', graph: { nodes: [start, split, business, compliance, join, end], edges: [edge(start, split), edge(split, business), edge(split, compliance), edge(business, join), edge(compliance, join), edge(join, end)] } }
  }
  if (templateId === 'insurance') {
    const start = node('Start', 'start', 'Start', 40, 260)
    const claimant = node('ResolveParticipant', 'resolve-claimant', 'Resolve claimant', 230, 260, {
      participantRoleCode: 'claimant', resolutionSource: 'Api',
    })
    const policyLookup = node('IntegrationAction', 'find-policy', 'Find matching policy', 440, 260, {
      connectionId: '00000000-0000-0000-0000-000000000003', actionKey: 'insurance.policy.find', maximumAttempts: '5',
    })
    const policyMatch = node('Decision', 'require-one-policy', 'Require one policy match', 670, 260)
    const coverageValidation = node('IntegrationAction', 'validate-coverage', 'Validate policy coverage', 900, 260, {
      connectionId: '00000000-0000-0000-0000-000000000003', actionKey: 'insurance.policy.coverage.validate', maximumAttempts: '5',
    })
    const duplicateLookup = node('IntegrationAction', 'find-duplicate-claims', 'Find duplicate claims', 1130, 260, {
      connectionId: '00000000-0000-0000-0000-000000000003', actionKey: 'insurance.claim.duplicates.find', maximumAttempts: '5',
    })
    const damageRequirement = node('EvidenceRequirement', 'damage-evidence', 'Damage photographs', 1360, 170, {
      requirementCode: 'damage_photos', requirementLabel: 'Damage photographs', participantRoleCode: 'claimant',
      minimumFileCount: '1', maximumFileCount: '5', acceptedMediaTypes: 'image/jpeg,image/png,application/pdf',
      maximumFileSizeBytes: '52428800', dueDuration: 'P5D', destinationJson: '{"collection":"Evidence"}',
      verificationPolicyJson: '{"malwareScan":true,"analysisProfile":"insurance-damage-standard"}',
      reminderPolicyJson: '{"interval":"P2D","maximum":2}', correctionPolicyJson: '{"maximumRounds":2}',
    })
    const estimateRequirement = node('EvidenceRequirement', 'repair-estimate', 'Repair estimate', 1360, 360, {
      requirementCode: 'repair_estimate', requirementLabel: 'Repair estimate', participantRoleCode: 'claimant',
      minimumFileCount: '1', maximumFileCount: '3', acceptedMediaTypes: 'application/pdf,image/jpeg,image/png',
      maximumFileSizeBytes: '26214400', dueDuration: 'P5D', destinationJson: '{"collection":"Evidence"}',
      verificationPolicyJson: '{"malwareScan":true,"analysisProfile":"insurance-estimate-standard"}',
      reminderPolicyJson: '{"interval":"P2D","maximum":2}', correctionPolicyJson: '{"maximumRounds":2}',
    })
    const damageRequest = node('ExternalRequest', 'request-damage-evidence', 'Request damage evidence', 1770, 120, {
      participantRoleCode: 'claimant', requestTemplateKey: 'damage-evidence-request', requestKind: 'Evidence',
      requirementCode: 'damage_photos', capabilityLifetime: 'P7D',
      dueDuration: 'P5D', reminderInterval: 'P2D', maximumReminders: '2', maximumCorrectionRounds: '2',
    })
    const estimateRequest = node('ExternalRequest', 'request-repair-estimate', 'Request repair estimate', 1770, 400, {
      participantRoleCode: 'claimant', requestTemplateKey: 'repair-estimate-request', requestKind: 'Evidence',
      requirementCode: 'repair_estimate', capabilityLifetime: 'P7D',
      dueDuration: 'P5D', reminderInterval: 'P2D', maximumReminders: '2', maximumCorrectionRounds: '2',
    })
    const damageProcessing = node('OcrClassificationExtraction', 'process-damage-evidence', 'Process damage evidence', 1890, 20, {
      processingProfileKey: 'insurance-damage-standard',
    })
    const estimateProcessing = node('OcrClassificationExtraction', 'process-repair-estimate', 'Process repair estimate', 1890, 520, {
      processingProfileKey: 'insurance-estimate-standard',
    })
    const damageValidation = node('ValidateEvidence', 'validate-damage-evidence', 'Validate damage evidence', 2000, 100, {
      requirementCode: 'damage_photos', validationPolicyKey: 'insurance-damage-standard',
    })
    const estimateValidation = node('ValidateEvidence', 'validate-repair-estimate', 'Validate repair estimate', 2000, 420, {
      requirementCode: 'repair_estimate', validationPolicyKey: 'insurance-estimate-standard',
    })
    const damageCorrection = node('RequestCorrection', 'correct-damage-evidence', 'Correct damage evidence', 2230, 20, {
      requirementCode: 'damage_photos', participantRoleCode: 'claimant', correctionTemplateKey: 'damage-evidence-correction',
      dueDuration: 'P3D', reminderInterval: 'P1D', maximumReminders: '2', maximumCorrectionRounds: '2', capabilityLifetime: 'P5D',
    })
    const damageRevalidation = node('ValidateEvidence', 'revalidate-damage-evidence', 'Revalidate damage evidence', 2460, 20, {
      requirementCode: 'damage_photos', validationPolicyKey: 'insurance-damage-standard',
    })
    const estimateCorrection = node('RequestCorrection', 'correct-repair-estimate', 'Correct repair estimate', 2230, 500, {
      requirementCode: 'repair_estimate', participantRoleCode: 'claimant', correctionTemplateKey: 'repair-estimate-correction',
      dueDuration: 'P3D', reminderInterval: 'P1D', maximumReminders: '2', maximumCorrectionRounds: '2', capabilityLifetime: 'P5D',
    })
    const estimateRevalidation = node('ValidateEvidence', 'revalidate-repair-estimate', 'Revalidate repair estimate', 2460, 500, {
      requirementCode: 'repair_estimate', validationPolicyKey: 'insurance-estimate-standard',
    })
    const damageReview = node('Approval', 'damage-exception-review', 'Review damage evidence', 2460, 180, {
      assignmentMode: 'RoomMembers', completionRule: 'AnyOne', rejectionRule: 'AnyRejects', dueDuration: 'P1D',
    })
    const estimateReview = node('Approval', 'estimate-exception-review', 'Review repair estimate', 2460, 380, {
      assignmentMode: 'RoomMembers', completionRule: 'AnyOne', rejectionRule: 'AnyRejects', dueDuration: 'P1D',
    })
    const evidenceGate = node('WaitForEvidence', 'all-evidence-accepted', 'All evidence accepted', 2700, 260, {
      gateRuleJson: '{"requirementCodes":["damage_photos","repair_estimate"],"allRequiredAccepted":true}',
    })
    const claimDecision = node('InsuranceClaimDecision', 'claim-policy-decision', 'Apply claim decision policy', 2930, 260, {
      policyCode: 'replace-with-active-policy',
    })
    const assessment = node('Approval', 'adjuster-assessment', 'Adjuster assessment', 3160, 260, {
      assignmentMode: 'RoomMembers', completionRule: 'AnyOne', rejectionRule: 'AnyRejects',
      dueDuration: 'P2D', reminderBefore: 'PT4H',
    })
    const createClaim = node('IntegrationAction', 'create-claim', 'Create insurer claim', 3390, 180, {
      connectionId: '00000000-0000-0000-0000-000000000003', actionKey: 'insurance.claim.create', maximumAttempts: '5',
    })
    const generate = node('GenerateDocument', 'generate-decision', 'Generate decision letter', 3620, 180, {
      templateId: '00000000-0000-0000-0000-000000000001', destination: 'DecisionDocuments', outputName: 'Claim decision.pdf', maximumAttempts: '5',
    })
    const signature = node('RequestSignature', 'claimant-signature', 'Request claimant signature', 3850, 180, {
      participantRoleCode: 'claimant', providerConnectionId: '00000000-0000-0000-0000-000000000002',
      source: 'GeneratedDocument', sourceNodeKey: 'generate-decision', maximumAttempts: '5',
    })
    const closeClaimStatus = node('SetMetadata', 'set-closed-claim-status', 'Set target claim status', 4080, 180, {
      fieldKey: 'insurance.targetClaimStatus', fieldValue: 'Closed',
    })
    const notifySystem = node('IntegrationAction', 'notify-claim-system', 'Notify claim system', 4310, 180, {
      connectionId: '00000000-0000-0000-0000-000000000003', actionKey: 'insurance.claim.status.update', maximumAttempts: '5',
    })
    const approved = node('End', 'approved', 'Claim closed', 4550, 180, { finalOutcome: 'Approved' })
    const rejected = node('End', 'rejected', 'Claim rejected', 3620, 420, { finalOutcome: 'Rejected' })
    const attention = node('End', 'needs-attention', 'Needs attention', 2700, 620, { finalOutcome: 'NeedsResolution' })
    const onePolicyCondition = JSON.stringify({ logic: 'And', rules: [{ field: 'metadata.insurance.policyMatchCount', operator: 'Equals', value: '1' }] })
    const ambiguousPolicyCondition = JSON.stringify({ default: true })
    return {
      ...draft,
      name: 'Insurance claim automation',
      workflowCode: 'insurance-claim-automation',
      description: 'End-to-end canonical policy lookup, coverage and duplicate checks, evidence, correction, assessment, generation, signature, and claim-system automation. Replace the placeholder policy, template, and connection IDs and configure governed response mappings before activation.',
      graph: {
        nodes: [start, claimant, policyLookup, policyMatch, coverageValidation, duplicateLookup,
          damageRequirement, estimateRequirement,
          damageRequest, estimateRequest, damageProcessing, estimateProcessing,
          damageValidation, estimateValidation,
          damageCorrection, damageRevalidation, estimateCorrection, estimateRevalidation,
          damageReview, estimateReview, evidenceGate, claimDecision, assessment, createClaim,
          generate, signature, closeClaimStatus, notifySystem,
          approved, rejected, attention],
        edges: [
          edge(start, claimant), edge(claimant, policyLookup),
          edge(policyLookup, policyMatch, 'Succeeded', 'Succeeded'), edge(policyLookup, attention, 'Needs resolution', 'NeedsResolution'),
          edge(policyMatch, coverageValidation, 'One policy', onePolicyCondition), edge(policyMatch, attention, 'Needs attention', ambiguousPolicyCondition),
          edge(coverageValidation, duplicateLookup, 'Succeeded', 'Succeeded'), edge(coverageValidation, attention, 'Needs resolution', 'NeedsResolution'),
          edge(duplicateLookup, damageRequirement, 'Succeeded', 'Succeeded'), edge(duplicateLookup, attention, 'Needs resolution', 'NeedsResolution'),
          edge(damageRequirement, estimateRequirement),
          edge(estimateRequirement, damageRequest),
          edge(damageRequest, damageProcessing, 'Completed', 'Completed'), edge(damageProcessing, damageValidation),
          edge(damageRequest, attention, 'No response', 'NoResponse'), edge(damageRequest, attention, 'Delivery failed', 'DeliveryFailed'),
          edge(damageRequest, attention, 'Other failure', 'default'),
          edge(estimateRequest, estimateProcessing, 'Completed', 'Completed'), edge(estimateProcessing, estimateValidation),
          edge(estimateRequest, attention, 'No response', 'NoResponse'), edge(estimateRequest, attention, 'Delivery failed', 'DeliveryFailed'),
          edge(estimateRequest, attention, 'Other failure', 'default'),
          edge(damageValidation, estimateRequest, 'Accepted', 'Accepted'), edge(damageValidation, damageCorrection, 'Rejected', 'Rejected'), edge(damageValidation, damageReview, 'Needs review', 'NeedsReview'),
          edge(damageValidation, attention, 'Other outcome', 'default'),
          edge(damageCorrection, damageRevalidation, 'Completed', 'Completed'), edge(damageCorrection, attention, 'No response', 'NoResponse'), edge(damageCorrection, attention, 'Delivery failed', 'DeliveryFailed'), edge(damageCorrection, attention, 'Correction limit reached', 'CorrectionLimitReached'),
          edge(damageCorrection, attention, 'Other failure', 'default'),
          edge(damageRevalidation, estimateRequest, 'Accepted', 'Accepted'), edge(damageRevalidation, attention, 'Rejected', 'Rejected'), edge(damageRevalidation, damageReview, 'Needs review', 'NeedsReview'),
          edge(damageRevalidation, attention, 'Other outcome', 'default'),
          edge(damageReview, estimateRequest, 'Approved'), edge(damageReview, attention, 'Rejected'),
          edge(estimateValidation, evidenceGate, 'Accepted', 'Accepted'), edge(estimateValidation, estimateCorrection, 'Rejected', 'Rejected'), edge(estimateValidation, estimateReview, 'Needs review', 'NeedsReview'),
          edge(estimateValidation, attention, 'Other outcome', 'default'),
          edge(estimateCorrection, estimateRevalidation, 'Completed', 'Completed'), edge(estimateCorrection, attention, 'No response', 'NoResponse'), edge(estimateCorrection, attention, 'Delivery failed', 'DeliveryFailed'), edge(estimateCorrection, attention, 'Correction limit reached', 'CorrectionLimitReached'),
          edge(estimateCorrection, attention, 'Other failure', 'default'),
          edge(estimateRevalidation, evidenceGate, 'Accepted', 'Accepted'), edge(estimateRevalidation, attention, 'Rejected', 'Rejected'), edge(estimateRevalidation, estimateReview, 'Needs review', 'NeedsReview'),
          edge(estimateRevalidation, attention, 'Other outcome', 'default'),
          edge(estimateReview, evidenceGate, 'Approved'), edge(estimateReview, attention, 'Rejected'),
          edge(evidenceGate, claimDecision, 'Satisfied', 'Satisfied'),
          edge(claimDecision, createClaim, 'Proceed'), edge(claimDecision, assessment, 'ManualReview'), edge(claimDecision, rejected, 'Reject'),
          edge(assessment, createClaim, 'Approved'), edge(assessment, rejected, 'Rejected'),
          edge(createClaim, generate, 'Succeeded', 'Succeeded'), edge(createClaim, attention, 'Needs resolution', 'NeedsResolution'),
          edge(generate, signature, 'Succeeded', 'Succeeded'), edge(generate, attention, 'Needs resolution', 'NeedsResolution'),
          edge(signature, closeClaimStatus, 'Completed', 'Completed'), edge(signature, rejected, 'Declined', 'Declined'),
          edge(signature, attention, 'Needs resolution', 'NeedsResolution'), edge(signature, attention, 'Other failure', 'default'),
          edge(closeClaimStatus, notifySystem),
          edge(notifySystem, approved, 'Succeeded', 'Succeeded'), edge(notifySystem, attention, 'Needs resolution', 'NeedsResolution'),
        ],
      },
    }
  }
  const start = node('Start', 'start', 'Start', 70, 200)
  const decision = node('Decision', 'route-by-amount', 'Route by amount', 300, 200)
  const approval = node('Approval', 'high-value-approval', 'High-value approval', 550, 90, { assignmentMode: 'RoomMembers', completionRule: 'AnyOne', rejectionRule: 'AnyRejects', dueDuration: 'P1D' })
  const standardEnd = node('End', 'standard-route', 'Standard route', 550, 330)
  const approvedEnd = node('End', 'approved', 'Approved', 810, 40, { finalOutcome: 'Approved' })
  const rejectedEnd = node('End', 'rejected', 'Rejected', 810, 160, { finalOutcome: 'Rejected' })
  const amountCondition = JSON.stringify({ logic: 'And', rules: [{ field: 'metadata.amount', operator: 'GreaterThanOrEqual', value: '1000' }] })
  const fallbackCondition = JSON.stringify({ default: true })
  return { ...draft, name: 'Conditional routing', workflowCode: 'conditional-routing', description: 'Route high-value documents for approval using metadata.', graph: { nodes: [start, decision, approval, standardEnd, approvedEnd, rejectedEnd], edges: [edge(start, decision), edge(decision, approval, 'High value', amountCondition), edge(decision, standardEnd, 'Standard', fallbackCondition), edge(approval, approvedEnd, 'Approved'), edge(approval, rejectedEnd, 'Rejected')] } }
}

function toDraft(value: WorkflowDefinition): Draft {
  return {
    workflowCode: value.workflowCode,
    name: value.name,
    description: value.description || '',
    roomScope: value.roomScope,
    roomIds: value.roomIds,
    graph: value.graph,
    rowVersion: value.rowVersion,
  }
}

function normalizeDraft(value: Draft): Draft {
  return {
    ...value,
    workflowCode: codeFrom(value.workflowCode),
    name: value.name.trim(),
    description: value.description?.trim() || undefined,
    roomIds: value.roomScope === 'SelectedRooms' ? value.roomIds : [],
    graph: normalizeWorkflowGraph(value.graph, codeFrom),
  }
}

function validateDraft(value: Draft) {
  if (!value.name.trim()) return 'Enter a workflow name.'
  if (!value.workflowCode.trim()) return 'Enter a permanent workflow code.'
  if (value.roomScope === 'SelectedRooms' && !value.roomIds.length) return 'Select at least one room.'
  return validateGraphLocally(value)
}

function validateGraphLocally(value: Draft) {
  return designerProblems(value)[0]?.message
}

function triggerSummaryFromNode(node: WorkflowNodeDefinition) {
  const mode = node.configuration.triggerMode || 'Automatic'
  if (mode === 'Manual') return 'An authorized user starts it from the document.'
  if (mode === 'Conditional') return node.configuration.triggerCondition
    ? `Starts when ${conditionSummary(node.configuration.triggerCondition)}.`
    : 'Starts only when configured conditions match.'
  return 'Starts automatically after the document is saved.'
}

function triggerProblem(value: Draft) {
  const start = value.graph.nodes.find(node => node.nodeType === 'Start')
  if (!start) return 'Add a Start node before configuring the trigger.'
  const mode = start.configuration.triggerMode || 'Automatic'
  if (!['Automatic', 'Conditional', 'Manual'].includes(mode)) return 'Choose Automatic, Conditional, or Manual start.'
  if (mode === 'Conditional' && !validTriggerCondition(start.configuration.triggerCondition)) return 'Add a complete document start condition.'
  if (mode === 'Manual' && !['RoomMembers', 'DocumentManagers', 'TenantAdministrators'].includes(start.configuration.manualStartPermission || 'RoomMembers')) return 'Choose who may start the workflow manually.'
  return undefined
}

function validTriggerCondition(expression?: string) {
  const parsed = parseCondition(expression)
  if (parsed.kind === 'default') return false
  if (parsed.kind === 'legacy') return Boolean(parsed.expression.trim())
  const validGroup = (group: VisualConditionGroup): boolean => {
    const items = group.rules.length + group.groups.length
    return items > 0
      && group.rules.every(rule => Boolean(rule.field.trim() && rule.operator && (valuelessConditionOperators.has(rule.operator) || (rule.valueField ?? rule.value).trim())))
      && group.groups.every(validGroup)
  }
  return validGroup(parsed.group)
}

type DesignerProblem = { nodeId?: string; message: string }

function designerProblems(value: Draft): DesignerProblem[] {
  const { nodes, edges } = value.graph
  const problems: DesignerProblem[] = []
  const starts = nodes.filter(node => node.nodeType === 'Start')
  const ends = nodes.filter(node => node.nodeType === 'End')
  if (starts.length !== 1) problems.push({ message: 'Add exactly one Start node.' })
  if (!ends.length) problems.push({ message: 'Add at least one End node.' })
  const nodeIds = new Set(nodes.map(node => node.nodeId))
  const duplicateKeys = new Set(nodes.filter((node, index) => nodes.findIndex(candidate => candidate.nodeKey.trim().toLowerCase() === node.nodeKey.trim().toLowerCase()) !== index).map(node => node.nodeKey.trim().toLowerCase()))
  for (const node of nodes) {
    if (!node.name.trim() || !node.nodeKey.trim()) problems.push({ nodeId: node.nodeId, message: 'Every node needs a name and node key.' })
    if (duplicateKeys.has(node.nodeKey.trim().toLowerCase())) problems.push({ nodeId: node.nodeId, message: `Node key "${node.nodeKey}" is duplicated.` })
    const incoming = edges.filter(edge => edge.targetNodeId === node.nodeId)
    const outgoing = edges.filter(edge => edge.sourceNodeId === node.nodeId)
    if (node.nodeType === 'Start' && incoming.length) problems.push({ nodeId: node.nodeId, message: 'The Start node cannot have incoming connections.' })
    if (node.nodeType === 'Start') {
      const problem = triggerProblem(value)
      if (problem) problems.push({ nodeId: node.nodeId, message: problem })
    }
    if (node.nodeType === 'End' && outgoing.length) problems.push({ nodeId: node.nodeId, message: 'End nodes cannot have outgoing connections.' })
    if (node.nodeType !== 'Start' && !incoming.length) problems.push({ nodeId: node.nodeId, message: `${node.name || 'This node'} needs an incoming connection.` })
    if (node.nodeType !== 'End' && !outgoing.length) problems.push({ nodeId: node.nodeId, message: `${node.name || 'This node'} needs an outgoing connection.` })
    if (node.nodeType === 'Decision') {
      if (outgoing.length < 2) problems.push({ nodeId: node.nodeId, message: `${node.name} needs at least two branches.` })
      if (outgoing.some(edge => !edge.condition?.trim())) problems.push({ nodeId: node.nodeId, message: `Every branch from ${node.name} needs a condition.` })
      if (outgoing.filter(edge => isDefaultCondition(edge.condition)).length > 1) problems.push({ nodeId: node.nodeId, message: `${node.name} can have only one Otherwise branch.` })
    }
    if (node.nodeType === 'InsuranceClaimDecision') {
      if (!node.configuration.policyCode?.trim())
        problems.push({ nodeId: node.nodeId, message: `${node.name} needs an active claim decision policy.` })
      for (const outcome of ['Proceed', 'ManualReview', 'Reject']) {
        const count = outgoing.filter(edge => edge.label?.trim().toLowerCase() === outcome.toLowerCase()).length
        if (count !== 1) problems.push({ nodeId: node.nodeId, message: `${node.name} needs exactly one outgoing connection labelled ${outcome}.` })
      }
    }
    if (node.nodeType === 'Approval') {
      const approvedRoutes = outgoing.filter(edge => edge.label?.trim().toLowerCase() === 'approved').length
      const rejectedRoutes = outgoing.filter(edge => edge.label?.trim().toLowerCase() === 'rejected').length
      if (approvedRoutes !== 1) problems.push({ nodeId: node.nodeId, message: `${node.name} needs exactly one outgoing connection labelled Approved.` })
      if (rejectedRoutes !== 1) problems.push({ nodeId: node.nodeId, message: `${node.name} needs exactly one outgoing connection labelled Rejected.` })
      if (node.configuration.requestChangesEnabled === 'true' && node.configuration.requestChangesTarget === 'Node' && !node.configuration.requestChangesTargetNodeId) problems.push({ nodeId: node.nodeId, message: `${node.name} needs an earlier stage for requested changes.` })
    }
    if (node.nodeType === 'ParallelSplit' && outgoing.length < 2) problems.push({ nodeId: node.nodeId, message: `${node.name} needs at least two outgoing branches.` })
    if (node.nodeType === 'ParallelJoin' && (incoming.length < 2 || outgoing.length !== 1)) problems.push({ nodeId: node.nodeId, message: `${node.name} needs at least two inputs and exactly one output.` })
    if (node.nodeType === 'SetMetadata') {
      const hasLiteral = Object.prototype.hasOwnProperty.call(node.configuration, 'fieldValue')
      const hasExpression = Boolean(node.configuration.fieldExpressionJson?.trim())
      if (!node.configuration.fieldKey?.trim() || hasLiteral === hasExpression)
        problems.push({ nodeId: node.nodeId, message: `${node.name} needs a metadata field and exactly one literal value or deterministic expression.` })
      if (hasExpression) {
        try { JSON.parse(node.configuration.fieldExpressionJson!) }
        catch { problems.push({ nodeId: node.nodeId, message: `${node.name} has invalid expression JSON.` }) }
      }
    }
    if (node.nodeType === 'ChangeDocumentStatus' && !['Active', 'Archived', 'Quarantined'].includes(node.configuration.documentStatus || '')) problems.push({ nodeId: node.nodeId, message: `${node.name} needs a supported document status.` })
    if (node.nodeType === 'MoveDocument' && node.configuration.folderId && !/^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(node.configuration.folderId)) problems.push({ nodeId: node.nodeId, message: `${node.name} has an invalid destination folder ID.` })
    if (node.nodeType === 'AssignOwner' && node.configuration.ownerSource === 'User' && !node.configuration.ownerUserId) problems.push({ nodeId: node.nodeId, message: `${node.name} needs a selected owner.` })
    if (['HumanTask', 'Approval'].includes(node.nodeType)) {
      const due = node.configuration.dueDuration
      const durations = [due, node.configuration.reminderBefore, node.configuration.escalationAfter, node.configuration.overdueAfter].filter(Boolean)
      if (durations.some(duration => !isIsoDuration(duration!))) problems.push({ nodeId: node.nodeId, message: `${node.name} has an invalid SLA duration.` })
      if (!due && (node.configuration.reminderBefore || node.configuration.escalationAfter || node.configuration.overdueAction)) problems.push({ nodeId: node.nodeId, message: `${node.name} needs a due duration before reminders or overdue actions.` })
      if (node.configuration.overdueAction && !node.configuration.overdueAfter) problems.push({ nodeId: node.nodeId, message: `${node.name} needs an overdue delay.` })
      if (node.configuration.overdueAction === 'Reassign' && !node.configuration.overdueRole) problems.push({ nodeId: node.nodeId, message: `${node.name} needs an overdue reassignment role.` })
      if (['Notify', 'Escalation'].includes(node.configuration.overdueAction || '') && !node.configuration.overdueRecipient?.trim()) problems.push({ nodeId: node.nodeId, message: `${node.name} needs an overdue notification recipient.` })
      if (['AutoApprove', 'AutoReject', 'Terminate'].includes(node.configuration.overdueAction || '') && (!node.configuration.overdueReason?.trim() || node.configuration.automaticDecisionConfirmed !== 'true')) problems.push({ nodeId: node.nodeId, message: `${node.name} needs an automatic-decision reason and administrator confirmation.` })
    }
  }
  for (const edge of edges) if (!nodeIds.has(edge.sourceNodeId) || !nodeIds.has(edge.targetNodeId) || edge.sourceNodeId === edge.targetNodeId) problems.push({ message: 'A connection has an invalid source or destination.' })
  if (starts.length === 1) {
    const reachable = new Set<string>()
    const pending = [starts[0].nodeId]
    while (pending.length) {
      const current = pending.pop()!
      if (reachable.has(current)) continue
      reachable.add(current)
      edges.filter(edge => edge.sourceNodeId === current).forEach(edge => pending.push(edge.targetNodeId))
    }
    nodes.filter(node => !reachable.has(node.nodeId)).forEach(node => problems.push({ nodeId: node.nodeId, message: `${node.name} is not reachable from Start.` }))
  }
  return problems.filter((problem, index) => problems.findIndex(candidate => candidate.nodeId === problem.nodeId && candidate.message === problem.message) === index)
}

function isDefaultCondition(value?: string) {
  if (!value) return false
  if (['default', 'else'].includes(value.trim().toLowerCase())) return true
  try { return JSON.parse(value).default === true } catch { return false }
}

function isIsoDuration(value: string) {
  return /^P(?=\d|T\d)(?:\d+D)?(?:T(?=\d)(?:\d+H)?(?:\d+M)?(?:\d+(?:\.\d+)?S)?)?$/i.test(value.trim())
}

function codeFrom(value: string) {
  return value.trimStart().toLowerCase().replace(/\s+/g, '-').replace(/[^a-z0-9_-]/g, '')
}

function scopeLabel(scope: WorkflowRoomScope, roomCount?: number) {
  if (scope === 'AllRooms') return 'All current and future rooms'
  if (scope === 'OrganizationTemplate') return 'Organization template'
  return roomCount == null ? 'Selected rooms' : `${roomCount} selected room${roomCount === 1 ? '' : 's'}`
}

function lifecycleLabel(status: WorkflowSummary['lifecycleStatus']) {
  return status === 'DraftOnly' ? 'Draft' : status
}

function workflowSafetyWarnings(roomScope: WorkflowRoomScope, nodes: WorkflowNodeDefinition[]): WorkflowSafetyWarning[] {
  const warnings: WorkflowSafetyWarning[] = []
  if (roomScope === 'AllRooms') warnings.push({
    code: 'WorkflowAllRoomsExposureWarning',
    path: 'roomScope',
    message: 'This workflow is available in every room. Confirm that its participants, integrations, and field policies are appropriate for all room audiences.',
  })
  for (const node of [...nodes].sort((left, right) => left.nodeKey.localeCompare(right.nodeKey))) {
    const path = `graph.nodes[${node.nodeKey}]`
    if (node.configuration.fieldPoliciesJson?.trim()) warnings.push({
      code: 'WorkflowStagePermissionWarning',
      path: `${path}.configuration.fieldPoliciesJson`,
      message: `${node.name} applies role-based field visibility or edit permissions. Confirm every allowed role before activation.`,
    })
    const exposure = node.nodeType === 'ExternalRequest' || node.nodeType === 'RequestCorrection'
      ? 'creates a capability link and exposes only the configured request or evidence fields to an external participant'
      : node.nodeType === 'SendEmail'
        ? 'sends configured participant contact data and message content through the selected email delivery provider'
        : node.nodeType === 'SendSms'
          ? 'sends configured participant contact data and message content through the selected SMS delivery provider'
          : node.nodeType === 'RequestSignature'
            ? 'sends an immutable document version and signer details to the selected signature provider'
            : node.nodeType === 'OcrClassificationExtraction'
              ? 'sends immutable content and configured field context through the governed processing adapter'
              : node.nodeType === 'IntegrationAction'
                ? 'sends configured document, participant, or workflow mappings to the selected integration connection'
                : node.nodeType === 'WebhookApiCall'
                  ? 'sends configured document, participant, or workflow mappings to an external webhook endpoint'
                  : undefined
    if (exposure) warnings.push({
      code: 'WorkflowExternalDataExposureWarning',
      path,
      message: `${node.name} ${exposure}. Confirm the destination and minimum-data mappings before activation.`,
    })
  }
  return warnings
}

function statusClass(status: WorkflowSummary['lifecycleStatus']) {
  return status === 'Active' ? 'status--success' : status === 'Archived' ? 'status--neutral' : 'status--warning'
}

function formatDate(value: string) {
  return new Date(value).toLocaleDateString([], { month: 'short', day: 'numeric', year: 'numeric' })
}
