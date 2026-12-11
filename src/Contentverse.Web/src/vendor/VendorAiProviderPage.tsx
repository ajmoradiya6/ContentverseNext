import { useEffect, useId, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useWorkspace } from '../workspace/workspace-context'
import { VendorShell } from './VendorShell'

type Settings = {
  provider: 'Local' | 'Gemini' | 'Groq'; enabled: boolean; localEndpoint: string; localModel: string;
  localTimeoutSeconds: number; geminiModel: string; geminiTimeoutSeconds: number;
  hasLocalKey: boolean; hasGeminiKey: boolean; hasGroqKey: boolean; groqModel: string; groqTimeoutSeconds: number; version: number;
}
type Form = Settings & { localApiKey: string; geminiApiKey: string; groqApiKey: string; clearLocalKey: boolean; clearGeminiKey: boolean }
const edit = (value: Settings): Form => ({ ...value, localApiKey: '', geminiApiKey: '', groqApiKey: '', clearLocalKey: false, clearGeminiKey: false })

export default function VendorAiProviderPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [replacing, setReplacing] = useState<'Local' | 'Gemini' | 'Groq' | null>(null)
  const query = useQuery({ queryKey: ['vendor-ai-provider'], queryFn: ({ signal }) => workspace.api.get<Settings>('/vendor/ai-provider', signal), retry: false })
  const [form, setForm] = useState<Form>()
  const [saved, setSaved] = useState(false)
  useEffect(() => { if (query.data && !form) setForm(edit(query.data)) }, [query.data, form])
  const save = useMutation({ mutationFn: () => workspace.api.putJson<Settings>('/vendor/ai-provider', form), onSuccess: value => { setForm(edit(value)); setReplacing(null); queryClient.setQueryData(['vendor-ai-provider'], value); setSaved(true) } })
  const test = useMutation({ mutationFn: () => workspace.api.postJson<{ success: boolean; message: string }>('/vendor/ai-provider/test', form) })
  const update = (value: Partial<Form>) => { setForm(current => current && ({ ...current, ...value })); setSaved(false); test.reset(); save.reset() }
  const busy = save.isPending || test.isPending
  const localEndpointChanged = Boolean(form && query.data && form.localEndpoint.trim().replace(/\/+$/, '').toLowerCase() !== query.data.localEndpoint.replace(/\/+$/, '').toLowerCase())
  const keyIncomplete = Boolean(form && (form.provider === 'Gemini'
    ? ((!form.hasGeminiKey || replacing === 'Gemini') && !form.geminiApiKey.trim())
    : form.provider === 'Groq' ? ((!form.hasGroqKey || replacing === 'Groq') && !form.groqApiKey.trim())
    : replacing === 'Local' && !form.clearLocalKey && !form.localApiKey.trim()))
  const switchProvider = (provider: 'Local' | 'Gemini' | 'Groq') => {
    setReplacing(null)
    update({ provider, localApiKey: '', geminiApiKey: '', groqApiKey: '', clearLocalKey: false, clearGeminiKey: false })
  }
  return <VendorShell pageTitle="AI Providers"><section className="vendor-ai-page">
    <header><h1>AI Providers</h1><p>Choose how Capture &amp; Scan reads documents and suggests index fields. These settings apply across customers.</p></header>
    {query.isLoading && <p role="status">Loading AI settings...</p>}
    {query.error && <p className="form-error" role="alert">{query.error.message}</p>}
    {form && <form className="vendor-ai-form" onSubmit={event => { event.preventDefault(); if (!busy && !keyIncomplete) save.mutate() }}>
      <fieldset disabled={busy}><legend>1. Choose where AI runs</legend>
        <label className="vendor-ai-enabled"><input type="checkbox" checked={form.enabled} onChange={event => update({ enabled: event.target.checked })} />Enable Capture &amp; Scan AI</label>
        <div className="vendor-ai-choices">
          <label className={form.provider === 'Local' ? 'is-selected' : ''}><input type="radio" name="provider" checked={form.provider === 'Local'} onChange={() => switchProvider('Local')} /><span><strong>Locally hosted model</strong><small>Use your own vision model server. Documents are sent to the endpoint below.</small></span></label>
          <label className={form.provider === 'Gemini' ? 'is-selected' : ''}><input type="radio" name="provider" checked={form.provider === 'Gemini'} onChange={() => switchProvider('Gemini')} /><span><strong>Gemini Flash API</strong><small>Google processes the selected document pages using your API key.</small></span></label>
          <label className={form.provider === 'Groq' ? 'is-selected' : ''}><input type="radio" name="provider" checked={form.provider === 'Groq'} onChange={() => switchProvider('Groq')} /><span><strong>Groq API</strong><small>Groq hosts Qwen vision models and processes the selected document pages using your API key.</small></span></label>
        </div>
      </fieldset>
      <fieldset disabled={busy}><legend>2. Connect {form.provider === 'Local' ? 'your local model' : form.provider === 'Gemini' ? 'Gemini Flash' : 'Groq'}</legend>
        {form.provider === 'Local' ? <>
          <label className="field"><span>Server address</span><input type="url" required value={form.localEndpoint} onChange={event => { setReplacing(null); update({ localEndpoint: event.target.value, localApiKey: '', clearLocalKey: false }) }} /><small>Base URL, for example http://127.0.0.1:8000. Must be reachable from both the API and batch worker. Changing it requires re-entering any server key.</small></label>
          <label className="field"><span>Model ID</span><input required value={form.localModel} onChange={event => update({ localModel: event.target.value })} /><small>Use the exact model ID exposed by your OpenAI-compatible vision server. This does not download or start a model.</small></label>
          <ApiKeyField label="Server API key" optional saved={form.hasLocalKey && !localEndpointChanged} editing={replacing === 'Local'} removing={form.clearLocalKey} value={form.localApiKey}
            onReplace={() => { setReplacing('Local'); update({ localApiKey: '', clearLocalKey: false }) }}
            onChange={value => update({ localApiKey: value, clearLocalKey: false })}
            onCancel={() => { setReplacing(null); update({ localApiKey: '', clearLocalKey: false }) }} />
          {localEndpointChanged && form.hasLocalKey && <p className="vendor-ai-notice">The server address has changed. The existing key will not be sent to the new address. Enter a key if needed; saving without one removes the old local key. Restore the saved address to keep it.</p>}
          {form.hasLocalKey && !localEndpointChanged && <label className="vendor-ai-enabled"><input type="checkbox" checked={form.clearLocalKey} onChange={event => { setReplacing(null); update({ clearLocalKey: event.target.checked, localApiKey: '' }) }} />Remove stored local key when saving</label>}
        </> : form.provider === 'Gemini' ? <>
          <ApiKeyField label="Gemini API key" saved={form.hasGeminiKey} editing={replacing === 'Gemini'} value={form.geminiApiKey}
            onReplace={() => { setReplacing('Gemini'); update({ geminiApiKey: '' }) }}
            onChange={value => update({ geminiApiKey: value })}
            onCancel={() => { setReplacing(null); update({ geminiApiKey: '' }) }} />
          <label className="field"><span>Gemini Flash model ID</span><input required list="gemini-model-examples" value={form.geminiModel} onChange={event => update({ geminiModel: event.target.value })} /><datalist id="gemini-model-examples"><option value="gemini-3.8-flash" /><option value="gemini-2.5-flash" /></datalist><small>Enter a Flash model available to your account. Test connection checks model access.</small></label>
          <p className="vendor-ai-notice">Gemini sends document pages to Google. Free-tier quotas and data-use terms depend on your account and can change. A model name does not guarantee free usage. <a href="https://ai.google.dev/gemini-api/docs/pricing" target="_blank" rel="noreferrer">Check current pricing and data-use terms</a>.</p>
        </> : <>
          <ApiKeyField label="Groq API key" saved={form.hasGroqKey} editing={replacing === 'Groq'} value={form.groqApiKey}
            onReplace={() => { setReplacing('Groq'); update({ groqApiKey: '' }) }}
            onChange={value => update({ groqApiKey: value })}
            onCancel={() => { setReplacing(null); update({ groqApiKey: '' }) }} />
          <label className="field"><span>Groq vision model</span><select value={form.groqModel} onChange={event => update({ groqModel: event.target.value })}><option value="qwen/qwen3.8-27b">Qwen 3.8 27B</option><option value="qwen/qwen3.6-27b">Qwen 3.6 27B</option></select><small>This model supports up to {form.groqModel === 'qwen/qwen3.6-27b' ? 5 : 3} page images per request. Capture page limits also apply. All selected fields are extracted together.</small></label>
          <p className="vendor-ai-notice">Selected document pages are sent to Groq. Free access has request and token limits. <a href="https://console.groq.com/keys" target="_blank" rel="noreferrer">Create a Groq API key</a> · <a href="https://console.groq.com/docs/rate-limits" target="_blank" rel="noreferrer">Check current limits</a>.</p>
        </>}
      </fieldset>
      <fieldset disabled={busy}><legend>3. Set the waiting time</legend>
        <label className="field"><span>Maximum minutes per request</span><input type="number" min="0.5" max="100" step="0.5" required value={(form.provider === 'Local' ? form.localTimeoutSeconds : form.provider === 'Gemini' ? form.geminiTimeoutSeconds : form.groqTimeoutSeconds) / 60} onChange={event => update(form.provider === 'Local' ? { localTimeoutSeconds: Math.round(Number(event.target.value) * 60) } : form.provider === 'Gemini' ? { geminiTimeoutSeconds: Math.round(Number(event.target.value) * 60) } : { groqTimeoutSeconds: Math.round(Number(event.target.value) * 60) })} /><small>{form.provider === 'Local' ? 'Local CPU processing can take longer. Your local default is 100 minutes.' : 'Allow time for the hosted model to read the pages and return its result. Default: 3 minutes.'}</small></label>
      </fieldset>
      <section className="vendor-ai-footer"><h2>4. Test and save</h2><p>Test connection checks credentials and model access without sending a document. Saved settings apply to new capture AI jobs; running jobs keep their current provider.</p>
        <div><button type="button" className="button" disabled={busy || keyIncomplete} onClick={() => test.mutate()}>{test.isPending ? 'Testing...' : 'Test connection'}</button><button type="submit" className="button button--primary" disabled={busy || keyIncomplete}>{save.isPending ? 'Saving...' : 'Save AI settings'}</button></div>
        {keyIncomplete && <p role="status">Enter a key, or cancel replacement to keep the saved key, before testing or saving.</p>}
        {test.data && <p role="status" className={test.data.success ? 'vendor-ai-success' : 'form-error'}>{test.data.message}</p>}
        {(save.error || test.error) && <p className="form-error" role="alert">{save.error?.message || test.error?.message}</p>}
        {saved && <p className="vendor-ai-success" role="status">Saved. New Capture &amp; Scan AI jobs will use {form.provider === 'Local' ? form.localModel : form.provider === 'Gemini' ? form.geminiModel : form.groqModel}. No service restart is required.</p>}
      </section>
    </form>}
  </section></VendorShell>
}

