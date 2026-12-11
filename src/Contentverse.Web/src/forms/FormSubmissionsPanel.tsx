import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, CheckCircle2, ExternalLink, FileText, LoaderCircle, RefreshCw, RotateCcw, Search } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { useWorkspace } from '../workspace/workspace-context'

type SubmissionStatus = 'Draft' | 'Submitted' | 'Processing' | 'Completed' | 'NeedsAttention' | 'Expired'
type SubmissionSummary = {
  submissionId: string; formId: string; formName: string; formVersionNumber: number
  status: SubmissionStatus; submissionReference: string; verifiedEmail?: string
  uploadCount: number; uploadBytes: number; finalizationAttempts: number
  finalizationErrorCode?: string; documentId?: string; submittedAt?: string
  completedAt?: string; updatedAt: string; rowVersion: number
}
type SubmissionDetail = {
  submission: SubmissionSummary; publicationId: string; formVersionId: string
  documentVersionId?: string; destinationFolderId?: string; createdAt: string
  expiresAt: string; stagingCleanedAt?: string
  uploads: Array<{ uploadId: string; fileName: string; fieldKey: string; mediaType: string; declaredSizeBytes: number; status: string }>
  timeline: Array<{ eventType: string; title: string; detail?: string; actor?: string; occurredAt: string }>
}

