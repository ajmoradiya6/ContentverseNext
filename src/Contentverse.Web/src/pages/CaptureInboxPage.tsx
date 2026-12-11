import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Archive, CheckCircle2, FileInput, LoaderCircle, Play, RefreshCw, Search, Trash2 } from 'lucide-react'
import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type { CaptureInboxItem } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function CaptureInboxPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [message, setMessage] = useState('')
  const inbox = useQuery({
    queryKey: ['capture-inbox', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureInboxItem[]>('/admin/capture/inbox?limit=500', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: 5_000,
  })
  const rows = useMemo(() => {
    const term = search.trim().toLowerCase()
    if (!term) return inbox.data || []
    return (inbox.data || []).filter(item => [item.sourceName, item.profileName, item.session.sourceKind,
      item.session.initiatedBy, ...item.pages.map(page => page.fileName)]
      .some(value => value.toLowerCase().includes(term)))
  }, [inbox.data, search])
  const selectedRows = rows.filter(item => selected.has(item.session.sessionId))
  const readySelected = selectedRows.filter(isReady)
  const allSelected = rows.length > 0 && rows.every(item => selected.has(item.session.sessionId))

  const action = useMutation({
    mutationFn: async ({ kind, items }: { kind: 'index' | 'discard', items: CaptureInboxItem[] }) => {
      for (const item of items) {
        if (kind === 'index') await workspace.api.postJson(`/api/capture/sessions/${item.session.sessionId}/complete`, {})
        else await workspace.api.request(`/api/capture/sessions/${item.session.sessionId}/inbox`, { method: 'DELETE' })
      }
      return { kind, count: items.length }
    },
    onSuccess: async result => {
      setSelected(new Set())
      setMessage(`${result.count} staged capture${result.count === 1 ? '' : 's'} ${result.kind === 'index' ? 'sent for indexing' : 'discarded'}.`)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['capture-inbox'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-active-sessions'] }),
        queryClient.invalidateQueries({ queryKey: ['capture-health'] }),
      ])
    },
  })
  const toggle = (id: string) => setSelected(current => { const next = new Set(current); next.has(id) ? next.delete(id) : next.add(id); return next })
  const toggleAll = () => setSelected(allSelected ? new Set() : new Set(rows.map(item => item.session.sessionId)))

  return <AppShell pageTitle="Capture Inbox" showDocumentTools={false}>
    <section className="access-page capture-inbox-page">
      <div className="page-heading access-page__heading"><div><h1>Capture Inbox</h1><p>Temporary encrypted acquisitions waiting for indexing. These are not final repository documents.</p></div><button className="button" disabled={inbox.isFetching} onClick={() => void inbox.refetch()}><RefreshCw className={inbox.isFetching ? 'spin' : ''} size={15} />Refresh</button></div>
      <div className="capture-inbox-summary">
        <div><FileInput size={20} /><span><small>Staged captures</small><strong>{inbox.data?.length || 0}</strong></span></div>
        <div><Archive size={20} /><span><small>Staged pages</small><strong>{(inbox.data || []).reduce((sum, item) => sum + item.pages.length, 0)}</strong></span></div>
        <div><CheckCircle2 size={20} /><span><small>Ready to index</small><strong>{(inbox.data || []).filter(isReady).length}</strong></span></div>
      </div>
      <section className="admin-panel capture-inbox-panel">
        <div className="capture-inbox-toolbar">
          <label className="processing-jobs-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search source, profile, file, or user" /></label>
          <span>{selected.size} selected</span>
          <button className="button" disabled={!readySelected.length || action.isPending} onClick={() => action.mutate({ kind: 'index', items: readySelected })}>{action.isPending ? <LoaderCircle className="spin" size={15} /> : <Play size={15} />}Send to indexing</button>
          <button className="button button--danger-link" disabled={!selectedRows.length || action.isPending} onClick={() => { if (window.confirm(`Discard ${selectedRows.length} staged capture${selectedRows.length === 1 ? '' : 's'}? The encrypted staging objects will be removed by the retention worker.`)) action.mutate({ kind: 'discard', items: selectedRows }) }}><Trash2 size={15} />Discard</button>
        </div>
        {inbox.error && <p className="form-error">Capture Inbox could not be loaded: {inbox.error.message}</p>}
        {action.error && <p className="form-error">The Inbox action failed: {action.error.message}</p>}
        {message && <p className="form-success">{message}</p>}
        {inbox.isLoading && <div className="admin-loading"><LoaderCircle className="spin" size={18} /> Loading staged captures...</div>}
        {!inbox.isLoading && !rows.length && <div className="capture-inbox-empty"><span><FileInput size={22} /></span><strong>{search ? 'No matching staged captures' : 'No files are waiting for indexing'}</strong><small>{search ? 'Try another source, profile, filename, or user.' : 'From Capture & Scan, choose “Keep in Capture Inbox” when you want to index files later.'}</small>{!search && <button className="button" onClick={() => navigate('/capture')}>Open Capture &amp; Scan</button>}</div>}
        {rows.length > 0 && <div className="capture-active-table-wrap"><table className="capture-active-table capture-inbox-table"><thead><tr><th><input aria-label="Select all staged captures" type="checkbox" checked={allSelected} onChange={toggleAll} /></th><th>Source</th><th>Files / pages</th><th>Profile</th><th>Acquired by</th><th>Size</th><th>State</th><th>Retained until</th><th>Action</th></tr></thead><tbody>{rows.map(item => {
          const ready = isReady(item)
          const names = item.pages.map(page => page.fileName)
          return <tr key={item.session.sessionId} className={selected.has(item.session.sessionId) ? 'is-selected' : ''}><td><input aria-label={`Select ${item.sourceName}`} type="checkbox" checked={selected.has(item.session.sessionId)} onChange={() => toggle(item.session.sessionId)} /></td><td><strong>{item.sourceName}</strong><small>{sourceLabel(item.session.sourceKind)} · {shortId(item.session.sessionId)}</small></td><td title={names.join('\n')}><strong>{item.pages.length} page{item.pages.length === 1 ? '' : 's'}</strong><small>{names.slice(0, 2).join(', ')}{names.length > 2 ? ` +${names.length - 2}` : ''}</small></td><td>{item.profileName}</td><td title={item.session.initiatedBy}>{item.session.initiatedBy}</td><td>{formatBytes(item.session.totalBytes)}</td><td><i className={`status status--${ready ? 'success' : 'info'}`}>{item.isHeld ? 'Waiting for indexing' : ready ? 'Acquisition complete' : 'Acquiring'}</i></td><td>{new Date(item.retainUntil).toLocaleString()}</td><td><div className="capture-inbox-row-actions"><button className="button" onClick={() => navigate(`/capture?session=${item.session.sessionId}`)}>Open</button><button className="button button--primary" disabled={!ready || action.isPending} onClick={() => action.mutate({ kind: 'index', items: [item] })}><Play size={14} />Index</button></div></td></tr>
        })}</tbody></table></div>}
      </section>
    </section>
  </AppShell>
}

function isReady(item: CaptureInboxItem) { return item.isHeld || item.session.scannerSettings['contentverse.acquisitionComplete']?.toLowerCase() === 'true' }
function sourceLabel(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function shortId(value: string) { return value.replaceAll('-', '').slice(0, 8).toUpperCase() }
function formatBytes(value: number) { return value < 1024 * 1024 ? `${(value / 1024).toFixed(1)} KB` : `${(value / 1024 / 1024).toFixed(1)} MB` }
