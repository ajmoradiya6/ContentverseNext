import { useState } from 'react'
import type { DocumentTypeDefinition, DocumentTypeSummary, WorkflowGraphDefinition, WorkflowRequirementDefinition, WorkflowRequirementList, WorkflowRequirementTypeOption } from '../../types'
import { changeRequirementKind, createRequirement, reorderRequirement, requirementCompletionLabels, setRequirementBinding, updateRequirementLists, withRequirements } from './requirement-authoring'

export function WorkflowRequirementsEditor({ graph, types, documentTypes, definitions, readOnly, onChange }: {
  graph: WorkflowGraphDefinition
  types: WorkflowRequirementTypeOption[]
  documentTypes: DocumentTypeSummary[]
  definitions: DocumentTypeDefinition[]
  readOnly: boolean
  onChange: (graph: WorkflowGraphDefinition) => void
}) {
  const [removal, setRemoval] = useState<{ listId: string; itemId?: string }>()
  const definition = graph.requirements || { version: 1, lists: [], bindings: [] }
  const lists = definition.lists
  const updateLists = (next: WorkflowRequirementList[]) => onChange(withRequirements(graph, updateRequirementLists(definition, next)))
  const updateList = (id: string, changes: Partial<WorkflowRequirementList>) => updateLists(lists.map(list => list.listId === id ? { ...list, ...changes } : list))
  const updateItem = (list: WorkflowRequirementList, id: string, changes: Partial<WorkflowRequirementDefinition>) => updateList(list.listId, { items: list.items.map(item => item.requirementId === id ? { ...item, ...changes } : item) })
  const totalItems = lists.reduce((total, list) => total + list.items.length, 0)
  const availableTypes = documentTypes.filter(type => type.lifecycleStatus !== 'Archived')
  const locked = readOnly || definition.version !== 1
  const selectBinding = (listId: string, itemId: string, purpose: 'Fulfil' | 'Review', nodeId: string) => onChange(withRequirements(graph, setRequirementBinding(definition, listId, itemId, purpose, nodeId)))

  return <div className="workflow-requirements">
    <div className="admin-panel__header"><div><h2>Requirements <small>Optional</small></h2><p>Define what must be completed at each stage of this Workflow. Simple workflows do not need a checklist.</p></div></div>
    <div className="inline-notice" role="status">Connect each requirement to a collection step and, when needed, an internal review step. Configure external collection and its permissions inside the External request card. Signature, integration-result and parallel checklist bindings remain draft-only.</div>
    {definition.version !== 1 && <div className="inline-error" role="alert">This requirement version is not supported. Upgrade before editing; the saved configuration has been preserved.</div>}
    {!lists.length && <p>No requirement lists. You can keep building and activating a simple Workflow in the Designer.</p>}
    {lists.map((list, listIndex) => {
      const path = `graph.requirements.lists[${listIndex}]`
      const bound = definition.bindings.some(binding => binding.listId === list.listId)
      return <fieldset key={list.listId} className="workflow-requirements__list" disabled={locked}>
        <legend>{list.name || `Requirement list ${listIndex + 1}`}</legend>
        <div className="workflow-requirements__fields">
          <label className="field"><span>List name</span><input id={`${path}.name`} value={list.name} maxLength={160} placeholder="For example, Supplier setup" onChange={event => updateList(list.listId, { name: event.target.value })} /></label>
          <label className="field"><span>Needed before which step? <em>Optional</em></span><select id={`${path}.beforeNodeId`} value={list.beforeNodeId || ''} onChange={event => updateList(list.listId, { beforeNodeId: event.target.value || undefined })}>
            <option value="">Choose later</option>
            {list.beforeNodeId && !graph.nodes.some(node => node.nodeId === list.beforeNodeId) && <option value={list.beforeNodeId}>Previously selected step is unavailable — choose again</option>}
            {graph.nodes.filter(node => node.nodeType !== 'Start').map(node => <option key={node.nodeId} value={node.nodeId}>{node.name}</option>)}
          </select><small>The Workflow cannot enter this step until the required items are complete. Choose a later step, not this list's collection, review or repeat step.</small></label>
          <label className="field"><span>Which condition checks this list? <em>Optional</em></span><select value={definition.bindings.find(binding => binding.listId === list.listId && binding.purpose === 'Check')?.nodeId || ''} onChange={event => {
            const bindings = definition.bindings.filter(binding => binding.listId !== list.listId || binding.purpose !== 'Check')
            if (event.target.value) bindings.push({ listId: list.listId, nodeId: event.target.value, purpose: 'Check', requirementIds: list.items.filter(item => item.required).map(item => item.requirementId) })
            onChange(withRequirements(graph, { ...definition, bindings }))
          }}><option value="">No condition selected</option>{graph.nodes.filter(node => node.nodeType === 'RepeatUntil').map(node => <option key={node.nodeId} value={node.nodeId}>{node.name}</option>)}</select><small>The condition checks the selected required items. Its existing attempts, deadline and exit routes still apply.</small></label>
        </div>
        {list.items.map((item, itemIndex) => {
          const itemPath = `${path}.items[${itemIndex}]`
          const option = types.find(type => type.kind === item.kind)
          const selectedType = definitions.find(type => type.documentTypeId === item.field?.documentTypeId)
          const fields = selectedType?.fields.filter(field => !field.isRetired && field.fieldType !== 'AutoSequence' && field.fieldId) || []
          const sources = graph.nodes.filter(node => item.kind === 'Signature' ? node.nodeType === 'RequestSignature' : node.nodeType === 'IntegrationAction' || node.nodeType === 'WebhookApiCall')
          const itemBound = definition.bindings.some(binding => binding.listId === list.listId && binding.requirementIds.includes(item.requirementId))
          return <fieldset key={item.requirementId} className="workflow-requirements__item">
            <legend>Requirement {itemIndex + 1}{item.name ? `: ${item.name}` : ''}</legend>
            <div className="workflow-requirements__fields">
              <label className="field"><span>What needs to be completed?</span><select id={`${itemPath}.kind`} value={item.kind} onChange={event => { const next = types.find(type => type.kind === event.target.value); if (next) updateItem(list, item.requirementId, changeRequirementKind(item, next)) }}>
                {!option && <option value={item.kind}>Unavailable requirement type</option>}
                {types.map(type => <option key={type.kind} value={type.kind}>{type.label}</option>)}
              </select><small>{option?.description}</small></label>
              <label className="field"><span>{item.kind === 'Answer' ? 'Question' : item.kind === 'Document' ? 'Document name' : 'Requirement name'}</span><input id={`${itemPath}.name`} value={item.name} maxLength={160} placeholder={item.kind === 'Document' ? 'For example, Delivery receipt' : 'Describe what is needed'} onChange={event => updateItem(list, item.requirementId, { name: event.target.value })} /></label>
              <label className="field"><span>When is it complete?</span><select id={`${itemPath}.completion`} value={item.completion} onChange={event => updateItem(list, item.requirementId, { completion: event.target.value as WorkflowRequirementDefinition['completion'] })}>
                {!option?.completionRules.includes(item.completion) && <option value={item.completion}>Choose a supported completion rule</option>}
                {(option?.completionRules || []).map(rule => <option key={rule} value={rule}>{requirementCompletionLabels[rule]}</option>)}
              </select></label>
              <label className="field"><span>Must this be completed?</span><select value={item.required ? 'required' : 'optional'} onChange={event => updateItem(list, item.requirementId, { required: event.target.value === 'required' })}><option value="required">Required</option><option value="optional">Optional — does not block completion</option></select></label>
              <label className="field"><span>Which step fulfils this requirement?</span><select disabled={definition.bindings.some(binding => binding.purpose === 'Fulfil' && binding.requirementIds.includes(item.requirementId) && graph.nodes.some(node => node.nodeId === binding.nodeId && node.nodeType === 'ExternalRequest'))} value={definition.bindings.find(binding => binding.purpose === 'Fulfil' && binding.requirementIds.includes(item.requirementId))?.nodeId || ''} onChange={event => selectBinding(list.listId, item.requirementId, 'Fulfil', event.target.value)}><option value="">Choose a collection step</option>{graph.nodes.filter(node => node.nodeType === (item.kind === 'Approval' ? 'Approval' : 'HumanTask') || node.nodeType === 'ExternalRequest' && definition.bindings.some(binding => binding.nodeId === node.nodeId && binding.purpose === 'Fulfil' && binding.requirementIds.includes(item.requirementId))).map(node => <option key={node.nodeId} value={node.nodeId}>{node.name}</option>)}</select><small>Choose internal assignments on the work step. Add or remove external collection using the External request card so its selected items and permissions stay together.</small></label>
              {item.completion === 'Accepted' && <label className="field"><span>Which step reviews this item?</span><select value={definition.bindings.find(binding => binding.purpose === 'Review' && binding.requirementIds.includes(item.requirementId))?.nodeId || ''} onChange={event => selectBinding(list.listId, item.requirementId, 'Review', event.target.value)}><option value="">Choose a review task</option>{graph.nodes.filter(node => node.nodeType === 'HumanTask').map(node => <option key={node.nodeId} value={node.nodeId}>{node.name}</option>)}</select><small>The reviewer accepts individual items or requests corrections. A review-only task is skipped when nothing awaits review.</small></label>}
              {item.kind === 'Document' && <label className="field"><span>Use an initially uploaded file?</span><select value={item.usePrimaryFile ? 'primary' : 'select'} onChange={event => updateItem(list, item.requirementId, { usePrimaryFile: event.target.value === 'primary' })}><option value="select">Someone will select the matching file</option><option value="primary">Use this document's primary (first) file</option></select><small>Use the primary file only when the initial upload represents this requirement. Other uploaded files must be matched explicitly.</small></label>}
              {item.kind === 'InformationUpdate' && <>
                <label className="field"><span>Document Type</span><select id={`${itemPath}.field`} value={item.field?.documentTypeId || ''} onChange={event => updateItem(list, item.requirementId, { field: event.target.value ? { documentTypeId: event.target.value, fieldId: '00000000-0000-0000-0000-000000000000' } : undefined })}>
                  <option value="">Choose a Document Type</option>
                  {item.field?.documentTypeId && !availableTypes.some(type => type.documentTypeId === item.field?.documentTypeId) && <option value={item.field.documentTypeId}>Previously selected type is unavailable — choose again</option>}
                  {availableTypes.map(type => <option key={type.documentTypeId} value={type.documentTypeId}>{type.name}</option>)}
                </select></label>
                <label className="field"><span>Which information field?</span><select disabled={!selectedType} value={item.field?.fieldId || ''} onChange={event => { if (item.field) updateItem(list, item.requirementId, { field: { ...item.field, fieldId: event.target.value } }) }}>
                  <option value="">Choose a field</option>
                  {item.field?.fieldId && !fields.some(field => field.fieldId === item.field?.fieldId) && <option value={item.field.fieldId}>{item.field.fieldId === '00000000-0000-0000-0000-000000000000' ? 'Choose a field' : 'Previously selected field is unavailable — choose again'}</option>}
                  {fields.map(field => <option key={field.fieldId} value={field.fieldId}>{field.label}</option>)}
                </select><small>Only existing editable fields are offered. Field values are not copied into the Workflow.</small></label>
              </>}
              {(item.kind === 'Signature' || item.kind === 'IntegrationResult') && <label className="field"><span>Which step confirms the result?</span><select id={`${itemPath}.sourceNodeId`} value={item.sourceNodeId || ''} onChange={event => updateItem(list, item.requirementId, { sourceNodeId: event.target.value || undefined })}>
                <option value="">Choose a compatible step</option>
                {item.sourceNodeId && !sources.some(node => node.nodeId === item.sourceNodeId) && <option value={item.sourceNodeId}>Previously selected step is unavailable — choose again</option>}
                {sources.map(node => <option key={node.nodeId} value={node.nodeId}>{node.name}</option>)}
              </select>{!sources.length && <small>Add a {item.kind === 'Signature' ? 'signature' : 'configured integration'} step in the Designer first.</small>}</label>}
            </div>
            <label className="field"><span>Instructions <em>Optional</em></span><textarea id={`${itemPath}.instructions`} rows={2} maxLength={2000} value={item.instructions || ''} onChange={event => updateItem(list, item.requirementId, { instructions: event.target.value })} /></label>
            <div className="workflow-requirements__actions">
              <button type="button" className="button button--small" disabled={!itemIndex} aria-label={`Move requirement ${itemIndex + 1} up`} onClick={() => updateList(list.listId, { items: reorderRequirement(list.items, itemIndex, -1) })}>Move up</button>
              <button type="button" className="button button--small" disabled={itemIndex === list.items.length - 1} aria-label={`Move requirement ${itemIndex + 1} down`} onClick={() => updateList(list.listId, { items: reorderRequirement(list.items, itemIndex, 1) })}>Move down</button>
              <button type="button" className="button button--small" disabled={itemBound} onClick={() => setRemoval({ listId: list.listId, itemId: item.requirementId })}>Remove requirement</button>
              {itemBound && <small>Remove this item's step selections before deleting it.</small>}
            </div>
          </fieldset>
        })}
        <div className="workflow-requirements__actions">
          <button type="button" className="button" disabled={!types.length || list.items.length >= 50 || totalItems >= 200} onClick={() => updateList(list.listId, { items: [...list.items, createRequirement(types[0])] })}>Add requirement</button>
          <button type="button" className="button" disabled={!listIndex} onClick={() => updateLists(reorderRequirement(lists, listIndex, -1))}>Move list up</button>
          <button type="button" className="button" disabled={listIndex === lists.length - 1} onClick={() => updateLists(reorderRequirement(lists, listIndex, 1))}>Move list down</button>
          <button type="button" className="button" disabled={bound} onClick={() => setRemoval({ listId: list.listId })}>Remove list</button>
          {bound && <small>Remove this list's step selections before deleting it.</small>}
        </div>
      </fieldset>
    })}
    {removal && <div className="inline-notice" role="group" aria-label="Confirm requirement removal"><p>Remove this {removal.itemId ? 'requirement' : 'list and its requirements'} from the draft? This does not delete submitted files or change an activated version.</p><div className="workflow-requirements__actions"><button type="button" className="button" onClick={() => setRemoval(undefined)}>Keep it</button><button type="button" className="button" disabled={locked} onClick={() => {
      const list = lists.find(value => value.listId === removal.listId)
      if (list && !definition.bindings.some(binding => binding.listId === list.listId && (!removal.itemId || binding.requirementIds.includes(removal.itemId)))) {
        if (removal.itemId) updateList(list.listId, { items: list.items.filter(item => item.requirementId !== removal.itemId) })
        else updateLists(lists.filter(value => value.listId !== removal.listId))
      }
      setRemoval(undefined)
    }}>Confirm removal</button></div></div>}
    <button id="graph.requirements" type="button" className="button button--primary" disabled={locked || !types.length || lists.length >= 20 || totalItems >= 200} onClick={() => updateLists([...lists, { listId: crypto.randomUUID(), name: '', items: [createRequirement(types[0])] }])}>Add requirement list</button>
    <small>Up to 20 lists, 50 requirements per list and 200 requirements per Workflow.</small>
  </div>
}
