// Pure graph/compiler and server-rendered component checks; no browser testing.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire, Module } from 'node:module'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import ts from 'typescript'
import React from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
const require = createRequire(import.meta.url)
function compile(relative, imports = {}) {
  const filename = fileURLToPath(new URL(relative, import.meta.url))
  const output = ts.transpileModule(readFileSync(filename, 'utf8'), { compilerOptions: { jsx: ts.JsxEmit.ReactJSX, module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
  const module = new Module(filename); module.require = name => imports[name] ?? require(name); module._compile(output, filename); return module.exports
}
const h = compile('../src/components/workflows/internal-work-setup.ts')
const requirements = compile('../src/components/workflows/requirement-authoring.ts')
const { InternalWorkConfiguration } = compile('../src/components/workflows/InternalWorkConfiguration.tsx', { './internal-work-setup': h, './requirement-authoring': requirements })
const create = () => h.addInternalWork({ nodes: [], edges: [] }, { x: 100, y: 120 })
test('administrator and owner titles do not substitute for room scope in the people picker', () => {
  const { graph, block }=create()
  graph.nodes[0].configuration.assignmentMode='Users'
  const member=(id,name,extras={})=>({userId:id,displayName:name,status:'Active',roomAccessScope:'SelectedRooms',rooms:[],...extras})
  const html=renderToStaticMarkup(React.createElement(InternalWorkConfiguration,{block,workflow:{graph,roomScope:'SelectedRooms',roomIds:['room']},
    members:[member('admin','Admin without room',{isTenantAdministrator:true}),member('owner','Owner without room',{isTenantOwner:true}),member('allowed','Person with room',{rooms:[{roomId:'room'}]})],
    groups:[],readOnly:false,onChange(){},onExpand(){},renderAdvanced:()=>null}))
  assert.ok(!html.includes('Admin without room'));assert.ok(!html.includes('Owner without room'));assert.ok(html.includes('Person with room'))
})
test('Designer no longer offers administrative or role-based assignment choices', () => {
  const source=readFileSync(new URL('../src/pages/WorkflowsPage.tsx',import.meta.url),'utf8')
  for(const choice of ['<option value="Role">','<option value="TenantAdministrator">','>Tenant administrators</option>','<span>Reassign to role</span>','role:TenantAdministrator, or email']) assert.ok(!source.includes(choice),choice)
})
test('one card starts as a normal task without mandatory requirements or new node types', () => {
  const { graph, block } = create()
  assert.deepEqual(graph.nodes.map(n => n.nodeType), ['HumanTask'])
  assert.equal(graph.requirements, undefined); assert.equal(block.blockVersion, 1)
})
test('Both compiles to an ordinary task then approval and retains existing task settings', () => {
  const { graph, block } = create()
  graph.nodes[0].configuration.taskInstructions = 'Keep these instructions'
  const next = h.changeInternalMode(graph, block, 'Both')
  assert.deepEqual(next.nodes.map(n => n.nodeType), ['HumanTask', 'Approval'])
  assert.equal(next.nodes[0].nodeId, graph.nodes[0].nodeId)
  assert.equal(next.nodes[0].configuration.taskInstructions, 'Keep these instructions')
  assert.equal(next.edges[0].sourceNodeId, next.nodes[0].nodeId); assert.equal(next.edges[0].targetNodeId, next.nodes[1].nodeId)
  assert.equal(graph.nodes.length, 1)
})
test('incoming and outgoing routes move to block boundaries without duplicate execution', () => {
  const { graph, block } = create()
  graph.edges.push({ edgeId: 'in', sourceNodeId: 'start', targetNodeId: block.entryNodeId }, { edgeId: 'out', sourceNodeId: block.entryNodeId, targetNodeId: 'end' })
  const next = h.changeInternalMode(graph, block, 'Both')
  assert.equal(next.edges.find(e => e.edgeId === 'in').targetNodeId, block.entryNodeId)
  assert.equal(next.edges.find(e => e.edgeId === 'out').sourceNodeId, next.nodes[1].nodeId)
  assert.equal(next.edges.find(e => e.edgeId === 'out').label, 'Approved')
})
test('adding a task before an existing approval keeps distinct editable positions', () => {
  const { graph, block } = create()
  const approval = h.changeInternalMode(graph, block, 'Approval')
  const both = h.changeInternalMode(approval, approval.authoring.blocks[0], 'Both')
  assert.notEqual(both.nodes[0].positionX, both.nodes[1].positionX)
  assert.equal(h.internalWorkStages(both, both.authoring.blocks[0]).approval.nodeId, approval.nodes[0].nodeId)
})
test('changing mode cannot silently delete selected requirements or approval outcomes', () => {
  const { graph, block } = create()
  graph.requirements = { lists: [], bindings: [{ nodeId: block.entryNodeId }] }
  assert.throws(() => h.changeInternalMode(graph, block, 'Approval'), /Reassign the requirements/)
  delete graph.requirements
  const both = h.changeInternalMode(graph, block, 'Both'), merged = both.authoring.blocks[0]
  both.edges.push({ edgeId: 'rejected', sourceNodeId: merged.exitNodeIds[0], targetNodeId: 'end', label: 'Rejected' })
  assert.throws(() => h.changeInternalMode(both, merged, 'Task'), /Remove the approval outcome connections/)
})
test('copying assignees never copies task completion/signature/deadline into approval', () => {
  const { graph, block } = create(), both = h.changeInternalMode(graph, block, 'Both')
  const { task, approval } = h.internalWorkStages(both, both.authoring.blocks[0])
  task.configuration = { assignmentMode: 'Users', participantUserIds: 'stable-user', completionRule: 'Everyone', allowedActions: 'Completed', dueDuration: 'P1D' }
  approval.configuration = { assignmentMode: 'Group', participantGroupId: 'old-group', completionRule: 'Minimum', minimumCompletions: '2', allowedActions: 'Approved,Rejected', dueDuration: 'P7D' }
  const next = h.copyInternalAssignment(approval, task)
  assert.equal(next.configuration.participantUserIds, 'stable-user')
  assert.equal(next.configuration.participantGroupId, undefined)
  for (const key of ['completionRule','minimumCompletions','allowedActions','dueDuration']) assert.equal(next.configuration[key], approval.configuration[key])
})
test('Both card offers plain-language sequential settings with advanced controls collapsed', () => {
  const { graph, block } = create(), both = h.changeInternalMode(graph, block, 'Both')
  const html = renderToStaticMarkup(React.createElement(InternalWorkConfiguration, { block: both.authoring.blocks[0], workflow: { graph: both, roomIds: [], roomScope: 'AllRooms' }, members: [], groups: [], readOnly: false, onChange() {}, onExpand() {}, renderAdvanced: () => React.createElement('p', null, 'Advanced policies') }))
  for (const text of ['What should happen here?', 'Task settings', 'Approval settings', 'Who should perform this action?', 'Requirements for this action (optional)', 'If approved', 'If rejected', 'requires its own decision']) assert.ok(html.includes(text), text)
  assert.ok(!html.includes('Node key')); assert.ok(!html.includes('participantGroupId'))
  assert.match(html, /<details><summary>Advanced settings for this action/)
})
test('read-only card is disabled and unknown contract versions preserve saved settings', () => {
  const { graph, block } = create()
  const render = b => renderToStaticMarkup(React.createElement(InternalWorkConfiguration, { block: b, workflow: { graph, roomIds: [] }, members: [], groups: [], readOnly: true, onChange() {}, onExpand() {}, renderAdvanced: () => null }))
  assert.match(render(block), /<fieldset[^>]*disabled/)
  assert.match(render({ ...block, blockVersion: 99 }), /unsupported version/)
})
