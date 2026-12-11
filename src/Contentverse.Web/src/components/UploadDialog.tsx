import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CircleDot, FileCog, FileUp, Workflow, X } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import type { AvailableDocumentType, DocumentManifest, DocumentMetadataFieldDefinition } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function UploadDialog({ open, onOpenChange, onCreated, folderId }: { open: boolean; onOpenChange: (open: boolean) => void; onCreated: (documentId: string) => void; folderId?: string }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [file, setFile] = useState<File | null>(null)
  const [name, setName] = useState('')
  const [comment, setComment] = useState('')
  const [documentTypeId, setDocumentTypeId] = useState('')
  const [workflowId, setWorkflowId] = useState('')
  const [metadata, setMetadata] = useState<Record<string, unknown>>({})
  const roomId = workspace.selection?.roomId
  const documentTypes = useQuery({
    queryKey: ['available-document-types', workspace.selection?.tenantId, roomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(`/api/document-types?roomId=${roomId}`, signal),
    enabled: open && Boolean(roomId),
  })
  const selectedType = documentTypes.data?.find(item => item.documentTypeId === documentTypeId)
  const selectedWorkflow = selectedType?.workflows.find(item => item.workflowId === workflowId)

  useEffect(() => {
    if (!open) { setFile(null); setName(''); setComment(''); setDocumentTypeId(''); setWorkflowId(''); setMetadata({}) }
  }, [open])

  const selectDocumentType = (id: string) => {
    setDocumentTypeId(id)
    setWorkflowId('')
    const selected = documentTypes.data?.find(item => item.documentTypeId === id)
    setMetadata(Object.fromEntries((selected?.fields || []).flatMap(field => {
      const value = initialValue(field)
      return value === undefined ? [] : [[field.fieldKey, value]]
    })))
  }

  const upload = useMutation({
    mutationFn: async () => {
      if (!file || !workspace.selection?.roomId) throw new Error('A file and room are required.')
      const form = new FormData()
      form.append('file', file)
      form.append('roomId', workspace.selection.roomId)
      if (folderId) form.append('folderId', folderId)
      form.append('name', name.trim() || file.name)
      form.append('comment', comment.trim())
      form.append('documentTypeId', documentTypeId)
      form.append('workflowId', workflowId)
      form.append('metadata', JSON.stringify(metadata))
      return workspace.api.post<DocumentManifest>('/api/documents/', form)
    },
    onSuccess: async manifest => {
      await queryClient.invalidateQueries({ queryKey: ['documents'] })
      await queryClient.invalidateQueries({ queryKey: ['repository-workspace'] })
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
        <Dialog.Content className="dialog upload-dialog upload-dialog--classified">
           <div className="dialog__title-row"><div><Dialog.Title>Upload document</Dialog.Title><Dialog.Description className="dialog__description">Classify the document and create its first encrypted version in the current folder.</Dialog.Description></div><Dialog.Close className="icon-button" aria-label="Close"><X size={18} /></Dialog.Close></div>
          <form onSubmit={submit}>
            <label className={`file-drop${file ? ' has-file' : ''}`}>
              <FileUp size={24} />
              <strong>{file?.name || 'Choose a document'}</strong>
              <span>{file ? formatBytes(file.size) : 'PDF, Office, image, text, or supported document format'}</span>
              <input type="file" onChange={event => { const selected = event.target.files?.[0] || null; setFile(selected); if (selected) setName(selected.name) }} />
            </label>
            <label className="field"><span>Document Type</span><select value={documentTypeId} onChange={event => selectDocumentType(event.target.value)} disabled={documentTypes.isLoading}>
              <option value="">{documentTypes.isLoading ? 'Loading Document Types...' : 'Select a Document Type'}</option>
              {(documentTypes.data || []).map(item => <option key={item.documentTypeId} value={item.documentTypeId}>{item.name}</option>)}
            </select></label>
            {documentTypes.error && <p className="form-error">{documentTypes.error.message}</p>}
            {!documentTypes.isLoading && documentTypes.data?.length === 0 && <div className="upload-classification-empty"><FileCog size={17} /><span><strong>No Document Types available</strong><small>Ask an administrator to activate a Document Type for this room.</small></span></div>}
            {selectedType && <section className="upload-metadata-fields">
              <p role="status">{selectedType.allowMultipleFiles
                ? 'Multiple files allowed: upload the first file now. You can add supporting files to this document later.'
                : 'Single file only: this Document Type does not allow additional supporting files.'}</p>
              <div><span><FileCog size={15} /></span><p><strong>{selectedType.name}</strong><small>{selectedType.description || 'Enter the metadata defined for this Document Type.'}</small></p></div>
              <label className="field upload-workflow-choice"><span>Workflow</span><select value={workflowId} onChange={event => setWorkflowId(event.target.value)}>
                <option value="">Select workflow handling</option>
                <option value="none">No workflow</option>
                {selectedType.workflows.map(workflow => <option key={workflow.workflowId} value={workflow.workflowId}>{workflow.workflowName} · {workflow.triggerMode}</option>)}
              </select><small>Choose one assigned workflow for this document, or explicitly continue without workflow.</small></label>
              {selectedWorkflow && <div className="upload-workflow-summary">
                <span><Workflow size={15} /></span>
                <p><strong>{selectedWorkflow.workflowName}</strong><small><CircleDot size={11} />{selectedWorkflow.triggerSummary}</small></p>
                <i className="status status--info">{selectedWorkflow.triggerMode}</i>
              </div>}
              {workflowId === 'none' && <div className="upload-workflow-summary upload-workflow-summary--none"><span><Workflow size={15} /></span><p><strong>No workflow</strong><small>This document will be created without workflow routing.</small></p></div>}
              <div className="upload-metadata-grid">{selectedType.fields.map(field => <MetadataInput key={field.fieldId} field={field} value={metadata[field.fieldKey]} onChange={value => setMetadata(current => ({ ...current, [field.fieldKey]: value }))} />)}</div>
            </section>}
            <label className="field"><span>Document name</span><input value={name} onChange={event => setName(event.target.value)} maxLength={255} /></label>
            <label className="field"><span>Version comment <small>Optional</small></span><textarea value={comment} onChange={event => setComment(event.target.value)} rows={3} maxLength={500} /></label>
            {upload.error && <p className="form-error">{upload.error.message}</p>}
            <div className="dialog__actions"><Dialog.Close className="button" type="button">Cancel</Dialog.Close><button className="button button--primary" disabled={!file || !documentTypeId || !workflowId || upload.isPending} type="submit">{upload.isPending ? 'Uploading...' : 'Upload document'}</button></div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function MetadataInput({ field, value, onChange }: {
  field: Omit<DocumentMetadataFieldDefinition, 'isRetired'>
  value: unknown
  onChange: (value: unknown) => void
}) {
  const label = <span><span className="metadata-label-name">{field.label}{field.isRequired && <b aria-label="Required">*</b>}</span><small>{field.isRequired ? 'Required' : 'Optional'}</small></span>
  if (field.fieldType === 'AutoSequence') {
    return <label className="field upload-metadata-field">{label}<input value="Generated automatically" disabled />{field.helpText && <small>{field.helpText}</small>}</label>
  }
  if (field.fieldType === 'Checkbox') {
    return <label className="upload-metadata-checkbox"><input type="checkbox" checked={Boolean(value)} onChange={event => onChange(event.target.checked)} /><span><strong>{field.label}</strong>{field.helpText && <small>{field.helpText}</small>}</span></label>
  }
  if (field.fieldType === 'Select') {
    return <label className="field upload-metadata-field">{label}<select value={String(value ?? '')} onChange={event => onChange(event.target.value)}><option value="">Select</option>{field.options.map(option => <option key={option}>{option}</option>)}</select>{field.helpText && <small>{field.helpText}</small>}</label>
  }
  if (field.fieldType === 'MultiSelect') {
    const selected = Array.isArray(value) ? value.map(String) : []
    return <label className="field upload-metadata-field">{label}<select multiple value={selected} onChange={event => onChange(Array.from(event.target.selectedOptions, option => option.value))}>{field.options.map(option => <option key={option}>{option}</option>)}</select>{field.helpText && <small>{field.helpText}</small>}</label>
  }
  if (field.fieldType === 'MultilineText') {
    return <label className="field upload-metadata-field upload-metadata-field--wide">{label}<textarea rows={3} value={String(value ?? '')} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
  }
  const type = field.isSensitive ? 'password'
    : field.fieldType === 'Number' || field.fieldType === 'Currency' ? 'number'
    : field.fieldType === 'Date' ? 'date'
      : field.fieldType === 'DateTime' ? 'datetime-local'
        : field.fieldType === 'Email' ? 'email'
          : 'text'
  return <label className="field upload-metadata-field">{label}<input type={type} step={field.fieldType === 'Number' || field.fieldType === 'Currency' ? 'any' : undefined} value={String(value ?? '')} onChange={event => onChange(event.target.value)} />{field.helpText && <small>{field.helpText}</small>}</label>
}

function initialValue(field: Omit<DocumentMetadataFieldDefinition, 'isRetired'>) {
  if (field.defaultValue == null) return field.fieldType === 'Checkbox' ? false : undefined
  if (field.fieldType === 'Checkbox') return field.defaultValue.toLowerCase() === 'true'
  if (field.fieldType === 'MultiSelect') return field.defaultValue.split(',').map(item => item.trim()).filter(Boolean)
  return field.defaultValue
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / 1024 / 1024).toFixed(1)} MB`
}
