import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { Module } from 'node:module'
import test from 'node:test'
import ts from 'typescript'
const source=readFileSync(new URL('../src/lib/rename-document.ts',import.meta.url),'utf8')
const module=new Module('rename-document')
module._compile(ts.transpileModule(source,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText,'rename-document')
const {renameDocument}=module.exports
const document={documentId:'doc',currentVersionId:'version',rowVersion:7,status:'Active',folderId:'folder'}
test('rename uses the acquired session and lease, preserves concurrency, then releases',async()=>{
  let session,write=false,released=false
  const api={
    postJson:async(path,body)=>{assert.equal(body.baseDocumentVersionId,'version');session=body.sessionId;return {lease:{leaseId:'lease'}}},
    putWithHeaders:async(path,body,headers)=>{assert.equal(headers['X-Document-Edit-Lease-Id'],'lease');assert.equal(headers['X-Document-Session-Id'],session);assert.equal(JSON.parse(body).rowVersion,7);assert.equal(JSON.parse(body).name,'new');write=true;return document},
    request:async(path,options)=>{assert.ok(write);assert.ok(path.endsWith('/lease'));assert.deepEqual(JSON.parse(options.body),{sessionId:session,reason:'Saved'});released=true},
  }
  assert.equal(await renameDocument(api,document,'room',' new '),document)
  assert.ok(released)
})
test('a denied lease never writes or releases someone else’s lease',async()=>{
  const denied=new Error('DocumentBeingEdited')
  const api={postJson:async()=>{throw denied},putWithHeaders:()=>assert.fail('must not write'),request:()=>assert.fail('must not release')}
  await assert.rejects(renameDocument(api,document,'room','new'),error=>error===denied)
})
test('rename conflict releases its lease and preserves the original error',async()=>{
  let released=false
  const conflict=new Error('RowVersionConflict')
  const api={postJson:async()=>({lease:{leaseId:'own-lease'}}),putWithHeaders:async()=>{throw conflict},request:async(path,options)=>{assert.equal(JSON.parse(options.body).reason,'Cancelled');released=true;throw new Error('release unavailable')}}
  await assert.rejects(renameDocument(api,document,'room','new'),error=>error===conflict)
  assert.ok(released)
})
