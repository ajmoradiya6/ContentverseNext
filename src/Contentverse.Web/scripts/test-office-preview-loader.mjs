import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'
const source = readFileSync(new URL('../src/lib/office-preview-loader.ts', import.meta.url), 'utf8')
const module = new Module('office-preview-loader')
module._compile(ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText, 'office-preview-loader')
const { createOfficePreviewLoader } = module.exports
for (const format of ['Word', 'Excel']) {
  test(`${format}: refreshed saved preview replaces the mounted old preview`, () => {
    const loader = createOfficePreviewLoader(), old = { text: 'before' }, saved = { text: 'after' }, seen = []
    loader.created()
    loader.load(old, content => seen.push(content))
    loader.load(saved, content => seen.push(content))
    assert.deepEqual(seen, [old, saved])
  })
  test(`${format}: callback and edit-mode changes do not reopen content or discard edits`, () => {
    const loader = createOfficePreviewLoader(), content = {}, seen = []
    loader.created()
    loader.load(content, value => seen.push(value))
    loader.load(content, () => assert.fail('must preserve local editor state'))
    loader.created()
    loader.load(content, () => assert.fail('duplicate created callback'))
    assert.equal(seen.length, 1)
  })
}
test('content arriving before editor creation loads the latest preview once ready', () => {
  const loader = createOfficePreviewLoader(), old = {}, latest = {}, seen = []
  loader.load(old, () => assert.fail('editor not ready'))
  loader.load(latest, () => assert.fail('editor not ready'))
  loader.created()
  loader.load(latest, content => seen.push(content))
  assert.deepEqual(seen, [latest])
})
