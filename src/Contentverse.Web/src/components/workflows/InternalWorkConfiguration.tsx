import { useState, type ReactNode } from 'react'
import type { RepositoryGroupRecord, SaasMemberRecord, SaveWorkflowDraftRequest, WorkflowBlockInstance, WorkflowGraphDefinition, WorkflowNodeDefinition } from '../../types'
import { changeInternalMode, copyInternalAssignment, internalModeProblem, internalWorkMode, internalWorkStages, updateInternalBlock, type InternalWorkMode } from './internal-work-setup'
import { setRequirementBinding } from './requirement-authoring'

const durations = [['', 'No deadline'], ['PT4H', '4 hours'], ['P1D', '1 day'], ['P2D', '2 days'], ['P7D', '7 days'], ['P14D', '14 days']]
export function InternalWorkConfiguration({ block, workflow, members, groups, readOnly, onChange, renderAdvanced, onExpand }: {
  block: WorkflowBlockInstance; workflow: SaveWorkflowDraftRequest; members: SaasMemberRecord[]; groups: RepositoryGroupRecord[];
  readOnly: boolean; onChange: (graph: WorkflowGraphDefinition) => void; renderAdvanced: (node: WorkflowNodeDefinition) => ReactNode; onExpand: () => void
}) {
  const [error, setError] = useState<string>()
  const graph = workflow.graph
  const { task, approval } = internalWorkStages(graph, block)
  const mode = internalWorkMode(graph, block)
  const updateNode = (node: WorkflowNodeDefinition) => onChange({ ...graph, nodes: graph.nodes.map(n => n.nodeId === node.nodeId ? node : n) })
  if (block.blockVersion !== 1 || !['Task', 'Approval', 'Both'].includes(block.configuration.mode)) return <p className="form-error">This Internal work card uses an unsupported version or mode. Its saved settings have been preserved.</p>
  return <fieldset className="workflow-assignment-options workflow-configuration-panel" disabled={readOnly}>
    <legend>Internal work</legend>
    <label className="field"><span>Card name</span><input maxLength={120} value={block.name} onChange={e => onChange(updateInternalBlock(graph, { ...block, name: e.target.value }))} /></label>
    <label className="field"><span>What should happen here?</span><select value={mode} onChange={e => {
      const next = e.target.value as InternalWorkMode
      const problem = internalModeProblem(graph, block, next); setError(problem)
      if (!problem) onChange(changeInternalMode(graph, block, next))
    }}><option value="Task">Task — perform internal work</option><option value="Approval">Approval — approve or reject</option><option value="Both">Both — perform work, then approve or reject</option></select></label>
    <p>{mode === 'Both' ? 'The task is completed first. Approval opens immediately afterwards and requires its own decision, even when the same person does both.' : mode === 'Approval' ? 'The assigned people approve or reject using the completion policy below.' : 'Complete assigned work. No approval or requirements list is required.'}</p>
    {error && <p className="form-error" role="alert">{error}</p>}
    {task && <InternalStage key={task.nodeId} title="1. Task settings" node={task} workflow={workflow} members={members} groups={groups} update={updateNode} onChange={onChange} advanced={renderAdvanced(task)} />}
    {approval && <>
      {task && <button type="button" className="button button--small" onClick={() => updateNode(copyInternalAssignment(approval, task))}>Copy task assignees to approval</button>}
      {task && <small>Copies the selected users or group only. Each part keeps its own completion policy, deadline and participant snapshot. A group does not guarantee the same person will do both.</small>}
      <InternalStage key={approval.nodeId} title={task ? '2. Approval settings' : '1. Approval settings'} node={approval} workflow={workflow} members={members} groups={groups} update={updateNode} onChange={onChange} advanced={renderAdvanced(approval)} />
    </>}
    <details open><summary>What happens next?</summary><small>{approval ? 'Choose separate paths for approval and rejection. Both may return to your existing bounded condition.' : 'Choose where work continues after completion.'}</small>
      {(approval ? ['Approved', 'Rejected'] : ['Completed']).map(route => {
        const source = approval || task!
        const outgoing = graph.edges.filter(e => e.sourceNodeId === source.nodeId && !block.nodeIds.includes(e.targetNodeId))
        const edge = outgoing.find(e => e.label === route || !approval && !e.label)
        return <label className="field" key={route}><span>{route === 'Approved' ? 'If approved' : route === 'Rejected' ? 'If rejected' : 'When complete'}</span><select value={edge?.targetNodeId || ''} onChange={e => {
          const edges = graph.edges.filter(value => value.edgeId !== edge?.edgeId)
          if (e.target.value) edges.push({ edgeId: edge?.edgeId || crypto.randomUUID(), sourceNodeId: source.nodeId, targetNodeId: e.target.value, label: route })
          onChange({ ...graph, edges })
        }}><option value="">Choose the next step</option>{graph.nodes.filter(n => n.nodeType !== 'Start' && !block.nodeIds.includes(n.nodeId) && !(graph.authoring?.blocks || []).some(b => b.nodeIds.includes(n.nodeId) && b.entryNodeId !== n.nodeId)).map(n => <option key={n.nodeId} value={n.nodeId}>{graph.authoring?.blocks.find(b => b.entryNodeId === n.nodeId)?.name || n.name}</option>)}</select></label>
      })}
    </details>
    <button type="button" className="button button--small" onClick={onExpand}>Expand existing steps</button>
    <small>Advanced steps remain editable. Ungroup the card if you want a different sequence.</small>
  </fieldset>
}

