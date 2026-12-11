import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  ChevronLeft, ChevronRight, Download, ExternalLink, FileSearch, Plus,
  Save, Search, Trash2, X,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type {
  AdvancedSearchCriteria, AdvancedSearchField, AdvancedSearchFieldCriterion,
  AdvancedSearchOperator, AvailableDocumentType, DocumentListPage,
  DocumentMetadataFieldType, SavedAdvancedSearch,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

const pageSize = 50

export function AdvancedSearchPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const initialRoom = workspace.selection?.roomId !== 'all'
    ? workspace.selection?.roomId
    : workspace.bootstrap?.rooms[0]?.roomId
  const [roomId, setRoomId] = useState(initialRoom || '')
  const [documentTypeId, setDocumentTypeId] = useState('')
  const [name, setName] = useState('')
  const [keyword, setKeyword] = useState('')
  const [scope, setScope] = useState<'PropertiesAndIndexFields' | 'DocumentContent' | 'All'>('PropertiesAndIndexFields')
  const [status, setStatus] = useState('')
  const [createdFrom, setCreatedFrom] = useState('')
  const [createdTo, setCreatedTo] = useState('')
  const [criteria, setCriteria] = useState<AdvancedSearchFieldCriterion[]>([])
  const [result, setResult] = useState<DocumentListPage>()
  const [page, setPage] = useState(0)
  const [saveOpen, setSaveOpen] = useState(false)
  const [savedName, setSavedName] = useState('')
  const [activeSaved, setActiveSaved] = useState<SavedAdvancedSearch>()
  const [advancedFieldsVisible, setAdvancedFieldsVisible] = useState(false)

  useEffect(() => {
    if (!roomId && initialRoom) setRoomId(initialRoom)
  }, [initialRoom, roomId])

  const documentTypes = useQuery({
    queryKey: ['advanced-search-types', roomId],
    queryFn: ({ signal }) => workspace.api.get<AvailableDocumentType[]>(
      `/api/document-types?roomId=${roomId}`,
      signal,
    ),
    enabled: Boolean(roomId),
  })
  const fields = useQuery({
    queryKey: ['advanced-search-fields', roomId, documentTypeId],
    queryFn: ({ signal }) => workspace.api.get<AdvancedSearchField[]>(
      `/api/advanced-search/fields?roomId=${roomId}${documentTypeId ? `&documentTypeId=${documentTypeId}` : ''}`,
      signal,
    ),
    enabled: Boolean(roomId),
  })
  const saved = useQuery({
    queryKey: ['saved-advanced-searches'],
    queryFn: ({ signal }) => workspace.api.get<SavedAdvancedSearch[]>('/api/advanced-search/saved', signal),
  })

  const request = (skip = page * pageSize): { criteria: AdvancedSearchCriteria; skip: number; take: number } => ({
    criteria: {
      roomId,
      documentTypeId: documentTypeId || undefined,
      name: name.trim() || undefined,
      status: status || undefined,
      createdFrom: createdFrom ? new Date(`${createdFrom}T00:00:00`).toISOString() : undefined,
      createdTo: createdTo ? new Date(`${createdTo}T23:59:59.999`).toISOString() : undefined,
      fields: criteria.map(item => ({ ...item, value: item.value?.trim() || undefined })),
      keyword: keyword.trim() || undefined,
      scope,
    },
    skip,
    take: pageSize,
  })

  const search = useMutation({
    mutationFn: (skip: number) => workspace.api.postJson<DocumentListPage>('/api/advanced-search', request(skip)),
    onSuccess: (value, skip) => {
      setResult(value)
      setPage(Math.floor(skip / pageSize))
    },
  })
  const saveSearch = useMutation({
    mutationFn: () => activeSaved
      ? workspace.api.putJson<SavedAdvancedSearch>(`/api/advanced-search/saved/${activeSaved.savedSearchId}`, {
          name: savedName,
          criteria: request(0).criteria,
          rowVersion: activeSaved.rowVersion,
        })
      : workspace.api.postJson<SavedAdvancedSearch>('/api/advanced-search/saved', {
          name: savedName,
          criteria: request(0).criteria,
        }),
    onSuccess: async value => {
      setActiveSaved(value)
      setSavedName(value.name)
      setSaveOpen(false)
      await queryClient.invalidateQueries({ queryKey: ['saved-advanced-searches'] })
    },
  })
  const removeSaved = useMutation({
    mutationFn: (value: SavedAdvancedSearch) => workspace.api.delete<void>(
      `/api/advanced-search/saved/${value.savedSearchId}?rowVersion=${value.rowVersion}`,
    ),
    onSuccess: async () => {
      setActiveSaved(undefined)
      setSavedName('')
      await queryClient.invalidateQueries({ queryKey: ['saved-advanced-searches'] })
    },
  })
  const exportSearch = useMutation({
    mutationFn: () => workspace.api.postDownload('/api/advanced-search/export', request(0).criteria),
    onSuccess: blob => {
      const url = URL.createObjectURL(blob)
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = `contentverse-search-${new Date().toISOString().slice(0, 10)}.csv`
      anchor.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000)
    },
  })

  const selectedFields = useMemo(
    () => new Set(criteria.map(item => item.fieldKey)),
    [criteria],
  )
  const availableToAdd = (fields.data || []).filter(field =>
    !selectedFields.has(field.fieldKey) &&
    (advancedFieldsVisible || !['Participants', 'Evidence', 'Communication'].includes(field.category || 'Document')),
  )
  const availableGroups = useMemo(() => {
    const groups = new Map<string, AdvancedSearchField[]>()
    for (const field of availableToAdd) {
      const category = field.category || 'Document'
      groups.set(category, [...(groups.get(category) || []), field])
    }
    return Array.from(groups.entries())
  }, [availableToAdd])
  const totalPages = Math.max(1, Math.ceil((result?.total || 0) / pageSize))

  const selectRoom = (value: string) => {
    setRoomId(value)
    setDocumentTypeId('')
    setCriteria([])
    setResult(undefined)
    setActiveSaved(undefined)
  }
  const selectType = (value: string) => {
    setDocumentTypeId(value)
    setCriteria(current => current.filter(item =>
      fields.data?.find(field => field.fieldKey === item.fieldKey)?.isSystemManaged,
    ))
    setResult(undefined)
  }
  const addField = (fieldKey: string) => {
    const field = fields.data?.find(item => item.fieldKey === fieldKey)
    if (!field) return
    setCriteria(current => [...current, {
      fieldKey,
      operator: operatorsFor(field.fieldType)[0],
    }])
  }
  const updateCriterion = (index: number, value: AdvancedSearchFieldCriterion) =>
    setCriteria(current => current.map((item, itemIndex) => itemIndex === index ? value : item))
  const loadSaved = (id: string) => {
    const value = saved.data?.find(item => item.savedSearchId === id)
    if (!value) {
      setActiveSaved(undefined)
      setSavedName('')
      return
    }
    setActiveSaved(value)
    setSavedName(value.name)
    setRoomId(value.criteria.roomId)
    setDocumentTypeId(value.criteria.documentTypeId || '')
    setName(value.criteria.name || '')
    setKeyword(value.criteria.keyword || '')
    setScope(value.criteria.scope || 'PropertiesAndIndexFields')
    setStatus(value.criteria.status || '')
    setCreatedFrom(value.criteria.createdFrom?.slice(0, 10) || '')
    setCreatedTo(value.criteria.createdTo?.slice(0, 10) || '')
    setCriteria(value.criteria.fields)
    setAdvancedFieldsVisible(value.criteria.fields.some(item =>
      item.fieldKey.startsWith('participant.') || item.fieldKey.startsWith('evidence.') ||
      item.fieldKey.startsWith('communication.')))
    setResult(undefined)
  }
  const clear = () => {
    setDocumentTypeId('')
    setName('')
    setKeyword('')
    setScope('PropertiesAndIndexFields')
    setStatus('')
    setCreatedFrom('')
    setCreatedTo('')
    setCriteria([])
    setResult(undefined)
    setActiveSaved(undefined)
    setSavedName('')
    setAdvancedFieldsVisible(false)
  }

  return <AppShell pageTitle="Advanced Search" showDocumentTools={false}>
    <section className="access-page advanced-search-page">
      <div className="page-heading access-page__heading">
        <div><h1>Advanced Search</h1><p>Find Documents using index fields, Workflow state, participants, evidence, deadlines, and communications</p></div>
        <div className="advanced-search-heading__actions">
          <label className="advanced-search-saved"><span>Saved search</span><select value={activeSaved?.savedSearchId || ''} onChange={event => loadSaved(event.target.value)}><option value="">Current search</option>{saved.data?.map(item => <option key={item.savedSearchId} value={item.savedSearchId}>{item.name}</option>)}</select></label>
          {activeSaved && <button className="icon-button" onClick={() => removeSaved.mutate(activeSaved)} disabled={removeSaved.isPending} aria-label="Delete saved search"><Trash2 size={15} /></button>}
          <button className="button" disabled={!roomId} onClick={() => { setSavedName(activeSaved?.name || ''); setSaveOpen(true) }}><Save size={15} />{activeSaved ? 'Update' : 'Save search'}</button>
          <button className="button" disabled={!result?.items.length || exportSearch.isPending} onClick={() => exportSearch.mutate()}><Download size={15} />Export CSV</button>
        </div>
      </div>

      <section className="admin-panel advanced-search-builder">
        <div className="advanced-search-builder__heading"><span><FileSearch size={19} /></span><div><strong>Search criteria</strong><small>Only authorized, searchable, non-sensitive Document and Workflow properties are available.</small></div><button className="button button--small" onClick={clear}>Clear</button></div>
        <div className="advanced-search-basic">
          <label className="field"><span>Room</span><select value={roomId} onChange={event => selectRoom(event.target.value)}><option value="">Select a room</option>{workspace.bootstrap?.rooms.map(room => <option key={room.roomId} value={room.roomId}>{room.displayName}</option>)}</select></label>
          <label className="field advanced-search-keyword"><span>Keyword <small>Optional</small></span><input value={keyword} maxLength={500} onChange={event => setKeyword(event.target.value)} placeholder="Search a name, index value, or words inside a document" /><small>Repository content is searched only for documents captured with full-text search enabled.</small></label>
          <label className="field"><span>Search in</span><select value={scope} onChange={event => setScope(event.target.value as typeof scope)}><option value="PropertiesAndIndexFields">Properties and index fields</option><option value="DocumentContent">Document content</option><option value="All">Both</option></select></label>
          <label className="field"><span>Document Type <small>Optional</small></span><select value={documentTypeId} onChange={event => selectType(event.target.value)} disabled={!roomId}><option value="">Any Document Type</option>{documentTypes.data?.map(item => <option key={item.documentTypeId} value={item.documentTypeId}>{item.name}</option>)}</select></label>
          <label className="field"><span>Document name <small>Optional</small></span><input value={name} onChange={event => setName(event.target.value)} placeholder="Contains..." /></label>
          <label className="field"><span>Status <small>Optional</small></span><select value={status} onChange={event => setStatus(event.target.value)}><option value="">Any status</option><option>Active</option><option>Archived</option></select></label>
          <label className="field"><span>Created from <small>Optional</small></span><input type="date" value={createdFrom} onChange={event => setCreatedFrom(event.target.value)} /></label>
          <label className="field"><span>Created to <small>Optional</small></span><input type="date" value={createdTo} onChange={event => setCreatedTo(event.target.value)} /></label>
        </div>

        <div className="advanced-search-metadata">
          <div><span><strong>Document and Workflow criteria</strong><small>{criteria.length} field{criteria.length === 1 ? '' : 's'} selected</small></span><span className="advanced-search-field-actions"><button className="button button--small" type="button" aria-pressed={advancedFieldsVisible} onClick={() => setAdvancedFieldsVisible(value => !value)}>{advancedFieldsVisible ? 'Hide advanced Workflow fields' : 'Advanced Workflow fields'}</button>{availableToAdd.length > 0 && <label className="advanced-search-add"><Plus size={14} /><select aria-label="Add search field" value="" onChange={event => addField(event.target.value)}><option value="">Add field</option>{availableGroups.map(([category, group]) => <optgroup key={category} label={category}>{group?.map(field => <option key={field.fieldKey} value={field.fieldKey}>{field.label}</option>)}</optgroup>)}</select></label>}</span></div>
          {!documentTypeId && <p className="advanced-search-hint">Select a Document Type to add customer index fields. Workflow properties are available for every Document.</p>}
          {fields.isLoading && <p className="advanced-search-hint">Loading searchable fields...</p>}
          {criteria.map((criterion, index) => {
            const field = fields.data?.find(item => item.fieldKey === criterion.fieldKey)
            if (!field) return null
            return <CriterionRow key={criterion.fieldKey} field={field} value={criterion} onChange={value => updateCriterion(index, value)} onRemove={() => setCriteria(current => current.filter((_, itemIndex) => itemIndex !== index))} />
          })}
        </div>
        {(search.error || exportSearch.error || removeSaved.error) && <p className="form-error">{search.error?.message || exportSearch.error?.message || removeSaved.error?.message}</p>}
        <div className="advanced-search-builder__actions"><button className="button button--primary" disabled={!roomId || search.isPending} onClick={() => search.mutate(0)}><Search size={15} />{search.isPending ? 'Searching...' : 'Search documents'}</button></div>
      </section>

      <section className="admin-panel admin-panel--table advanced-search-results">
        <div className="advanced-search-results__heading"><span><strong>Results</strong><small>{result ? `${result.total} matching documents` : 'Run a search to see results'}</small></span>{result && <span>Page {page + 1} of {totalPages}</span>}</div>
        <div className="advanced-search-table">
          <div className="advanced-search-table__head"><span>Document</span><span>Document Type</span><span>Status</span><span>Size</span><span>Modified</span><span /></div>
          {result?.items.map(item => <button className="advanced-search-table__row" key={item.documentId} onClick={() => navigate(`/viewer/${item.documentId}`)}><span><i><FileSearch size={16} /></i><span><strong>{item.name}</strong><small>{item.contentType}</small></span></span><span>{item.documentTypeName || 'Legacy / unclassified'}</span><span><i className={`status ${item.status === 'Active' ? 'status--success' : 'status--neutral'}`}>{item.status}</i></span><span>{formatBytes(item.sizeBytes)}</span><time>{formatDate(item.modifiedAt)}</time><ExternalLink size={14} /></button>)}
          {!result && <div className="admin-empty advanced-search-empty"><FileSearch size={24} /><strong>Build a precise search</strong><span>Combine document properties with searchable metadata fields.</span></div>}
          {result && result.items.length === 0 && <div className="admin-empty advanced-search-empty"><FileSearch size={24} /><strong>No documents matched</strong><span>Adjust or remove one of the search criteria.</span></div>}
        </div>
        {result && totalPages > 1 && <div className="advanced-search-pagination"><button className="button" disabled={page === 0 || search.isPending} onClick={() => search.mutate((page - 1) * pageSize)}><ChevronLeft size={14} />Previous</button><button className="button" disabled={page + 1 >= totalPages || search.isPending} onClick={() => search.mutate((page + 1) * pageSize)}>Next<ChevronRight size={14} /></button></div>}
      </section>
    </section>
    <SaveSearchDialog open={saveOpen} name={savedName} updating={Boolean(activeSaved)} saving={saveSearch.isPending} error={saveSearch.error?.message} onNameChange={setSavedName} onOpenChange={setSaveOpen} onSave={() => saveSearch.mutate()} />
  </AppShell>
}

