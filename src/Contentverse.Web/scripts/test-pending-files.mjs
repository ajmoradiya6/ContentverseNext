import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'
const source = readFileSync(new URL('../src/lib/pending-files.ts', import.meta.url), 'utf8')
const module = new Module('pending-files')
module._compile(ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText, 'pending-files')
const { createPendingFile, pendingFileForm, appendPendingFile } = module.exports

test('same-name pending files have independent, stable identities and no saved version', () => {
  const file = new File(['original'], 'photo.jpg', { type: 'image/jpeg' })
  const first = createPendingFile(file, 'doc', 'version'), second = createPendingFile(file, 'doc', 'version')
  assert.notEqual(first.item.contentItemId, second.item.contentItemId)
  assert.equal(first.file, file)
  assert.equal(first.item.status, 'Pending')
  assert.equal(first.item.versionNumber, 0)
})
test('native preview options send metadata without the file bytes', () => {
  const pending = createPendingFile(new File(['bytes'], 'photo.jpg'), 'doc', 'v')
  const form = pendingFileForm(pending, true)
  assert.equal(form.has('file'), false)
  assert.equal(form.get('name'), 'photo.jpg')
  assert.equal(form.get('size'), '5')
})
test('save keeps addition order and includes original only for converted PDF', async () => {
  const image = createPendingFile(new File(['image'], 'photo.jpg'), 'doc', 'v')
  const pdf = createPendingFile(new File(['pdf'], 'report.pdf'), 'doc', 'v')
  const office = createPendingFile(new File(['word'], 'letter.docx'), 'doc', 'v')
  const form = new FormData()
  appendPendingFile(form, image, 0, { blob: new Blob(['edited image pdf'], {type:'application/pdf'}), fileName:'photo.pdf' })
  appendPendingFile(form, pdf, 1)
  appendPendingFile(form, office, 2, { blob:new Blob(['edited word']), fileName:'letter.docx' })
  assert.deepEqual(form.getAll('files').map(f => f.name), ['photo.pdf', 'report.pdf', 'letter.docx'])
  assert.deepEqual(form.getAll('pendingContentItemId'), [image.item.contentItemId, pdf.item.contentItemId, office.item.contentItemId])
  assert.equal(await form.get('originalSource_0').text(), 'image')
  assert.equal(form.has('originalSource_1'), false)
  assert.equal(form.has('originalSource_2'), false)
  assert.equal(await form.getAll('files')[2].text(), 'edited word')
})