function InternalStage({ title, node, workflow, members, groups, update, onChange, advanced }: {
  title: string; node: WorkflowNodeDefinition; workflow: SaveWorkflowDraftRequest; members: SaasMemberRecord[]; groups: RepositoryGroupRecord[];
  update: (node: WorkflowNodeDefinition) => void; onChange: (graph: WorkflowGraphDefinition) => void; advanced: ReactNode
}) {
  const config = node.configuration, graph = workflow.graph
  const approval = node.nodeType === 'Approval'
  const mode = config.assignmentMode || (config.assignee ? 'Legacy' : 'Initiator')
  const selectedIds = (config.participantUserIds || '').split(',').filter(Boolean)
  const active = members.filter(m => m.status === 'Active' && (m.roomAccessScope === 'AllCurrentAndFuture'
    || workflow.roomScope === 'OrganizationTemplate' || workflow.roomScope === 'SelectedRooms' && workflow.roomIds.length > 0 && workflow.roomIds.every(id => m.rooms.some(r => r.roomId === id))))
  const group = groups.find(g => g.groupId === config.participantGroupId)
  const rule = config.completionRule || 'AnyOne'
  const save = (changes: Record<string, string | undefined>) => update({ ...node, configuration: Object.fromEntries(Object.entries({ ...config, ...changes }).filter((entry): entry is [string, string] => entry[1] !== undefined)) })
  const assignedIds = mode === 'Group' ? group?.memberUserIds || [] : selectedIds
  const configuredOrder = (config.participantSequence || '').split(',').filter(Boolean)
  const sequence = [...configuredOrder.filter(id => assignedIds.includes(id)), ...assignedIds.filter(id => !configuredOrder.includes(id))]
  return <details open><summary>{title}</summary>
    <label className="field"><span>Action name</span><input maxLength={160} value={node.name} onChange={e => update({ ...node, name: e.target.value })} /></label>
    <label className="field"><span>What should this person do?</span><textarea maxLength={2000} rows={3} value={config.taskInstructions || ''} onChange={e => save({ taskInstructions: e.target.value })} /><small>These instructions appear with the assigned task.</small></label>
    <label className="field"><span>Who should perform this action?</span><select value={mode} onChange={e => save({ assignmentMode: e.target.value, assignee: undefined, assigneeRole: undefined, participantUserIds: undefined, participantGroupId: undefined, participantSequence: undefined })}>
      <option value="Initiator">The person who starts the workflow</option><option value="Users">Select internal users</option><option value="Group">Select an internal group</option>{!['Initiator', 'Users', 'Group'].includes(mode) && <option value={mode} disabled>Choose users or a group to replace the previous assignment</option>}
    </select></label>
    {mode === 'Users' && <fieldset><legend>Select people</legend>{active.map(m => <label key={m.userId}><input type="checkbox" checked={selectedIds.includes(m.userId)} onChange={e => save({ participantUserIds: (e.target.checked ? [...selectedIds, m.userId] : selectedIds.filter(id => id !== m.userId)).join(',') })} />{m.displayName}</label>)}{selectedIds.some(id => !active.some(m => m.userId === id)) && <p className="form-error">An existing assignee is unavailable for this workflow scope. Review the advanced assignment settings.</p>}</fieldset>}
    {mode === 'Group' && <label className="field"><span>Internal group</span><select value={config.participantGroupId || ''} onChange={e => save({ participantGroupId: e.target.value, participantSequence: undefined })}><option value="">Choose a group</option>{groups.map(g => <option key={g.groupId} value={g.groupId}>{g.displayName}</option>)}{config.participantGroupId && !group && <option value={config.participantGroupId}>Previously selected group — unavailable</option>}</select></label>}
    <label className="field"><span>When is this action complete?</span><select value={rule} onChange={e => save({ completionRule: e.target.value, ...(e.target.value === 'Sequential' ? { participantSequence: sequence.join(',') } : {}) })}><option value="AnyOne">Anyone can complete</option><option value="Everyone">Everyone must complete</option><option value="Minimum">At least N people must complete</option><option value="Percentage">A percentage must complete</option><option value="Sequential">Everyone in a configured order</option></select></label>
    {rule === 'Minimum' && <label className="field"><span>How many people?</span><input type="number" min={1} value={config.minimumCompletions || '1'} onChange={e => save({ minimumCompletions: e.target.value })} /></label>}
    {rule === 'Percentage' && <label className="field"><span>Required percentage</span><input type="number" min={1} max={100} value={config.requiredPercentage || '50'} onChange={e => save({ requiredPercentage: e.target.value })} /></label>}
    {rule === 'Sequential' && <fieldset><legend>Completion order</legend><small>Only eligible assigned members are used. Newly added group members follow these people.</small>{sequence.map((id, index) => <div key={id}><span>{index + 1}. {members.find(m => m.userId === id)?.displayName || 'Unavailable member'}</span><button type="button" className="button button--small" disabled={index === 0} aria-label={`Move participant ${index + 1} earlier`} onClick={() => { const next = [...sequence]; [next[index - 1], next[index]] = [next[index], next[index - 1]]; save({ participantSequence: next.join(',') }) }}>Move earlier</button></div>)}</fieldset>}
    {group && <p>{rule === 'AnyOne' ? 'Anyone' : rule === 'Everyone' ? 'Everyone' : rule === 'Minimum' ? `At least ${config.minimumCompletions || 1} people` : rule === 'Percentage' ? `${config.requiredPercentage || 50}% of people` : 'Everyone, in order,'} in {group.displayName} {approval ? 'can approve' : 'completes this action'}.</p>}
    {approval && <><label className="field"><span>If someone rejects</span><select value={config.rejectionRule || 'AnyRejects'} onChange={e => save({ rejectionRule: e.target.value })}><option value="AnyRejects">Any rejection ends this approval</option><option value="WaitForAll">Wait for all responses</option><option value="MinimumRejects">A minimum number must reject</option></select></label>{config.rejectionRule === 'MinimumRejects' && <label className="field"><span>Minimum rejections</span><input min={1} type="number" value={config.minimumRejections || '1'} onChange={e => save({ minimumRejections: e.target.value })} /></label>}<label><input type="checkbox" checked={config.rejectionReasonRequirement === 'Required'} onChange={e => save({ rejectionReasonRequirement: e.target.checked ? 'Required' : 'Optional' })} />Require a reason for rejection</label></>}
    <details><summary>Requirements for this action (optional)</summary><p>Use the workflow’s Requirements section to define items once. Select only what this action fulfils or reviews. Leave everything unchecked for a simple task.</p>
      {!graph.requirements?.lists.length && <small>No requirements defined. You can still use this action.</small>}
      {graph.requirements?.lists.map(list => <fieldset key={list.listId}><legend>{list.name}</legend>{list.items.filter(item => approval ? item.kind === 'Approval' : !['Approval', 'Signature', 'IntegrationResult'].includes(item.kind)).map(item => <div key={item.requirementId}>{(approval || item.completion !== 'Accepted' ? ['Fulfil'] as const : ['Fulfil', 'Review'] as const).map(purpose => {
        const binding = graph.requirements!.bindings.find(b => b.purpose === purpose && b.requirementIds.includes(item.requirementId))
        const elsewhere = binding && binding.nodeId !== node.nodeId
        const incompatible = purpose === 'Review' && !['AnyOne', 'Anyone'].includes(rule)
        return <label key={purpose}><input type="checkbox" checked={binding?.nodeId === node.nodeId} disabled={Boolean(elsewhere) || incompatible} onChange={e => onChange({ ...graph, requirements: setRequirementBinding(graph.requirements!, list.listId, item.requirementId, purpose, e.target.checked ? node.nodeId : '') })} />{purpose === 'Review' ? 'Review' : approval ? 'Approve' : 'Fulfil'}: {item.name}{elsewhere && <small> — assigned to another step; change it in Requirements</small>}{incompatible && <small> — item review requires Anyone completion; group approval remains separate</small>}</label>
      })}</div>)}</fieldset>)}
    </details>
    <details><summary>Deadline and reminder (optional)</summary>
      <label className="field"><span>Complete within</span><select value={config.dueDuration || ''} onChange={e => save({ dueDuration: e.target.value || undefined, ...(!e.target.value ? { reminderBefore: undefined, reminderRecipient: undefined } : {}) })}>{durations.map(([value, label]) => <option key={value} value={value}>{label}</option>)}{config.dueDuration && !durations.some(([v]) => v === config.dueDuration) && <option value={config.dueDuration}>Existing custom deadline</option>}</select><small>Starts when this part opens, not when the previous part starts.</small></label>
      <label><input type="checkbox" disabled={!config.dueDuration} checked={Boolean(config.reminderBefore)} onChange={e => save({ reminderBefore: e.target.checked ? 'PT1H' : undefined, reminderRecipient: e.target.checked ? 'initiator' : undefined })} />Send one reminder before the deadline</label>
      {config.reminderBefore && <><label className="field"><span>Remind before due</span><select value={config.reminderBefore} onChange={e => save({ reminderBefore: e.target.value })}>{[['PT1H', '1 hour'], ['PT4H', '4 hours'], ['P1D', '1 day']].map(([v, l]) => <option key={v} value={v}>{l}</option>)}{!['PT1H', 'PT4H', 'P1D'].includes(config.reminderBefore) && <option value={config.reminderBefore}>Existing custom reminder</option>}</select></label><small>The workflow initiator receives this reminder. Advanced settings retain other existing recipient policies.</small></>}
      <small>For repeated correction attempts, use Condition with repeat. This card does not start a second loop. Existing overdue actions remain available below.</small>
    </details>
    <details><summary>Advanced settings for this action</summary>{advanced}</details>
  </details>
}
