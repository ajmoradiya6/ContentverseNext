import { useQuery } from '@tanstack/react-query'
import { AlertTriangle, CheckCircle2, ChevronDown, ChevronRight, FileText, FormInput, LoaderCircle, RefreshCw, ScanLine, Search } from 'lucide-react'
import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { isTenantAdministrator } from '../authorization'
import type { ActiveCaptureSession, CaptureManifestBatch, CaptureManifestBatchDetails } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function ProcessingJobsPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [statusFilter, setStatusFilter] = useState<'All' | 'Open' | 'Queued' | 'Processing'>('All')
  const [selectedManifestBatchId, setSelectedManifestBatchId] = useState('')
  const canViewFormJobs = isTenantAdministrator(workspace.bootstrap?.user) || Boolean(workspace.bootstrap?.user.permissions.some(permission => ['forms.submissions.view', 'forms.submissions.retry'].includes(permission)))
  const active = useQuery({
    queryKey: ['capture-active-sessions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<ActiveCaptureSession[]>('/admin/capture/active?limit=500', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: 2_000,
  })
  const manifestBatches = useQuery({
    queryKey: ['capture-manifest-batches', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureManifestBatch[]>('/admin/capture/manifests?limit=100', signal),
    enabled: Boolean(workspace.selection?.tenantId),
    refetchInterval: 5_000,
  })
  const manifestDetails = useQuery({
    queryKey: ['capture-manifest-batch', selectedManifestBatchId],
    queryFn: ({ signal }) => workspace.api.get<CaptureManifestBatchDetails>(`/admin/capture/manifests/${selectedManifestBatchId}`, signal),
    enabled: Boolean(selectedManifestBatchId),
    refetchInterval: 3_000,
  })
  const formJobs = useQuery({
    queryKey: ['form-processing-jobs', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<FormProcessingSnapshot>('/api/forms/operations/jobs?limit=200', signal),
    enabled: Boolean(workspace.selection?.tenantId && canViewFormJobs),
    refetchInterval: 5_000,
  })
  const rows = useMemo(() => {
    const value = search.trim().toLowerCase()
    return (active.data || []).filter(item => {
      if (statusFilter !== 'All' && item.session.status !== statusFilter) return false
      if (!value) return true
      return [
        item.session.sessionId, item.session.initiatedBy, item.session.sourceKind,
        item.session.status, item.progress.stage, item.progress.currentItem,
      ].some(candidate => candidate?.toLowerCase().includes(value))
    })
  }, [active.data, search, statusFilter])
  const statusCounts = useMemo(() => {
    const items = active.data || []
    return {
      All: items.length,
      Open: items.filter(item => item.session.status === 'Open').length,
      Queued: items.filter(item => item.session.status === 'Queued').length,
      Processing: items.filter(item => item.session.status === 'Processing').length,
    }
  }, [active.data])

  return <AppShell pageTitle="Processing Jobs" showDocumentTools={false}>
    <section className="access-page processing-jobs-page">
      <div className="page-heading access-page__heading"><div><h1>Processing Jobs</h1><p>Monitor durable form intake, manifest batches, and live capture sessions.</p></div><button className="button" disabled={active.isFetching || manifestBatches.isFetching || formJobs.isFetching} onClick={() => void Promise.all([active.refetch(), manifestBatches.refetch(), canViewFormJobs ? formJobs.refetch() : Promise.resolve(), selectedManifestBatchId ? manifestDetails.refetch() : Promise.resolve()])}><RefreshCw className={active.isFetching || manifestBatches.isFetching || formJobs.isFetching ? 'spin' : ''} size={15} />Refresh</button></div>
      <div className="processing-jobs-commandbar">
        <label className="processing-jobs-search"><Search size={16} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search by session, current item, stage, source, or user" aria-label="Search processing jobs" /></label>
        <div className="processing-jobs-status-filters" role="group" aria-label="Filter active processing by status">
          {(['All', 'Open', 'Queued', 'Processing'] as const).map(status => <button key={status} type="button" className={statusFilter === status ? 'is-active' : ''} onClick={() => setStatusFilter(status)} aria-pressed={statusFilter === status}><span>{status}</span><strong>{statusCounts[status]}</strong></button>)}
        </div>
      </div>
      {canViewFormJobs && <section className="admin-panel capture-active-panel">
        <div className="capture-review-heading"><div><h2>Form intake</h2><p>Document finalization and quarantined upload scans across published forms.</p></div><span className="processing-jobs-panel-icon"><FormInput size={18} /></span></div>
        {formJobs.isLoading && <div className="processing-jobs-loading"><LoaderCircle className="spin" size={19} /><strong>Loading form jobs</strong><span>Checking finalization and security scan queues...</span></div>}
        {formJobs.error && <p className="form-error">Form processing could not be loaded: {formJobs.error.message}</p>}
        {formJobs.data && <><div className="form-job-health"><Metric label="Submitted" value={formJobs.data.health.submitted} /><Metric label="Processing" value={formJobs.data.health.processing} /><Metric label="Needs attention" value={formJobs.data.health.needsAttention} warning={formJobs.data.health.needsAttention > 0} /><Metric label="Scanning" value={formJobs.data.health.quarantinedUploads} /></div>
          {!formJobs.data.jobs.length ? <div className="processing-jobs-empty processing-jobs-empty--success"><span><CheckCircle2 size={20} /></span><strong>No form jobs need processing</strong><small>New submissions and security scans will appear here automatically.</small></div>
            : <div className="capture-active-table-wrap"><table className="capture-active-table"><thead><tr><th>Form</th><th>Job</th><th>Status</th><th>Stage</th><th>Attempt</th><th>Error</th><th>Updated</th></tr></thead><tbody>{formJobs.data.jobs.map(job => <tr key={`${job.jobType}-${job.jobId}`} tabIndex={0} onClick={() => navigate(`/forms/${job.formId}?tab=submissions`)} onKeyDown={event => { if (event.key === 'Enter') navigate(`/forms/${job.formId}?tab=submissions`) }}><td><strong>{job.formName}</strong></td><td>{splitWords(job.jobType)}</td><td><Status status={job.status} /></td><td>{job.stage}</td><td>{job.attempt}</td><td>{job.errorCode ? <span className="processing-job-error"><AlertTriangle size={13} />{splitWords(job.errorCode)}</span> : '—'}</td><td>{new Date(job.updatedAt).toLocaleString()}</td></tr>)}</tbody></table></div>}</>}
      </section>}
      <section className="admin-panel capture-active-panel">
        <div className="capture-review-heading"><div><h2>Manifest batches</h2><p>Durable parent batches and the documents submitted from each manifest.</p></div><span className="processing-jobs-panel-icon"><FileText size={18} /></span></div>
        {manifestBatches.isLoading && <div className="processing-jobs-loading"><LoaderCircle className="spin" size={19} /><strong>Loading manifest batches</strong><span>Retrieving the latest batch status...</span></div>}
        {manifestBatches.error && <p className="form-error">Manifest batches could not be loaded: {manifestBatches.error.message}</p>}
        {!manifestBatches.isLoading && !manifestBatches.data?.length && <div className="processing-jobs-empty"><span><FileText size={20} /></span><strong>No manifest batches yet</strong><small>Manifest imports will appear here with document-level progress.</small></div>}
        {Boolean(manifestBatches.data?.length) && <div className="capture-active-table-wrap"><table className="capture-active-table capture-manifest-batches-table"><thead><tr><th>Batch</th><th>Status</th><th>Documents</th><th>Ready</th><th>Active</th><th>Review</th><th>Completed</th><th>Failed</th><th>Updated</th></tr></thead><tbody>{manifestBatches.data?.map(batch => <tr key={batch.manifestBatchId} className={selectedManifestBatchId === batch.manifestBatchId ? 'is-selected' : ''} tabIndex={0} onClick={() => setSelectedManifestBatchId(current => current === batch.manifestBatchId ? '' : batch.manifestBatchId)} onKeyDown={event => { if (event.key === 'Enter') setSelectedManifestBatchId(current => current === batch.manifestBatchId ? '' : batch.manifestBatchId) }}><td><span className="capture-manifest-batch-name">{selectedManifestBatchId === batch.manifestBatchId ? <ChevronDown size={14} /> : <ChevronRight size={14} />}<span><strong>{batch.externalBatchId}</strong><small>{batch.fileCount} files · {batch.initiatedBy}</small></span></span></td><td><Status status={batch.status} /></td><td>{batch.documentCount}</td><td>{batch.readyCount}</td><td>{batch.activeCount}</td><td>{batch.needsReviewCount}</td><td>{batch.completedCount}</td><td>{batch.failedCount}</td><td>{new Date(batch.updatedAt).toLocaleString()}</td></tr>)}</tbody></table></div>}
        {selectedManifestBatchId && <div className="capture-manifest-items">
          {manifestDetails.isLoading && <div className="admin-loading"><LoaderCircle className="spin" size={16} /> Loading batch documents...</div>}
          {manifestDetails.error && <p className="form-error">Batch documents could not be loaded: {manifestDetails.error.message}</p>}
          {manifestDetails.data && <div className="capture-active-table-wrap"><table className="capture-active-table"><thead><tr><th>#</th><th>External ID</th><th>Document name</th><th>Status</th><th>Files</th><th>Session</th><th>Updated</th></tr></thead><tbody>{manifestDetails.data.items.map(item => <tr key={item.manifestItemId} className={item.sessionId ? '' : 'is-disabled'} tabIndex={item.sessionId ? 0 : undefined} onClick={() => item.sessionId && navigate(`/capture?session=${item.sessionId}`)} onKeyDown={event => { if (event.key === 'Enter' && item.sessionId) navigate(`/capture?session=${item.sessionId}`) }}><td>{item.ordinal}</td><td><strong>{item.externalDocumentId}</strong></td><td>{item.documentName}</td><td><Status status={item.status} /></td><td>{item.fileCount}</td><td>{item.sessionId ? shortId(item.sessionId) : 'Not submitted'}</td><td>{new Date(item.updatedAt).toLocaleString()}</td></tr>)}</tbody></table></div>}
        </div>}
      </section>
      <section className="admin-panel capture-active-panel">
        <div className="capture-review-heading"><div><h2>Active capture processing</h2><p>Live capture sessions update automatically every two seconds.</p></div><span className="processing-jobs-panel-icon"><ScanLine size={18} /></span></div>
        {active.isLoading && <div className="processing-jobs-loading"><LoaderCircle className="spin" size={19} /><strong>Loading active processing</strong><span>Checking the capture queue...</span></div>}
        {active.error && <p className="form-error">Active processing could not be loaded: {active.error.message}</p>}
        {!active.isLoading && !rows.length && <div className="processing-jobs-empty processing-jobs-empty--success"><span><CheckCircle2 size={20} /></span><strong>{search || statusFilter !== 'All' ? 'No jobs match these filters' : 'No processing jobs are running'}</strong><small>{search || statusFilter !== 'All' ? 'Change the search or choose another status.' : 'Queued and processing capture sessions will appear here automatically.'}</small></div>}
        {rows.length > 0 && <div className="capture-active-table-wrap"><table className="capture-active-table"><thead><tr><th>Session</th><th>Status</th><th>Stage</th><th>Current item</th><th>Progress</th><th>Pages</th><th>Started by</th><th>Updated</th></tr></thead><tbody>{rows.map(item => <tr key={item.session.sessionId} tabIndex={0} onClick={() => navigate(`/capture?session=${item.session.sessionId}`)} onKeyDown={event => { if (event.key === 'Enter') navigate(`/capture?session=${item.session.sessionId}`) }}><td><strong>{shortId(item.session.sessionId)}</strong><small>{splitWords(item.session.sourceKind)}</small></td><td><Status status={item.session.status} /></td><td><strong>{item.progress.stage}</strong></td><td title={item.progress.currentItem || ''}>{item.progress.currentItem || 'Waiting for worker'}</td><td>{item.progress.totalItems > 0 ? `${item.progress.completedItems} / ${item.progress.totalItems}` : '—'}</td><td>{item.session.pageCount}{item.session.expectedPageCount ? ` / ${item.session.expectedPageCount}` : ''}</td><td title={item.session.initiatedBy}>{item.session.initiatedBy}</td><td>{new Date(item.progress.updatedAt).toLocaleString()}</td></tr>)}</tbody></table></div>}
      </section>
    </section>
  </AppShell>
}

function Status({ status }: { status: string }) {
  const tone = status === 'Completed' ? 'success' : status === 'NeedsReview' || status === 'NeedsAttention' || status === 'Quarantined' || status === 'Duplicate' || status === 'CompletedWithErrors' ? 'warning' : status === 'Failed' || status === 'Expired' ? 'danger' : 'info'
  return <i className={`status status--${tone}`}>{splitWords(status)}</i>
}

function splitWords(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function shortId(value: string) { return value.replaceAll('-', '').slice(0, 8).toUpperCase() }

type FormProcessingSnapshot = {
  health: { submitted: number; processing: number; needsAttention: number; quarantinedUploads: number; oldestPendingAt?: string }
  jobs: Array<{ jobType: string; jobId: string; formId: string; formName: string; status: string; stage: string; attempt: number; errorCode?: string; updatedAt: string }>
}
function Metric({ label, value, warning }: { label: string; value: number; warning?: boolean }) { return <div className={warning ? 'is-warning' : ''}><span>{warning && <AlertTriangle size={14} />}{label}</span><strong>{value}</strong></div> }
