import type { WorkflowBlockInstance, WorkflowGraphDefinition, WorkflowNodeDefinition } from '../../types'

// Authoring V1 only: the saved executable graph always contains ordinary task/approval nodes.
export const internalWorkType = 'internal-work'
export type InternalWorkMode = 'Task' | 'Approval' | 'Both'
const assignmentKeys = ['assignmentMode', 'participantUserIds', 'participantGroupId', 'assigneeRole', 'assignee']
export function internalWorkStages(graph: WorkflowGraphDefinition, block: WorkflowBlockInstance) {
  const nodes = graph.nodes.filter(node => block.nodeIds.includes(node.nodeId))
  return { task: nodes.find(node => node.nodeType === 'HumanTask'), approval: nodes.find(node => node.nodeType === 'Approval') }
}
export function internalWorkMode(graph: WorkflowGraphDefinition, block: WorkflowBlockInstance): InternalWorkMode {
  const { task, approval } = internalWorkStages(graph, block)
  return task && approval ? 'Both' : approval ? 'Approval' : 'Task'
}
export function updateInternalBlock(graph: WorkflowGraphDefinition, block: WorkflowBlockInstance): WorkflowGraphDefinition {
  return { ...graph, authoring: { ...(graph.authoring || { version: 1, guidedAnswers: [], generatedFingerprints: {}, blocks: [] }), blocks: [...(graph.authoring?.blocks || []).filter(b => b.blockInstanceId !== block.blockInstanceId), block] } }
}
function stage(kind: 'HumanTask' | 'Approval', position: { x: number; y: number }): WorkflowNodeDefinition {
  const nodeId = crypto.randomUUID()
  return { nodeId, nodeKey: `${kind === 'HumanTask' ? 'internal-task' : 'internal-approval'}-${nodeId.slice(0, 8)}`, nodeType: kind,
    name: kind === 'HumanTask' ? 'Complete internal work' : 'Approve internal work', positionX: position.x, positionY: position.y,
    configuration: { assignmentMode: 'Initiator', completionRule: 'AnyOne', ...(kind === 'Approval' ? { rejectionRule: 'AnyRejects' } : {}) } }
}
export function addInternalWork(graph: WorkflowGraphDefinition, position: { x: number; y: number }) {
  const task = stage('HumanTask', position)
  const block: WorkflowBlockInstance = { blockInstanceId: crypto.randomUUID(), blockType: internalWorkType, blockVersion: 1, name: 'Internal work',
    nodeIds: [task.nodeId], entryNodeId: task.nodeId, exitNodeIds: [task.nodeId], configuration: { mode: 'Task', summary: 'Complete assigned work' } }
  return { graph: updateInternalBlock({ ...graph, nodes: [...graph.nodes, task] }, block), block }
}
export function copyInternalAssignment(target: WorkflowNodeDefinition, source: WorkflowNodeDefinition): WorkflowNodeDefinition {
  const configuration = { ...target.configuration }
  for (const key of assignmentKeys) { delete configuration[key]; if (source.configuration[key]) configuration[key] = source.configuration[key] }
  return { ...target, configuration }
}
export function internalModeProblem(graph: WorkflowGraphDefinition, block: WorkflowBlockInstance, mode: InternalWorkMode): string | undefined {
  if (block.blockVersion !== 1) return 'This Internal work card uses an unsupported version. Its saved settings have been preserved.'
  const { task, approval } = internalWorkStages(graph, block)
  const removed = [mode === 'Approval' ? task : undefined, mode === 'Task' ? approval : undefined].filter((node): node is WorkflowNodeDefinition => !!node)
  for (const node of removed) {
    if (graph.requirements?.bindings.some(b => b.nodeId === node.nodeId)
      || graph.requirements?.lists.some(l => l.beforeNodeId === node.nodeId || l.items.some(i => i.sourceNodeId === node.nodeId)))
      return `Reassign the requirements connected to “${node.name}” before removing that part of Internal work.`
    if (graph.nodes.some(n => n.nodeId !== node.nodeId && Object.values(n.configuration).includes(node.nodeId)))
      return `Update the step that refers to “${node.name}” before removing it.`
  }
  if (mode === 'Task' && approval && graph.edges.some(e => e.sourceNodeId === approval.nodeId && !block.nodeIds.includes(e.targetNodeId)))
    return 'Remove the approval outcome connections before switching to Task only. They will not be silently changed into task completion.'
}
export function changeInternalMode(graph: WorkflowGraphDefinition, block: WorkflowBlockInstance, mode: InternalWorkMode): WorkflowGraphDefinition {
  const problem = internalModeProblem(graph, block, mode)
  if (problem) throw new Error(problem)
  if (internalWorkMode(graph, block) === mode) return graph
  const existing = internalWorkStages(graph, block)
  const anchor = graph.nodes.find(n => n.nodeId === block.entryNodeId)!
  const task = mode !== 'Approval' ? existing.task || stage('HumanTask', { x: anchor.positionX - (existing.approval ? 260 : 0), y: anchor.positionY }) : undefined
  const approval = mode !== 'Task' ? existing.approval || stage('Approval', { x: anchor.positionX + (task ? 260 : 0), y: anchor.positionY }) : undefined
  const nodes = [task, approval].filter((n): n is WorkflowNodeDefinition => !!n)
  const entry = nodes[0], exit = nodes[nodes.length - 1]
  const edges = graph.edges.filter(e => !(block.nodeIds.includes(e.sourceNodeId) && block.nodeIds.includes(e.targetNodeId))).map(e => ({ ...e,
    targetNodeId: e.targetNodeId === block.entryNodeId ? entry.nodeId : e.targetNodeId,
    sourceNodeId: block.exitNodeIds.includes(e.sourceNodeId) ? exit.nodeId : e.sourceNodeId,
    label: !existing.approval && approval && block.exitNodeIds.includes(e.sourceNodeId) && (!e.label || e.label === 'Completed') ? 'Approved' : e.label,
  }))
  if (task && approval) edges.push({ edgeId: crypto.randomUUID(), sourceNodeId: task.nodeId, targetNodeId: approval.nodeId, label: 'Completed', condition: undefined })
  return updateInternalBlock({ ...graph, nodes: [...graph.nodes.filter(n => !block.nodeIds.includes(n.nodeId)), ...nodes], edges }, {
    ...block, nodeIds: nodes.map(n => n.nodeId), entryNodeId: entry.nodeId, exitNodeIds: [exit.nodeId],
    configuration: { ...block.configuration, mode, summary: mode === 'Both' ? 'Complete work, then approve or reject' : mode === 'Approval' ? 'Approve or reject' : 'Complete assigned work' },
  })
}
