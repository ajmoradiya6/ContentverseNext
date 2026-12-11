import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'

const source = ts.transpileModule(readFileSync(new URL('../src/components/PreviewMetadataEditor.tsx', import.meta.url), 'utf8'), {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, jsx: ts.JsxEmit.ReactJSX },
}).outputText
const tick = () => new Promise(resolve => setImmediate(resolve))
const manifest = { document: { documentId: 'document', rowVersion: 7 }, version: { versionId: 'version' } }

// Exercise the component's async handlers with deterministic hook state and an API double.
function setup({ allowed = true, holder = false, failRelease = false, acquire } = {}) {
  let cursor = 0
  const state = [], effects = [], calls = [], saved = []
  const timers = new Map()
  globalThis.window = { setInterval: (fn, ms) => { timers.set(ms, fn); return ms }, clearInterval: ms => timers.delete(ms), addEventListener() {}, removeEventListener() {} }
  const api = {
    get: async path => path.endsWith('edit-eligibility') ? { allowed } : holder ? { activeEditor: { sessionId: 'other', holderDisplayName: 'Other user' } } : {},
    postJson: async (path, body) => { calls.push(['acquire', body]); return acquire ? acquire() : { outcome: 'Acquired', lease: { leaseId: 'our-lease' } } },
    putJson: async () => {},
    request: async (path, options) => {
      calls.push([options.method, path, options])
      if (options.method === 'DELETE' && failRelease) throw new Error('Release failed')
      return options.method === 'PUT' ? { ...manifest, document: { ...manifest.document, rowVersion: 8 } } : undefined
    },
  }
  const hooks = {
    useRef: initial => { const i = cursor++; return state[i] ??= { current: initial } },
    useState: initial => { const i = cursor++; if (!(i in state)) state[i] = initial; return [state[i], value => { state[i] = typeof value === 'function' ? value(state[i]) : value }] },
    useEffect: (fn, deps) => { const i = cursor++; if (!state[i] || deps.some((dep, n) => dep !== state[i].deps[n])) { state[i]?.cleanup?.(); state[i] = { deps }; effects.push(() => { state[i].cleanup = fn() }) } },
  }
  const module = new Module('preview-metadata-test')
  module.require = name => name === 'react' ? hooks : name === 'react/jsx-runtime' ? { jsx: (type, props) => ({ type, props }), jsxs: (type, props) => ({ type, props }) } : name.includes('workspace-context') ? { useWorkspace: () => ({ api }) } : { DocumentDetailsContent: 'details' }
  module._compile(source, 'preview-metadata-test')
  const render = () => {
    cursor = 0
    const tree = module.exports.PreviewMetadataEditor({ manifest, onSaved: value => saved.push(value) })
    effects.splice(0).forEach(fn => fn())
    return { tree, editor: tree.props.children[0].props }
  }
  render()
  return { render, calls, saved, timers, unmount: () => state.forEach(value => value?.cleanup?.()) }
}

test('no permission: Update is hidden and acquisition is refused', async () => {
  const h = setup({ allowed: false }); await tick()
  assert.equal(h.render().editor.canEdit, false)
  assert.equal(await h.render().editor.onBegin(), false)
  assert.equal(h.calls.length, 0); h.unmount()
})
test('another session keeps Update disabled', async () => {
  const h = setup({ holder: true }); await tick()
  assert.equal(h.render().editor.disabled, true)
  assert.equal(await h.render().editor.onBegin(), false)
  assert.equal(h.calls.length, 0); h.unmount()
})
test('Cancel releases only the preview lease and then clears its draft', async () => {
  const h = setup(); await tick()
  assert.equal(await h.render().editor.onBegin(), true)
  h.render().editor.onDraft({ values: {}, submittedValues: {}, changed: true })
  await h.render().editor.onCancel()
  assert.equal(h.render().editor.draft, undefined)
  const release = h.calls.find(call => call[0] === 'DELETE')
  assert.match(release[1], /our-lease$/)
  assert.equal(JSON.parse(release[2].body).sessionId, h.calls[0][1].sessionId)
  h.unmount()
})
test('release failure preserves the draft for retry', async () => {
  const h = setup({ failRelease: true }); await tick(); await h.render().editor.onBegin()
  h.render().editor.onDraft({ values: { Report: 'draft' }, submittedValues: {}, changed: true })
  await assert.rejects(h.render().editor.onCancel(), /Release failed/)
  assert.equal(h.render().editor.draft.values.Report, 'draft'); h.unmount()
})
test('Save sends the lease and optimistic row version, then releases', async () => {
  const h = setup(); await tick(); await h.render().editor.onBegin()
  h.render().editor.onDraft({ values: {}, submittedValues: { Report: 'new' }, changed: true })
  h.render().tree.props.onSubmit({ preventDefault() {} }); await tick()
  const put = h.calls.find(call => call[0] === 'PUT')
  assert.equal(put[2].headers['X-Document-Edit-Lease-Id'], 'our-lease')
  assert.deepEqual(JSON.parse(put[2].body), { expectedDocumentRowVersion: 7, values: { Report: 'new' } })
  assert.deepEqual(h.calls.map(call => call[0]), ['acquire', 'PUT', 'DELETE'])
  assert.equal(h.saved[0].document.rowVersion, 8)
  assert.equal(h.render().editor.draft, undefined); h.unmount()
})
test('closing while acquisition is in flight releases the eventual lease', async () => {
  let finish
  const h = setup({ acquire: () => new Promise(resolve => { finish = resolve }) }); await tick()
  const pending = h.render().editor.onBegin(); h.unmount()
  finish({ outcome: 'Acquired', lease: { leaseId: 'our-lease' } })
  assert.equal(await pending, false)
  assert.deepEqual(h.calls.map(call => call[0]), ['acquire', 'DELETE'])
})
