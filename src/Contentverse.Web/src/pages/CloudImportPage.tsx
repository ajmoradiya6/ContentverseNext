import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, CloudDownload, FolderSearch2, LoaderCircle, Play, Plus, RefreshCw, Save, Send, Wifi } from 'lucide-react'
import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type { CaptureProfile, CloudImportConnector, CloudImportWatch, CloudObjectCatalogItem, CloudObjectCatalogPage } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

const newId = () => crypto.randomUUID()
const emptyConnector = (): CloudImportConnector => ({
  connectorId: newId(), tenantId: '', name: '', providerType: 'ObjectCatalog', catalogUri: '', rootPrefix: '',
  authenticationMode: 'None', isEnabled: true, rowVersion: 0, createdAt: '', updatedAt: '',
})

export function CloudImportPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [connectorId, setConnectorId] = useState('')
  const [draft, setDraft] = useState<CloudImportConnector>(emptyConnector)
  const [prefix, setPrefix] = useState('')
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [message, setMessage] = useState('')
  const [watchName, setWatchName] = useState('')
  const [watchInterval, setWatchInterval] = useState(60)

  const connectors = useQuery({
    queryKey: ['cloud-import-connectors', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CloudImportConnector[]>('/admin/cloud-import/connectors', signal),
    enabled: Boolean(workspace.selection?.tenantId),
  })
  const profiles = useQuery({
    queryKey: ['capture-profiles', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureProfile[]>('/admin/capture/profiles', signal),
    enabled: Boolean(workspace.selection?.tenantId),
  })
  const watches = useQuery({
    queryKey: ['cloud-import-watches', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CloudImportWatch[]>('/admin/cloud-import/watches', signal),
    enabled: Boolean(workspace.selection?.tenantId),
  })
  const objects = useQuery({
    queryKey: ['cloud-import-objects', connectorId, prefix],
    queryFn: ({ signal }) => workspace.api.get<CloudObjectCatalogPage>(`/admin/cloud-import/connectors/${connectorId}/objects?prefix=${encodeURIComponent(prefix)}&limit=500`, signal),
    enabled: false,
  })
  const enabledProfiles = useMemo(() => (profiles.data || []).filter(profile => profile.isEnabled), [profiles.data])
  const currentConnector = connectors.data?.find(item => item.connectorId === connectorId)

  const saveConnector = useMutation({
    mutationFn: (value: CloudImportConnector) => workspace.api.request<CloudImportConnector>(`/admin/cloud-import/connectors/${value.connectorId}`, {
      method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({
        name: value.name, providerType: value.providerType, catalogUri: value.catalogUri, rootPrefix: value.rootPrefix,
        authenticationMode: value.authenticationMode, authenticationHeader: value.authenticationMode === 'Header' ? value.authenticationHeader : null,
        secretReference: value.authenticationMode === 'None' ? null : value.secretReference,
        defaultCaptureProfileId: value.defaultCaptureProfileId || null, isEnabled: value.isEnabled,
        expectedRowVersion: value.rowVersion || null,
      }),
    }),
    onSuccess: async value => {
      await queryClient.invalidateQueries({ queryKey: ['cloud-import-connectors'] })
      setConnectorId(value.connectorId); setDraft(value); setMessage('Connector saved.')
    },
  })
  const saveWatch = useMutation({
    mutationFn: () => workspace.api.request<CloudImportWatch>(`/admin/cloud-import/watches/${newId()}`, {
      method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({
        connectorId, name: watchName, prefix, captureProfileId: currentConnector?.defaultCaptureProfileId,
        intervalMinutes: watchInterval, isEnabled: true, expectedRowVersion: null,
      }),
    }),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['cloud-import-watches'] }); setWatchName(''); setMessage('Import schedule saved.') },
  })
  const testConnector = useMutation({
    mutationFn: () => workspace.api.request(`/admin/cloud-import/connectors/${connectorId}/test`, { method: 'POST' }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['cloud-import-connectors'] })
      setMessage('Connection test succeeded.')
    },
  })
  const runWatch = useMutation({
    mutationFn: (watchId: string) => workspace.api.request(`/admin/cloud-import/watches/${watchId}/run`, { method: 'POST' }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['cloud-import-watches'] })
      setMessage('Import run queued. Activity will update when the worker claims it.')
    },
  })

  const chooseConnector = (id: string) => {
    setConnectorId(id); setSelected(new Set()); setMessage('')
    const value = connectors.data?.find(item => item.connectorId === id)
    if (value) { setDraft(value); setPrefix(value.rootPrefix) }
  }
  const browse = async () => { setSelected(new Set()); setMessage(''); await objects.refetch() }
  const toggle = (key: string) => setSelected(current => { const next = new Set(current); next.has(key) ? next.delete(key) : next.add(key); return next })
  const sendToCapture = () => {
    if (!currentConnector?.defaultCaptureProfileId) { setMessage('Choose a default Capture Profile before sending objects.'); return }
    if (currentConnector.providerType === 'GoogleDrive') {
      setMessage('Google Drive content is imported server-side. Save an import schedule below, then choose Run now for immediate intake.'); return
    }
    const items = (objects.data?.items || []).filter(item => selected.has(item.key))
    if (!items.length) { setMessage('Select at least one object.'); return }
    const stamp = Date.now()
    const manifest = {
      schemaVersion: '1.0', batchId: `CLOUD-${stamp}`,
      documents: items.map((item, index) => ({
        externalId: `cloud-${stamp}-${index + 1}`,
        documentName: cleanDocumentName(item.name, index), indexFields: {},
        files: [{ path: `remote/${index + 1}-${cleanFileName(item.name)}`, ordinal: 1, uri: item.downloadUri,
          fileName: item.name, mediaType: item.mediaType, sha256: item.sha256 }],
      })),
    }
    sessionStorage.setItem('contentverse.cloudImport.handoff', JSON.stringify({ manifest, profileId: currentConnector.defaultCaptureProfileId }))
    navigate('/capture?cloudImport=1')
  }

  return <AppShell pageTitle="Cloud Import" showDocumentTools={false}>
    <section className="access-page cloud-import-page">
      <div className="page-heading access-page__heading"><div><h1>Cloud Import Center</h1><p>Browse approved external storage without exposing provider credentials, then send selected content through the governed Capture pipeline.</p></div><button className="button" onClick={() => void Promise.all([connectors.refetch(), watches.refetch()])}><RefreshCw size={15} />Refresh</button></div>
      <div className="cloud-import-steps" aria-label="Cloud import workflow"><span className="is-active"><i>1</i><b>Connect storage</b><small>Choose a secure catalog</small></span><span><i>2</i><b>Browse objects</b><small>Select supported files</small></span><span><i>3</i><b>Review in Capture</b><small>Validate before indexing</small></span></div>
      <div className="cloud-import-layout">
        <section className="admin-panel cloud-import-connectors">
          <div className="capture-review-heading"><div><h2>Storage connector</h2><p>Connect Google Drive directly, or use an approved catalog for S3, Azure, GCS, SharePoint, Box, and SFTP.</p></div><span className="cloud-import-section-icon"><CloudDownload size={18} /></span></div>
          <label className="field"><span>Saved connector</span><select value={connectorId} onChange={event => chooseConnector(event.target.value)}><option value="">Create a connector</option>{connectors.data?.map(item => <option key={item.connectorId} value={item.connectorId}>{item.name}</option>)}</select></label>
          <div className="cloud-import-form-grid">
            <label className="field"><span>Name</span><input value={draft.name} onChange={event => setDraft({ ...draft, name: event.target.value })} /></label>
            <label className="field"><span>Provider</span><select value={draft.providerType} onChange={event => { const google = event.target.value === 'GoogleDrive'; setDraft({ ...draft, providerType: google ? 'GoogleDrive' : 'ObjectCatalog', catalogUri: google ? 'https://www.googleapis.com/drive/v3' : '', authenticationMode: google ? 'OAuth2' : 'None', authenticationHeader: undefined }) }}><option value="ObjectCatalog">Approved object catalog</option><option value="GoogleDrive">Google Drive</option></select></label>
            {draft.providerType === 'ObjectCatalog' && <label className="field"><span>Catalog HTTPS URL</span><input value={draft.catalogUri} placeholder="https://catalog.example.com/objects" onChange={event => setDraft({ ...draft, catalogUri: event.target.value })} /></label>}
            <label className="field"><span>{draft.providerType === 'GoogleDrive' ? 'Folder ID' : 'Root prefix'}</span><input value={draft.rootPrefix} placeholder={draft.providerType === 'GoogleDrive' ? 'root or Google Drive folder ID' : 'incoming/finance'} onChange={event => setDraft({ ...draft, rootPrefix: event.target.value })} /></label>
            {draft.providerType === 'ObjectCatalog' && <label className="field"><span>Authentication</span><select value={draft.authenticationMode} onChange={event => setDraft({ ...draft, authenticationMode: event.target.value as CloudImportConnector['authenticationMode'] })}><option value="None">None</option><option value="Bearer">Bearer token</option><option value="Header">Custom header</option></select></label>}
            {draft.providerType === 'GoogleDrive' && <label className="field"><span>Authentication</span><input value="Google OAuth 2.0" readOnly /></label>}
            {draft.authenticationMode === 'Header' && <label className="field"><span>Header name</span><input value={draft.authenticationHeader || ''} placeholder="X-Api-Key" onChange={event => setDraft({ ...draft, authenticationHeader: event.target.value })} /></label>}
            {draft.authenticationMode !== 'None' && <label className="field"><span>Secret reference ID</span><input value={draft.secretReference || ''} placeholder="Managed secret UUID" onChange={event => setDraft({ ...draft, secretReference: event.target.value })} />{draft.providerType === 'GoogleDrive' && <small>Secret JSON: clientId, clientSecret, refreshToken</small>}</label>}
            <label className="field"><span>Default Capture Profile</span><select value={draft.defaultCaptureProfileId || ''} onChange={event => setDraft({ ...draft, defaultCaptureProfileId: event.target.value || undefined })}><option value="">Select profile</option>{enabledProfiles.map(profile => <option key={profile.profileId} value={profile.profileId}>{profile.name}</option>)}</select></label>
            <label className="field field--checkbox"><input type="checkbox" checked={draft.isEnabled} onChange={event => setDraft({ ...draft, isEnabled: event.target.checked })} /><span>Connector enabled</span></label>
          </div>
          <div className="cloud-import-actions"><button className="button" onClick={() => { setConnectorId(''); setDraft(emptyConnector()); setPrefix(''); setSelected(new Set()) }}><Plus size={15} />New</button><button className="button" disabled={!connectorId || testConnector.isPending} onClick={() => testConnector.mutate()}>{testConnector.isPending ? <LoaderCircle className="spin" size={15} /> : <Wifi size={15} />}Test connection</button><button className="button button--primary" disabled={!draft.name.trim() || (draft.providerType === 'ObjectCatalog' && !draft.catalogUri.trim()) || (draft.providerType === 'GoogleDrive' && !draft.secretReference) || saveConnector.isPending} onClick={() => saveConnector.mutate(draft)}>{saveConnector.isPending ? <LoaderCircle className="spin" size={15} /> : <Save size={15} />}Save connector</button></div>
          {currentConnector?.lastTestedAt && <p className={currentConnector.lastError ? 'form-error' : 'form-success'}>{currentConnector.lastError || `Connection verified ${formatDate(currentConnector.lastTestedAt)}.`}</p>}
          {saveConnector.error && <p className="form-error">{saveConnector.error.message}</p>}
          {testConnector.error && <p className="form-error">Connection test failed: {testConnector.error.message}</p>}
        </section>

        <section className="admin-panel cloud-import-browser">
          <div className="capture-review-heading"><div><h2>Remote objects</h2><p>Browse metadata first. File content is streamed only after Capture submission.</p></div><span className="cloud-import-section-icon"><FolderSearch2 size={18} /></span></div>
          <div className="cloud-import-browse"><label className="field"><span>{currentConnector?.providerType === 'GoogleDrive' ? 'Folder ID override' : 'Prefix / folder'}</span><input value={prefix} placeholder={currentConnector?.providerType === 'GoogleDrive' ? 'Leave blank for connector folder' : undefined} onChange={event => setPrefix(event.target.value)} /></label><button className="button" disabled={!connectorId || objects.isFetching} onClick={() => void browse()}>{objects.isFetching ? <LoaderCircle className="spin" size={15} /> : <FolderSearch2 size={15} />}Browse</button></div>
          {objects.error && <p className="form-error">Objects could not be loaded: {objects.error.message}</p>}
          {!objects.data && !objects.isFetching && <div className="cloud-import-empty"><span><FolderSearch2 size={22} /></span><strong>Choose a connector to browse</strong><small>Select a saved connector, enter an optional folder prefix, and load its supported PDF or image objects.</small></div>}
          {objects.data && !objects.data.items.length && <div className="cloud-import-empty"><span><CheckCircle2 size={22} /></span><strong>No supported objects found</strong><small>Try another prefix or confirm that the catalog contains PDF, JPEG, PNG, or TIFF files.</small></div>}
          {Boolean(objects.data?.items.length) && <div className="capture-active-table-wrap"><table className="capture-active-table"><thead><tr><th>Select</th><th>Object</th><th>Key</th><th>Type</th><th>Size</th><th>Updated</th></tr></thead><tbody>{objects.data?.items.map(item => <ObjectRow key={item.key} item={item} checked={selected.has(item.key)} onToggle={() => toggle(item.key)} />)}</tbody></table></div>}
          <div className="cloud-import-actions"><span>{selected.size} selected</span><button className="button button--primary" disabled={!selected.size} onClick={sendToCapture}><Send size={15} />{currentConnector?.providerType === 'GoogleDrive' ? 'Secure import options' : 'Review in Capture'}</button></div>
        </section>
      </div>

      <section className="admin-panel cloud-import-schedules">
        <div className="capture-review-heading"><div><h2>Import schedules</h2><p>Run unattended cloud intake through the governed Capture pipeline with retries, duplicate protection, and execution history.</p></div></div>
        <div className="cloud-import-watch-form"><label className="field"><span>Schedule name</span><input value={watchName} onChange={event => setWatchName(event.target.value)} placeholder="Finance inbox" /></label><label className="field"><span>Interval (minutes)</span><input type="number" min={5} max={10080} value={watchInterval} onChange={event => setWatchInterval(Number(event.target.value))} /></label><button className="button" disabled={!connectorId || !currentConnector?.defaultCaptureProfileId || !watchName.trim() || saveWatch.isPending} onClick={() => saveWatch.mutate()}><Save size={15} />Save schedule</button></div>
        {saveWatch.error && <p className="form-error">{saveWatch.error.message}</p>}
        {Boolean(watches.data?.length) && <div className="capture-active-table-wrap"><table className="capture-active-table"><thead><tr><th>Name</th><th>Connector</th><th>Prefix</th><th>Interval</th><th>Health</th><th>Last success</th><th>Next run</th><th></th></tr></thead><tbody>{watches.data?.map(watch => <tr key={watch.watchId}><td><strong>{watch.name}</strong></td><td>{connectors.data?.find(item => item.connectorId === watch.connectorId)?.name || 'Unknown'}</td><td>{watch.prefix || 'Root'}</td><td>{watch.intervalMinutes} min</td><td><i className={`status status--${watch.lastError ? 'danger' : watch.isEnabled ? 'success' : 'warning'}`}>{watch.lastError ? `${watch.failureCount} failed` : watch.isEnabled ? 'Healthy' : 'Disabled'}</i>{watch.lastError && <small>{watch.lastError}</small>}</td><td>{formatDate(watch.lastSucceededAt)}</td><td>{formatDate(watch.nextRunAt)}</td><td><button className="button button--compact" disabled={runWatch.isPending} onClick={() => runWatch.mutate(watch.watchId)}><Play size={13} />Run now</button></td></tr>)}</tbody></table></div>}
        {runWatch.error && <p className="form-error">Run could not be queued: {runWatch.error.message}</p>}
      </section>
      {message && <p className={message.includes('saved') || message.includes('succeeded') || message.includes('queued') ? 'form-success' : 'form-error'}>{message}</p>}
    </section>
  </AppShell>
}

function ObjectRow({ item, checked, onToggle }: { item: CloudObjectCatalogItem, checked: boolean, onToggle: () => void }) {
  return <tr className={checked ? 'is-selected' : ''}><td><input aria-label={`Select ${item.name}`} type="checkbox" checked={checked} onChange={onToggle} /></td><td><strong>{item.name}</strong></td><td title={item.key}>{item.key}</td><td>{item.mediaType.replace('application/', '').replace('image/', '').toUpperCase()}</td><td>{formatBytes(item.sizeBytes)}</td><td>{formatDate(item.updatedAt)}</td></tr>
}
function formatBytes(value: number) { return value < 1024 * 1024 ? `${(value / 1024).toFixed(1)} KB` : `${(value / 1024 / 1024).toFixed(1)} MB` }
function formatDate(value?: string) { return value ? new Date(value).toLocaleString() : '—' }
function cleanFileName(value: string) { return value.replace(/[\\/:*?"<>|\0]/g, '-').slice(0, 400) || 'document.pdf' }
function cleanDocumentName(value: string, index: number) { return (value.replace(/\.[^.]+$/, '').replace(/[\\/\0\r\n]/g, '-').trim() || `Cloud document ${index + 1}`).slice(0, 255) }
