import type { WorkflowNodeDefinition } from '../../types'

export const businessResultKey = 'businessResultMappingJson'
const values = ['accepted','approved','completed','succeeded','rejected','declined','failed','cancelled']
export function IntegrationBusinessResultConfiguration({ node, readOnly, onChange }: {
  node: WorkflowNodeDefinition; readOnly: boolean; onChange: (node: WorkflowNodeDefinition) => void
}) {
  const raw = node.configuration[businessResultKey]
  let mapping: { version: number; field: string; acceptedValue: string; rejectedValue: string } | undefined
  try { const parsed = JSON.parse(raw || 'null'); if (parsed?.version === 1) mapping = parsed } catch { /* Preserve unsupported data. */ }
  const update = (next?: typeof mapping) => {
    const configuration = { ...node.configuration }
    if (next) configuration[businessResultKey] = JSON.stringify(next)
    else delete configuration[businessResultKey]
    onChange({ ...node, configuration })
  }
  return <><fieldset className="workflow-configuration-panel workflow-configuration-panel--compact" disabled={readOnly}><legend>Repeat this integration check (optional)</legend>
    <label><input type="checkbox" checked={node.configuration.integrationRepeatVersion === '1'} onChange={e => {
      const configuration = { ...node.configuration }
      if(e.target.checked) configuration.integrationRepeatVersion = '1'; else delete configuration.integrationRepeatVersion
      onChange({ ...node, configuration })
    }} />Run a new read-only check each loop attempt</label>
    <small>Only for a connection administrator's approved synchronous read-only operation inside a bounded loop. Each attempt gets its own job; delivery retries reuse that job. The loop's limit, deadline and wait time still apply. Payments, submissions, signatures and other write operations cannot use this option. Off means reuse the original job.</small>
    {node.configuration.integrationRepeatVersion && node.configuration.integrationRepeatVersion !== '1' && <p className="form-error">Unsupported repeat setting is preserved. Replace it explicitly to continue.</p>}
  </fieldset><fieldset className="workflow-configuration-panel workflow-configuration-panel--compact" disabled={readOnly}><legend>Business answer (optional)</legend>
    <label><input type="checkbox" checked={Boolean(raw)} onChange={e => update(e.target.checked ? { version: 1, field: '', acceptedValue: '', rejectedValue: '' } : undefined)} />Read an accepted or rejected answer from the provider</label>
    <p>Only enable this when the connection returns a final business answer. A successful API call alone does not mean approval or payment settlement.</p>
    {raw && !mapping && <p className="form-error">Unsupported saved mapping is preserved. Turn this option off and on only if you want to replace it.</p>}
    {mapping && <>
      <label className="field"><span>Which response field contains the answer?</span><select value={mapping.field} onChange={e => update({ ...mapping!, field: e.target.value })}><option value="">Choose the provider's field</option>{['status','outcome','decision'].map(v => <option key={v} value={v}>{v}</option>)}</select></label>
      {([['acceptedValue','Which answer means accepted?'],['rejectedValue','Which answer means rejected?']] as const).map(([key,label]) => <label className="field" key={key}><span>{label}</span><select value={mapping[key]} onChange={e => update({ ...mapping!, [key]: e.target.value })}><option value="">Choose an answer</option>{values.map(v => <option key={v} value={v}>{v}</option>)}</select></label>)}
      <small>Matches the exact lower-case answer in a top-level response field. Ask your connection administrator if unsure; nested or other values are not supported by this preset. Missing, pending or unrecognized answers go to internal review when checked by the condition. No new request is sent. Only the result category is saved, not the provider's full response.</small>
    </>}
  </fieldset></>
}
