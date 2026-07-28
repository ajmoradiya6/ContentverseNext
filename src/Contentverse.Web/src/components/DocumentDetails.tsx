import { Download, ExternalLink, FileText, Route, ShieldCheck, X } from 'lucide-react'
import { useState } from 'react'
import type { DocumentListItem, DocumentManifest, ViewerRouteDecision } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type DetailTab = 'metadata' | 'version' | 'artifacts'

export function DocumentDetails({ item, manifest, loading, onClose }: { item: DocumentListItem; manifest?: DocumentManifest; loading: boolean; onClose: () => void }) {
  const workspace = useWorkspace()
  const [tab, setTab] = useState<DetailTab>('metadata')
  const [routeDecision, setRouteDecision] = useState<ViewerRouteDecision | null>(null)
  const [actionError, setActionError] = useState('')
  const [opening, setOpening] = useState(false)
  const original = manifest?.artifacts.find(value => value.artifactType === 'Original') || manifest?.artifacts[0]

  const download = async (openInBrowser: boolean) => {
    if (!manifest || !original) return
    const placeholder = openInBrowser ? window.open('', '_blank') : null
    try {
      const blob = await workspace.api.download(`/api/documents/${manifest.document.documentId}/artifacts/${original.artifactId}/content`)
      const url = URL.createObjectURL(blob)
      if (placeholder) placeholder.location.href = url
      else {
        const anchor = document.createElement('a')
        anchor.href = url
        anchor.download = original.originalFileName
        anchor.click()
      }
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } catch (error) {
      placeholder?.close()
      setActionError(error instanceof Error ? error.message : 'Document download failed.')
    }
  }

  const open = async () => {
    if (!manifest || !original) return
    setOpening(true)
    setActionError('')
    try {
      const decision = await workspace.api.postJson<ViewerRouteDecision>(`/api/documents/${manifest.document.documentId}/viewer-route`, {
        operation: 'View',
        versionId: manifest.version.versionId,
        artifactId: original.artifactId,
        deploymentId: workspace.bootstrap?.rooms.find(room => room.roomId === workspace.selection?.roomId)?.deploymentId,
      })
      setRouteDecision(decision)
      if (decision.allowed) await download(true)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Viewer routing failed.')
    } finally {
      setOpening(false)
    }
  }

  const downloadArtifact = async (artifactId: string, fileName: string) => {
    setActionError('')
    try {
      const blob = await workspace.api.download(`/api/documents/${item.documentId}/artifacts/${artifactId}/content`)
      const url = URL.createObjectURL(blob)
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = fileName
      anchor.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    } catch (error) {
      setActionError(error instanceof Error ? error.message : 'Document download failed.')
    }
  }

  return (
    <aside className="document-details" aria-label="Document details">
      <header className="document-details__header">
        <span className="file-icon file-icon--large"><FileText size={20} /></span>
        <div><strong title={item.name}>{item.name}</strong><small>Version {versionLabel(item)}</small></div>
        <button className="icon-button" onClick={onClose} aria-label="Close details"><X size={18} /></button>
      </header>
      <div className="document-details__actions">
        <button className="button button--primary" onClick={() => void open()} disabled={loading || !original || opening}><ExternalLink size={16} />{opening ? 'Routing...' : 'Open'}</button>
        <button className="button" onClick={() => void download(false)} disabled={loading || !original}><Download size={16} />Download</button>
      </div>
      {routeDecision && <div className="route-decision"><Route size={16} /><span><strong>{routeDecision.provider}</strong><small>{routeDecision.reasonCode}</small></span></div>}
      {actionError && <p className="form-error document-details__error">{actionError}</p>}
      <div className="tabs" role="tablist">
        <button role="tab" aria-selected={tab === 'metadata'} className={tab === 'metadata' ? 'is-active' : ''} onClick={() => setTab('metadata')}>Metadata</button>
        <button role="tab" aria-selected={tab === 'version'} className={tab === 'version' ? 'is-active' : ''} onClick={() => setTab('version')}>Version</button>
        <button role="tab" aria-selected={tab === 'artifacts'} className={tab === 'artifacts' ? 'is-active' : ''} onClick={() => setTab('artifacts')}>Files</button>
      </div>
      <div className="document-details__body">
        {loading && <DetailsSkeleton />}
        {!loading && tab === 'metadata' && <dl className="metadata-list">
          <Row label="Name" value={manifest?.document.name || item.name} />
          <Row label="Status" value={manifest?.document.status || item.status} />
          <Row label="Content type" value={manifest?.document.contentType || item.contentType} />
          <Row label="Size" value={formatBytes(manifest?.document.sizeBytes || item.sizeBytes)} />
          <Row label="Created" value={formatDate(manifest?.document.createdAt || item.createdAt)} />
          <Row label="Document ID" value={item.documentId} mono />
        </dl>}
        {!loading && tab === 'version' && <div className="version-panel">
          <span className="version-panel__icon"><ShieldCheck size={20} /></span>
          <strong>Version {manifest ? `${manifest.version.versionNumber}.${manifest.version.revisionNumber}` : versionLabel(item)}</strong>
          <small>{manifest?.version.state || 'Current'}</small>
          <dl className="metadata-list">
            <Row label="Created by" value={manifest?.version.createdBy || item.modifiedBy || 'Unknown'} />
            <Row label="Created" value={formatDate(manifest?.version.createdAt || item.modifiedAt)} />
            <Row label="Comment" value={manifest?.version.comment || 'No version comment'} />
          </dl>
        </div>}
        {!loading && tab === 'artifacts' && <div className="artifact-list">
          {!manifest?.artifacts.length && <p className="muted">No available document files.</p>}
          {manifest?.artifacts.map(artifact => (
            <button key={artifact.artifactId} onClick={() => void downloadArtifact(artifact.artifactId, artifact.originalFileName)}>
              <span className="file-icon"><FileText size={16} /></span><span><strong>{artifact.originalFileName}</strong><small>{artifact.artifactType} - {formatBytes(artifact.sizeBytes)}</small></span><Download size={15} />
            </button>
          ))}
        </div>}
      </div>
    </aside>
  )
}

function Row({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) {
  return <div><dt>{label}</dt><dd className={mono ? 'mono' : ''}>{value}</dd></div>
}

function DetailsSkeleton() {
  return <div className="details-skeleton">{Array.from({ length: 6 }, (_, index) => <span key={index} />)}</div>
}

function versionLabel(item: DocumentListItem) {
  return item.versionNumber ? `${item.versionNumber}.${item.revisionNumber || 0}` : '-'
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`
  return `${(value / 1024 / 1024 / 1024).toFixed(1)} GB`
}

function formatDate(value: string) {
  return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value))
}
