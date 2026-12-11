import type { DocumentContentItem } from '../types'

export interface PendingFile {
  file: File
  item: DocumentContentItem
}

export function createPendingFile(file: File, documentId: string, documentVersionId: string): PendingFile {
  const id = crypto.randomUUID()
  const now = new Date().toISOString()
  return { file, item: {
    contentItemId: id, documentId, contentItemVersionId: id, documentVersionId, artifactId: id,
    name: file.name, mediaType: file.type || 'application/octet-stream', sizeBytes: file.size,
    plaintextSha256: '', ordinal: 0, status: 'Pending', versionNumber: 0, createdAt: now, updatedAt: now,
  } }
}

export function pendingFileForm(pending: PendingFile, metadataOnly = false): FormData {
  const form = new FormData()
  if (metadataOnly) {
    form.append('name', pending.file.name)
    form.append('mediaType', pending.item.mediaType)
    form.append('size', String(pending.file.size))
  } else form.append('file', pending.file)
  return form
}

export function appendPendingFile(form: FormData, pending: PendingFile, index: number,
  draft?: { blob: Blob; fileName: string }) {
  form.append('pendingContentItemId', pending.item.contentItemId)
  form.append('files', draft?.blob ?? pending.file, draft?.fileName ?? pending.file.name)
  if (draft && /\.pdf$/i.test(draft.fileName) && !/\.pdf$/i.test(pending.file.name))
    form.append(`originalSource_${index}`, pending.file)
}
