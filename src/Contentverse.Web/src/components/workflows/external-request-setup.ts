import type { WorkflowGraphDefinition, WorkflowNodeDefinition, WorkflowRequirementDefinition, WorkflowRequirementKind } from '../../types'
import { updateRequirementLists } from './requirement-authoring'
export const externalSetupKey = 'externalRequestSetupJson'
export const unsetExternalId = '00000000-0000-0000-0000-000000000000'
export interface ExternalRequestSetup {
  version: 1
  recipient: { source: 'FixedEmail' | 'DocumentField'; email?: string; field?: { documentTypeId: string; fieldId: string } }
  requirementIds: string[]
  permissions: { updateSelectedFields: boolean; uploadRequestedDocuments: boolean; answerSelectedQuestions: boolean; confirmSelectedInformation: boolean }
  instructions: string
  remindersEnabled: boolean
  reminderIntervalHours: number
  maximumReminders: number
  deadlineHours: number
  exceptionOwner: { assignmentMode: 'Users' | 'Group'; userId?: string; groupId?: string }
}
export const requestChoices: { kind: WorkflowRequirementKind; label: string; permission: keyof ExternalRequestSetup['permissions']; explanation: string }[] = [
  { kind: 'InformationUpdate', label: 'Update document information', permission: 'updateSelectedFields', explanation: 'They may update only the fields selected below. Other document fields are not exposed.' },
  { kind: 'Document', label: 'Provide documents', permission: 'uploadRequestedDocuments', explanation: 'They may upload files for the selected requirements. Existing files cannot be viewed, deleted or replaced through this link.' },
  { kind: 'Answer', label: 'Answer questions', permission: 'answerSelectedQuestions', explanation: 'They may answer only the selected questions.' },
  { kind: 'Confirmation', label: 'Confirm information', permission: 'confirmSelectedInformation', explanation: 'They may confirm only the selected statements. Confirmation is not an approval or signature.' },
]
export function newExternalRequestSetup(): ExternalRequestSetup {
  return { version: 1, recipient: { source: 'FixedEmail', email: '' }, requirementIds: [],
    permissions: { updateSelectedFields: false, uploadRequestedDocuments: false, answerSelectedQuestions: false, confirmSelectedInformation: false },
    instructions: '', remindersEnabled: false, reminderIntervalHours: 48, maximumReminders: 0, deadlineHours: 168, exceptionOwner: { assignmentMode: 'Users' } }
}
export function readExternalRequestSetup(node: WorkflowNodeDefinition): ExternalRequestSetup | undefined {
  try {
    const value = JSON.parse(node.configuration[externalSetupKey] || 'null')
    return value?.version === 1 && ['FixedEmail', 'DocumentField'].includes(value.recipient?.source)
      && requestChoices.every(choice => typeof value.permissions?.[choice.permission] === 'boolean')
      && Array.isArray(value.requirementIds) && value.requirementIds.every((id: unknown) => typeof id === 'string')
      && (value.instructions == null || typeof value.instructions === 'string') && typeof value.remindersEnabled === 'boolean'
      && ['reminderIntervalHours', 'maximumReminders', 'deadlineHours'].every(key => Number.isInteger(value[key]))
      && ['Users', 'Group'].includes(value.exceptionOwner?.assignmentMode) ? { ...value, instructions: value.instructions ?? '' } : undefined
  } catch { return undefined }
}
export function addExternalRequirement(graph: WorkflowGraphDefinition, node: WorkflowNodeDefinition, kind: WorkflowRequirementKind): { graph: WorkflowGraphDefinition; item: WorkflowRequirementDefinition } {
  const item: WorkflowRequirementDefinition = { requirementId: crypto.randomUUID(), name: '', kind, required: true, completion: 'Accepted' }
  const requirements = graph.requirements || { version: 1, lists: [], bindings: [] }
  const list = requirements.lists.find(value => requirements.bindings.some(binding => binding.nodeId === node.nodeId && binding.purpose === 'Fulfil' && binding.listId === value.listId))
  const lists = list ? requirements.lists.map(value => value.listId === list.listId ? { ...value, items: [...value.items, item] } : value)
    : [...requirements.lists, { listId: crypto.randomUUID(), name: node.name, items: [item] }]
  return { item, graph: selectExternalRequirement({ ...graph, requirements: updateRequirementLists(requirements, lists) }, node.nodeId, item.requirementId, true) }
}
export function selectExternalRequirement(graph: WorkflowGraphDefinition, nodeId: string, itemId: string, selected: boolean): WorkflowGraphDefinition {
  if (!graph.requirements) return graph
  const list = graph.requirements.lists.find(list => list.items.some(item => item.requirementId === itemId))
  if (!list) return graph
  const bindings = graph.requirements.bindings.map(binding => binding.nodeId === nodeId && binding.purpose === 'Fulfil' ? { ...binding, requirementIds: binding.requirementIds.filter(id => id !== itemId) } : binding).filter(binding => binding.requirementIds.length)
  if (selected) {
    const target = bindings.find(binding => binding.listId === list.listId && binding.nodeId === nodeId && binding.purpose === 'Fulfil')
    if (target) target.requirementIds = [...target.requirementIds, itemId]
    else bindings.push({ listId: list.listId, nodeId, purpose: 'Fulfil', requirementIds: [itemId] })
  }
  return { ...graph, requirements: { ...graph.requirements, bindings } }
}
