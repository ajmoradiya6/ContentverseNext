import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'
const module = new Module('cancel-metadata-update')
module._compile(ts.transpileModule(readFileSync(new URL('../src/lib/cancel-metadata-update.ts', import.meta.url), 'utf8'), {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
}).outputText, 'cancel-metadata-update')
const { cancelMetadataUpdate } = module.exports
const idle = { activeFileEditors: 0, dirtyFiles: 0, fileDrafts: 0, pendingFiles: 0, viewerEdited: false }

test('metadata-only cancel releases the lease before discarding its draft', async () => {
  const actions = []
  await cancelMetadataUpdate(idle, {
    releaseLease: async () => actions.push('release'),
    discardMetadata: changes => actions.push(['discard', changes]),
  })
  assert.deepEqual(actions, ['release', ['discard', false]])
})
for (const [field, value, hasChanges] of [
  ['activeFileEditors', 1, false], ['dirtyFiles', 1, true], ['fileDrafts', 1, true],
  ['pendingFiles', 1, true], ['viewerEdited', true, true],
]) test(`cancel retains lease when ${field} remains`, async () => {
  let discarded = false
  await cancelMetadataUpdate({ ...idle, [field]: value }, {
    releaseLease: async () => assert.fail('Other editing work must retain its lease'),
    discardMetadata: changes => { discarded = true; assert.equal(changes, hasChanges) },
  })
  assert.equal(discarded, true)
})
test('failed lease release keeps the draft available for retry', async () => {
  await assert.rejects(cancelMetadataUpdate(idle, {
    releaseLease: async () => { throw new Error('Network unavailable') },
    discardMetadata: () => assert.fail('Do not discard before release succeeds'),
  }), /Network unavailable/)
})
