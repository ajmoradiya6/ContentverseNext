// Pure authoring and server-rendered component tests. No browser or UI automation.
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
  const module = new Module(filename)
  module.require = name => imports[name] ?? require(name)
  module._compile(output, filename)
  return module.exports
}
const authoring = compile('../src/components/workflows/requirement-authoring.ts')
const helpers = compile('../src/components/workflows/external-request-setup.ts', { './requirement-authoring': authoring })
const fields = [
  { fieldId: 'email', label: 'Supplier email', fieldType: 'Email', uniquenessScope: 'None' },
  { fieldId: 'notes', label: 'Delivery notes', fieldType: 'Text', uniquenessScope: 'None' },
  { fieldId: 'secret', label: 'Sensitive number', fieldType: 'Text', uniquenessScope: 'None', isSensitive: true },
  { fieldId: 'unique', label: 'Unique number', fieldType: 'Text', uniquenessScope: 'Tenant' },
  { fieldId: 'retired', label: 'Retired field', fieldType: 'Text', uniquenessScope: 'None', isRetired: true },
]
const { ExternalRequestConfiguration } = compile('../src/components/workflows/ExternalRequestConfiguration.tsx', {
  './external-request-setup': helpers, './requirement-authoring': authoring,
  '../../workspace/workspace-context': { useWorkspace: () => ({ selection: { tenantId: 'tenant-a' }, api: {} }) },
  '@tanstack/react-query': { useQuery: ({ queryKey }) => ({ data: queryKey[0] === 'document-types' ? [{ documentTypeId: 'type', name: 'Delivery', lifecycleStatus: 'Active' }] : { fields } }) },
})
const setupNode = setup => ({ nodeId: 'external', nodeKey: 'external', nodeType: 'ExternalRequest', name: 'Ask supplier', configuration: { [helpers.externalSetupKey]: JSON.stringify(setup) } })
const render = (setup = helpers.newExternalRequestSetup(), graph = {}, overrides = {}) => renderToStaticMarkup(React.createElement(ExternalRequestConfiguration, {
  node: setupNode(setup), workflow: { graph: { nodes: [setupNode(setup)], edges: [], ...graph } }, members: [], groups: [], readOnly: false, onChange() {}, ...overrides,
}))

test('card presents the five agreed sections and node-level invitation explanation', () => {
  const html = render()
  for (const title of ['Who receives this request?', 'What do you want to request?', 'Permissions and instructions', 'Reminders and response deadline', 'If something goes wrong', 'recipient verifies access', 'No form verification']) assert.ok(html.includes(title), title)
  assert.ok(!html.includes('participantRoleCode'))
  assert.ok(!html.includes('informationFieldsJson'))
})
test('defaults do not grant permissions, invent a recipient or enable reminders', () => {
  const value = helpers.newExternalRequestSetup()
  assert.ok(Object.values(value.permissions).every(permission => !permission))
  assert.equal(value.recipient.email, '')
  assert.equal(value.maximumReminders, 0)
  assert.equal(value.deadlineHours, 168)
})
test('document-field recipient uses friendly per-document explanation', () => {
  const value = { ...helpers.newExternalRequestSetup(), recipient: { source: 'DocumentField', field: { documentTypeId: 'type', fieldId: 'email' } } }
  assert.match(render(value), /Each request uses the Supplier email value on that document/)
})
test('inline additions reuse a local list and bind each stable item once', () => {
  const node = setupNode(helpers.newExternalRequestSetup())
  const original = { nodes: [node], edges: [] }
  const first = helpers.addExternalRequirement(original, node, 'Document')
  const second = helpers.addExternalRequirement(first.graph, node, 'Answer')
  assert.equal(second.graph.requirements.lists.length, 1)
  assert.equal(second.graph.requirements.lists[0].items.length, 2)
  assert.equal(second.graph.requirements.bindings.length, 1)
  assert.equal(second.graph.requirements.bindings[0].requirementIds.length, 2)
  assert.notEqual(first.item.requirementId, second.item.requirementId)
  assert.equal(original.requirements, undefined)
  const again = helpers.selectExternalRequirement(second.graph, node.nodeId, first.item.requirementId, true)
  assert.equal(again.requirements.bindings.flatMap(b => b.requirementIds).filter(id => id === first.item.requirementId).length, 1)
})
test('deselecting a request preserves the shared requirement and reviewer', () => {
  const node = setupNode(helpers.newExternalRequestSetup())
  const { graph, item } = helpers.addExternalRequirement({ nodes: [node], edges: [] }, node, 'Document')
  const listId = graph.requirements.lists[0].listId
  const withReview = { ...graph, requirements: authoring.setRequirementBinding(graph.requirements, listId, item.requirementId, 'Review', 'review') }
  const next = helpers.selectExternalRequirement(withReview, node.nodeId, item.requirementId, false)
  assert.equal(next.requirements.lists[0].items[0], item)
  assert.equal(next.requirements.bindings.length, 1)
  assert.equal(next.requirements.bindings[0].purpose, 'Review')
})
test('selected information has its field picker inside the card and omits protected update fields', () => {
  const setup = helpers.newExternalRequestSetup()
  setup.permissions.updateSelectedFields = true
  setup.requirementIds = ['item']
  const graph = { requirements: { version: 1, lists: [{ listId: 'list', name: 'Details', items: [{ requirementId: 'item', name: 'Update notes', kind: 'InformationUpdate', completion: 'Submitted', field: { documentTypeId: 'type', fieldId: 'notes' } }] }], bindings: [] } }
  const html = render(setup, graph)
  assert.match(html, /Index field they may update/)
  assert.match(html, /Delivery notes/)
  for (const label of ['Sensitive number', 'Unique number', 'Retired field']) assert.ok(!html.includes(label))
})
test('group choices display names but store stable IDs', () => {
  const setup = { ...helpers.newExternalRequestSetup(), exceptionOwner: { assignmentMode: 'Group', groupId: 'group-id' } }
  const html = render(setup, {}, { groups: [{ groupId: 'group-id', displayName: 'Operations Team', isActive: true }] })
  assert.match(html, /value="group-id" selected="">Operations Team/)
})
test('new contract is validated by the backend and legacy nodes are not rewritten', () => {
  assert.equal(authoring.requirementsAreDraftOnly({ nodes: [setupNode(helpers.newExternalRequestSetup())], edges: [] }), false)
  const legacy = { nodeId: 'old', nodeType: 'ExternalRequest', configuration: { participantRoleCode: 'Supplier' } }
  assert.equal(helpers.readExternalRequestSetup(legacy), undefined)
  assert.equal(authoring.requirementsAreDraftOnly({ nodes: [legacy], edges: [] }), false)
  assert.deepEqual(legacy.configuration, { participantRoleCode: 'Supplier' })
})
test('unsupported or malformed settings are preserved instead of silently defaulted', () => {
  const value = { ...helpers.newExternalRequestSetup(), version: 2 }
  assert.match(render(value), /unsupported or invalid/)
  assert.equal(helpers.readExternalRequestSetup(setupNode({ ...helpers.newExternalRequestSetup(), permissions: {} })), undefined)
})
test('read-only card disables configuration as one fieldset', () => assert.match(render(undefined, {}, { readOnly: true }), /<fieldset[^>]*disabled=""/))

