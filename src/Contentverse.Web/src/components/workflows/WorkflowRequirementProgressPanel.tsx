import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { DocumentContentItemPage, WorkflowRequirementProgress, WorkflowWorkItem } from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'
import './requirement-progress.css'

const statusLabels = { Missing: 'Not supplied', AwaitingReview: 'Awaiting review', Accepted: 'Accepted', Completed: 'Complete', ChangesRequested: 'Correction requested' }

export function WorkflowRequirementProgressPanel({ documentId, items, task }: { documentId: string; items: WorkflowRequirementProgress[]; task?: WorkflowWorkItem }) {
  const workspace = useWorkspace()
  const cache = useQueryClient()
  const files = useQuery({ queryKey: ['requirement-files', workspace.selection?.tenantId, documentId],
    queryFn: ({ signal }) => workspace.api.get<DocumentContentItemPage>(`/api/documents/${documentId}/content-items?take=100`, signal),
    enabled: items.some(item => item.kind === 'Document' && (item.canSubmit || item.canReview)), refetchInterval: 10000,
  })
  return <section className="document-work-panel__requirements" aria-label="Workflow requirement progress">
    <h3>What needs to be completed?</h3>
    {items.map(item => <RequirementRow key={`${item.requirementId}-${item.rowVersion}-${item.documentRowVersion}-${task?.workItemId}`} item={item} task={task} files={files.data?.items || []} api={workspace.api} refresh={() => cache.invalidateQueries({ queryKey: ['document-work-panel', documentId] })} />)}
    {files.error && <p className="form-error">File choices could not be loaded. Refresh before selecting a file.</p>}
  </section>
}

function RequirementRow({ item, task, files, api, refresh }: {
  item: WorkflowRequirementProgress; task?: WorkflowWorkItem; files: DocumentContentItemPage['items'];
  api: ReturnType<typeof useWorkspace>['api']; refresh: () => Promise<unknown>
}) {
  const [response, setResponse] = useState(item.responseText || '')
  const [reason, setReason] = useState('')
  const [contentId, setContentId] = useState('')
  const complete = item.status === 'Completed' || item.status === 'Accepted'
  const submit = useMutation({ mutationFn: (action: 'Submit' | 'Accept' | 'RequestChanges') => api.postJson<void>(`/api/tasks/${task!.workItemId}/requirements/${item.requirementId}`, {
    action, responseText: response || (item.kind === 'Confirmation' ? 'Confirmed' : undefined), contentItemId: contentId || undefined, reason,
    rowVersion: item.rowVersion, taskRowVersion: task!.rowVersion, documentRowVersion: item.documentRowVersion,
  }), onSuccess: refresh })
  return <div className="document-work-panel__requirement">
    <small>{item.listName}{item.required ? '' : ' · Optional'}</small><strong>{item.name}</strong><span>{statusLabels[item.status]}</span>
    {item.instructions && <p>{item.instructions}</p>}
    {item.reason && <p>Correction needed: {item.reason}</p>}
    {item.contentItemId && <p>Submitted file: {files.find(file => file.contentItemId === item.contentItemId)?.name || 'Refresh the file list to inspect the linked file.'}</p>}
    {task && item.canSubmit && !complete && <>
      {item.kind === 'Answer' && <label className="field"><span>Your answer</span><textarea rows={2} maxLength={4000} value={response} onChange={event => setResponse(event.target.value)} /></label>}
      {item.kind === 'Confirmation' && <p>Confirm the requested information after checking it.</p>}
      {item.kind === 'InformationUpdate' && <p>Update and save the requested field in Details, then refresh this panel.</p>}
      {item.kind === 'Document' && <label className="field"><span>Matching document file</span><select value={contentId} onChange={event => setContentId(event.target.value)}><option value="">Choose an uploaded file</option>{files.map(file => <option key={file.contentItemId} value={file.contentItemId}>{file.name}</option>)}</select><small>Upload missing files using Supporting files, then choose the matching file here.</small></label>}
      <button type="button" className="button button--small" disabled={submit.isPending || item.kind === 'Answer' && !response.trim()} onClick={() => submit.mutate('Submit')}>Submit this item</button>
    </>}
    {task && item.canReview && item.status === 'AwaitingReview' && <>
      {item.responseText && <p>Submitted answer: {item.responseText}</p>}
      <label className="field"><span>Correction instructions</span><textarea maxLength={2000} rows={2} value={reason} onChange={event => setReason(event.target.value)} /></label>
      <div className="heading-actions"><button type="button" className="button button--small" disabled={submit.isPending} onClick={() => submit.mutate('Accept')}>Accept item</button><button type="button" className="button button--small" disabled={submit.isPending || !reason.trim()} onClick={() => submit.mutate('RequestChanges')}>Request correction</button></div>
    </>}
    {submit.error && <p className="form-error" role="alert">{submit.error.message} <button type="button" className="button button--small" onClick={() => void refresh()}>Refresh</button></p>}
    {!complete && !item.canReview && !item.canSubmit && <small>{item.kind === 'Approval' ? 'Waiting for the configured approval step.' : item.kind === 'InternalTask' ? 'Completes when its assigned task is completed.' : 'Waiting for the configured collection or review step. See the assigned tasks below.'}</small>}
  </div>
}