function CriterionRow({ field, value, onChange, onRemove }: {
  field: AdvancedSearchField
  value: AdvancedSearchFieldCriterion
  onChange: (value: AdvancedSearchFieldCriterion) => void
  onRemove: () => void
}) {
  const operators = operatorsFor(field.fieldType)
  const needsValue = !['IsEmpty', 'IsNotEmpty', 'IsTrue', 'IsFalse'].includes(value.operator)
  return <div className="advanced-search-criterion">
    <span><strong>{field.label}</strong><small>{field.fieldType}</small></span>
    <label className="field"><span>Operator</span><select value={value.operator} onChange={event => onChange({ ...value, operator: event.target.value as AdvancedSearchOperator, value: undefined })}>{operators.map(operator => <option key={operator} value={operator}>{operatorLabel(operator)}</option>)}</select></label>
    <label className="field"><span>Value</span>{needsValue ? <CriterionValue field={field} value={value.value || ''} onChange={next => onChange({ ...value, value: next })} /> : <input value={value.operator === 'IsTrue' ? 'True' : value.operator === 'IsFalse' ? 'False' : 'No value required'} disabled />}</label>
    <button className="icon-button" onClick={onRemove} aria-label={`Remove ${field.label} criterion`}><X size={15} /></button>
  </div>
}

