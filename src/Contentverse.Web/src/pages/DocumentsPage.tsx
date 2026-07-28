import { useQuery } from '@tanstack/react-query'
import { createColumnHelper, flexRender, getCoreRowModel, useReactTable } from '@tanstack/react-table'
import { ChevronLeft, ChevronRight, File, FileSearch, Filter, HardDriveUpload, MoreHorizontal, RefreshCw, Search, SlidersHorizontal } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { DocumentDetails } from '../components/DocumentDetails'
import { UploadDialog } from '../components/UploadDialog'
import type { DocumentListItem, DocumentListPage, DocumentManifest } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

const pageSize = 25
const columnHelper = createColumnHelper<DocumentListItem>()

export function DocumentsPage() {
  const workspace = useWorkspace()
  const [params, setParams] = useSearchParams()
  const search = params.get('search') || ''
  const [searchDraft, setSearchDraft] = useState(search)
  const [page, setPage] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [uploadOpen, setUploadOpen] = useState(false)
  const roomId = workspace.selection?.roomId
  const allRooms = roomId === 'all'
  const roomName = workspace.bootstrap?.rooms.find(room => room.roomId === roomId)?.displayName
  const canUpload = Boolean(
    workspace.bootstrap?.user.permissions?.some(permission => permission === 'documents.manage')
    || workspace.bootstrap?.user.roles.some(role => role === 'DocumentManager'),
  )

  useEffect(() => { setSearchDraft(search); setPage(0) }, [roomId, search])

  const documents = useQuery({
    queryKey: ['documents', roomId, search, page],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ skip: String(page * pageSize), take: String(pageSize) })
      if (allRooms) query.set('allRooms', 'true')
      else if (roomId) query.set('roomId', roomId)
      if (search) query.set('search', search)
      return workspace.api.get<DocumentListPage>(`/api/documents/?${query}`, signal)
    },
    enabled: Boolean(workspace.bootstrap && roomId),
  })

  useEffect(() => {
    if (!selectedId || documents.data?.items.some(item => item.documentId === selectedId)) return
    setSelectedId(null)
  }, [documents.data, selectedId])

  const selectedItem = documents.data?.items.find(item => item.documentId === selectedId)
  const manifest = useQuery({
    queryKey: ['document-manifest', selectedId],
    queryFn: ({ signal }) => workspace.api.get<DocumentManifest>(`/api/documents/${selectedId}`, signal),
    enabled: Boolean(selectedId),
  })

  const columns = useMemo(() => [
    columnHelper.accessor('name', { header: 'Name', cell: context => <div className="document-name"><span className="file-icon"><File size={16} /></span><span><strong>{context.getValue()}</strong><small>{context.row.original.contentType}</small></span></div> }),
    ...(allRooms ? [columnHelper.accessor('roomId', { header: 'Room', cell: context => workspace.bootstrap?.rooms.find(room => room.roomId === context.getValue())?.displayName || '-' })] : []),
    columnHelper.accessor('versionNumber', { header: 'Version', cell: context => context.getValue() ? `${context.getValue()}.${context.row.original.revisionNumber || 0}` : '-' }),
    columnHelper.accessor('status', { header: 'Status', cell: context => <Status value={context.getValue()} /> }),
    columnHelper.accessor('sizeBytes', { header: 'Size', cell: context => formatBytes(context.getValue()) }),
    columnHelper.accessor('modifiedAt', { header: 'Modified', cell: context => formatDate(context.getValue()) }),
    columnHelper.accessor('modifiedBy', { header: 'Owner', cell: context => context.getValue() || '-' }),
    columnHelper.display({ id: 'actions', header: '', cell: () => <button className="icon-button table-action" aria-label="Document actions"><MoreHorizontal size={17} /></button> }),
  ], [allRooms, workspace.bootstrap?.rooms])
  const table = useReactTable({ data: documents.data?.items || [], columns, getCoreRowModel: getCoreRowModel() })
  const totalPages = Math.max(1, Math.ceil((documents.data?.total || 0) / pageSize))

  const applySearch = (event: FormEvent) => {
    event.preventDefault()
    const next = new URLSearchParams(params)
    if (searchDraft.trim()) next.set('search', searchDraft.trim())
    else next.delete('search')
    setParams(next)
  }

  return (
    <AppShell onUpload={() => setUploadOpen(true)}>
      <div className={`documents-workspace${selectedItem ? ' has-details' : ''}`}>
        <section className="documents-page">
          <div className="page-heading"><div><h1>Documents</h1><p>{allRooms ? 'Files and versions in all accessible rooms' : roomName ? `Files and versions in ${roomName}` : 'Select an active room to view documents'}</p></div><button className="button button--primary page-upload" onClick={() => setUploadOpen(true)} disabled={!roomId || allRooms || !canUpload}><HardDriveUpload size={17} />Upload document</button></div>
          <div className="document-toolbar">
            <form className="document-search" onSubmit={applySearch}><Search size={16} /><input value={searchDraft} onChange={event => setSearchDraft(event.target.value)} placeholder="Search by document name..." aria-label="Search by document name" /></form>
            <button className="button"><Filter size={16} />Filters</button>
            <button className="button icon-only-mobile" aria-label="View settings"><SlidersHorizontal size={16} /><span>View</span></button>
            <button className="icon-button" onClick={() => void documents.refetch()} aria-label="Refresh documents"><RefreshCw size={17} /></button>
          </div>

          <div className="table-panel">
            {!roomId && !workspace.loading && <EmptyState icon={FileSearch} title="No active room selected" />}
            {roomId && documents.isLoading && <TableSkeleton />}
            {documents.error && <div className="table-message table-message--error"><strong>Documents could not be loaded.</strong><span>{documents.error.message}</span><button className="button" onClick={() => void documents.refetch()}>Retry</button></div>}
            {documents.data && documents.data.items.length === 0 && <EmptyState icon={search ? FileSearch : HardDriveUpload} title={search ? 'No matching documents' : allRooms ? 'No documents in your accessible rooms' : 'No documents in this room'} action={!search && canUpload && !allRooms ? () => setUploadOpen(true) : undefined} />}
            {documents.data && documents.data.items.length > 0 && <table className="data-table">
              <thead>{table.getHeaderGroups().map(group => <tr key={group.id}>{group.headers.map(header => <th key={header.id}>{flexRender(header.column.columnDef.header, header.getContext())}</th>)}</tr>)}</thead>
              <tbody>{table.getRowModel().rows.map(row => <tr key={row.id} className={row.original.documentId === selectedId ? 'is-selected' : ''} onClick={() => setSelectedId(row.original.documentId)}>{row.getVisibleCells().map(cell => <td key={cell.id}>{flexRender(cell.column.columnDef.cell, cell.getContext())}</td>)}</tr>)}</tbody>
            </table>}
            <footer className="table-footer"><span>{documents.data ? `${documents.data.total} document${documents.data.total === 1 ? '' : 's'}` : '-'}</span><div><button className="icon-button" disabled={page === 0} onClick={() => setPage(value => value - 1)} aria-label="Previous page"><ChevronLeft size={17} /></button><span>Page {page + 1} of {totalPages}</span><button className="icon-button" disabled={page + 1 >= totalPages} onClick={() => setPage(value => value + 1)} aria-label="Next page"><ChevronRight size={17} /></button></div></footer>
          </div>
        </section>
        {selectedItem && <DocumentDetails item={selectedItem} manifest={manifest.data} loading={manifest.isLoading} onClose={() => setSelectedId(null)} />}
      </div>
      <UploadDialog open={uploadOpen} onOpenChange={setUploadOpen} onCreated={setSelectedId} />
    </AppShell>
  )
}

function Status({ value }: { value: string }) {
  const normalized = value.toLowerCase()
  const tone = normalized.includes('fail') || normalized.includes('quarant') ? 'danger' : normalized.includes('process') || normalized.includes('migrat') ? 'warning' : normalized.includes('active') || normalized.includes('commit') || normalized.includes('approv') ? 'success' : 'neutral'
  return <span className={`status status--${tone}`}>{value}</span>
}

function EmptyState({ icon: Icon, title, action }: { icon: typeof FileSearch; title: string; action?: () => void }) {
  return <div className="empty-state"><span><Icon size={22} /></span><strong>{title}</strong>{action && <button className="button button--primary" onClick={action}><HardDriveUpload size={16} />Upload document</button>}</div>
}

function TableSkeleton() {
  return <div className="table-skeleton">{Array.from({ length: 7 }, (_, index) => <span key={index} />)}</div>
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
