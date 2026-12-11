import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  BookOpenCheck, CheckCircle2, Clock3, ExternalLink, Eye, RefreshCw,
  LoaderCircle, RotateCcw, SquareCheckBig, UserRoundCheck, X, XCircle,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type { BulkWorkflowTaskCompletionResult, WorkflowTaskQueueState, WorkflowWorkItem } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type QueueTab = WorkflowTaskQueueState | 'Completed'
const queueTabs: QueueTab[] = ['New', 'Opened', 'Review', 'Completed']

export function MyTasksPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [tab, setTab] = useState<QueueTab>('New')
  const [selectedIds, setSelectedIds] = useState<string[]>([])
  const [bulkOpen, setBulkOpen] = useState(false)
  const query = tab === 'Completed' ? 'status=Completed' : `status=Open&queueState=${tab}`
  const tasks = useQuery({
    queryKey: ['my-tasks', tab],
    queryFn: ({ signal }) => workspace.api.get<WorkflowWorkItem[]>(`/api/tasks?${query}`, signal),
  })
  const values = useMemo(() => tasks.data || [], [tasks.data])
  const selected = values.filter(task => selectedIds.includes(task.workItemId))
  const groupKey = selected[0] ? compatibilityKey(selected[0]) : undefined
  const compatible = useMemo(
    () => {
      const eligible = values.filter(task => task.status === 'Open')
      const key = groupKey || (eligible[0] ? compatibilityKey(eligible[0]) : undefined)
      return key ? eligible.filter(task => compatibilityKey(task) === key) : []
    },
    [groupKey, values],
  )

  useEffect(() => setSelectedIds([]), [tab])

  const changeQueue = useMutation({
    mutationFn: ({ task, queueState }: { task: WorkflowWorkItem; queueState: WorkflowTaskQueueState }) =>
      workspace.api.postJson<WorkflowWorkItem>(`/api/tasks/${task.workItemId}/queue-state`, { queueState, rowVersion: task.rowVersion }),
    onSuccess: async () => queryClient.invalidateQueries({ queryKey: ['my-tasks'] }),
  })

  const openDocument = async (task: WorkflowWorkItem) => {
    if (task.status === 'Open' && task.queueState === 'New') {
      try { await changeQueue.mutateAsync({ task, queueState: 'Opened' }) } catch { return }
    }
    navigate(`/viewer/${task.documentId}`)
  }

  const toggle = (task: WorkflowWorkItem) => {
    if (task.status !== 'Open' || (groupKey && compatibilityKey(task) !== groupKey)) return
    setSelectedIds(current => current.includes(task.workItemId)
      ? current.filter(id => id !== task.workItemId)
      : [...current, task.workItemId])
  }

  const selectCompatible = () => {
    const ids = compatible.map(task => task.workItemId)
    setSelectedIds(selectedIds.length === ids.length ? [] : ids)
  }
  const assistantContext = useMemo(() => ({
    scope: 'MyTasks',
    label: `My Tasks · ${tab}`,
    entities: values.slice(0, 50).map(task => ({
      kind: 'Task' as const,
      id: task.workItemId,
      name: `${task.documentName} · ${task.nodeName}`,
      description: `${task.workflowName}; ${task.status === 'Completed' ? 'Completed' : task.queueState}${task.signatureRequired && !task.signatureSatisfied ? '; signature required' : ''}`,
      selected: selectedIds.includes(task.workItemId),
    })),
  }), [selectedIds, tab, values])

  return <AppShell pageTitle="My Tasks" showDocumentTools={false} assistantContext={assistantContext}>
    <section className="access-page task-page task-review-page">
      <div className="page-heading access-page__heading">
        <div><h1>My Tasks</h1><p>Open documents, prepare a review queue, and safely process compatible work together</p></div>
        <button className="button" disabled={tasks.isFetching} onClick={() => void tasks.refetch()}><RefreshCw className={tasks.isFetching ? 'spin' : ''} size={15} />Refresh</button>
      </div>

      <div className="task-summary">
        <div><span><BookOpenCheck size={17} /></span><p><small>In this queue</small><strong>{values.length}</strong></p></div>
        <div className="is-warning"><span><Clock3 size={17} /></span><p><small>Due soon</small><strong>{values.filter(isDueSoon).length}</strong></p></div>
        <div className="is-danger"><span><XCircle size={17} /></span><p><small>Overdue</small><strong>{values.filter(isOverdue).length}</strong></p></div>
        <div><span><SquareCheckBig size={17} /></span><p><small>Selected</small><strong>{selected.length}</strong></p></div>
      </div>

      <section className="admin-panel admin-panel--table">
        <div className="task-toolbar task-review-toolbar">
          <div className="tabs app-tabs" role="tablist" aria-label="Task queues">
            {queueTabs.map(value => <QueueTabButton key={value} value={value} selected={tab} onSelect={setTab} />)}
          </div>
          {tab === 'Review' && <div className="task-bulk-toolbar">
            <span>{selected.length ? `${selected.length} compatible selected` : 'Select a task to define a compatible group'}</span>
            <button className="button button--small" disabled={!compatible.length && !selected.length} onClick={selectCompatible}>{selected.length === compatible.length && selected.length ? 'Clear selection' : 'Select compatible'}</button>
            <button className="button button--primary button--small" disabled={!selected.length} onClick={() => setBulkOpen(true)}>Process selected</button>
          </div>}
        </div>
        <div className="task-table task-review-table" id="my-tasks-queue-panel" role="tabpanel" aria-labelledby={`my-tasks-${tab}-tab`} tabIndex={0}>
          <div className={`task-table__head${tab === 'Review' ? ' has-selection' : ''}`}>{tab === 'Review' && <span><input type="checkbox" aria-label="Select compatible tasks" checked={Boolean(selected.length && selected.length === compatible.length)} onChange={selectCompatible} /></span>}<span>Task</span><span>Document</span><span>Workflow</span><span>Assigned</span><span>Due</span><span>Status</span><span /></div>
          {values.map(task => {
            const selectable = task.status === 'Open' && (!groupKey || compatibilityKey(task) === groupKey)
            return <div className={`task-table__row${tab === 'Review' ? ' has-selection' : ''}${selectedIds.includes(task.workItemId) ? ' is-selected' : ''}`} key={task.workItemId}>
              {tab === 'Review' && <span className="task-select"><input type="checkbox" checked={selectedIds.includes(task.workItemId)} disabled={!selectable} title={selectable ? 'Select task' : 'Different workflow revision, step, or task type'} onChange={() => toggle(task)} /></span>}
              <span className="task-name"><i>{task.nodeType === 'Approval' ? <UserRoundCheck size={17} /> : <BookOpenCheck size={17} />}</i><span><strong>{task.nodeName}</strong><small>{task.signatureRequired ? `Signature policy: ${(task.signatureRequiredOutcomes || []).join(' and ') || (task.nodeType === 'Approval' ? 'Approved' : 'Completed')}` : task.nodeType === 'Approval' ? 'Approval' : 'Human task'}</small></span></span>
              <button className="task-document" onClick={() => void openDocument(task)}>{task.documentName}<ExternalLink size={12} /></button>
              <span>{task.workflowName}<small className="task-revision">Revision {task.workflowVersionNumber}</small></span>
              <span>{task.assignedRole || 'Direct assignment'}</span>
              <time className={isOverdue(task) ? 'is-overdue' : ''}>{task.dueAt ? formatDate(task.dueAt) : 'No due date'}</time>
              <span><i className={`status ${task.status === 'Completed' ? 'status--success' : task.queueState === 'Review' ? 'status--info' : 'status--warning'}`}>{task.status === 'Completed' ? 'Completed' : task.queueState}</i></span>
              <span className="task-row-actions">
                {tab === 'Opened' && <button className="button button--small" disabled={changeQueue.isPending} onClick={() => changeQueue.mutate({ task, queueState: 'Review' })}><SquareCheckBig size={13} />Review</button>}
                {tab === 'Review' && <button className="button button--small" disabled={changeQueue.isPending} onClick={() => changeQueue.mutate({ task, queueState: 'Opened' })}><RotateCcw size={13} />Opened</button>}
                <button className="button button--small" onClick={() => void openDocument(task)}>{tab === 'Completed' ? <Eye size={13} /> : <ExternalLink size={13} />}{tab === 'Completed' ? 'View' : 'Open'}</button>
              </span>
            </div>
          })}
          {tasks.isLoading && <div className="task-state"><span><LoaderCircle className="spin" size={19} /></span><strong>Loading tasks</strong><small>Retrieving your current work queue...</small></div>}
          {!tasks.isLoading && !tasks.error && values.length === 0 && <div className="task-state task-state--success"><span><CheckCircle2 size={19} /></span><strong>This queue is clear</strong><small>No {tab.toLowerCase()} tasks are assigned to you.</small></div>}
          {tasks.error && <div className="task-state task-state--error"><span><XCircle size={19} /></span><strong>Tasks could not be loaded</strong><small>{tasks.error.message}</small></div>}
          {changeQueue.error && <p className="form-error task-inline-error">{changeQueue.error.message}</p>}
        </div>
      </section>
    </section>
    <BulkTaskDialog open={bulkOpen} tasks={selected} onOpenChange={setBulkOpen} onCompleted={async () => { setBulkOpen(false); setSelectedIds([]); await queryClient.invalidateQueries({ queryKey: ['my-tasks'] }) }} />
  </AppShell>
}

