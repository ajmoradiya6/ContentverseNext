import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useWorkspace } from '../../workspace/workspace-context'
import type { DocumentWorkPanelData, WorkflowWorkItem } from '../../types'

export function BackgroundResultConfirmation({ results, task }: { results: NonNullable<DocumentWorkPanelData['backgroundResults']>; task?: WorkflowWorkItem }) {
  const { api } = useWorkspace()
  const cache = useQueryClient()
  const [selected,setSelected]=useState('')
  const [outcome,setOutcome]=useState('')
  const [evidence,setEvidence]=useState('')
  const save=useMutation({ mutationFn: async()=> {
    const item=results.find(r=>r.jobId===selected)
    if(!task || !item || !outcome || evidence.trim().length<10)throw new Error('Select a result and explain how you checked it.')
    await api.postJson(`/api/tasks/${task.workItemId}/background-results`,{
      jobKind:item.jobKind,jobId:item.jobId,confirmedOutcome:outcome,evidence,rowVersion:task.rowVersion,
    })
  },onSuccess:async()=>{setSelected('');setOutcome('');setEvidence('');await cache.invalidateQueries({queryKey:['document-work-panel']})} })
  if(!results.length)return null
  const pending=results.filter(r=>!r.confirmedOutcome)
  return <section className="document-work-panel__state" aria-label="Confirm stopped automation">
    <strong>{pending.length ? 'Confirm what happened' : 'External results confirmed'}</strong>
    <p>{pending.length ? 'Check the external system or generated files first. A pending result is not a confirmed failure.' : 'Complete the internal task when ready. The old requests stay stopped; confirmation does not resend them.'}</p>
    {results.map((r,i)=><small key={r.jobId}>{r.name || r.jobKind} — attempt record {i+1}: {r.confirmedOutcome==='Succeeded'?'Confirmed successful':r.confirmedOutcome==='NotPerformed'?'Confirmed not performed':'Needs confirmation'}</small>)}
    {task && pending.length>0 && <fieldset disabled={save.isPending}>
      <label className="field"><span>Which operation?</span><select value={selected} onChange={e=>setSelected(e.target.value)}><option value="">Choose an operation</option>{pending.map((r,i)=><option key={r.jobId} value={r.jobId}>{r.name || r.jobKind} — record {i+1}</option>)}</select></label>
      <label className="field"><span>What did you confirm?</span><select value={outcome} onChange={e=>setOutcome(e.target.value)}><option value="">Choose the confirmed result</option><option value="Succeeded">It succeeded — do not send it again</option><option value="NotPerformed">It definitely did not happen and is no longer pending</option></select></label>
      <label className="field"><span>How did you verify it?</span><textarea maxLength={2000} value={evidence} onChange={e=>setEvidence(e.target.value)} placeholder="Record the provider reference, status and how you checked. Do not include passwords or sensitive payment details." /></label>
      <p>This records your confirmation only. It does not resend the operation or complete your task.</p>
      <button type="button" className="button" disabled={!selected || !outcome || evidence.trim().length<10 || save.isPending} onClick={()=>save.mutate()}>Record confirmed result</button>
      {save.error && <p className="form-error">{save.error.message}</p>}
    </fieldset>}
  </section>
}