function ApiKeyField({ label, optional = false, saved, editing, removing = false, value, onReplace, onChange, onCancel }: {
  label: string; optional?: boolean; saved: boolean; editing: boolean; removing?: boolean; value: string;
  onReplace: () => void; onChange: (value: string) => void; onCancel: () => void;
}) {
  const id = useId()
  const locked = saved && !editing
  const status = removing ? 'Key removal pending — save required'
    : value.trim() ? (saved ? 'Replacement key entered — save required' : 'New key entered — save required')
    : saved ? (editing ? 'Existing key remains saved until you save a replacement' : 'API key saved')
    : 'No API key saved'
  return <div className="field vendor-ai-key">
    <label htmlFor={id}>{label}{optional && <small> Optional</small>}</label>
    <div className="vendor-ai-key__controls">
      {locked || removing
        ? <input id={id} type="text" value="••••••••••••" disabled aria-describedby={`${id}-status`} />
        : <input key="key-entry" id={id} autoFocus={editing} type="password" autoComplete="new-password" maxLength={4096} required={!optional || editing} value={value} placeholder={saved ? 'Enter replacement key' : optional ? 'Enter key if your server requires one' : 'Enter your API key'} onChange={event => onChange(event.target.value)} aria-describedby={`${id}-status`} />}
      {locked && !removing && <button type="button" className="button" onClick={onReplace}>Replace key</button>}
      {(editing || removing || value.length > 0) && <button type="button" className="button" onClick={onCancel}>Cancel</button>}
    </div>
    <small id={`${id}-status`} role="status" className={saved && !editing && !removing ? 'vendor-ai-success' : undefined}>{status}</small>
    <small>The saved key is hidden. Test connection checks access but does not save changes. Switching providers discards unsaved key edits.</small>
  </div>
}