function QueueTabButton({ value, selected, onSelect }: { value: QueueTab; selected: QueueTab; onSelect: (value: QueueTab) => void }) {
  const onKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
    const current = queueTabs.indexOf(value)
    const next = event.key === 'Home' ? 0
      : event.key === 'End' ? queueTabs.length - 1
        : event.key === 'ArrowRight' ? (current + 1) % queueTabs.length
          : event.key === 'ArrowLeft' ? (current - 1 + queueTabs.length) % queueTabs.length
            : -1
    if (next < 0) return
    event.preventDefault()
    const nextValue = queueTabs[next]
    onSelect(nextValue)
    document.getElementById(`my-tasks-${nextValue}-tab`)?.focus()
  }
  return <button type="button" id={`my-tasks-${value}-tab`} role="tab" aria-selected={selected === value} aria-controls="my-tasks-queue-panel" tabIndex={selected === value ? 0 : -1} className={selected === value ? 'is-active' : ''} onKeyDown={onKeyDown} onClick={() => onSelect(value)}>{value}</button>
}

function BulkTaskDialog({ open, tasks, onOpenChange, onCompleted }: { open: boolean; tasks: WorkflowWorkItem[]; onOpenChange: (open: boolean) => void; onCompleted: () => Promise<void> }) {
  const workspace = useWorkspace()
  const [outcome, setOutcome] = useState('')
  const [comment, setComment] = useState('')
  const approval = tasks[0]?.nodeType === 'Approval'
  const resubmission = tasks[0]?.workItemPurpose === 'Resubmission'
  const effectiveOutcome = resubmission ? 'Resubmitted' : approval ? outcome : outcome.trim() || 'Completed'
  const requiresSignature = (task: WorkflowWorkItem) => task.signatureRequired
    && (task.signatureRequiredOutcomes?.length
      ? task.signatureRequiredOutcomes.some(value => value.toLowerCase() === effectiveOutcome.toLowerCase())
      : effectiveOutcome === (task.nodeType === 'Approval' ? 'Approved' : 'Completed'))
  const unsignedCount = effectiveOutcome ? tasks.filter(task => requiresSignature(task) && !task.signatureSatisfied).length : 0
  const mismatchedCount = effectiveOutcome ? tasks.filter(task => task.signedOutcome && task.signedOutcome.toLowerCase() !== effectiveOutcome.toLowerCase()).length : 0
  const rejectionReasonRequired = effectiveOutcome === 'Rejected' && tasks.some(task => task.rejectionReasonRequired)
  const changeInstructionsRequired = effectiveOutcome === 'ChangesRequested'
  const actionAvailable = (action: string) => tasks.length > 0 && tasks.every(task => !task.allowedActions?.length || task.allowedActions.includes(action))
  const requestChangesAvailable = tasks.length > 0 && tasks.every(task => task.requestChangesEnabled) && actionAvailable('ChangesRequested')
  const blocked = unsignedCount > 0 || mismatchedCount > 0 || ((rejectionReasonRequired || changeInstructionsRequired) && !comment.trim())
  useEffect(() => { if (!open) { setOutcome(''); setComment('') } }, [open])
  const complete = useMutation({
    mutationFn: () => workspace.api.postJson<BulkWorkflowTaskCompletionResult>('/api/tasks/bulk/complete', {
      items: tasks.map(task => ({ workItemId: task.workItemId, rowVersion: task.rowVersion })),
      outcome: approval ? outcome : outcome.trim() || 'Completed',
      comment: comment.trim() || undefined,
    }),
    onSuccess: onCompleted,
  })
  return <Dialog.Root open={open} onOpenChange={value => { if (!complete.isPending) onOpenChange(value) }}><Dialog.Portal>
    <Dialog.Overlay className="dialog-overlay" />
    <Dialog.Content className="dialog task-dialog bulk-task-dialog">
      <div className="dialog__title-row"><div><Dialog.Title>Process {tasks.length} compatible tasks</Dialog.Title><Dialog.Description className="dialog__description">Contentverse will revalidate every assignment, workflow revision, step, outcome, and row version before processing.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
      <div className="bulk-task-contract"><CheckCircle2 size={16} /><span><strong>{tasks[0]?.workflowName} · {tasks[0]?.nodeName}</strong><small>Revision {tasks[0]?.workflowVersionNumber} · {tasks[0]?.nodeType}</small></span></div>
      {approval ? <fieldset className="task-outcomes"><legend>Decision for all selected tasks</legend>{actionAvailable('Approved') && <label className={outcome === 'Approved' ? 'is-selected' : ''}><input type="radio" name="bulk-outcome" value="Approved" checked={outcome === 'Approved'} onChange={event => setOutcome(event.target.value)} /><CheckCircle2 size={17} /><span><strong>{tasks[0]?.actionLabels?.Approved || 'Approve'} all</strong><small>Continue each approved path</small></span></label>}{actionAvailable('Rejected') && <label className={outcome === 'Rejected' ? 'is-selected' : ''}><input type="radio" name="bulk-outcome" value="Rejected" checked={outcome === 'Rejected'} onChange={event => setOutcome(event.target.value)} /><XCircle size={17} /><span><strong>{tasks[0]?.actionLabels?.Rejected || 'Reject'} all</strong><small>Continue each rejected path</small></span></label>}{requestChangesAvailable && <label className={outcome === 'ChangesRequested' ? 'is-selected' : ''}><input type="radio" name="bulk-outcome" value="ChangesRequested" checked={outcome === 'ChangesRequested'} onChange={event => setOutcome(event.target.value)} /><RotateCcw size={17} /><span><strong>{tasks[0]?.actionLabels?.ChangesRequested || 'Request changes'}</strong><small>Start a preserved revision iteration</small></span></label>}</fieldset> : resubmission ? <div className="bulk-task-contract"><RotateCcw size={16} /><span><strong>Resubmit selected documents</strong><small>Each document returns to its configured review stage.</small></span></div> : <div className="bulk-task-contract"><CheckCircle2 size={16} /><span><strong>{tasks[0]?.actionLabels?.Completed || 'Complete selected tasks'}</strong><small>Complete every compatible task.</small></span></div>}
      <label className="field"><span>{effectiveOutcome === 'Rejected' ? 'Rejection reason' : effectiveOutcome === 'ChangesRequested' ? 'Change instructions' : 'Comment for all tasks'} <small>{rejectionReasonRequired || changeInstructionsRequired ? 'Required' : 'Optional'}</small></span><textarea rows={4} value={comment} onChange={event => setComment(event.target.value)} /></label>
      {unsignedCount > 0 && <p className="form-error">{unsignedCount} selected task(s) require a governed signature for {effectiveOutcome}. Open each document and sign this decision first.</p>}
      {mismatchedCount > 0 && <p className="form-error">{mismatchedCount} selected task(s) were signed for a different outcome. Use the signed outcome or process them separately.</p>}
      {complete.error && <p className="form-error">{complete.error.message}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={complete.isPending || !tasks.length || (approval && !outcome) || blocked} onClick={() => complete.mutate()}><SquareCheckBig size={15} />{complete.isPending ? 'Processing' : `Process ${tasks.length}`}</button></div>
    </Dialog.Content>
  </Dialog.Portal></Dialog.Root>
}

function compatibilityKey(task: WorkflowWorkItem) { return `${task.workflowId}:${task.workflowVersionNumber}:${task.nodeId}:${task.nodeType}:${task.workItemPurpose}` }
function isOverdue(task: WorkflowWorkItem) { return task.status === 'Open' && Boolean(task.dueAt && new Date(task.dueAt).getTime() < Date.now()) }
function isDueSoon(task: WorkflowWorkItem) { if (task.status !== 'Open' || !task.dueAt) return false; const due = new Date(task.dueAt).getTime(); return due >= Date.now() && due - Date.now() <= 86_400_000 }
function formatDate(value: string) { return new Date(value).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) }
