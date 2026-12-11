// Server-rendered component checks only. No browser or UI automation.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire, Module } from 'node:module'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import ts from 'typescript'
import React from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
const require = createRequire(import.meta.url)
function render(result) {
  const filename = fileURLToPath(new URL('../src/vendor/VendorCredentialEncryptionPage.tsx', import.meta.url))
  const output = ts.transpileModule(readFileSync(filename, 'utf8'), { compilerOptions: { jsx: ts.JsxEmit.ReactJSX, module: ts.ModuleKind.CommonJS } }).outputText
  const mocks = {
    '@tanstack/react-query': { useQuery: () => ({ refetch() {}, ...result }) },
    '../workspace/workspace-context': { useWorkspace: () => ({ api: {} }) },
    './VendorShell': { VendorShell: ({ children }) => React.createElement('main', {}, children) },
  }
  const module = new Module(filename); module.require = name => mocks[name] ?? require(name); module._compile(output, filename)
  return renderToStaticMarkup(React.createElement(module.exports.VendorCredentialEncryptionPage))
}
test('unconfigured state explains deployment setup without requesting a secret', () => {
  const html = render({ data: { configured: false, activeKeyId: null, storage: 'Encrypted database' } })
  assert.match(html, /Deployment configuration required/)
  assert.match(html, /outside the database and source code/)
  assert.doesNotMatch(html, /<input|<textarea/)
})
test('configured status reports API only, never fleet-wide verification', () => {
  const html = render({ data: { configured: true, activeKeyId: 'test-key', verifiedService: 'API only' } })
  assert.match(html, /API encryption configured/); assert.match(html, /test-key/); assert.match(html, /API only/)
  assert.match(html, /Guided reauthorization is pending/)
})
test('authorization errors are visible and do not render configured controls', () => {
  const html = render({ error: new Error('Vendor administrator access required') })
  assert.match(html, /role="alert"/); assert.match(html, /Vendor administrator access required/)
  assert.doesNotMatch(html, /API encryption configured/)
})
