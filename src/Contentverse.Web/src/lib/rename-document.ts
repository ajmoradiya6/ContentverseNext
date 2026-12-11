import type { ApiClient } from './api-client'
import type { DocumentListItem, DocumentManifest } from '../types'

export async function renameDocument(api: ApiClient, document: DocumentListItem, roomId: string, name: string): Promise<DocumentListItem> {
  const sessionId = crypto.randomUUID()
  const baseDocumentVersionId = document.currentVersionId
    ?? (await api.get<DocumentManifest>(`/api/documents/${document.documentId}`)).version.versionId
  const path = `/api/documents/${document.documentId}/collaboration/edit-lease`
  const acquisition = await api.postJson<{ lease: { leaseId: string } }>(path, { sessionId, baseDocumentVersionId })
  let saved = false
  try {
    const result = await api.putWithHeaders<DocumentListItem>(`/api/repository/documents/${document.documentId}`,
      JSON.stringify({ roomId, folderId: document.folderId || null, name: name.trim(), status: document.status,
        previousStatus: document.status, rowVersion: document.rowVersion }),
      { 'Content-Type': 'application/json', 'X-Document-Edit-Lease-Id': acquisition.lease.leaseId,
        'X-Document-Session-Id': sessionId })
    saved = true
    return result
  } finally {
    // Only release this action's lease, never another viewer's session. Failed
    // release leaves the lease to expire and must not mask the rename result.
    await api.request(`${path}/${acquisition.lease.leaseId}`, { method: 'DELETE',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ sessionId, reason: saved ? 'Saved' : 'Cancelled' }),
    }).catch(() => undefined)
  }
}
