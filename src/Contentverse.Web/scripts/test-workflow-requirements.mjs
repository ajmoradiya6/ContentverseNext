// Component rendering and pure authoring operations only; no browser or DOM automation.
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
  const source = readFileSync(filename, 'utf8')
  const output = ts.transpileModule(source, { compilerOptions: { jsx: ts.JsxEmit.ReactJSX, module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText
  const loaded = new Module(filename)
  loaded.require = name => imports[name] ?? require(name)
  loaded._compile(output, filename)
  return loaded.exports
}
const helpers = compile('../src/components/workflows/requirement-authoring.ts')
const { WorkflowRequirementsEditor } = compile('../src/components/workflows/WorkflowRequirementsEditor.tsx', { './requirement-authoring': helpers })
const types = [
  { kind: 'Document', label: 'Provide a document', description: 'Name a document to provide.', completionRules: ['Accepted', 'Submitted'] },
  { kind: 'InformationUpdate', label: 'Update document information', description: 'Choose a field.', completionRules: ['Accepted', 'Submitted'] },
  { kind: 'Approval', label: 'Obtain approval', description: 'Ask an approver.', completionRules: ['Approved'] },
]
const graph = { nodes: [], edges: [] }
const render = (overrides = {}) => renderToStaticMarkup(React.createElement(WorkflowRequirementsEditor, {
  graph, types, documentTypes: [], definitions: [], readOnly: false, onChange() {}, ...overrides,
}))

test('simple workflows have no required checklist and no invented requirements', () => {
  const html = render()
  assert.match(html, /Requirements.*Optional/)
  assert.match(html, /No requirement lists/)
  assert.match(html, /Add requirement list/)
  assert.equal(helpers.requirementsAreDraftOnly(graph), false)
  assert.equal(graph.requirements, undefined)
})

test('new items use stable IDs and safe review defaults', () => {
  const first = helpers.createRequirement(types[0])
  const second = helpers.createRequirement(types[0])
  assert.notEqual(first.requirementId, second.requirementId)
  assert.equal(first.completion, 'Accepted')
  assert.equal(first.required, true)
})

test('changing type clears inapplicable settings but preserves identity and instructions', () => {
  const original = { ...helpers.createRequirement(types[0]), instructions: 'Please confirm', field: { fieldId: 'old', documentTypeId: 'old' }, sourceNodeId: 'old' }
  const next = helpers.changeRequirementKind(original, types[2])
  assert.equal(next.requirementId, original.requirementId)
  assert.equal(next.instructions, original.instructions)
  assert.equal(next.completion, 'Approved')
  assert.equal(next.field, undefined)
  assert.equal(next.sourceNodeId, undefined)
  assert.equal(original.sourceNodeId, 'old')
})

test('reordering preserves references and does not mutate the original list', () => {
  const items = [helpers.createRequirement(types[0]), helpers.createRequirement(types[1])]
  const next = helpers.reorderRequirement(items, 0, 1)
  assert.equal(next[1], items[0])
  assert.equal(next[0], items[1])
  assert.equal(helpers.reorderRequirement(items, 0, -1), items)
})

test('removing the last checklist restores legacy JSON without losing graph metadata', () => {
  const existing = { ...graph, authoring: { version: 1 }, requirements: { version: 1, lists: [{}], bindings: [] } }
  const next = helpers.withRequirements(existing, { version: 1, lists: [], bindings: [] })
  assert.equal(next.authoring, existing.authoring)
  assert.equal(next.nodes, existing.nodes)
  assert.equal(next.requirements, undefined)
  assert.equal(helpers.requirementsAreDraftOnly(next), false)
  assert.equal(existing.requirements.lists.length, 1)
})

test('save normalization preserves checklists, block metadata and edge routing', () => {
  const original = {
    nodes: [{ nodeId: 'node', nodeKey: ' review ', name: ' Review ', configuration: { message: ' Review this ', empty: ' ' } }],
    edges: [{ edgeId: 'edge', sourceNodeId: 'a', targetNodeId: 'b', label: ' Continue ', waypoints: [{ x: 5, y: 10 }] }],
    requirements: { version: 1, lists: [{ listId: 'local', items: [] }], bindings: [] },
    authoring: { version: 1, blocks: [{ blockInstanceId: 'block' }], generatedFingerprints: { review: 'fingerprint' } },
  }
  const normalized = helpers.normalizeWorkflowGraph(original, code => code.trim())
  assert.equal(normalized.requirements, original.requirements)
  assert.equal(normalized.authoring, original.authoring)
  assert.equal(normalized.edges[0].waypoints, original.edges[0].waypoints)
  assert.equal(normalized.nodes[0].name, 'Review')
  assert.deepEqual(normalized.nodes[0].configuration, { message: 'Review this' })
  assert.equal(original.nodes[0].name, ' Review ')
})

test('editor renders human-friendly choices and scoped runtime limitation', () => {
  const item = { ...helpers.createRequirement(types[0]), name: 'Delivery receipt' }
  const configured = { ...graph, requirements: { version: 1, lists: [{ listId: 'local-list', name: 'Delivery review', items: [item] }], bindings: [] } }
  const html = render({ graph: configured })
  assert.match(html, /What needs to be completed/)
  assert.match(html, /Reviewed and accepted/)
  assert.match(html, /Connect each requirement to a collection step/)
  assert.match(html, /parallel checklist bindings remain draft-only/)
  assert.equal(helpers.requirementsAreDraftOnly(configured), true)
})

test('binding a collector and reviewer enables supported internal configuration without mutating input', () => {
  const item = { ...helpers.createRequirement(types[0]), name: 'Receipt' }
  const definition = { version: 1, lists: [{ listId: 'list', name: 'Checks', items: [item] }], bindings: [] }
  const fulfil = helpers.setRequirementBinding(definition, 'list', item.requirementId, 'Fulfil', 'collect')
  const ready = helpers.setRequirementBinding(fulfil, 'list', item.requirementId, 'Review', 'review')
  assert.equal(definition.bindings.length, 0)
  assert.equal(fulfil.bindings.length, 1)
  assert.equal(helpers.requirementsAreDraftOnly({ nodes: [{ nodeId: 'collect', nodeType: 'HumanTask' }, { nodeId: 'review', nodeType: 'HumanTask' }], edges: [], requirements: ready }), false)
  assert.equal(helpers.setRequirementBinding(ready, 'list', item.requirementId, 'Review', '').bindings.length, 1)
})

test('list checks follow added items and incompatible review bindings are removed', () => {
  const item = helpers.createRequirement(types[0]); const second = helpers.createRequirement(types[0])
  const definition = { version: 1, lists: [{ listId: 'list', name: 'Checks', items: [item] }], bindings: [
    { listId: 'list', nodeId: 'loop', purpose: 'Check', requirementIds: [item.requirementId] },
    { listId: 'list', nodeId: 'review', purpose: 'Review', requirementIds: [item.requirementId] },
  ] }
  const next = helpers.updateRequirementLists(definition, [{ ...definition.lists[0], items: [{ ...item, completion: 'Submitted' }, second] }])
  assert.deepEqual(next.bindings[0].requirementIds, [item.requirementId, second.requirementId])
  assert.equal(next.bindings.length, 1)
  assert.equal(definition.bindings.length, 2)
})

const { QueryClient, QueryClientProvider } = require('@tanstack/react-query')
const progressWorkspace = { api: { get() { return Promise.resolve({ items: [] }) }, postJson() {} }, selection: { tenantId: 'test' } }
const { WorkflowRequirementProgressPanel } = compile('../src/components/workflows/WorkflowRequirementProgressPanel.tsx', {
  '../../workspace/workspace-context': { useWorkspace: () => progressWorkspace }, './requirement-progress.css': {},
})
test('work panel renders per-item review and correction actions only for the authorized task', () => {
  const item = { requirementId: 'r1', listId: 'list', listName: 'Checks', name: 'Explain delivery', kind: 'Answer', completion: 'Accepted', required: true, status: 'AwaitingReview', rowVersion: 2, documentRowVersion: 1, responseText: 'Arrived', canSubmit: false, canReview: true }
  const renderProgress = (task) => renderToStaticMarkup(React.createElement(QueryClientProvider, { client: new QueryClient() }, React.createElement(WorkflowRequirementProgressPanel, { documentId: 'doc', items: [item], task })))
  assert.match(renderProgress({ workItemId: 'task', rowVersion: 1 }), /Accept item/)
  assert.match(renderProgress({ workItemId: 'task', rowVersion: 1 }), /Request correction/)
  assert.doesNotMatch(renderProgress(undefined), /Accept item|Request correction|Submitted answer/)
})

test('field picker shows labels and excludes retired and automatic fields', () => {
  const item = { ...helpers.createRequirement(types[1]), name: 'Correct supplier email', field: { documentTypeId: 'type-a', fieldId: 'field-a' } }
  const html = render({
    graph: { ...graph, requirements: { version: 1, lists: [{ listId: 'list-a', name: 'Supplier details', items: [item] }], bindings: [] } },
    documentTypes: [{ documentTypeId: 'type-a', name: 'Supplier record', lifecycleStatus: 'Active' }],
    definitions: [{ documentTypeId: 'type-a', fields: [
      { fieldId: 'field-a', label: 'Supplier email', fieldKey: 'supplier_email_internal', fieldType: 'Email', isRetired: false },
      { fieldId: 'field-b', label: 'Retired field', fieldType: 'Text', isRetired: true },
      { fieldId: 'field-c', label: 'Automatic number', fieldType: 'AutoSequence', isRetired: false },
    ] }],
  })
  assert.match(html, /Supplier email/)
  assert.doesNotMatch(html, /supplier_email_internal|Retired field|Automatic number/)
})

test('archived and unknown-version configurations are read-only', () => {
  const configured = { ...graph, requirements: { version: 1, lists: [{ listId: 'list', name: 'Review', items: [helpers.createRequirement(types[0])] }], bindings: [] } }
  assert.match(render({ graph: configured, readOnly: true }), /fieldset[^>]*disabled/)
  assert.match(render({ graph: { ...configured, requirements: { ...configured.requirements, version: 99 } } }), /version is not supported/)
})