function CriterionValue({ field, value, onChange }: { field: AdvancedSearchField; value: string; onChange: (value: string) => void }) {
  if (field.fieldType === 'Select') return <select value={value} onChange={event => onChange(event.target.value)}><option value="">Select</option>{field.options.map(option => <option key={option}>{option}</option>)}</select>
  if (field.fieldType === 'MultiSelect') {
    const selected = value ? value.split(',') : []
    return <select multiple value={selected} onChange={event => onChange(Array.from(event.target.selectedOptions, option => option.value).join(','))}>{field.options.map(option => <option key={option}>{option}</option>)}</select>
  }
  const type = field.fieldType === 'Date' ? 'date' : field.fieldType === 'DateTime' ? 'datetime-local' : field.fieldType === 'Number' || field.fieldType === 'Currency' || field.fieldType === 'AutoSequence' ? 'number' : 'text'
  return <input type={type} value={value} onChange={event => onChange(event.target.value)} />
}

function SaveSearchDialog({ open, name, updating, saving, error, onNameChange, onOpenChange, onSave }: {
  open: boolean
  name: string
  updating: boolean
  saving: boolean
  error?: string
  onNameChange: (value: string) => void
  onOpenChange: (open: boolean) => void
  onSave: () => void
}) {
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog advanced-search-save-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{updating ? 'Update saved search' : 'Save this search'}</Dialog.Title><Dialog.Description className="dialog__description">Reuse these criteria without rebuilding the filters.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <label className="field"><span>Name</span><input autoFocus maxLength={120} value={name} onChange={event => onNameChange(event.target.value)} placeholder="Quarterly finance reports" /></label>
    {error && <p className="form-error">{error}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!name.trim() || saving} onClick={onSave}><Save size={15} />{updating ? 'Update search' : 'Save search'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function operatorsFor(fieldType: DocumentMetadataFieldType): AdvancedSearchOperator[] {
  if (['Text', 'MultilineText', 'Email', 'User'].includes(fieldType)) return ['Contains', 'Equals', 'NotEquals', 'StartsWith', 'IsEmpty', 'IsNotEmpty']
  if (fieldType === 'Select') return ['Equals', 'NotEquals', 'IsEmpty', 'IsNotEmpty']
  if (fieldType === 'MultiSelect') return ['ContainsAny', 'IsEmpty', 'IsNotEmpty']
  if (fieldType === 'Checkbox') return ['IsTrue', 'IsFalse', 'IsEmpty', 'IsNotEmpty']
  return ['Equals', 'NotEquals', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual', 'IsEmpty', 'IsNotEmpty']
}

function operatorLabel(operator: AdvancedSearchOperator) {
  return ({
    Equals: 'Equals', NotEquals: 'Does not equal', Contains: 'Contains', StartsWith: 'Starts with',
    GreaterThan: 'Greater than', GreaterThanOrEqual: 'Greater than or equal',
    LessThan: 'Less than', LessThanOrEqual: 'Less than or equal',
    IsTrue: 'Is true', IsFalse: 'Is false', ContainsAny: 'Contains any selected value',
    IsEmpty: 'Is empty', IsNotEmpty: 'Is not empty',
  })[operator]
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / (1024 * 1024)).toFixed(1)} MB`
}

function formatDate(value: string) {
  return new Date(value).toLocaleString([], { month: 'short', day: 'numeric', year: 'numeric' })
}
