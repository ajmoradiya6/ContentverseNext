import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'
const compiled = ts.transpileModule(readFileSync(new URL('../src/lib/api-client.ts', import.meta.url), 'utf8'), {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
}).outputText
const module = new Module('api-client'); module._compile(compiled, 'api-client')
const { ApiClient, ApiError } = module.exports
const client = new ApiClient({ apiBaseUrl: '/backend' }, () => ({ tenantId: 'tenant' }), () => 'token')
test('pending thumbnail stays a placeholder and preserves authorization, cancellation and low priority', async () => {
  const signal = new AbortController().signal
  const original = globalThis.fetch
  globalThis.fetch = async (url, options) => {
    assert.equal(options.priority, 'low'); assert.equal(options.signal, signal)
    assert.equal(options.headers.get('Authorization'), 'Bearer token')
    assert.equal(options.headers.get('X-Contentverse-Tenant-Id'), 'tenant')
    return new Response(null, { status: 202 })
  }
  try { assert.equal(await client.downloadThumbnail('/thumbnail', signal), null) }
  finally { globalThis.fetch = original }
})
test('ready thumbnail returns bytes and authorization failures remain errors', async () => {
  const original = globalThis.fetch
  try {
    globalThis.fetch = async () => new Response('preview', { headers: { 'Content-Type': 'image/webp' } })
    assert.equal(await (await client.downloadThumbnail('/thumbnail')).text(), 'preview')
    assert.equal(await (await client.download('/original')).text(), 'preview')
    globalThis.fetch = async () => new Response(null, { status: 403 })
    await assert.rejects(client.downloadThumbnail('/thumbnail'), error => error instanceof ApiError && error.status === 403)
  } finally { globalThis.fetch = original }
})
