import * as Dialog from '@radix-ui/react-dialog'
import { useQuery } from '@tanstack/react-query'
import { CheckCircle2, Eye, History, RefreshCw, X, XCircle } from 'lucide-react'
import { useState } from 'react'
import { AppShell } from '../components/AppShell'
import type { AuditEventRecord } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function AuditTrailPage() {
  const workspace = useWorkspace()
  const [selected, setSelected] = useState<AuditEventRecord>()
  const audit = useQuery({
    queryKey: ['saas-audit'],
    queryFn: ({ signal }) => workspace.api.get<AuditEventRecord[]>('/admin/saas/audit?limit=200', signal),
  })
  return <AppShell pageTitle="Audit Trail" showDocumentTools={false}>
    <section className="access-page">
      <div className="page-heading access-page__heading"><div><h1>Audit Trail</h1><p>Security, membership, room, billing, and document activity</p></div><button className="button" onClick={() => void audit.refetch()}><RefreshCw size={16} />Refresh</button></div>
      <section className="admin-panel admin-panel--table">
        <div className="audit-table">
          <div className="audit-table__head"><span>Result</span><span>Activity</span><span>Target</span><span>Actor</span><span>Time</span><span>Details</span></div>
          {audit.data?.map(event => <div key={event.auditEventId}><span>{event.succeeded ? <CheckCircle2 className="success-icon" size={17} /> : <XCircle className="danger-icon" size={17} />}</span><span><strong>{event.action.replaceAll('.', ' ')}</strong><small>{event.failureReason}</small></span><span>{event.entityType}{event.entityId ? ` / ${event.entityId}` : ''}</span><span>{event.userId || 'System'}</span><time>{new Date(event.occurredAt).toLocaleString()}</time><button className="icon-button" disabled={!Object.keys(event.metadata).length} onClick={() => setSelected(event)} aria-label={`View details for ${event.action}`}><Eye size={15} /></button></div>)}
          {!audit.isLoading && !audit.data?.length && <div className="admin-empty"><History size={23} /><strong>No audit events</strong></div>}
        </div>
      </section>
    </section>
    <AuditDetailDialog event={selected} onOpenChange={open => { if (!open) setSelected(undefined) }} />
  </AppShell>
}

function AuditDetailDialog({ event, onOpenChange }: {
  event?: AuditEventRecord
  onOpenChange: (open: boolean) => void
}) {
  const before = prettyJson(event?.metadata.beforeDefinition)
  const after = prettyJson(event?.metadata.afterDefinition)
  const summary = Object.entries(event?.metadata || {})
    .filter(([key]) => key !== 'beforeDefinition' && key !== 'afterDefinition')
  return <Dialog.Root open={Boolean(event)} onOpenChange={onOpenChange}><Dialog.Portal>
    <Dialog.Overlay className="dialog-overlay" />
    <Dialog.Content className="dialog audit-detail-dialog">
      <div className="dialog__title-row">
        <div><Dialog.Title>Audit event details</Dialog.Title><Dialog.Description className="dialog__description">{event?.action.replaceAll('.', ' ')} · {event ? new Date(event.occurredAt).toLocaleString() : ''}</Dialog.Description></div>
        <Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close>
      </div>
      {summary.length > 0 && <dl className="audit-detail-summary">
        {summary.map(([key, value]) => <div key={key}><dt>{key.replace(/([A-Z])/g, ' $1')}</dt><dd>{value}</dd></div>)}
      </dl>}
      {(before || after) && <div className="audit-definition-comparison">
        <section><strong>Before</strong><pre>{before || 'No previous definition'}</pre></section>
        <section><strong>After</strong><pre>{after || 'No resulting definition'}</pre></section>
      </div>}
    </Dialog.Content>
  </Dialog.Portal></Dialog.Root>
}

function prettyJson(value?: string) {
  if (!value || value === 'null') return undefined
  try {
    return JSON.stringify(JSON.parse(value), null, 2)
  } catch {
    return value
  }
}
