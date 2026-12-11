import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, Database, Image, Images, RefreshCw, RotateCw } from 'lucide-react'
import { AppShell } from '../components/AppShell'
import { useWorkspace } from '../workspace/workspace-context'

interface ThumbnailFailure { jobId: string; fileName: string; attempts: number; errorCode?: string; errorMessage?: string; updatedAt: string }
interface ThumbnailHealth {
  eligibleContentCount: number; persistedThumbnailCount: number; missingThumbnailCount: number
  queuedCount: number; processingCount: number; retryingCount: number; deadLetteredCount: number
  storedBytes: number; sampledAt: string; recentFailures: ThumbnailFailure[]
}
interface BackfillResult { queuedCount: number; requestedLimit: number; priority: number }

export function ThumbnailOperationsPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const health = useQuery({
    queryKey: ['thumbnail-operations-health'],
    queryFn: ({ signal }) => workspace.api.get<ThumbnailHealth>('/admin/thumbnail-operations/health', signal),
    refetchInterval: 15_000,
  })
  const backfill = useMutation({
    mutationFn: () => workspace.api.postJson<BackfillResult>('/admin/thumbnail-operations/backfill', { limit: 200 }),
    onSuccess: async () => queryClient.invalidateQueries({ queryKey: ['thumbnail-operations-health'] }),
  })
  const value = health.data
  const coverage = value?.eligibleContentCount ? Math.round(value.persistedThumbnailCount / value.eligibleContentCount * 100) : 100
  return <AppShell pageTitle="Thumbnail Processing" showDocumentTools={false}>
    <section className="access-page thumbnail-operations-page">
      <div className="page-heading access-page__heading"><div><h1>Thumbnail Processing</h1><p>Preview coverage and encrypted derived-file health</p></div>
        <button className="button" disabled={health.isFetching} onClick={() => void health.refetch()}><RefreshCw className={health.isFetching ? 'spin' : ''} size={15} />Refresh</button></div>
      <div className="metric-strip thumbnail-metrics">
        <div className="metric"><span><Images size={17} /></span><div><small>Preview coverage</small><strong>{value ? `${coverage}%` : '-'}</strong><p>{value ? `${value.persistedThumbnailCount} of ${value.eligibleContentCount} current files` : 'Loading coverage'}</p></div></div>
        <div className="metric"><span><RotateCw size={17} /></span><div><small>Queued / processing</small><strong>{value ? value.queuedCount + value.processingCount : '-'}</strong><p>{value ? `${value.retryingCount} retrying` : 'Loading queue'}</p></div></div>
        <div className="metric"><span><AlertTriangle size={17} /></span><div><small>Needs attention</small><strong>{value?.deadLetteredCount ?? '-'}</strong><p>Dead-lettered after three attempts</p></div></div>
        <div className="metric"><span><Database size={17} /></span><div><small>Encrypted storage</small><strong>{value ? formatBytes(value.storedBytes) : '-'}</strong><p>Low-resolution WebP artifacts</p></div></div>
      </div>
      {health.error && <p className="form-error">Thumbnail health could not be loaded: {health.error.message}</p>}
      <section className="admin-panel thumbnail-backfill-panel">
        <div><span className="thumbnail-backfill-panel__icon"><Image size={20} /></span><div><h2>Older-file backfill</h2><p>Queue up to 200 missing current-file previews as low-priority work. Uploads and viewer requests continue first.</p></div></div>
        <button className="button button--primary" disabled={backfill.isPending || !value?.missingThumbnailCount} onClick={() => backfill.mutate()}><RotateCw className={backfill.isPending ? 'spin' : ''} size={15} />{backfill.isPending ? 'Queuing' : 'Queue next 200'}</button>
      </section>
      {backfill.data && <p className="form-success">Queued {backfill.data.queuedCount} missing thumbnail{backfill.data.queuedCount === 1 ? '' : 's'} for background processing.</p>}
      {backfill.error && <p className="form-error">Backfill could not be queued: {backfill.error.message}</p>}
      <section className="admin-panel admin-panel--table thumbnail-failures">
        <div className="thumbnail-failures__heading"><div><h2>Recent failures</h2><p>Only jobs requiring administrator attention are shown.</p></div><i className={`status ${value?.deadLetteredCount ? 'status--danger' : 'status--success'}`}>{value?.deadLetteredCount ? `${value.deadLetteredCount} open` : 'Healthy'}</i></div>
        <div className="thumbnail-failures__head"><span>File</span><span>Error</span><span>Attempts</span><span>Updated</span></div>
        {value?.recentFailures.map(failure => <div className="thumbnail-failures__row" key={failure.jobId}><span><strong>{failure.fileName}</strong><small>{failure.jobId}</small></span><span>{failure.errorMessage || failure.errorCode || 'Generation failed'}</span><span>{failure.attempts}</span><span>{new Date(failure.updatedAt).toLocaleString()}</span></div>)}
        {value && !value.recentFailures.length && <div className="admin-empty"><Images size={24} /><strong>No thumbnail failures</strong><span>Background preview generation is healthy.</span></div>}
      </section>
      {value && <p className="thumbnail-sampled">Last sampled {new Date(value.sampledAt).toLocaleString()}</p>}
    </section>
  </AppShell>
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  const units = ['KB', 'MB', 'GB', 'TB']
  let size = value / 1024
  let unit = 0
  while (size >= 1024 && unit < units.length - 1) { size /= 1024; unit += 1 }
  return `${size.toFixed(size >= 10 ? 1 : 2)} ${units[unit]}`
}
