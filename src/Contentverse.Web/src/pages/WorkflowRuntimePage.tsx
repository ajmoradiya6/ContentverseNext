import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Activity, AlertTriangle, Clock3, MailCheck, RefreshCw, RotateCcw, Search, UserRoundCog, X, XCircle } from 'lucide-react'
import { useMemo, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import { AppShell } from '../components/AppShell'
import type { WorkflowAutomationHealth, WorkflowAutomationJobSummary, WorkflowInstanceDetails, WorkflowNotificationTemplate, WorkflowPilotMetrics, WorkflowRuntimeHealth, WorkflowRuntimeSummary, WorkflowWorkItem } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type StatusFilter = 'all' | 'Running' | 'Failed' | 'Completed' | 'Cancelled'
const statusFilters: StatusFilter[] = ['all', 'Running', 'Failed', 'Completed', 'Cancelled']

export function WorkflowRuntimePage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [status, setStatus] = useState<StatusFilter>('all')
  const [search, setSearch] = useState('')
  const [selected, setSelected] = useState<WorkflowRuntimeSummary>()
  const [automationRecoveryReason, setAutomationRecoveryReason] = useState('')
  const [metricDays, setMetricDays] = useState<7 | 30 | 90>(30)
  const instances = useQuery({
    queryKey: ['workflow-runtime', status],
    queryFn: ({ signal }) => workspace.api.get<WorkflowRuntimeSummary[]>(`/admin/workflow-runtime/instances${status === 'all' ? '' : `?status=${status}`}`, signal),
  })
  const health = useQuery({
    queryKey: ['workflow-runtime-health'],
    queryFn: ({ signal }) => workspace.api.get<WorkflowRuntimeHealth>('/admin/workflow-runtime/health', signal),
    refetchInterval: 30_000,
  })
  const automationHealth = useQuery({
    queryKey: ['workflow-automation-health'],
    queryFn: ({ signal }) => workspace.api.get<WorkflowAutomationHealth>('/admin/workflow-runtime/automation-health', signal),
    refetchInterval: 30_000,
  })
  const automationJobs = useQuery({
    queryKey: ['workflow-automation-jobs'],
    queryFn: ({ signal }) => workspace.api.get<WorkflowAutomationJobSummary[]>('/admin/workflow-runtime/automation-jobs?take=100', signal),
    refetchInterval: 30_000,
  })
  const pilotMetrics = useQuery({
    queryKey: ['workflow-pilot-metrics', metricDays],
    queryFn: ({ signal }) => {
      const to = new Date()
      const from = new Date(to.getTime() - metricDays * 86_400_000)
      return workspace.api.get<WorkflowPilotMetrics>(
        `/admin/workflow-runtime/pilot-metrics?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`,
        signal)
    },
  })
  const retryAutomationJob = useMutation({
    mutationFn: (job: WorkflowAutomationJobSummary) => workspace.api.postJson(
      `/admin/workflow-runtime/automation-jobs/${job.jobKind}/${job.jobId}/retry`,
      { reason: automationRecoveryReason.trim() }),
    onSuccess: async () => {
      setAutomationRecoveryReason('')
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['workflow-automation-jobs'] }),
        queryClient.invalidateQueries({ queryKey: ['workflow-automation-health'] }),
      ])
    },
  })
  const values = useMemo(() => {
    const query = search.trim().toLowerCase()
    return (instances.data || []).filter(item => !query || [item.instance.documentName, item.instance.workflowName, item.instance.currentNodeName, item.instance.finalOutcome].some(value => value?.toLowerCase().includes(query)))
  }, [instances.data, search])
  const refresh = async () => Promise.all([
    queryClient.invalidateQueries({ queryKey: ['workflow-runtime'] }),
    queryClient.invalidateQueries({ queryKey: ['workflow-runtime-health'] }),
    queryClient.invalidateQueries({ queryKey: ['workflow-automation-health'] }),
    queryClient.invalidateQueries({ queryKey: ['workflow-automation-jobs'] }),
    queryClient.invalidateQueries({ queryKey: ['workflow-pilot-metrics'] }),
  ])
  const pending = health.data
    ? health.data.pendingStartCount + health.data.pendingActionCount + health.data.pendingSlaCount
      + health.data.pendingWorkflowNotificationCount + health.data.queuedEmailCount
    : 0
  const automationPending = automationHealth.data
    ? automationHealth.data.evidencePendingCount + automationHealth.data.integrationPendingCount
      + automationHealth.data.generationPendingCount + automationHealth.data.signaturePendingCount
      + automationHealth.data.communicationPendingCount + automationHealth.data.projectionPendingCount
    : 0
  const automationAttention = automationHealth.data
    ? automationHealth.data.evidenceDeadLetteredCount + automationHealth.data.integrationNeedsResolutionCount
      + automationHealth.data.generationNeedsResolutionCount + automationHealth.data.projectionDeadLetteredCount
      + automationHealth.data.signatureNeedsAttentionCount + automationHealth.data.communicationDeadLetteredCount
      + automationHealth.data.staleLeaseCount + automationHealth.data.integrationExpiredCallbackCount
      + automationHealth.data.insuranceAdapterAttentionCount
    : 0

  return <AppShell pageTitle="Workflow Runtime" showDocumentTools={false}>
    <section className="access-page workflow-runtime-page">
      <div className="page-heading access-page__heading"><div><h1>Workflow Runtime</h1><p>Monitor active work and perform audited recovery operations</p></div><button className="button" onClick={() => void instances.refetch()}><RefreshCw size={15} />Refresh</button></div>
      <div className="task-summary workflow-health-summary workflow-health-summary--runtime">
        <span><Activity size={18} /><small>Pending work</small><strong>{pending}</strong></span>
        <span><Clock3 size={18} /><small>Active leases</small><strong>{health.data?.activeLeaseCount ?? '-'}</strong></span>
        <span className={health.data?.staleLeaseCount ? 'is-alert' : ''}><AlertTriangle size={18} /><small>Stale leases / failures</small><strong>{health.data ? health.data.staleLeaseCount + health.data.failedCount : '-'}</strong></span>
        <span className={health.data?.deadLetteredEmailCount ? 'is-alert' : ''}><MailCheck size={18} /><small>Dead-lettered email</small><strong>{health.data?.deadLetteredEmailCount ?? '-'}</strong></span>
        <span><RefreshCw size={18} /><small>Automation pending</small><strong>{automationHealth.data ? automationPending : '-'}</strong></span>
        <span className={automationAttention ? 'is-alert' : ''}><AlertTriangle size={18} /><small>Automation attention</small><strong>{automationHealth.data ? automationAttention : '-'}</strong></span>
      </div>
      {health.data?.oldestPendingAt && <p className="workflow-health-age">Oldest pending item: {formatAge(health.data.oldestPendingAt)} · refreshed {formatDate(health.data.sampledAt)}</p>}
      {automationHealth.data?.integrationAwaitingCallbackCount ? <p className="workflow-health-age">Integration callbacks awaiting providers: {automationHealth.data.integrationAwaitingCallbackCount}{automationHealth.data.integrationExpiredCallbackCount ? ` · expired: ${automationHealth.data.integrationExpiredCallbackCount}` : ''}</p> : null}
      {automationHealth.data?.insuranceContractFailureCount ? <p className="workflow-health-age form-error">Insurer connector contract incidents: {automationHealth.data.insuranceContractFailureCount}. Review the affected job and certified adapter before retrying.</p> : null}
      {automationHealth.data?.insuranceAdapterAttentionCount ? <p className="workflow-health-age form-error">Insurer adapter certification attention: {automationHealth.data.insuranceAdapterAttentionCount} of {automationHealth.data.insuranceActiveAdapterCount} active. Expiring within 30 days: {automationHealth.data.insuranceCertificationExpiringCount} · expired: {automationHealth.data.insuranceCertificationExpiredCount} · configuration changed: {automationHealth.data.insuranceConfigurationChangedCount} · contract outdated: {automationHealth.data.insuranceContractOutdatedCount}. Review Integrations → Insurer adapters.</p> : null}
      {!automationHealth.data?.insuranceAdapterAttentionCount && automationHealth.data?.nextInsuranceCertificationExpiryAt ? <p className="workflow-health-age">Next insurer adapter certification expiry: {formatDate(automationHealth.data.nextInsuranceCertificationExpiryAt)}.</p> : null}
      {health.error && <p className="form-error">Runtime health could not be loaded: {health.error.message}</p>}
      {automationHealth.error && <p className="form-error">Automation health could not be loaded: {automationHealth.error.message}</p>}
      <section className="admin-panel">
        <div className="admin-panel__header"><div><h2>Pilot measurements</h2><p>Tenant-scoped operational outcomes for the selected baseline window. Rates remain blank when there is no eligible sample.</p></div><label className="field"><span>Measurement window</span><select aria-label="Pilot measurement window" value={metricDays} onChange={event => setMetricDays(Number(event.target.value) as 7 | 30 | 90)}><option value={7}>Last 7 days</option><option value={30}>Last 30 days</option><option value={90}>Last 90 days</option></select></label></div>
        <div className="task-summary workflow-health-summary workflow-health-summary--metrics">
          <span><Activity size={18} /><small>Instances</small><strong>{pilotMetrics.data?.workflowInstanceCount ?? '-'}</strong></span>
          <span><Activity size={18} /><small>Completed without repair</small><strong>{formatRate(pilotMetrics.data?.completionWithoutRepairRate)}</strong></span>
          <span><Activity size={18} /><small>Manual touches / Document</small><strong>{formatDecimal(pilotMetrics.data?.averageManualTouchesPerDocument)}</strong></span>
          <span><Activity size={18} /><small>External completion</small><strong>{formatRate(pilotMetrics.data?.externalCompletionRate)}</strong></span>
          <span><Activity size={18} /><small>First-submission complete</small><strong>{formatRate(pilotMetrics.data?.firstSubmissionEvidenceCompletenessRate)}</strong></span>
          <span><Clock3 size={18} /><small>Median completion time</small><strong>{formatDuration(pilotMetrics.data?.medianWorkflowDurationSeconds)}</strong></span>
          <span className={pilotMetrics.data?.slaBreachedWorkItemCount ? 'is-alert' : ''}><AlertTriangle size={18} /><small>SLA breach rate</small><strong>{formatRate(pilotMetrics.data?.slaBreachRate)}</strong></span>
          <span className={pilotMetrics.data?.integrationNeedsResolutionCount ? 'is-alert' : ''}><RefreshCw size={18} /><small>Integration retry rate</small><strong>{formatRate(pilotMetrics.data?.integrationRetryRate)}</strong></span>
        </div>
        {pilotMetrics.data && <p className="workflow-health-age">Window {formatDate(pilotMetrics.data.windowFrom)} to {formatDate(pilotMetrics.data.windowTo)} · sampled {formatDate(pilotMetrics.data.sampledAt)}</p>}
        {pilotMetrics.data?.externalMeasurementsRequired.length ? <div className="workflow-baseline-inputs">
          <AlertTriangle size={18} />
          <div>
            <strong>Customer baseline inputs still required</strong>
            <p>These measures require customer validation and are not inferred from runtime activity.</p>
            <ul>{pilotMetrics.data.externalMeasurementsRequired.map(measurement => <li key={measurement}>{measurement}</li>)}</ul>
          </div>
        </div> : null}
        {pilotMetrics.error && <p className="form-error">Pilot measurements could not be loaded: {pilotMetrics.error.message}</p>}
      </section>
      <section className="admin-panel admin-panel--table">
        <div className="admin-panel__header"><div><h2>Automation jobs</h2><p>Tenant-scoped identifiers and safe operational state. Payloads, capabilities, contact data, and credentials are never shown.</p></div></div>
        <div className="workflow-runtime-toolbar">
          <label className="compact-search"><span>Recovery reason</span><input value={automationRecoveryReason} maxLength={1000} onChange={event => setAutomationRecoveryReason(event.target.value)} placeholder="Required before retrying a terminal job" /></label>
        </div>
        <div className="workflow-runtime-table">
          <div className="workflow-runtime-table__head"><span>Kind / job</span><span>Document</span><span>Status</span><span>Attempts</span><span>Safe error</span><span>Recovery</span></div>
          {(automationJobs.data || []).map(job => {
            const immutableJobConfiguration = job.lastErrorCode === 'InsuranceCanonicalRequestInvalid'
              || job.lastErrorCode === 'InsuranceConnectionConfigurationChanged'
              || job.lastErrorCode === 'IntegrationConnectionConfigurationChanged'
            const insurerContractFailure = isInsuranceContractFailure(job.lastErrorCode)
            const loopStopped = job.lastErrorCode === 'WorkflowRepeatStopped' || job.lastErrorCode === 'WorkflowRepeatResultUnknown'
            const recoverable = !loopStopped && !immutableJobConfiguration && (job.status === 'DeadLettered' || job.status === 'NeedsResolution' || job.status === 'NeedsAttention')
            const attention = recoverable || job.status === 'DeliveryFailed'
            return <div className="workflow-runtime-table__row" key={`${job.jobKind}:${job.jobId}`}>
              <span><strong>{automationKindLabel(job.jobKind)}</strong><small>{shortId(job.jobId)} · {formatDate(job.createdAt)}</small></span>
              <span><strong>{shortId(job.documentId)}</strong><small>{job.workflowInstanceId ? `Workflow ${shortId(job.workflowInstanceId)}` : 'Projection job'}</small></span>
              <span><i className={`status ${attention ? 'status--danger' : job.status === 'Succeeded' || job.status === 'Completed' || job.status === 'Delivered' ? 'status--success' : 'status--info'}`}>{job.status === 'AwaitingCallback' ? 'Awaiting callback' : job.status === 'DeliveryFailed' ? 'Delivery failed' : job.status === 'NeedsAttention' ? 'Needs attention' : job.status}</i>{job.leaseExpiresAt && <small>Lease until {formatDate(job.leaseExpiresAt)}</small>}{job.callbackExpiresAt && <small>Callback expires {formatDate(job.callbackExpiresAt)}</small>}</span>
              <span>{job.attemptCount}{job.maximumAttempts ? ` / ${job.maximumAttempts}` : ''}</span>
              <span>{loopStopped ? job.lastErrorCode === 'WorkflowRepeatResultUnknown' ? 'Deadline reached — result needs review' : 'Stopped before dispatch' : job.lastErrorCode || '—'}{insurerContractFailure && <small>Canonical insurer contract incident</small>}</span>
              <span>{loopStopped ? <small>Retry blocked. Check existing results; follow the workflow’s internal resolution task.</small> : recoverable ? <button className="button" disabled={!automationRecoveryReason.trim() || retryAutomationJob.isPending} onClick={() => retryAutomationJob.mutate(job)}><RotateCcw size={14} />Retry</button> : immutableJobConfiguration ? <small>Start a new job using the current connection configuration</small> : '—'}</span>
            </div>
          })}
          {!automationJobs.isLoading && !automationJobs.data?.length && <div className="admin-empty"><Activity size={24} /><strong>No automation jobs</strong><span>No advanced automation jobs are available for this tenant.</span></div>}
          {automationJobs.error && <div className="admin-empty"><XCircle size={24} /><strong>Automation jobs could not be loaded</strong><span>{automationJobs.error.message}</span></div>}
          {retryAutomationJob.error && <p className="form-error">Automation job could not be retried: {retryAutomationJob.error.message}</p>}
        </div>
      </section>
      <section className="admin-panel admin-panel--table">
        <div className="workflow-runtime-toolbar">
          <div className="tabs app-tabs" role="tablist" aria-label="Workflow instance status">{statusFilters.map(value => <RuntimeStatusTab key={value} value={value} selected={status} onSelect={setStatus} />)}</div>
          <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search instances" /></label>
        </div>
        <div className="workflow-runtime-table" id="workflow-runtime-instances-panel" role="tabpanel" aria-labelledby={`workflow-runtime-${status}-tab`} tabIndex={0}>
          <div className="workflow-runtime-table__head"><span>Document</span><span>Workflow</span><span>Current step</span><span>Open tasks</span><span>Runtime</span><span>Status</span></div>
          {values.map(item => <button className="workflow-runtime-table__row" key={item.instance.workflowInstanceId} onClick={() => setSelected(item)}>
            <span><strong>{item.instance.documentName}</strong><small>{formatDate(item.instance.startedAt)}</small></span>
            <span>{item.instance.workflowName}</span><span>{item.instance.currentNodeName || formatOutcome(item.instance.finalOutcome) || 'Complete'}</span><span>{item.openTaskCount}</span>
            <span>{item.failedActionCount + item.failedNotificationCount ? `${item.failedActionCount + item.failedNotificationCount} failed` : item.queuedNotificationCount ? `${item.queuedNotificationCount} delivering` : item.pendingActionCount ? `${item.pendingActionCount} pending` : item.deliveredNotificationCount ? `${item.deliveredNotificationCount} delivered` : 'Healthy'}</span>
            <span><i className={`status ${outcomeStatusClass(item.instance.status, item.instance.finalOutcome)}`}>{item.instance.status === 'Completed' ? formatOutcome(item.instance.finalOutcome) || 'Completed' : item.instance.status}</i></span>
          </button>)}
          {!instances.isLoading && !values.length && <div className="admin-empty"><Activity size={24} /><strong>No workflow instances</strong><span>No instances match the selected filters.</span></div>}
          {instances.error && <div className="admin-empty"><XCircle size={24} /><strong>Runtime could not be loaded</strong><span>{instances.error.message}</span></div>}
        </div>
      </section>
      <NotificationTemplatePanel />
    </section>
    <RuntimeDialog summary={selected} onClose={() => setSelected(undefined)} onChanged={async () => { setSelected(undefined); await refresh() }} />
  </AppShell>
}