const { ExternalRequestCard } = compile('../src/pages/ExternalWorkflowRequestPage.tsx', {
  '../components/Brand': { Brand: () => null }, '../workspace/workspace-context': {},
})
const publicView = { requestKind: 'Information', state: 'Viewed', allowedAction: 'SubmitInformation', expiresAt: '2026-09-10T12:00:00Z',
  instructions: 'Upload the receipt and confirm the details.', requestedItems: [
    { requirementId: 'receipt', kind: 'Document', name: 'Delivery receipt', required: true, supplied: false },
    { requirementId: 'confirm', kind: 'Confirmation', name: 'Details are correct', required: true },
  ], informationFields: [{ key: 'confirm', label: 'Details are correct', fieldType: 'Confirmation', required: true, maximumLength: 4000 }] }
const renderPublic = (value = publicView, props = {}) => renderToStaticMarkup(React.createElement(ExternalRequestCard, {
  value, pending: false, failed: false, evidenceFile: null, informationValues: {}, onInformationValue() {}, onEvidenceFile() {}, onComplete() {}, onUpload() {}, ...props,
}))
test('public combined request exposes only selected item controls and explicit submit', () => {
  const html = renderPublic()
  assert.match(html, /Upload the receipt and confirm the details/)
  assert.match(html, /requested-file-receipt/)
  assert.match(html, /type="checkbox"/)
  assert.match(html, /disabled="">Submit response/)
  assert.ok(!html.includes('Delete') && !html.includes('Download') && !html.includes('recipient'))
})
test('all required items enable submit but never silently submit a partial upload', () => {
  const value = { ...publicView, state: 'PartiallyCompleted', requestedItems: publicView.requestedItems.map(item => ({ ...item, supplied: true })) }
  const html = renderPublic(value, { informationValues: { confirm: 'true' } })
  assert.match(html, /File received/)
  assert.match(html, /<button class="button button--primary button--full">Submit response/)
  assert.match(html, /then submit your response/)
})
test('closed requests never expose upload or field controls even if stale data is supplied', () => {
  for (const state of ['Completed', 'Revoked', 'Expired', 'NoResponse', 'DeliveryFailed']) {
    const html = renderPublic({ ...publicView, state })
    assert.ok(!html.includes('<input') && !html.includes('<button'))
  }
})
test('public instructions and errors are escaped and a pending request disables actions', () => {
  const html = renderPublic({ ...publicView, instructions: '<script>bad()</script>' }, { pending: true, failed: true, errorMessage: 'Upload Delivery receipt before completing.' })
  assert.ok(!html.includes('<script>'))
  assert.match(html, /role="alert">Upload Delivery receipt/)
  assert.match(html, /type="file" disabled=""/)
})

test('verification screen hides task fields even if stale task data is supplied', () => {
  const html=renderPublic({ ...publicView, verificationRequired: true }, { onVerify() {} })
  assert.match(html, /Verify and open request/)
  assert.match(html, /task will open immediately/)
  assert.match(html, /does not submit the task or extend its deadline/)
  assert.ok(!html.includes('Delivery receipt') && !html.includes('<input') && !html.includes('Submit response'))
})
test('verification pending disables confirmation and completion stays separate', () => {
  const html=renderPublic({ ...publicView, verificationRequired: true }, { pending: true, onVerify() {} })
  assert.match(html, /disabled="">Verifying/)
  assert.ok(!html.includes('Submit response'))
})
