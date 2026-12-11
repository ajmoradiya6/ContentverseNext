// Compiler and server-rendered components only; no browser testing.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire, Module } from 'node:module'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import ts from 'typescript'
import React from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
const require=createRequire(import.meta.url)
function compile(relative,imports={}) {
  const filename=fileURLToPath(new URL(relative,import.meta.url))
  const output=ts.transpileModule(readFileSync(filename,'utf8'),{compilerOptions:{jsx:ts.JsxEmit.ReactJSX,module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  const m=new Module(filename);m.require=name=>imports[name]??require(name);m._compile(output,filename);return m.exports
}
const h=compile('../src/components/workflows/repeat-condition-setup.ts')
const {RepeatConditionConfiguration}=compile('../src/components/workflows/RepeatConditionConfiguration.tsx',{
  './repeat-condition-setup':h,
  '@tanstack/react-query':{useQuery:()=>({data:undefined})},
  '../../workspace/workspace-context':{useWorkspace:()=>({selection:{tenantId:'tenant'},api:{}})}
})
const create=()=>({nodes:[{nodeId:'check',nodeKey:'check',name:'Is the work complete?',nodeType:'RepeatUntil',configuration:{maximumIterations:'3',overallDeadline:'P7D',delayBetweenIterations:'PT0S'}}],edges:[]})

const {IntegrationBusinessResultConfiguration}=compile('../src/components/workflows/IntegrationBusinessResultConfiguration.tsx')
test('optional business mapping exposes dropdowns without assuming provider answers',()=>{
  const node={...create().nodes[0],nodeType:'IntegrationAction'}
  const render=()=>renderToStaticMarkup(React.createElement(IntegrationBusinessResultConfiguration,{node,readOnly:true,onChange(){}}))
  assert.ok(!render().includes('<select'));assert.ok(render().includes('optional'))
  assert.ok(render().includes('Run a new read-only check each loop attempt'))
  assert.ok(render().includes('delivery retries reuse that job'))
  node.configuration.businessResultMappingJson=JSON.stringify({version:1,field:'status',acceptedValue:'approved',rejectedValue:'rejected'})
  const html=render();assert.equal((html.match(/<select/g)||[]).length,3)
  assert.ok(html.includes('Only the result category'));assert.ok(html.includes('not mean approval or payment settlement'))
  assert.match(html,/<fieldset disabled/);assert.ok(!html.includes('<textarea'))
  node.configuration.businessResultMappingJson='{"version":99}'
  assert.ok(render().includes('Unsupported saved mapping is preserved'));assert.ok(!render().includes('<select'))
})

test('business condition is version three and distinguishes it from operation success',()=>{
  const g=create(),setup={version:3,kind:'IntegrationResult',integrationNodeId:'integration',value:'BusinessRejected'}
  const result=h.setRepeatCondition(g,g.nodes[0],setup)
  assert.deepEqual(h.readRepeatCondition(result.nodes[0]),setup)
  assert.equal(JSON.parse(result.nodes[0].configuration.successCondition).rules[1].value,'BusinessRejected')
  const html=renderToStaticMarkup(React.createElement(RepeatConditionConfiguration,{node:result.nodes[0],workflow:{graph:result},readOnly:false,onChange(){},advanced:null}))
  assert.ok(html.includes('returned a rejected business answer'));assert.ok(html.includes('Old runs without a mapped answer require internal review'))
})

const {BackgroundResultConfirmation}=compile('../src/components/workflows/BackgroundResultConfirmation.tsx',{
  '@tanstack/react-query':{useMutation:()=>({isPending:false}),useQueryClient:()=>({})},
  '../../workspace/workspace-context':{useWorkspace:()=>({api:{}})},
})
const renderConfirmation=(task,outcome)=>renderToStaticMarkup(React.createElement(BackgroundResultConfirmation,{task,results:[{jobKind:'Integration',jobId:'job',nodeId:'node',confirmedOutcome:outcome}]}))
test('confirmation offers only final outcomes and requires evidence without automatic resending',()=>{
  const html=renderConfirmation({workItemId:'task',rowVersion:1})
  assert.ok(html.includes('It succeeded'));assert.ok(html.includes('definitely did not happen'))
  assert.ok(html.includes('How did you verify'));assert.ok(html.includes('does not resend'))
  assert.match(html,/<button[^>]*disabled/)
})
test('observers cannot submit confirmations',()=>{
  const html=renderConfirmation(undefined)
  assert.ok(html.includes('Needs confirmation'));assert.ok(!html.includes('<select'));assert.ok(!html.includes('<textarea'))
})
test('confirmed results remain visible without another confirmation button',()=>{
  const html=renderConfirmation({workItemId:'task',rowVersion:2},'Succeeded')
  assert.ok(html.includes('Confirmed successful'));assert.ok(html.includes('old requests stay stopped'));assert.ok(!html.includes('<button'))
})
test('integration results use a versioned stable step reference and guarded final result',()=>{
  const g=create(), setup={version:2,kind:'IntegrationResult',integrationNodeId:'integration',value:'Succeeded'}
  const result=h.setRepeatCondition(g,g.nodes[0],setup)
  assert.deepEqual(h.readRepeatCondition(result.nodes[0]),setup)
  const condition=JSON.parse(h.compileRepeatCondition(setup))
  assert.equal(condition.rules[0].field,'repeat.selectedIntegration')
  assert.equal(condition.rules[0].operator,'IsNotEmpty')
  assert.equal(condition.rules[1].value,'Succeeded')
  result.nodes[0].configuration[h.repeatConditionKey]=JSON.stringify({...setup,version:1})
  assert.equal(h.readRepeatCondition(result.nodes[0]),undefined)
})

test('presets compile to governed conditions, including presence guards and date reference',()=>{
  for(const kind of ['Requirements','Approval','IndexField','Date']) {
    const c=JSON.parse(h.compileRepeatCondition({version:1,kind,operator:'Equals',value:'Approved'}))
    assert.equal(c.version,1);assert.equal(c.logic,'And');assert.deepEqual(c.groups,[])
    if(kind!=='Requirements')assert.equal(c.rules[0].operator,'IsNotEmpty')
    if(kind==='Date')assert.equal(c.rules[1].valueField,'repeat.currentTime')
  }
})
test('source switching preserves other bindings and all local requirement definitions',()=>{
  const g=create();g.requirements={version:1,lists:[{listId:'list',items:[]}],bindings:[{nodeId:'check',purpose:'Check'},{nodeId:'other',purpose:'Check'},{nodeId:'check',purpose:'Review'}]}
  const result=h.setRepeatCondition(g,g.nodes[0],{version:1,kind:'Approval',approvalNodeId:'approval',value:'Approved'})
  assert.equal(result.requirements.bindings.length,2);assert.equal(result.requirements.lists,g.requirements.lists);assert.equal(g.requirements.bindings.length,3)
})
test('list selection binds required items only',()=>{
  const g=create();g.requirements={version:1,lists:[{listId:'list',items:[{requirementId:'required',required:true},{requirementId:'optional',required:false}]}],bindings:[]}
  assert.deepEqual(h.selectRepeatList(g,'check','list',true).requirements.bindings[0].requirementIds,['required'])
})
test('No connection updates runtime repeat target and keeps edge identity',()=>{
  const g=create();g.edges=[{edgeId:'edge',sourceNodeId:'check',targetNodeId:'old',label:'Repeat',waypoints:[{x:1,y:2}]}]
  const result=h.setRepeatRoute(g,'check','Repeat','new')
  assert.equal(result.nodes[0].configuration.repeatTargetNodeId,'new');assert.equal(result.edges[0].edgeId,'edge');assert.equal(result.edges[0].waypoints,undefined)
  assert.equal(h.setRepeatRoute(g,'check','Repeat','old').edges[0].waypoints,g.edges[0].waypoints)
  assert.equal(h.setRepeatRoute(result,'check','Repeat','').edges.length,0)
})
test('unknown versions are not silently rewritten and advanced switching is explicit',()=>{
  const g=create(),n=g.nodes[0];n.configuration[h.repeatConditionKey]='{"version":99,"kind":"Requirements"}';n.configuration.successCondition='original'
  assert.equal(h.readRepeatCondition(n),undefined);assert.equal(n.configuration.successCondition,'original')
  assert.equal(h.setRepeatCondition(g,n).nodes[0].configuration[h.repeatConditionKey],undefined)
})
test('simple component exposes predefined sources, routes, immediate attempt and deadline explanation',()=>{
  const g=create();const html=renderToStaticMarkup(React.createElement(RepeatConditionConfiguration,{node:g.nodes[0],workflow:{graph:g},readOnly:false,onChange(){},advanced:null,onPreview(){}}))
  for(const text of ['Workflow requirements','A specific approval result','An index field on the document','A date or deadline field','Maximum attempts reached','Time ran out','Something went wrong','first attempt','No on every attempt'])assert.ok(html.includes(text),text)
  assert.ok(!html.includes('Node key'))
})
test('read-only definition disables configuration',()=>{
  const g=create();const html=renderToStaticMarkup(React.createElement(RepeatConditionConfiguration,{node:g.nodes[0],workflow:{graph:g},readOnly:true,onChange(){},advanced:null}))
  assert.match(html,/<fieldset disabled=""/)
})
test('incomplete field selection remains a readable draft with a friendly backend required-field error',()=>{
  const g=create();const result=h.setRepeatCondition(g,g.nodes[0],{version:1,kind:'IndexField',field:{documentTypeId:'type',fieldId:''},operator:'IsNotEmpty'})
  assert.equal(JSON.parse(result.nodes[0].configuration[h.repeatConditionKey]).field.fieldId,'00000000-0000-0000-0000-000000000000')
  assert.equal(h.readRepeatCondition(result.nodes[0]).field.fieldId,'')
})
test('automatic deadline and legacy behavior are explained without silently upgrading old definitions',()=>{
  const g=create();const render=()=>renderToStaticMarkup(React.createElement(RepeatConditionConfiguration,{node:g.nodes[0],workflow:{graph:g},readOnly:false,onChange(){},advanced:null}))
  assert.ok(render().includes('Legacy behavior'))
  g.nodes[0].configuration.automaticDeadlineVersion='1'
  const html=render();assert.ok(html.includes('Even without a response'));assert.ok(html.includes('catches up on restart'));assert.ok(html.includes('checked=""'))
  assert.ok(html.includes('Wait for everyone'));assert.ok(html.includes('only unfinished work in this loop closes'))
  assert.ok(html.includes('Parallel requirement checklists'))
})
