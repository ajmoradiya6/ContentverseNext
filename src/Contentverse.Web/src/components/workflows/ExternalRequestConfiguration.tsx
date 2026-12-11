import { useQuery } from '@tanstack/react-query'
import type { DocumentTypeDefinition, DocumentTypeSummary, RepositoryGroupRecord, SaasMemberRecord, SaveWorkflowDraftRequest, WorkflowGraphDefinition, WorkflowNodeDefinition, WorkflowRequirementDefinition } from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'
import { addExternalRequirement, externalSetupKey, newExternalRequestSetup, readExternalRequestSetup, requestChoices, selectExternalRequirement, unsetExternalId, type ExternalRequestSetup } from './external-request-setup'
import { setRequirementBinding, updateRequirementLists } from './requirement-authoring'

export function ExternalRequestConfiguration({ node, workflow, members, groups, readOnly, onChange }: {
  node: WorkflowNodeDefinition; workflow: SaveWorkflowDraftRequest; members: SaasMemberRecord[]; groups: RepositoryGroupRecord[]; readOnly: boolean; onChange: (workflow: SaveWorkflowDraftRequest) => void
}) {
  const workspace = useWorkspace()
  const configured = readExternalRequestSetup(node)
  const setup = configured || newExternalRequestSetup()
  const typeId = setup.recipient.field?.documentTypeId
  const types = useQuery({ queryKey: ['document-types', workspace.selection?.tenantId], queryFn: ({ signal }) => workspace.api.get<DocumentTypeSummary[]>('/admin/document-types', signal) })
  const definition = useQuery({ queryKey: ['external-request-document-type', workspace.selection?.tenantId, typeId], queryFn: ({ signal }) => workspace.api.get<DocumentTypeDefinition>(`/admin/document-types/${typeId}`, signal), enabled: Boolean(typeId && typeId !== unsetExternalId) })
  const items = workflow.graph.requirements?.lists.flatMap(list => list.items) || []
  const save = (next: ExternalRequestSetup, graph: WorkflowGraphDefinition = workflow.graph) => onChange({ ...workflow, graph: { ...graph, nodes: graph.nodes.map(value => value.nodeId === node.nodeId ? { ...value, configuration: { ...value.configuration, [externalSetupKey]: JSON.stringify(next) } } : value) } })
  const select = (item: WorkflowRequirementDefinition, selected: boolean) => save({ ...setup, requirementIds: selected ? [...setup.requirementIds, item.requirementId] : setup.requirementIds.filter(id => id !== item.requirementId) }, selectExternalRequirement(workflow.graph, node.nodeId, item.requirementId, selected))
  const add = (kind: WorkflowRequirementDefinition['kind']) => {
    const { item, graph } = addExternalRequirement(workflow.graph, node, kind)
    save({ ...setup, requirementIds: [...setup.requirementIds, item.requirementId] }, graph)
  }
  const updateItem = (itemId: string, changes: Partial<WorkflowRequirementDefinition>) => {
    if (!workflow.graph.requirements) return
    save(setup, { ...workflow.graph, requirements: updateRequirementLists(workflow.graph.requirements, workflow.graph.requirements.lists.map(list => ({ ...list, items: list.items.map(item => item.requirementId === itemId ? { ...item, ...changes } : item) }))) })
  }
  if (node.configuration[externalSetupKey] && !configured) return <p className="form-error">This external request setup is unsupported or invalid. Its saved configuration has been preserved.</p>
  return <fieldset className="workflow-assignment-options workflow-configuration-panel" disabled={readOnly}>
    <legend>External request</legend>
    <p className="form-message" role="status">A private invitation is sent when this step starts. The recipient verifies access, then the requested task opens immediately. Verification does not submit the task or reset its deadline. Invalid addresses and failed delivery follow your problem route. No form verification or manual participant setup is needed.</p>
    <p>Choose what this person needs to do. Only enabled permissions and selected items are exposed by their private link.</p>
    {(types.error || definition.error) && <p className="form-error">Document field choices could not be loaded. Try again before selecting a field.</p>}
    <details open><summary>1. Who receives this request?</summary>
      <label className="field"><span>Recipient</span><select value={setup.recipient.source} onChange={e => save({ ...setup, recipient: { source: e.target.value as 'FixedEmail' | 'DocumentField' } })}><option value="FixedEmail">A fixed email address</option><option value="DocumentField">Email field on each document</option></select></label>
      {setup.recipient.source === 'FixedEmail' ? <label className="field"><span>Email address</span><input type="email" maxLength={320} value={setup.recipient.email || ''} onChange={e => save({ ...setup, recipient: { source: 'FixedEmail', email: e.target.value } })} /><small>Every request from this step goes to this address.</small></label> : <>
        <label className="field"><span>Document Type</span><select value={typeId || ''} onChange={e => save({ ...setup, recipient: { source: 'DocumentField', field: { documentTypeId: e.target.value || unsetExternalId, fieldId: unsetExternalId } } })}><option value="">Choose a Document Type</option>{types.data?.filter(t => t.lifecycleStatus !== 'Archived').map(t => <option key={t.documentTypeId} value={t.documentTypeId}>{t.name}</option>)}</select></label>
        <label className="field"><span>Email field</span><select disabled={!typeId || typeId === unsetExternalId} value={setup.recipient.field?.fieldId === unsetExternalId ? '' : setup.recipient.field?.fieldId || ''} onChange={e => save({ ...setup, recipient: { source: 'DocumentField', field: { documentTypeId: typeId!, fieldId: e.target.value || unsetExternalId } } })}><option value="">Choose an email field</option>{definition.data?.fields.filter(f => f.fieldType === 'Email' && !f.isRetired).map(f => <option key={f.fieldId} value={f.fieldId}>{f.label}</option>)}</select><small>Each request uses the {definition.data?.fields.find(f => f.fieldId === setup.recipient.field?.fieldId)?.label || 'selected email field'} value on that document.</small></label>
      </>}
      <small>Empty or invalid addresses follow the problem route and notify the internal person or group selected below.</small>
    </details>
    <details open><summary>2. What do you want to request?</summary>
      {requestChoices.map(choice => <div key={choice.kind}>
        <label className="field field--checkbox"><input type="checkbox" checked={setup.permissions[choice.permission]} onChange={e => {
          let graph = workflow.graph
          const ids = items.filter(item => item.kind === choice.kind && setup.requirementIds.includes(item.requirementId)).map(item => item.requirementId)
          if (!e.target.checked) ids.forEach(id => { graph = selectExternalRequirement(graph, node.nodeId, id, false) })
          save({ ...setup, permissions: { ...setup.permissions, [choice.permission]: e.target.checked }, requirementIds: e.target.checked ? setup.requirementIds : setup.requirementIds.filter(id => !ids.includes(id)) }, graph)
        }} /><span>{choice.label}</span></label>
        <small>{choice.explanation}</small>
        {setup.permissions[choice.permission] && <>
          {items.filter(item => item.kind === choice.kind).map(item => {
            const selected = setup.requirementIds.includes(item.requirementId)
            const assignedElsewhere = workflow.graph.requirements?.bindings.some(binding => binding.purpose === 'Fulfil' && binding.nodeId !== node.nodeId && binding.requirementIds.includes(item.requirementId))
            return <div key={item.requirementId}>
              <label><input type="checkbox" checked={selected} disabled={!selected && assignedElsewhere} onChange={e => select(item, e.target.checked)} /> {item.name || 'New requirement'}{assignedElsewhere && !selected ? ' — collected by another step' : ''}</label>
              {selected && <>
                <label className="field"><span>{choice.kind === 'Answer' ? 'Question' : choice.kind === 'Document' ? 'Document name' : 'What needs to be completed?'}</span><input value={item.name} maxLength={160} onChange={e => updateItem(item.requirementId, { name: e.target.value })} /></label>
                <label className="field"><span>When is this complete?</span><select value={item.completion} onChange={e => updateItem(item.requirementId, { completion: e.target.value as 'Accepted' | 'Submitted' })}><option value="Accepted">After internal review and acceptance</option><option value="Submitted">When supplied — no internal review</option></select></label>
                {choice.kind === 'InformationUpdate' && <ExternalRequestFieldPicker item={item} types={types.data || []} onChange={field => updateItem(item.requirementId, { field })} />}
                {item.completion === 'Accepted' && <label className="field"><span>Who reviews this item?</span><select value={workflow.graph.requirements?.bindings.find(binding => binding.purpose === 'Review' && binding.requirementIds.includes(item.requirementId))?.nodeId || ''} onChange={e => {
                  const requirements = workflow.graph.requirements!
                  const list = requirements.lists.find(value => value.items.some(value => value.requirementId === item.requirementId))!
                  save(setup, { ...workflow.graph, requirements: setRequirementBinding(requirements, list.listId, item.requirementId, 'Review', e.target.value) })
                }}><option value="">Choose an internal review step</option>{workflow.graph.nodes.filter(candidate => candidate.nodeType === 'HumanTask' && (!candidate.configuration.completionRule || ['AnyOne', 'Anyone'].includes(candidate.configuration.completionRule))).map(candidate => <option key={candidate.nodeId} value={candidate.nodeId}>{candidate.name}</option>)}</select><small>Set the user or group on that internal step. This external request does not approve submissions.</small></label>}
              </>}
            </div>
          })}
          <button type="button" className="button button--small" disabled={setup.requirementIds.length >= 25 || ((workflow.graph.requirements?.lists.length || 0) >= 20 && !workflow.graph.requirements?.bindings.some(binding => binding.nodeId === node.nodeId && binding.purpose === 'Fulfil'))} onClick={() => add(choice.kind)}>Add {choice.kind === 'Document' ? 'document' : choice.kind === 'Answer' ? 'question' : 'requirement'}</button>
        </>}
      </div>)}
      <small>These are the same Workflow-local requirements used by review and repeat steps. Turning off an option removes its items from this request, but keeps the requirements. Reassign or remove any unused requirements in Requirements.</small>
    </details>
    <details><summary>3. Permissions and instructions</summary>
      <p>The enabled options above grant access only to their selected items. This link does not grant document browsing, downloads, deletion, approval or signing.</p>
      <label className="field"><span>What should this person do?</span><textarea rows={4} maxLength={2000} value={setup.instructions} onChange={e => save({ ...setup, instructions: e.target.value })} /><small>Explain the requested action in plain language. This message appears on the secure request page.</small></label>
    </details>
    <details><summary>4. Reminders and response deadline</summary>
      <label><input type="checkbox" checked={setup.remindersEnabled} onChange={e => save({ ...setup, remindersEnabled: e.target.checked, maximumReminders: e.target.checked ? 3 : 0 })} /> Send reminders</label>
      {setup.remindersEnabled && <>
        <label className="field"><span>Remind every</span><select value={setup.reminderIntervalHours} onChange={e => save({ ...setup, reminderIntervalHours: Number(e.target.value) })}>{[1,4,12,24,48,72,168].map(hours => <option key={hours} value={hours}>{hours < 24 ? `${hours} hours` : `${hours / 24} days`}</option>)}</select></label>
        <label className="field"><span>Maximum reminders</span><input type="number" min={1} max={20} value={setup.maximumReminders} onChange={e => save({ ...setup, maximumReminders: Number(e.target.value) })} /></label>
      </>}
      <label className="field"><span>Response deadline</span><select value={setup.deadlineHours} onChange={e => save({ ...setup, deadlineHours: Number(e.target.value) })}>{[1,4,12,24,48,72,168,336,720,2160].map(hours => <option key={hours} value={hours}>{hours < 24 ? `${hours} hours` : `${hours / 24} days`}</option>)}</select></label>
      <small>Reminders follow up on this request. Correction attempts are controlled by the separate Condition with repeat. Connect the No response route for an exhausted reminder limit or deadline.</small>
    </details>
    <details><summary>5. If something goes wrong</summary>
      <label className="field"><span>Who should be notified?</span><select value={setup.exceptionOwner.assignmentMode} onChange={e => save({ ...setup, exceptionOwner: { assignmentMode: e.target.value as 'Users' | 'Group' } })}><option value="Users">An internal user</option><option value="Group">An internal group</option></select></label>
      <label className="field"><span>{setup.exceptionOwner.assignmentMode === 'Users' ? 'User' : 'Group'}</span><select value={setup.exceptionOwner.userId || setup.exceptionOwner.groupId || ''} onChange={e => save({ ...setup, exceptionOwner: setup.exceptionOwner.assignmentMode === 'Users' ? { assignmentMode: 'Users', userId: e.target.value || undefined } : { assignmentMode: 'Group', groupId: e.target.value || undefined } })}><option value="">Choose who handles problems</option>{setup.exceptionOwner.assignmentMode === 'Users' ? members.filter(m => m.status === 'Active').map(m => <option key={m.userId} value={m.userId}>{m.displayName || m.email}</option>) : groups.filter(g => g.isActive).map(g => <option key={g.groupId} value={g.groupId}>{g.displayName}</option>)}</select></label>
      <small>Connect Completed to the next step and No response / Delivery failed to your chosen recovery steps. Configured internal users must have access to the workflow's room.</small>
    </details>
  </fieldset>
}

