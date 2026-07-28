import { useQuery } from '@tanstack/react-query'
import { CheckCircle2, History, RefreshCw, XCircle } from 'lucide-react'
import { AppShell } from '../components/AppShell'
import type { AuditEventRecord } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function AuditTrailPage() {
  const workspace = useWorkspace()
  const audit = useQuery({
    queryKey: ['saas-audit'],
    queryFn: ({ signal }) => workspace.api.get<AuditEventRecord[]>('/admin/saas/audit?limit=200', signal),
  })
  return <AppShell pageTitle="Audit Trail" showDocumentTools={false}>
    <section className="access-page">
      <div className="page-heading access-page__heading"><div><h1>Audit Trail</h1><p>Security, membership, room, billing, and document activity</p></div><button className="button" onClick={() => void audit.refetch()}><RefreshCw size={16} />Refresh</button></div>
      <section className="admin-panel admin-panel--table">
        <div className="audit-table">
          <div className="audit-table__head"><span>Result</span><span>Activity</span><span>Target</span><span>Actor</span><span>Time</span></div>
          {audit.data?.map(event => <div key={event.auditEventId}><span>{event.succeeded ? <CheckCircle2 className="success-icon" size={17} /> : <XCircle className="danger-icon" size={17} />}</span><span><strong>{event.action.replaceAll('.', ' ')}</strong><small>{event.failureReason}</small></span><span>{event.entityType}{event.entityId ? ` / ${event.entityId}` : ''}</span><span>{event.userId || 'System'}</span><time>{new Date(event.occurredAt).toLocaleString()}</time></div>)}
          {!audit.isLoading && !audit.data?.length && <div className="admin-empty"><History size={23} /><strong>No audit events</strong></div>}
        </div>
      </section>
    </section>
  </AppShell>
}