export function FormSubmissionsPanel({ formId, canRetry }: { formId: string; canRetry: boolean }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [search, setSearch] = useState('')
  const [status, setStatus] = useState<'All' | SubmissionStatus>('All')
  const [selectedId, setSelectedId] = useState('')
  const [note, setNote] = useState('')
  const query = useQuery({
    queryKey: ['form-submissions', formId, status],
    queryFn: ({ signal }) => workspace.api.get<SubmissionSummary[]>(`/api/forms/submissions?formId=${formId}${status === 'All' ? '' : `&status=${status}`}&limit=500`, signal),
    refetchInterval: 5000,
  })
  const detail = useQuery({
    queryKey: ['form-submission', selectedId],
    queryFn: ({ signal }) => workspace.api.get<SubmissionDetail>(`/api/forms/submissions/${selectedId}`, signal),
    enabled: Boolean(selectedId),
    refetchInterval: selectedId ? 5000 : false,
  })
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ['form-submissions', formId] })
    if (selectedId) await queryClient.invalidateQueries({ queryKey: ['form-submission', selectedId] })
  }
  const retry = useMutation({
    mutationFn: () => workspace.api.postJson<SubmissionDetail>(`/api/forms/submissions/${selectedId}/retry`, { rowVersion: detail.data?.submission.rowVersion, note: note || null }),
    onSuccess: async () => { setNote(''); await refresh() },
  })
  const resolve = useMutation({
    mutationFn: () => workspace.api.postJson<SubmissionDetail>(`/api/forms/submissions/${selectedId}/resolve-committed`, { rowVersion: detail.data?.submission.rowVersion, note: note || null }),
    onSuccess: async () => { setNote(''); await refresh() },
  })
  const rows = useMemo(() => {
    const value = search.trim().toLowerCase()
    return (query.data || []).filter(item => !value || [item.submissionReference, item.verifiedEmail,
      item.finalizationErrorCode, item.status].some(candidate => candidate?.toLowerCase().includes(value)))
  }, [query.data, search])
  const attention = detail.data?.submission.status === 'NeedsAttention'

  return <div className="form-submissions-panel">
    <div className="form-submissions-toolbar">
      <label><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search reference, email, status, or error" /></label>
      <select value={status} onChange={event => setStatus(event.target.value as typeof status)} aria-label="Submission status">
        {(['All', 'Draft', 'Submitted', 'Processing', 'Completed', 'NeedsAttention', 'Expired'] as const).map(value => <option key={value} value={value}>{split(value)}</option>)}
      </select>
      <button className="button" disabled={query.isFetching} onClick={() => void refresh()}><RefreshCw className={query.isFetching ? 'spin' : ''} size={15} />Refresh</button>
    </div>
    <div className={`form-submissions-layout${selectedId ? ' has-detail' : ''}`}>
      <section className="admin-panel form-submissions-list">
        {query.isLoading && <div className="admin-loading"><LoaderCircle className="spin" size={17} />Loading submissions...</div>}
        {query.error && <p className="form-error">Submissions could not be loaded: {query.error.message}</p>}
        {!query.isLoading && !rows.length && <div className="admin-empty"><FileText size={22} /><strong>No submissions found</strong><span>New customer submissions will appear here automatically.</span></div>}
        {rows.length > 0 && <div className="capture-active-table-wrap"><table className="capture-active-table form-submissions-table"><thead><tr><th>Reference</th><th>Status</th><th>Respondent</th><th>Files</th><th>Attempts</th><th>Updated</th></tr></thead><tbody>
          {rows.map(item => <tr key={item.submissionId} className={selectedId === item.submissionId ? 'is-selected' : ''} tabIndex={0} onClick={() => setSelectedId(item.submissionId)} onKeyDown={event => { if (event.key === 'Enter') setSelectedId(item.submissionId) }}><td><strong>{shortReference(item.submissionReference)}</strong><small>Version {item.formVersionNumber}{item.finalizationErrorCode ? ` · ${split(item.finalizationErrorCode)}` : ''}</small></td><td><Status value={item.status} /></td><td>{item.verifiedEmail || 'Anonymous'}</td><td>{item.uploadCount}</td><td>{item.finalizationAttempts}</td><td>{new Date(item.updatedAt).toLocaleString()}</td></tr>)}
        </tbody></table></div>}
      </section>
      {selectedId && <aside className="admin-panel form-submission-detail">
        {detail.isLoading && <div className="admin-loading"><LoaderCircle className="spin" size={17} />Loading details...</div>}
        {detail.error && <p className="form-error">Submission details could not be loaded: {detail.error.message}</p>}
        {detail.data && <>
          <header><div><small>Submission</small><h2>{shortReference(detail.data.submission.submissionReference)}</h2></div><Status value={detail.data.submission.status} /></header>
          <dl className="form-submission-facts">
            <div><dt>Submitted</dt><dd>{detail.data.submission.submittedAt ? new Date(detail.data.submission.submittedAt).toLocaleString() : 'Draft'}</dd></div>
            <div><dt>Respondent</dt><dd>{detail.data.submission.verifiedEmail || 'Anonymous'}</dd></div>
            <div><dt>Files</dt><dd>{detail.data.submission.uploadCount} · {formatBytes(detail.data.submission.uploadBytes)}</dd></div>
            <div><dt>Attempts</dt><dd>{detail.data.submission.finalizationAttempts}</dd></div>
          </dl>
          {detail.data.submission.finalizationErrorCode && <div className="inline-notice inline-notice--warning"><AlertTriangle size={16} /><span><strong>Needs attention</strong>{split(detail.data.submission.finalizationErrorCode)}</span></div>}
          {detail.data.submission.documentId && <Link className="button" to={`/viewer/${detail.data.submission.documentId}`}><ExternalLink size={15} />Open resulting document</Link>}
          {attention && canRetry && <section className="form-submission-actions"><label className="field"><span>Operator note <small>Optional</small></span><textarea value={note} maxLength={1000} onChange={event => setNote(event.target.value)} placeholder="Record what was checked or corrected" /></label><div><button className="button button--primary" disabled={retry.isPending || resolve.isPending} onClick={() => retry.mutate()}><RotateCcw size={15} />Retry finalization</button>{detail.data.submission.documentId && detail.data.documentVersionId && <button className="button" disabled={retry.isPending || resolve.isPending} onClick={() => resolve.mutate()}><CheckCircle2 size={15} />Acknowledge committed document</button>}</div>{(retry.error || resolve.error) && <p className="form-error">{(retry.error || resolve.error)?.message}</p>}</section>}
          <section className="form-submission-section"><h3>Supporting files</h3>{detail.data.uploads.length ? detail.data.uploads.map(file => <div className="form-submission-file" key={file.uploadId}><FileText size={15} /><span><strong>{file.fileName}</strong><small>{file.fieldKey} · {file.mediaType} · {formatBytes(file.declaredSizeBytes)}</small></span><Status value={file.status} /></div>) : <p>No supporting files.</p>}</section>
          <section className="form-submission-section"><h3>Timeline</h3><ol className="form-submission-timeline">{detail.data.timeline.map((item, index) => <li key={`${item.eventType}-${item.occurredAt}-${index}`}><span /><div><strong>{item.title}</strong>{item.detail && <p>{item.detail}</p>}<small>{new Date(item.occurredAt).toLocaleString()}{item.actor ? ` · ${item.actor}` : ''}</small></div></li>)}</ol></section>
        </>}
      </aside>}
    </div>
  </div>
}

function Status({ value }: { value: string }) {
  const tone = value === 'Completed' || value === 'Ready' ? 'success' : value === 'NeedsAttention' || value === 'Quarantined' ? 'warning' : value === 'Expired' || value === 'Rejected' ? 'danger' : 'info'
  return <i className={`status status--${tone}`}>{split(value)}</i>
}
function split(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function shortReference(value: string) { const parts = value.split('-'); return parts.length > 2 ? `${parts[0]}-${parts[1]}-${parts.at(-1)?.slice(0, 8).toUpperCase()}` : value }
function formatBytes(value: number) { return value < 1024 ? `${value} B` : value < 1024 * 1024 ? `${(value / 1024).toFixed(1)} KB` : `${(value / 1024 / 1024).toFixed(1)} MB` }
