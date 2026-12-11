import type { WorkflowGraphDefinition, WorkflowRequirementDefinition, WorkflowRequirementList, WorkflowRequirementTypeOption, WorkflowRequirementsDefinition } from '../../types'

export const requirementCompletionLabels = {
  Submitted: 'Submitted with valid information — no human review',
  Accepted: 'Reviewed and accepted',
  Completed: 'Authorized person completes the task',
  Approved: 'Required approval is obtained',
  Signed: 'Signature step confirms completion',
  Succeeded: 'Integration step confirms success',
}

export function createRequirement(option: WorkflowRequirementTypeOption): WorkflowRequirementDefinition {
  return { requirementId: crypto.randomUUID(), name: '', kind: option.kind, required: true, completion: option.completionRules[0] }
}

export function changeRequirementKind(item: WorkflowRequirementDefinition, option: WorkflowRequirementTypeOption): WorkflowRequirementDefinition {
  return { ...item, kind: option.kind, completion: option.completionRules[0], field: undefined, sourceNodeId: undefined, usePrimaryFile: undefined }
}

export function setRequirementBinding(definition: WorkflowRequirementsDefinition, listId: string, itemId: string, purpose: 'Fulfil' | 'Review', nodeId: string): WorkflowRequirementsDefinition {
  const bindings = definition.bindings.map(binding => binding.listId === listId && binding.purpose === purpose
    ? { ...binding, requirementIds: binding.requirementIds.filter(id => id !== itemId) } : binding).filter(binding => binding.requirementIds.length)
  const target = bindings.find(binding => binding.nodeId === nodeId && binding.listId === listId && binding.purpose === purpose)
  if (nodeId) {
    if (target) target.requirementIds = [...target.requirementIds, itemId]
    else bindings.push({ nodeId, listId, requirementIds: [itemId], purpose })
  }
  return { ...definition, bindings }
}

export function reorderRequirement<T>(items: T[], index: number, offset: number): T[] {
  const target = index + offset
  if (index < 0 || index >= items.length || target < 0 || target >= items.length) return items
  const next = [...items]
  ;[next[index], next[target]] = [next[target], next[index]]
  return next
}

// List-level check selections follow additions and required/optional changes.
// Changing an item's type clears incompatible bindings instead of hiding them.
export function updateRequirementLists(definition: WorkflowRequirementsDefinition, lists: WorkflowRequirementList[]): WorkflowRequirementsDefinition {
  return { ...definition, lists, bindings: definition.bindings.map(binding => {
    const list = lists.find(value => value.listId === binding.listId)
    const previous = definition.lists.find(value => value.listId === binding.listId)
    const requirementIds = binding.purpose === 'Check' ? (list?.items.filter(item => item.required).map(item => item.requirementId) || [])
      : binding.requirementIds.filter(id => {
        const item = list?.items.find(value => value.requirementId === id)
        const old = previous?.items.find(value => value.requirementId === id)
        return item && item.kind === old?.kind && (binding.purpose !== 'Review' || item.completion === 'Accepted')
      })
    return { ...binding, requirementIds }
  }).filter(binding => binding.requirementIds.length) }
}

export function withRequirements(graph: WorkflowGraphDefinition, requirements: WorkflowRequirementsDefinition): WorkflowGraphDefinition {
  return { ...graph, requirements: requirements.lists.length || requirements.bindings.length ? requirements : undefined }
}

export function requirementsAreDraftOnly(graph: WorkflowGraphDefinition): boolean {
  const requirements = graph.requirements
  if (!requirements) return false
  if (requirements.version !== 1) return true
  if (requirements.lists.length && graph.nodes.some(node => node.nodeType === 'ParallelSplit' || node.nodeType === 'ParallelJoin')) return true
  return requirements.lists.some(list => list.items.some(item => {
    if (item.kind === 'Signature' || item.kind === 'IntegrationResult') return true
    const fulfil = requirements.bindings.filter(binding => binding.purpose === 'Fulfil' && binding.requirementIds.includes(item.requirementId))
    const review = requirements.bindings.filter(binding => binding.purpose === 'Review' && binding.requirementIds.includes(item.requirementId))
    const collector = graph.nodes.find(node => node.nodeId === fulfil[0]?.nodeId)
    const external = collector?.nodeType === 'ExternalRequest' && Boolean(collector.configuration.externalRequestSetupJson)
    // Detailed contract, permission and tenant checks are returned by backend validation.
    return fulfil.length !== 1 || (!external && collector?.nodeType !== (item.kind === 'Approval' ? 'Approval' : 'HumanTask'))
      || item.completion === 'Accepted' && !review.some(binding => graph.nodes.find(node => node.nodeId === binding.nodeId)?.nodeType === 'HumanTask')
  }))
}

export function normalizeWorkflowGraph(graph: WorkflowGraphDefinition, normalizeCode: (value: string) => string): WorkflowGraphDefinition {
  return {
    ...graph,
    nodes: graph.nodes.map(node => ({
      ...node, nodeKey: normalizeCode(node.nodeKey), name: node.name.trim(),
      configuration: Object.fromEntries(Object.entries(node.configuration).map(([key, item]) => [key, item.trim()]).filter(([, item]) => item)),
    })),
    edges: graph.edges.map(edge => ({ ...edge, label: edge.label?.trim() || undefined, condition: edge.condition?.trim() || undefined })),
  }
}
