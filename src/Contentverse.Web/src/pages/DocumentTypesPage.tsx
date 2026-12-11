import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Archive, ArrowDown, ArrowLeft, ArrowUp, Boxes, Check, CheckCircle2, ChevronDown, ChevronRight,
  CircleDot, FileCog, Files, FormInput, Plus, RefreshCw, RotateCcw,
  Save, Search, ShieldCheck, Trash2, Workflow, X,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { ComponentType } from 'react'
import { AppShell } from '../components/AppShell'
import type {
  DocumentFieldUniquenessScope,
  DocumentMetadataFieldDefinition,
  DocumentMetadataFieldType,
  DocumentTypeDefinition,
  DocumentTypeRoomScope,
  DocumentTypeSummary,
  SaveDocumentTypeDraftRequest,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type EditorSection = 'details' | 'rooms' | 'fields' | 'review'
type DraftField = DocumentMetadataFieldDefinition & { clientId: string }
type Draft = Omit<SaveDocumentTypeDraftRequest, 'fields'> & { fields: DraftField[] }

const fieldTypes: { value: DocumentMetadataFieldType; label: string }[] = [
  { value: 'Text', label: 'Text' },
  { value: 'MultilineText', label: 'Long text' },
  { value: 'Number', label: 'Number' },
  { value: 'Currency', label: 'Currency' },
  { value: 'Date', label: 'Date' },
  { value: 'DateTime', label: 'Date and time' },
  { value: 'Select', label: 'Single select' },
  { value: 'MultiSelect', label: 'Multi-select' },
  { value: 'Checkbox', label: 'Checkbox' },
  { value: 'Email', label: 'Email address' },
  { value: 'User', label: 'User' },
  { value: 'AutoSequence', label: 'Automatic sequence' },
]

const emptyDraft = (): Draft => ({
  typeCode: '',
  name: '',
  description: '',
  iconKey: 'file',
  roomScope: 'AllRooms',
  namingPattern: '',
  allowMultipleFiles: true,
  maximumDocumentSizeBytes: undefined,
  roomIds: [],
  fields: [],
})

export function DocumentTypesPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [search, setSearch] = useState('')
  const [selectedId, setSelectedId] = useState<string>()
  const [creating, setCreating] = useState(false)
  const [section, setSection] = useState<EditorSection>('details')
  const [draft, setDraft] = useState<Draft>(emptyDraft)
  const [archiveTarget, setArchiveTarget] = useState<DocumentTypeDefinition>()

  const types = useQuery({
    queryKey: ['document-types', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<DocumentTypeSummary[]>('/admin/document-types', signal),
  })
  const definition = useQuery({
    queryKey: ['document-type', selectedId],
    queryFn: ({ signal }) => workspace.api.get<DocumentTypeDefinition>(`/admin/document-types/${selectedId}`, signal),
    enabled: Boolean(selectedId),
  })
  useEffect(() => {
    if (!definition.data) return
    setDraft(toDraft(definition.data))
  }, [definition.data])

  const invalidate = async (documentTypeId?: string) => {
    await queryClient.invalidateQueries({ queryKey: ['document-types'] })
    if (documentTypeId) await queryClient.invalidateQueries({ queryKey: ['document-type', documentTypeId] })
  }
  const save = useMutation({
    mutationFn: (value: Draft) => selectedId
      ? workspace.api.putJson<DocumentTypeDefinition>(`/admin/document-types/${selectedId}/draft`, value)
      : workspace.api.postJson<DocumentTypeDefinition>('/admin/document-types', value),
    onSuccess: async saved => {
      setSelectedId(saved.documentTypeId)
      setCreating(false)
      setDraft(toDraft(saved))
      await invalidate(saved.documentTypeId)
    },
  })
  const activate = useMutation({
    mutationFn: (documentTypeId: string) =>
      workspace.api.postJson<DocumentTypeDefinition>(
        `/admin/document-types/${documentTypeId}/activate`,
        { rowVersion: definition.data?.rowVersion }),
    onSuccess: async saved => {
      setDraft(toDraft(saved))
      await invalidate(saved.documentTypeId)
    },
  })
  const archive = useMutation({
    mutationFn: (documentTypeId: string) =>
      workspace.api.postJson<DocumentTypeDefinition>(
        `/admin/document-types/${documentTypeId}/archive`,
        { rowVersion: definition.data?.rowVersion }),
    onSuccess: async saved => {
      setArchiveTarget(undefined)
      setDraft(toDraft(saved))
      await invalidate(saved.documentTypeId)
    },
  })

  const filtered = useMemo(() => {
    const value = search.trim().toLowerCase()
    if (!value) return types.data || []
    return (types.data || []).filter(item =>
      [item.name, item.typeCode, item.description, item.lifecycleStatus]
        .some(field => field?.toLowerCase().includes(value)))
  }, [search, types.data])

  const openNew = () => {
    setSelectedId(undefined)
    setCreating(true)
    setDraft(emptyDraft())
    setSection('details')
    save.reset()
  }
  const openExisting = (documentTypeId: string) => {
    setCreating(false)
    setSelectedId(documentTypeId)
    setSection('details')
    save.reset()
  }
  const closeEditor = () => {
    setCreating(false)
    setSelectedId(undefined)
    setDraft(emptyDraft())
    setSection('details')
  }

  const editing = creating || Boolean(selectedId)
  const savedDefinition = definition.data
  const isArchived = savedDefinition?.lifecycleStatus === 'Archived'
  const validation = validateDraft(draft)
  const metadataValidation = validateMetadataFields(draft.fields)

  return <AppShell pageTitle="Document Types" showDocumentTools={false}>
    <section className="access-page document-types-page">
      {!editing ? <>
        <div className="page-heading access-page__heading">
          <div><h1>Document Types</h1><p>Define how documents are classified, indexed, and made available to rooms</p></div>
          <div className="heading-actions">
            <button className="button" onClick={() => void types.refetch()} disabled={types.isFetching}><RefreshCw size={16} className={types.isFetching ? 'spin' : ''} />Refresh</button>
            <button className="button button--primary" onClick={openNew}><Plus size={16} />New document type</button>
          </div>
        </div>

        <section className="room-summary-strip" aria-label="Document type overview">
          <Metric icon={Files} label="Document types" value={types.data?.length} />
          <Metric icon={CheckCircle2} label="Active" value={types.data?.filter(item => item.lifecycleStatus === 'Active').length} />
          <Metric icon={FileCog} label="Drafts" value={types.data?.filter(item => item.lifecycleStatus === 'DraftOnly').length} />
          <Metric icon={FormInput} label="Metadata fields" value={types.data?.reduce((total, item) => total + item.fieldCount, 0)} />
        </section>

        <section className="admin-panel document-type-list-panel">
          <div className="admin-panel__header">
            <div><h2>Organization document types</h2><p>Each type has one current definition. Changes are preserved in the audit trail.</p></div>
            <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search document types" aria-label="Search document types" /></label>
          </div>
          {types.error && <div className="inline-error">{types.error.message}</div>}
          <div className="document-type-table">
            <div className="document-type-table__head">
              <span>Document type</span><span>Availability</span><span>Fields</span><span>Status</span><span>Updated</span><span />
            </div>
            {types.isLoading
              ? <div className="admin-loading">Loading document types...</div>
              : filtered.length
                ? filtered.map(item => <button className="document-type-table__row" key={item.documentTypeId} onClick={() => openExisting(item.documentTypeId)}>
                    <span className="document-type-name"><i><FileCog size={17} /></i><span><strong>{item.name}</strong><small>{item.description || item.typeCode}</small></span></span>
                    <span>{scopeLabel(item.roomScope, item.roomCount)}</span>
                    <span>{item.fieldCount}</span>
                    <span><i className={`status ${statusClass(item.lifecycleStatus)}`}>{statusLabel(item)}</i></span>
                    <span>{formatDate(item.updatedAt)}</span>
                    <span><ChevronRight size={16} /></span>
                  </button>)
                : <div className="admin-empty document-type-empty"><FileCog size={25} /><strong>{search ? 'No document types match your search' : 'No document types yet'}</strong><span>{search ? 'Try a different name, code, or status.' : 'Create a type to define document metadata and room availability.'}</span>{!search && <button className="button button--primary" onClick={openNew}><Plus size={15} />New document type</button>}</div>}
          </div>
        </section>
      </> : <>
        <div className="page-heading document-type-editor-heading">
          <div className="document-type-title">
            <button className="icon-button" onClick={closeEditor} aria-label="Back to document types"><ArrowLeft size={18} /></button>
            <span><h1>{draft.name || 'New document type'}</h1><p>{selectedId ? `${draft.typeCode} - ${savedDefinition ? lifecycleLabel(savedDefinition.lifecycleStatus) : 'Loading'}` : 'Create a governed document definition'}</p></span>
          </div>
          <div className="heading-actions">
            {!isArchived && savedDefinition && <button className="button" onClick={() => setArchiveTarget(savedDefinition)}><Archive size={15} />Archive</button>}
            <button className="button" disabled={isArchived || save.isPending || Boolean(validation)} onClick={() => save.mutate(normalizeDraft(draft))}><Save size={15} />{selectedId ? 'Save changes' : 'Save'}</button>
            <button className="button button--primary" disabled={isArchived || !selectedId || savedDefinition?.lifecycleStatus !== 'DraftOnly' || !draft.rowVersion || save.isPending || activate.isPending} onClick={() => selectedId && activate.mutate(selectedId)}><Check size={15} />Activate</button>
          </div>
        </div>

        {(save.error || activate.error) && <div className="inline-error">{(save.error || activate.error)?.message}</div>}
        {isArchived && <div className="inline-notice">This document type is archived and retained as a read-only audited record.</div>}
        <nav className="document-type-steps app-tabs" aria-label="Document type editor">
          <Step active={section === 'details'} complete={Boolean(draft.name && draft.typeCode)} label="Details" icon={FileCog} onClick={() => setSection('details')} />
          <Step active={section === 'rooms'} complete={draft.roomScope !== 'SelectedRooms' || draft.roomIds.length > 0} label="Room availability" icon={Boxes} onClick={() => setSection('rooms')} />
          <Step active={section === 'fields'} complete={!metadataValidation} label="Metadata fields" icon={FormInput} onClick={() => setSection('fields')} />
          <Step active={section === 'review'} complete={!validation} label="Review" icon={ShieldCheck} onClick={() => setSection('review')} />
        </nav>

        <section className="admin-panel document-type-editor">
          {selectedId && definition.isLoading ? <div className="admin-loading">Loading definition...</div> : <>
            {section === 'details' && <DetailsEditor value={draft} codeLocked={Boolean(selectedId)} onChange={setDraft} />}
            {section === 'rooms' && <RoomScopeEditor value={draft} rooms={workspace.bootstrap?.rooms || []} onChange={setDraft} />}
            {section === 'fields' && <MetadataFieldsEditor value={draft} onChange={setDraft} />}
            {section === 'review' && <ReviewDefinition value={draft} validation={validation} definition={savedDefinition} />}
          </>}
        </section>
      </>}
    </section>

    <ArchiveDialog
      definition={archiveTarget}
      saving={archive.isPending}
      error={archive.error?.message}
      onOpenChange={open => { if (!open) setArchiveTarget(undefined) }}
      onConfirm={() => archiveTarget && archive.mutate(archiveTarget.documentTypeId)}
    />
  </AppShell>
}

function DetailsEditor({ value, codeLocked, onChange }: { value: Draft; codeLocked: boolean; onChange: (value: Draft) => void }) {
  const maximumMb = value.maximumDocumentSizeBytes ? value.maximumDocumentSizeBytes / 1024 / 1024 : ''
  return <div className="document-type-section">
    <div className="document-type-section__heading"><span><FileCog size={19} /></span><div><h2>Basic details</h2><p>Name the type and set its document-level behavior.</p></div></div>
    <div className="document-type-form">
      <div className="form-grid">
        <label className="field"><span>Name</span><input value={value.name} onChange={event => onChange({ ...value, name: event.target.value })} placeholder="Vendor invoice" maxLength={160} /></label>
        <label className="field"><span>Permanent type code</span><input value={value.typeCode} disabled={codeLocked} onChange={event => onChange({ ...value, typeCode: codeFrom(event.target.value) })} placeholder="vendor-invoice" maxLength={80} /><small>Used by integrations and cannot change after creation.</small></label>
      </div>
      <label className="field"><span>Description <small>Optional</small></span><textarea value={value.description || ''} onChange={event => onChange({ ...value, description: event.target.value })} placeholder="Invoices received from suppliers and service providers" maxLength={1000} /></label>
      <div className="form-grid">
        <label className="field"><span>Document naming pattern <small>Optional</small></span><input value={value.namingPattern || ''} onChange={event => onChange({ ...value, namingPattern: event.target.value })} placeholder="{vendor}-{invoice_number}" /><small>Reserved for automatic naming during capture.</small></label>
        <label className="field"><span>Maximum document size <small>MB, optional</small></span><input type="number" min="1" step="1" value={maximumMb} onChange={event => onChange({ ...value, maximumDocumentSizeBytes: event.target.value ? Number(event.target.value) * 1024 * 1024 : undefined })} placeholder="No organization override" /></label>
      </div>
      <label className="switch-row document-type-switch">
        <input type="checkbox" checked={value.allowMultipleFiles} onChange={event => onChange({ ...value, allowMultipleFiles: event.target.checked })} />
        <span><strong>Allow multiple files in one document</strong><small>Supports compound records containing PDFs, images, email, Office files, and other artifacts.</small></span>
      </label>
    </div>
  </div>
}

function RoomScopeEditor({ value, rooms, onChange }: { value: Draft; rooms: { roomId: string; displayName: string; status: string }[]; onChange: (value: Draft) => void }) {
  const setScope = (roomScope: DocumentTypeRoomScope) => onChange({ ...value, roomScope, roomIds: roomScope === 'SelectedRooms' ? value.roomIds : [] })
  const toggleRoom = (roomId: string) => onChange({
    ...value,
    roomIds: value.roomIds.includes(roomId) ? value.roomIds.filter(id => id !== roomId) : [...value.roomIds, roomId],
  })
  return <div className="document-type-section">
    <div className="document-type-section__heading"><span><Boxes size={19} /></span><div><h2>Room availability</h2><p>Choose where this definition can be used. Room access for members remains separate.</p></div></div>
    <div className="document-type-form">
      <div className="scope-options">
        <ScopeOption checked={value.roomScope === 'AllRooms'} title="All current and future rooms" detail="The type is available everywhere in this organization and automatically applies to rooms created later." onChange={() => setScope('AllRooms')} />
        <div className={`scope-option-group${value.roomScope === 'SelectedRooms' ? ' is-selected' : ''}`}>
          <ScopeOption checked={value.roomScope === 'SelectedRooms'} title="Selected rooms" detail="The type is available only in the rooms selected below." onChange={() => setScope('SelectedRooms')} />
          {value.roomScope === 'SelectedRooms' && <div className="room-scope-list">
            <div className="room-scope-list__header"><strong>Select rooms</strong><small>{value.roomIds.length} selected</small></div>
            {rooms.filter(room => room.status === 'Active').map(room => <label key={room.roomId}><input type="checkbox" checked={value.roomIds.includes(room.roomId)} onChange={() => toggleRoom(room.roomId)} /><span>{room.displayName}</span></label>)}
            {!rooms.some(room => room.status === 'Active') && <p className="field-empty">Create an active room before selecting this scope.</p>}
          </div>}
        </div>
        <ScopeOption checked={value.roomScope === 'OrganizationTemplate'} title="Organization template only" detail="Keep this definition centrally managed without making it available for document creation yet." onChange={() => setScope('OrganizationTemplate')} />
      </div>
    </div>
  </div>
}

function MetadataFieldsEditor({ value, onChange }: { value: Draft; onChange: (value: Draft) => void }) {
  const add = () => onChange({ ...value, fields: [...value.fields, newField(value.fields.length)] })
  const update = (index: number, field: DraftField) =>
    onChange({ ...value, fields: value.fields.map((item, itemIndex) => itemIndex === index ? field : item) })
  const remove = (index: number) => {
    const field = value.fields[index]
    onChange({
      ...value,
      fields: field.fieldId
        ? value.fields.map((item, itemIndex) => itemIndex === index ? { ...item, isRetired: !item.isRetired } : item)
        : value.fields.filter((_, itemIndex) => itemIndex !== index).map((item, ordinal) => ({ ...item, ordinal })),
    })
  }
  const move = (index: number, direction: -1 | 1) => {
    const target = index + direction
    if (target < 0 || target >= value.fields.length) return
    const fields = [...value.fields]
    ;[fields[index], fields[target]] = [fields[target], fields[index]]
    onChange({ ...value, fields: fields.map((field, ordinal) => ({ ...field, ordinal })) })
  }

  return <div className="document-type-section">
    <div className="document-type-section__heading document-type-section__heading--actions">
      <span><FormInput size={19} /></span><div><h2>Metadata fields</h2><p>Define the indexed information users enter for this document type.</p></div>
      <button className="button button--primary" onClick={add}><Plus size={15} />Add field</button>
    </div>
    <div className="metadata-field-list">
      {value.fields.length
        ? <div className="metadata-field-table">
            <div className="metadata-field-table__head"><span>Order</span><span>Label</span><span>Field key</span><span>Type</span><span>Rules</span><span>Actions</span></div>
            {value.fields.map((field, index) => <MetadataFieldRow key={field.clientId} field={field} index={index} count={value.fields.length} onChange={next => update(index, next)} onMove={direction => move(index, direction)} onRemove={() => remove(index)} />)}
          </div>
        : <div className="admin-empty metadata-field-empty"><FormInput size={24} /><strong>No metadata fields</strong><span>Add the information needed to classify and find this type of document.</span><button className="button" onClick={add}><Plus size={15} />Add first field</button></div>}
    </div>
  </div>
}

function MetadataFieldRow({ field, index, count, onChange, onMove, onRemove }: {
  field: DraftField
  index: number
  count: number
  onChange: (field: DraftField) => void
  onMove: (direction: -1 | 1) => void
  onRemove: () => void
}) {
  const hasOptions = field.fieldType === 'Select' || field.fieldType === 'MultiSelect'
  const [expanded, setExpanded] = useState(!field.fieldId)
  const ruleCount = [field.isRequired, field.isSearchable, field.isSensitive, field.uniquenessScope !== 'None']
    .filter(Boolean).length
  return <article className={`metadata-field${field.isRetired ? ' metadata-field--retired' : ''}`}>
    <div className="metadata-field__order">
      <strong>{index + 1}</strong>
      <button className="icon-button" disabled={index === 0} onClick={() => onMove(-1)} aria-label="Move field up"><ArrowUp size={14} /></button>
      <button className="icon-button" disabled={index === count - 1} onClick={() => onMove(1)} aria-label="Move field down"><ArrowDown size={14} /></button>
    </div>
    <label className="field metadata-field__label"><span className="mobile-field-label">Label</span><input value={field.label} disabled={field.isRetired} onChange={event => onChange({ ...field, label: event.target.value, fieldKey: field.fieldId ? field.fieldKey : codeFrom(event.target.value).replaceAll('-', '_') })} placeholder="Invoice number" /></label>
    <label className="field metadata-field__key"><span className="mobile-field-label">Field key</span><input value={field.fieldKey} disabled={Boolean(field.fieldId) || field.isRetired} onChange={event => onChange({ ...field, fieldKey: codeFrom(event.target.value).replaceAll('-', '_') })} placeholder="invoice_number" /></label>
    <label className="field metadata-field__type"><span className="mobile-field-label">Type</span><select value={field.fieldType} disabled={Boolean(field.fieldId) || field.isRetired} onChange={event => onChange({ ...field, fieldType: event.target.value as DocumentMetadataFieldType, options: [] })}>{fieldTypes.map(type => <option key={type.value} value={type.value}>{type.label}</option>)}</select></label>
    <button className="button metadata-field__rules-button" type="button" aria-expanded={expanded} onClick={() => setExpanded(current => !current)}>
      {ruleCount} rule{ruleCount === 1 ? '' : 's'}<ChevronDown size={14} className={expanded ? 'is-expanded' : ''} />
    </button>
    <button className={`icon-button metadata-field__remove${field.fieldId ? '' : ' is-danger'}`} onClick={onRemove} aria-label={field.fieldId ? field.isRetired ? 'Restore field' : 'Retire field' : 'Remove field'} title={field.fieldId ? field.isRetired ? 'Restore field' : 'Retire field' : 'Remove field'}>
      {field.fieldId && field.isRetired ? <RotateCcw size={15} /> : <Trash2 size={15} />}
    </button>
    {expanded && <div className="metadata-field__body">
      <div className="metadata-field__settings">
        <label><input type="checkbox" checked={field.isRequired} disabled={field.isRetired} onChange={event => onChange({ ...field, isRequired: event.target.checked })} />Required</label>
        <label><input type="checkbox" checked={field.isSearchable} disabled={field.isRetired} onChange={event => onChange({ ...field, isSearchable: event.target.checked })} />Searchable</label>
        <label><input type="checkbox" checked={field.isSensitive} disabled={field.isRetired} onChange={event => onChange({ ...field, isSensitive: event.target.checked })} />Sensitive</label>
        <label className="metadata-field__uniqueness">Unique within <select value={field.uniquenessScope} disabled={field.isRetired} onChange={event => onChange({ ...field, uniquenessScope: event.target.value as DocumentFieldUniquenessScope })}><option value="None">Not unique</option><option value="Room">Room</option><option value="Tenant">Organization</option></select></label>
      </div>
      <div className="form-grid">
        <label className="field"><span>Help text <small>Optional</small></span><input value={field.helpText || ''} disabled={field.isRetired} onChange={event => onChange({ ...field, helpText: event.target.value })} placeholder="Shown below the field during indexing" /></label>
        {hasOptions
          ? <label className="field"><span>Options <small>One per line or comma-separated</small></span><input value={field.options.join(', ')} disabled={field.isRetired} onChange={event => onChange({ ...field, options: event.target.value.split(/[,\n]/).map(item => item.trim()).filter(Boolean) })} placeholder="Pending, Approved, Paid" /></label>
          : <label className="field"><span>Default value <small>Optional</small></span><input value={field.defaultValue || ''} disabled={field.isRetired} onChange={event => onChange({ ...field, defaultValue: event.target.value })} /></label>}
      </div>
    </div>}
  </article>
}

function ReviewDefinition({ value, validation, definition }: {
  value: Draft
  validation?: string
  definition?: DocumentTypeDefinition
}) {
  const activeFields = value.fields.filter(field => !field.isRetired)
  return <div className="document-type-section">
    <div className="document-type-section__heading"><span><ShieldCheck size={19} /></span><div><h2>Review and activate</h2><p>Confirm the governed definition before making it available for document creation.</p></div></div>
    <div className="definition-review">
      {validation
        ? <div className="review-warning"><CircleDot size={17} /><span><strong>Definition needs attention</strong><small>{validation}</small></span></div>
        : <div className="review-ready"><CheckCircle2 size={17} /><span><strong>Ready to save{definition?.lifecycleStatus === 'DraftOnly' ? ' and activate' : ''}</strong><small>Changes are recorded automatically in the audit trail.</small></span></div>}
      <dl>
        <div><dt>Name</dt><dd>{value.name || '-'}</dd></div>
        <div><dt>Permanent code</dt><dd><code>{value.typeCode || '-'}</code></dd></div>
        <div><dt>Availability</dt><dd>{scopeLabel(value.roomScope, value.roomIds.length)}</dd></div>
        <div><dt>Metadata fields</dt><dd>{activeFields.length} active{value.fields.length !== activeFields.length ? `, ${value.fields.length - activeFields.length} retired` : ''}</dd></div>
        <div><dt>Document contents</dt><dd>{value.allowMultipleFiles ? 'Multiple files allowed' : 'Single file only'}</dd></div>
        <div><dt>Current state</dt><dd>{definition ? lifecycleLabel(definition.lifecycleStatus) : 'Unsaved draft'}</dd></div>
      </dl>
      <section className="workflow-placeholder"><span><Workflow size={18} /></span><div><strong>Workflow assignment</strong><p>Activated workflow revisions are assigned from Configuration &gt; Workflows, where room compatibility is verified before assignment.</p></div></section>
      {definition && <section className="audit-note"><ShieldCheck size={18} /><div><strong>Audited changes</strong><p>Every save, activation, and archive records the previous and new definition for audit reporting.</p></div></section>}
    </div>
  </div>
}

function ScopeOption({ checked, title, detail, onChange }: { checked: boolean; title: string; detail: string; onChange: () => void }) {
  return <label className={`scope-option${checked ? ' is-selected' : ''}`}><input type="radio" checked={checked} onChange={onChange} /><span><strong>{title}</strong><small>{detail}</small></span></label>
}

function Step({ active, complete, label, icon: Icon, onClick }: { active: boolean; complete: boolean; label: string; icon: ComponentType<{ size?: number }>; onClick: () => void }) {
  return <button className={`${active ? 'is-active' : ''}${complete ? ' is-complete' : ''}`} onClick={onClick}><Icon size={16} /><span>{label}</span>{complete && <Check size={13} />}</button>
}

function Metric({ icon: Icon, label, value }: { icon: ComponentType<{ size?: number }>; label: string; value?: number }) {
  return <div><span><Icon size={17} /></span><p>{label}<strong>{value ?? '-'}</strong></p></div>
}

function ArchiveDialog({ definition, saving, error, onOpenChange, onConfirm }: {
  definition?: DocumentTypeDefinition
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  return <Dialog.Root open={Boolean(definition)} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Archive document type?</Dialog.Title><Dialog.Description className="dialog__description">{definition?.name} will no longer be available for new documents. Existing documents and audit records are retained.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {error && <p className="form-error">{error}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--danger" disabled={saving} onClick={onConfirm}><Archive size={15} />Archive document type</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function newField(ordinal: number): DraftField {
  return {
    clientId: crypto.randomUUID(),
    fieldKey: '',
    label: '',
    fieldType: 'Text',
    ordinal,
    isRequired: false,
    isSearchable: true,
    isSensitive: false,
    uniquenessScope: 'None',
    options: [],
    isRetired: false,
  }
}

function toDraft(definition: DocumentTypeDefinition): Draft {
  return {
    typeCode: definition.typeCode,
    name: definition.name,
    description: definition.description || '',
    iconKey: definition.iconKey || 'file',
    roomScope: definition.roomScope,
    namingPattern: definition.namingPattern || '',
    allowMultipleFiles: definition.allowMultipleFiles,
    maximumDocumentSizeBytes: definition.maximumDocumentSizeBytes,
    defaultWorkflowId: definition.defaultWorkflowId,
    roomIds: definition.roomIds,
    fields: definition.fields.map(field => ({
      ...field,
      clientId: field.fieldId || crypto.randomUUID(),
    })),
    rowVersion: definition.rowVersion,
  }
}

function normalizeDraft(value: Draft): Draft {
  return {
    ...value,
    typeCode: codeFrom(value.typeCode),
    name: value.name.trim(),
    description: value.description?.trim() || undefined,
    namingPattern: value.namingPattern?.trim() || undefined,
    roomIds: value.roomScope === 'SelectedRooms' ? value.roomIds : [],
    fields: value.fields.map((field, ordinal) => ({
      ...field,
      fieldKey: codeFrom(field.fieldKey).replaceAll('-', '_'),
      label: field.label.trim(),
      ordinal,
      defaultValue: field.defaultValue?.trim() || undefined,
      helpText: field.helpText?.trim() || undefined,
      options: field.options.map(option => option.trim()).filter(Boolean),
    })),
  }
}

function validateDraft(value: Draft) {
  if (!value.name.trim()) return 'Enter a document type name.'
  if (!value.typeCode.trim()) return 'Enter a permanent document type code.'
  if (value.roomScope === 'SelectedRooms' && value.roomIds.length === 0) return 'Select at least one room.'
  return validateMetadataFields(value.fields)
}

function validateMetadataFields(fields: DraftField[]) {
  const activeFields = fields.filter(field => !field.isRetired)
  if (activeFields.some(field => !field.label.trim() || !field.fieldKey.trim())) return 'Every active metadata field needs a label and field key.'
  if (new Set(activeFields.map(field => field.fieldKey.toLowerCase())).size !== activeFields.length) return 'Metadata field keys must be unique.'
  const missingOptions = activeFields.find(field => (field.fieldType === 'Select' || field.fieldType === 'MultiSelect') && field.options.length === 0)
  if (missingOptions) return `${missingOptions.label || 'Select field'} needs at least one option.`
  return undefined
}

function codeFrom(value: string) {
  return value.trimStart().toLowerCase().replace(/\s+/g, '-').replace(/[^a-z0-9_-]/g, '')
}

function statusClass(status: string) {
  return status === 'Active' ? 'status--success' : status === 'Archived' ? 'status--neutral' : 'status--warning'
}

function statusLabel(item: DocumentTypeSummary) {
  return lifecycleLabel(item.lifecycleStatus)
}

function lifecycleLabel(status: DocumentTypeDefinition['lifecycleStatus']) {
  return status === 'DraftOnly' ? 'Draft' : status
}

function scopeLabel(scope: DocumentTypeRoomScope, roomCount: number) {
  if (scope === 'AllRooms') return 'All current and future rooms'
  if (scope === 'OrganizationTemplate') return 'Organization template'
  return `${roomCount} selected room${roomCount === 1 ? '' : 's'}`
}

function formatDate(value: string) {
  return new Date(value).toLocaleDateString([], { month: 'short', day: 'numeric', year: 'numeric' })
}