function ExternalRequestFieldPicker({ item, types, onChange }: { item: WorkflowRequirementDefinition; types: DocumentTypeSummary[]; onChange: (field: NonNullable<WorkflowRequirementDefinition['field']>) => void }) {
  const workspace = useWorkspace()
  const typeId = item.field?.documentTypeId
  const definition = useQuery({ queryKey: ['external-request-document-type', workspace.selection?.tenantId, typeId], queryFn: ({ signal }) => workspace.api.get<DocumentTypeDefinition>(`/admin/document-types/${typeId}`, signal), enabled: Boolean(typeId && typeId !== unsetExternalId) })
  const allowedTypes = ['Text', 'MultilineText', 'Email', 'Number', 'Currency', 'Date', 'Checkbox']
  return <>
    <label className="field"><span>Document Type for this field</span><select value={typeId === unsetExternalId ? '' : typeId || ''} onChange={event => onChange({ documentTypeId: event.target.value || unsetExternalId, fieldId: unsetExternalId })}><option value="">Choose a Document Type</option>{types.filter(type => type.lifecycleStatus !== 'Archived').map(type => <option key={type.documentTypeId} value={type.documentTypeId}>{type.name}</option>)}</select></label>
    <label className="field"><span>Index field they may update</span><select disabled={!typeId || typeId === unsetExternalId} value={item.field?.fieldId === unsetExternalId ? '' : item.field?.fieldId || ''} onChange={event => onChange({ documentTypeId: typeId!, fieldId: event.target.value || unsetExternalId })}><option value="">Choose an index field</option>{definition.data?.fields.filter(field => !field.isRetired && !field.isSensitive && field.uniquenessScope === 'None' && allowedTypes.includes(field.fieldType)).map(field => <option key={field.fieldId} value={field.fieldId}>{field.label}</option>)}</select><small>Only this selected field can be changed. Sensitive and uniqueness-controlled fields are not offered.</small></label>
    {definition.error && <p className="form-error">Index fields could not be loaded. Try again before choosing a field.</p>}
  </>
}