function RuntimeStatusTab({ value, selected, onSelect }: { value: StatusFilter; selected: StatusFilter; onSelect: (value: StatusFilter) => void }) {
  const onKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
    const current = statusFilters.indexOf(value)
    const next = event.key === 'Home' ? 0
      : event.key === 'End' ? statusFilters.length - 1
        : event.key === 'ArrowRight' ? (current + 1) % statusFilters.length
          : event.key === 'ArrowLeft' ? (current - 1 + statusFilters.length) % statusFilters.length
            : -1
    if (next < 0) return
    event.preventDefault()
    const nextValue = statusFilters[next]
    onSelect(nextValue)
    document.getElementById(`workflow-runtime-${nextValue}-tab`)?.focus()
  }
  return <button type="button" id={`workflow-runtime-${value}-tab`} role="tab" aria-selected={selected === value} aria-controls="workflow-runtime-instances-panel" tabIndex={selected === value ? 0 : -1} className={selected === value ? 'is-active' : ''} onKeyDown={onKeyDown} onClick={() => onSelect(value)}>{value === 'all' ? 'All instances' : value}</button>
}

function NotificationTemplatePanel() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState<WorkflowNotificationTemplate>()
  const templates = useQuery({
    queryKey: ['workflow-notification-templates'],
    queryFn: ({ signal }) => workspace.api.get<WorkflowNotificationTemplate[]>('/admin/workflow-runtime/notification-templates', signal),
  })
  const value = draft || templates.data?.find(item => item.templateKey === 'workflow-notification')
  const save = useMutation({
    mutationFn: () => workspace.api.putJson<WorkflowNotificationTemplate>(`/admin/workflow-runtime/notification-templates/${value!.templateKey}`, {
      name: value!.name, subjectTemplate: value!.subjectTemplate, bodyTemplate: value!.bodyTemplate,
      bodyFormat: value!.bodyFormat, rowVersion: value!.rowVersion,
    }),
    onSuccess: async () => { setDraft(undefined); await queryClient.invalidateQueries({ queryKey: ['workflow-notification-templates'] }) },
  })
  if (!value) return null
  const change = (changes: Partial<WorkflowNotificationTemplate>) => setDraft({ ...value, ...changes })
  return <section className="admin-panel workflow-template-panel">
    <div className="admin-panel__header"><div><h2>Default notification template</h2><p>Used when a notification node does not reference another governed template.</p></div></div>
    <div className="workflow-template-fields"><label className="field"><span>Subject</span><input maxLength={500} value={value.subjectTemplate} onChange={event => change({ subjectTemplate: event.target.value })} /></label><label className="field"><span>Format</span><select value={value.bodyFormat} onChange={event => change({ bodyFormat: event.target.value as 'PlainText' | 'Html' })}><option value="PlainText">Plain text</option><option value="Html">HTML</option></select></label></div>
    <label className="field"><span>Body</span><textarea rows={5} maxLength={100000} value={value.bodyTemplate} onChange={event => change({ bodyTemplate: event.target.value })} /><small>Available tokens: {'{documentName}'}, {'{workflowName}'}, {'{nodeName}'}, and {'{workflowInstanceId}'}. Maximum 100,000 characters.</small></label>
    {save.error && <p className="form-error">{save.error.message}</p>}
    <div className="dialog__actions"><button className="button button--primary" disabled={!draft || save.isPending} onClick={() => save.mutate()}>Save template</button></div>
  </section>
}

