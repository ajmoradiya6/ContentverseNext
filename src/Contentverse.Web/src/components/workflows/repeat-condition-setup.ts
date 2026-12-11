import type { WorkflowGraphDefinition, WorkflowNodeDefinition } from '../../types'
export const repeatConditionKey = 'repeatConditionSetupJson'
const emptyId = '00000000-0000-0000-0000-000000000000'
export type RepeatConditionSetup = { version: 1 | 2 | 3; kind: 'Requirements' | 'Approval' | 'IndexField' | 'Date' | 'IntegrationResult'; approvalNodeId?: string; integrationNodeId?: string; field?: { documentTypeId: string; fieldId: string }; operator?: string; value?: string }
export const repeatRoutes = [
  ['Satisfied', 'Yes — continue'], ['Repeat', 'No — start repeat steps'],
  ['LimitReached', 'Maximum attempts reached'], ['TimedOut', 'Time ran out'], ['NeedsAttention', 'Something went wrong'],
] as const
export function readRepeatCondition(node: WorkflowNodeDefinition): RepeatConditionSetup | undefined {
  try {
    const value = JSON.parse(node.configuration[repeatConditionKey] || 'null')
    if (!(value?.version === 1 && ['Requirements','Approval','IndexField','Date'].includes(value.kind)) && !([2,3].includes(value?.version) && value.kind === 'IntegrationResult')) return undefined
    if (value.field) {
      if (typeof value.field.documentTypeId !== 'string' || typeof value.field.fieldId !== 'string') return undefined
      if (value.field.documentTypeId === emptyId) value.field.documentTypeId = ''
      if (value.field.fieldId === emptyId) value.field.fieldId = ''
    }
    return value
  } catch { return undefined }
}
export function compileRepeatCondition(setup: RepeatConditionSetup) {
  const rules: { field: string; operator: string; value?: string; valueField?: string }[] = []
  const add = (field: string, operator: string, value?: string, valueField?: string) => rules.push({ field, operator, ...(value !== undefined ? { value } : {}), ...(valueField ? { valueField } : {}) })
  if (setup.kind === 'Requirements') add('requirements.complete', 'Equals', 'true')
  if (setup.kind === 'Approval') { add('repeat.selectedApproval', 'IsNotEmpty'); add('repeat.selectedApproval', 'Equals', setup.value) }
  if (setup.kind === 'IntegrationResult') { add('repeat.selectedIntegration', 'IsNotEmpty'); add('repeat.selectedIntegration', 'Equals', setup.value) }
  if (setup.kind === 'IndexField') {
    if (!['IsEmpty','IsNotEmpty'].includes(setup.operator || '')) add('repeat.selectedField', 'IsNotEmpty')
    add('repeat.selectedField', setup.operator || 'IsNotEmpty', ['IsEmpty','IsNotEmpty'].includes(setup.operator || '') ? undefined : setup.value)
  }
  if (setup.kind === 'Date') { add('repeat.selectedField', 'IsNotEmpty'); add('repeat.selectedField', setup.operator === 'AfterNow' ? 'GreaterThan' : 'LessThanOrEqual', undefined, 'repeat.currentTime') }
  return JSON.stringify({ version: 1, logic: 'And', rules, groups: [] })
}
export function setRepeatCondition(graph: WorkflowGraphDefinition, node: WorkflowNodeDefinition, setup?: RepeatConditionSetup) {
  const configuration = { ...node.configuration }
  if (setup) { configuration[repeatConditionKey] = JSON.stringify(setup, (key, value) => ['fieldId','documentTypeId','integrationNodeId'].includes(key) && value === '' ? emptyId : value); configuration.successCondition = compileRepeatCondition(setup) }
  else { delete configuration[repeatConditionKey]; if (node.configuration[repeatConditionKey]) configuration.successCondition = '' }
  return { ...graph, nodes: graph.nodes.map(n => n.nodeId === node.nodeId ? { ...node, configuration } : n),
    requirements: graph.requirements ? { ...graph.requirements, bindings: graph.requirements.bindings.filter(b => setup?.kind === 'Requirements' || b.nodeId !== node.nodeId || b.purpose !== 'Check') } : undefined }
}
export function selectRepeatList(graph: WorkflowGraphDefinition, nodeId: string, listId: string, selected: boolean): WorkflowGraphDefinition {
  if (!graph.requirements) return graph
  const list = graph.requirements.lists.find(l => l.listId === listId)
  const bindings = graph.requirements.bindings.filter(b => !(b.nodeId === nodeId && b.listId === listId && b.purpose === 'Check'))
  if (selected && list) bindings.push({ nodeId, listId, purpose: 'Check', requirementIds: list.items.filter(i => i.required).map(i => i.requirementId) })
  return { ...graph, requirements: { ...graph.requirements, bindings } }
}
export function setRepeatRoute(graph: WorkflowGraphDefinition, nodeId: string, route: string, target: string): WorkflowGraphDefinition {
  const old = graph.edges.find(e => e.sourceNodeId === nodeId && e.label === route)
  const edges = graph.edges.filter(e => e.sourceNodeId !== nodeId || e.label !== route)
  if (target) edges.push({ edgeId: old?.edgeId || crypto.randomUUID(), sourceNodeId: nodeId, targetNodeId: target, label: route, waypoints: old?.targetNodeId === target ? old.waypoints : undefined })
  return { ...graph, edges, nodes: graph.nodes.map(n => n.nodeId === nodeId && route === 'Repeat' ? { ...n, configuration: { ...n.configuration, repeatTargetNodeId: target } } : n) }
}
