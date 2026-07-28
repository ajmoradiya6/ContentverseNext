import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { FileUp, X } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import type { DocumentManifest } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function UploadDialog({ open, onOpenChange, onCreated }: { open: boolean; onOpenChange: (open: boolean) => void; onCreated: (documentId: string) => void }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [file, setFile] = useState<File | null>(null)
  const [name, setName] = useState('')
  const [comment, setComment] = useState('')

  useEffect(() => {
    if (!open) { setFile(null); setName(''); setComment('') }
  }, [open])

  const upload = useMutation({
    mutationFn: async () => {
      if (!file || !workspace.selection?.roomId) throw new Error('A file and room are required.')
      const form = new FormData()
      form.append('file', file)
      form.append('roomId', workspace.selection.roomId)
      form.append('name', name.trim() || file.name)
      form.append('comment', comment.trim())
      return workspace.api.post<DocumentManifest>('/api/documents/', form)
    },
    onSuccess: async manifest => {
      await queryClient.invalidateQueries({ queryKey: ['documents'] })
      onCreated(manifest.document.documentId)
      onOpenChange(false)
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    upload.mutate()
  }

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="dialog-overlay" />
        <Dialog.Content className="dialog upload-dialog">
          <div className="dialog__title-row"><div><Dialog.Title>Upload document</Dialog.Title><Dialog.Description>Create the first encrypted version in the selected room.</Dialog.Description></div><Dialog.Close className="icon-button" aria-label="Close"><X size={18} /></Dialog.Close></div>
          <form onSubmit={submit}>
            <label className={`file-drop${file ? ' has-file' : ''}`}>
              <FileUp size={24} />
              <strong>{file?.name || 'Choose a document'}</strong>
              <span>{file ? formatBytes(file.size) : 'PDF, Office, image, text, or supported document format'}</span>
              <input type="file" onChange={event => { const selected = event.target.files?.[0] || null; setFile(selected); if (selected) setName(selected.name) }} />
            </label>
            <label className="field"><span>Document name</span><input value={name} onChange={event => setName(event.target.value)} maxLength={255} /></label>
            <label className="field"><span>Version comment <small>Optional</small></span><textarea value={comment} onChange={event => setComment(event.target.value)} rows={3} maxLength={500} /></label>
            {upload.error && <p className="form-error">{upload.error.message}</p>}
            <div className="dialog__actions"><Dialog.Close className="button" type="button">Cancel</Dialog.Close><button className="button button--primary" disabled={!file || upload.isPending} type="submit">{upload.isPending ? 'Uploading...' : 'Upload document'}</button></div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / 1024 / 1024).toFixed(1)} MB`
}
