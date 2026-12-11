import { useEffect, useRef, useState } from 'react'
import type { DocumentManifest } from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { DocumentDetailsContent, type MetadataDraft } from './DocumentInspector'

// A preview owns a separate session: cancelling it cannot release another viewer's lock.
export function PreviewMetadataEditor({ manifest, onSaved }: {
  manifest: DocumentManifest
  onSaved: (manifest: DocumentManifest) => void
}) {
  const { api } = useWorkspace()
  const documentId = manifest.document.documentId
  const path = `/api/documents/${documentId}/collaboration`
  const session = useRef(crypto.randomUUID())
  const lease = useRef<string | undefined>(undefined)
  const mounted = useRef(false)
  const working = useRef(false)
  const [busy, setBusy] = useState(false)
  const [allowed, setAllowed] = useState(false)
  const [otherEditor, setOtherEditor] = useState('')
  const [leaseValid, setLeaseValid] = useState(false)
  const [draft, setDraft] = useState<MetadataDraft>()
  const [error, setError] = useState('')

  const release = async (reason = 'Cancelled') => {
    const id = lease.current
    if (!id) return
    await api.request<void>(`${path}/edit-lease/${id}`, {
      method: 'DELETE', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ sessionId: session.current, reason }),
    })
    if (lease.current === id) lease.current = undefined
  }

  useEffect(() => {
    mounted.current = true
    let disposed = false
    const reconcile = async () => {
      try {
        const [eligibility, status] = await Promise.all([
          api.get<{ allowed: boolean }>(`${path}/edit-eligibility`),
          api.get<{ activeEditor?: { sessionId: string; holderDisplayName: string } }>(path),
        ])
        if (!disposed) {
          setAllowed(eligibility.allowed)
          setOtherEditor(status.activeEditor && status.activeEditor.sessionId !== session.current
            ? status.activeEditor.holderDisplayName : '')
        }
      } catch (value) {
        if (!disposed) { setAllowed(false); setError(value instanceof Error ? value.message : 'Editing availability could not be checked.') }
      }
    }
    void reconcile()
    const poll = window.setInterval(() => void reconcile(), 15_000)
    const heartbeat = window.setInterval(async () => {
      const id = lease.current
      if (!id || working.current) return
      try {
        await api.putJson(`${path}/edit-lease/${id}/heartbeat`, { sessionId: session.current })
      } catch (value) {
        if (!disposed && lease.current === id) {
          setLeaseValid(false)
          setError(`Editing paused because the lock could not be renewed. Cancel and retry. ${value instanceof Error ? value.message : ''}`)
        }
      }
    }, 30_000)
    return () => {
      disposed = true
      mounted.current = false
      window.clearInterval(poll)
      window.clearInterval(heartbeat)
      // In-flight acquisition/save releases its own lease when it finishes.
      if (!working.current) void release().catch(() => undefined)
    }
  }, [api, path])

  useEffect(() => {
    const warn = (event: BeforeUnloadEvent) => {
      if (draft?.changed) { event.preventDefault(); event.returnValue = '' }
    }
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [draft?.changed])

  const begin = async () => {
    if (working.current || !allowed || otherEditor) return false
    working.current = true; setBusy(true); setError('')
    try {
      const acquisition = await api.postJson<{ outcome: string; lease: { leaseId: string } }>(`${path}/edit-lease`, {
        sessionId: session.current, baseDocumentVersionId: manifest.version.versionId,
      })
      if (acquisition.outcome === 'HeldByAnotherSession') throw new Error('Another session is editing this document.')
      lease.current = acquisition.lease.leaseId
      if (!mounted.current) { await release(); return false }
      setLeaseValid(true)
      return true
    } catch (value) {
      if (mounted.current) setError(value instanceof Error ? value.message : 'Could not acquire the edit lock.')
      return false
    } finally { working.current = false; if (mounted.current) setBusy(false) }
  }

  const cancel = async () => {
    if (working.current) return
    working.current = true; setBusy(true)
    try {
      await release()
      setDraft(undefined); setLeaseValid(false); setError('')
    } finally { working.current = false; if (mounted.current) setBusy(false) }
  }

  const save = async () => {
    if (working.current || !lease.current || !leaseValid || !allowed || !draft?.changed) return
    working.current = true; setBusy(true); setError('')
    try {
      const saved = await api.request<DocumentManifest>(`/api/documents/${documentId}/metadata`, {
        method: 'PUT', headers: {
          'Content-Type': 'application/json', 'X-Document-Edit-Lease-Id': lease.current,
          'X-Document-Session-Id': session.current,
        },
        body: JSON.stringify({ expectedDocumentRowVersion: manifest.document.rowVersion, values: draft.submittedValues }),
      })
      if (mounted.current) { onSaved(saved); setDraft(current => current ? { ...current, changed: false } : current) }
      await release('Saved')
      if (mounted.current) { setDraft(undefined); setLeaseValid(false) }
    } catch (value) {
      if (mounted.current) setError(value instanceof Error ? value.message : 'Metadata could not be saved.')
    } finally {
      working.current = false
      if (mounted.current) setBusy(false)
      else void release().catch(() => undefined)
    }
  }

  return <form className="preview-metadata-editor" onSubmit={event => { event.preventDefault(); void save() }}>
    <DocumentDetailsContent metadataOnly documentId={documentId} manifest={manifest} loading={false}
      canEdit={allowed && (!draft || (leaseValid && !otherEditor))} disabled={busy || (!draft && Boolean(otherEditor))}
      onBegin={begin} onCancel={cancel} draft={draft} onDraft={setDraft}
      saveAction={draft && <button type="submit" className="button button--small" disabled={busy || !allowed || !leaseValid || !draft.changed}>Save</button>} />
    {otherEditor && <p className="muted">{otherEditor} is editing this document.</p>}
    {error && <p className="form-error" role="alert">{error}</p>}
  </form>
}