function RuntimeDialog({ summary, onClose, onChanged }: { summary?: WorkflowRuntimeSummary; onClose: () => void; onChanged: () => Promise<void> }) {
  const workspace = useWorkspace()
  const [reason, setReason] = useState('')
  const [reassign, setReassign] = useState<WorkflowWorkItem>()
  const [assignee, setAssignee] = useState('')
  const details = useQuery({
    queryKey: ['workflow-runtime-details', summary?.instance.workflowInstanceId],
    queryFn: ({ signal }) => workspace.api.get<WorkflowInstanceDetails>(`/admin/workflow-runtime/instances/${summary!.instance.workflowInstanceId}`, signal),
    enabled: Boolean(summary),
  })
  const operate = useMutation({
    mutationFn: (action: 'cancel' | 'retry') => workspace.api.postJson(`/admin/workflow-runtime/instances/${summary!.instance.workflowInstanceId}/${action}`, { rowVersion: summary!.instance.rowVersion, reason: reason.trim() || undefined }),
    onSuccess: onChanged,
  })
  const assign = useMutation({
    mutationFn: () => workspace.api.postJson(`/admin/workflow-runtime/tasks/${reassign!.workItemId}/reassign`, { assignedUserId: assignee.startsWith('role:') ? undefined : assignee.trim(), assignedRole: assignee.startsWith('role:') ? assignee.slice(5).trim() : undefined, rowVersion: reassign!.rowVersion }),
    onSuccess: async () => { setReassign(undefined); setAssignee(''); await details.refetch(); await onChanged() },
  })
  return <Dialog.Root open={Boolean(summary)} onOpenChange={open => { if (!open && !operate.isPending && !assign.isPending) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog workflow-runtime-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{summary?.instance.documentName}</Dialog.Title><Dialog.Description className="dialog__description">{summary?.instance.workflowName} &middot; {summary?.instance.currentNodeName || formatOutcome(summary?.instance.finalOutcome) || 'Complete'}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {summary?.failureMessage && <div className="inline-error"><strong>{summary.failureCode || 'Runtime failure'}</strong><span>{summary.failureMessage}</span></div>}
    <div className="runtime-detail-grid"><span><small>{summary?.instance.status === 'Completed' ? 'Final outcome' : 'Status'}</small><strong>{summary?.instance.status === 'Completed' ? formatOutcome(summary?.instance.finalOutcome) || 'Completed' : summary?.instance.status}</strong></span><span><small>Open tasks</small><strong>{summary?.openTaskCount}</strong></span><span><small>Failed actions</small><strong>{(summary?.failedActionCount || 0) + (summary?.failedNotificationCount || 0)}</strong></span></div>
    <section className="runtime-task-list"><strong>Work items</strong>{details.data?.workItems.map(task => <div key={task.workItemId}><span><b>{task.nodeName}</b><small>{task.assignedRole || task.assignedUserId || 'Unassigned'} &middot; {task.status}</small></span>{task.status === 'Open' && <button className="button button--small" onClick={() => { setReassign(task); setAssignee(task.assignedRole ? `role:${task.assignedRole}` : task.assignedUserId || '') }}><UserRoundCog size={14} />Reassign</button>}</div>)}</section>
    {reassign && <label className="field"><span>New assignee</span><input value={assignee} onChange={event => setAssignee(event.target.value)} placeholder="User ID or role:Member" /><small>Use role: followed by a role name for a role assignment.</small></label>}
    {!reassign && summary?.instance.status !== 'Completed' && summary?.instance.status !== 'Cancelled' && <label className="field"><span>Operation reason <small>Optional</small></span><textarea rows={3} value={reason} onChange={event => setReason(event.target.value)} placeholder="Reason recorded in the audit trail" /></label>}
    {(operate.error || assign.error) && <p className="form-error">{operate.error?.message || assign.error?.message}</p>}
    <div className="dialog__actions">
      {reassign
        ? <><button className="button" onClick={() => setReassign(undefined)}>Back</button><button className="button button--primary" disabled={!assignee.trim() || assign.isPending} onClick={() => assign.mutate()}><UserRoundCog size={15} />Save assignment</button></>
        : <><Dialog.Close asChild><button className="button">Close</button></Dialog.Close>{summary?.instance.status === 'Running' && <button className="button button--danger" disabled={operate.isPending} onClick={() => operate.mutate('cancel')}><XCircle size={15} />Cancel instance</button>}{summary && (summary.instance.status === 'Failed' || summary.failedActionCount > 0 || summary.failedNotificationCount > 0) && <button className="button button--primary" disabled={operate.isPending} onClick={() => operate.mutate('retry')}><RotateCcw size={15} />Retry</button>}</>}
    </div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function statusClass(status: string) { return status === 'Completed' ? 'status--success' : status === 'Failed' ? 'status--danger' : status === 'Running' ? 'status--warning' : 'status--neutral' }
function outcomeStatusClass(status: string, outcome?: string | null) { return status !== 'Completed' ? statusClass(status) : outcome === 'Rejected' ? 'status--danger' : outcome === 'ChangesRequested' ? 'status--warning' : 'status--success' }
function formatOutcome(outcome?: string | null) { return outcome === 'ChangesRequested' ? 'Changes requested' : outcome || '' }
function shortId(value: string) { return value.slice(0, 8) }
function automationKindLabel(value: WorkflowAutomationJobSummary['jobKind']) { return value === 'EvidenceProcessing' ? 'Evidence processing' : value === 'SearchProjection' ? 'Search projection' : value === 'Signature' ? 'Signature envelope' : value === 'Communication' ? 'Communication delivery' : value }
function isInsuranceContractFailure(value?: string | null) { return ['InsuranceCanonicalRequestInvalid', 'InsuranceCanonicalResponseInvalid', 'InsuranceSensitiveOutputDetected', 'InsuranceResponseCorrelationInvalid', 'InsuranceConnectionConfigurationChanged'].includes(value || '') }
function formatDate(value: string) { return new Date(value).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) }
function formatAge(value: string) { const minutes = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 60_000)); return minutes < 60 ? `${minutes} minutes` : minutes < 1_440 ? `${Math.floor(minutes / 60)} hours` : `${Math.floor(minutes / 1_440)} days` }
function formatRate(value?: number | null) { return value === undefined || value === null ? '—' : `${(value * 100).toFixed(1)}%` }
function formatDecimal(value?: number | null) { return value === undefined || value === null ? '—' : value.toFixed(1) }
function formatDuration(value?: number | null) { if (value === undefined || value === null) return '—'; const minutes = Math.round(value / 60); return minutes < 60 ? `${minutes}m` : minutes < 1_440 ? `${(minutes / 60).toFixed(1)}h` : `${(minutes / 1_440).toFixed(1)}d` }
