import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import * as Dialog from '@radix-ui/react-dialog'
import {
  Archive, ArrowDown, ArrowLeft, ArrowRight, ArrowUp, Building2, Check, ChevronDown, ChevronRight,
  ClipboardPaste, Copy, ExternalLink, File, FileSearch, Filter, Folder, FolderOpen, Grid2X2,
  Columns3, HardDriveUpload, Home, Info, List, LockKeyhole, PanelRight, Pencil, Plus, RefreshCw, RotateCcw,
  Scissors, Search, Send, SortAsc, Trash2, X,
} from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import type { CSSProperties, DragEvent, FormEvent, KeyboardEvent, MouseEvent, PointerEvent as ReactPointerEvent } from 'react'
import type {
  DocumentCapabilityDecision, DocumentListItem, DocumentManifest, RepositoryFolder,
  RepositoryColumnField, RepositoryColumnFieldPage, RepositoryFolderOption, RepositoryListLayout, RepositoryWorkspacePage,
} from '../types'
import { DocumentDetails } from './DocumentDetails'

type ViewMode = 'list' | 'grid'
type RepositoryItemType = 'Folder' | 'Document'
export type RepositorySelectedItem =
  | { kind: 'folder'; item: RepositoryFolder }
  | { kind: 'document'; item: DocumentListItem }
type ContextTarget =
  | RepositorySelectedItem
  | { kind: 'background' }

const defaultRepositoryDetailsWidth = 300
const minimumRepositoryDetailsWidth = 270
const maximumRepositoryDetailsWidth = 520
const repositoryDetailsWidthStorageKey = 'contentverse.repository.detailsWidth'
const optionalWorkflowColumns = [
  'system:document-type',
  'system:workflow-status', 'system:workflow-stage', 'system:workflow-due',
  'system:workflow-owner', 'system:workflow-assignee', 'system:workflow-sla',
  'system:evidence-completion', 'system:missing-evidence',
  'system:external-response', 'system:last-external-contact', 'system:last-activity',
] as const

interface RepositoryClipboardItem {
  itemType: RepositoryItemType
  itemId: string
  sourceFolderId?: string
  name: string
  rowVersion: number
}

interface RepositoryClipboard {
  operation: 'copy' | 'cut'
  roomId: string
  items: RepositoryClipboardItem[]
}

interface ContextMenuState {
  x: number
  y: number
  target: ContextTarget
}

interface SelectionRectangle {
  left: number
  top: number
  width: number
  height: number
}

interface SelectionDragState {
  pointerId: number
  startX: number
  startY: number
  additive: boolean
  original: Set<string>
  active: boolean
  surface: HTMLElement
}

interface FolderTreeNode {
  id: string
  name: string
  children: FolderTreeNode[]
}

const maxBatchSelection = 100

interface RepositoryExplorerProps {
  roomId: string
  roomName: string
  apiPost: (path: string, value: unknown) => Promise<unknown>
  folderId?: string
  search: string
  searchDraft: string
  includeArchived: boolean
  viewMode: ViewMode
  page: number
  totalPages: number
  data?: RepositoryWorkspacePage
  folderOptions: RepositoryFolderOption[]
  loading: boolean
  error?: string
  selectedDocument?: DocumentListItem
  manifest?: DocumentManifest
  manifestLoading: boolean
  capabilities?: DocumentCapabilityDecision
  capabilitiesLoading: boolean
  canCreate: boolean
  canModify: boolean
  canDelete: boolean
  canManageAccess: boolean
  customColumns: RepositoryColumnField[]
  listLayout: RepositoryListLayout
  layoutSourceKind: 'Default' | 'Room' | 'Folder'
  layoutSourceName?: string
  hasLocalLayout: boolean
  loadColumnFields: (search: string, signal?: AbortSignal) => Promise<RepositoryColumnFieldPage>
  onCustomColumnsChange: (fieldIds: string[]) => Promise<void>
  onListLayoutChange: (layout: RepositoryListLayout) => Promise<void>
  onResetListLayout: () => Promise<void>
  onSearchDraftChange: (value: string) => void
  onSearch: (event: FormEvent) => void
  onNavigateFolder: (folderId?: string) => void
  onOpenDocument: (document: DocumentListItem, openInNewTab?: boolean) => void
  onSelectDocument: (documentId: string | null) => void
  onViewChange: (view: ViewMode) => void
  onArchivedChange: () => void
  onRefresh: () => void
  onRetry: () => void
  onNewFolder: () => void
  onUpload: () => void
  onEditFolder: (folder: RepositoryFolder) => void
  onEditDocument: (document: DocumentListItem) => void
  onLifecycleItems: (items: RepositorySelectedItem[]) => void
  onDeleteDocuments: (items: RepositorySelectedItem[]) => void
  onManageAccess: (folderId?: string) => void
  onRequestAccess: (folderId?: string, resourceName?: string) => void
  onPageChange: (page: number) => void
}

export function RepositoryExplorer(props: RepositoryExplorerProps) {
  const [selection, setSelection] = useState<Set<string>>(() => new Set())
  const [clipboard, setClipboard] = useState<RepositoryClipboard | null>(readRepositoryClipboard)
  const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null)
  const [selectionRectangle, setSelectionRectangle] = useState<SelectionRectangle>()
  const selectionAnchor = useRef<string | undefined>(undefined)
  const selectionDrag = useRef<SelectionDragState | undefined>(undefined)
  const [operationError, setOperationError] = useState<string>()
  const [operationMessage, setOperationMessage] = useState<string>()
  const [operationPending, setOperationPending] = useState(false)
  const [detailsOpen, setDetailsOpen] = useState(() =>
    window.localStorage.getItem('contentverse.repository.details') !== 'false')
  const [detailsWidth, setDetailsWidth] = useState(storedRepositoryDetailsWidth)
  const [columnsOpen, setColumnsOpen] = useState(false)

  useEffect(() => {
    if (!props.selectedDocument) return
    const key = documentSelectionKey(props.selectedDocument.documentId)
    setSelection(current => current.has(key) ? current : new Set([key]))
  }, [props.selectedDocument])

  useEffect(() => {
    setSelection(new Set())
    selectionAnchor.current = undefined
    setContextMenu(null)
    setSelectionRectangle(undefined)
    setOperationError(undefined)
    setOperationMessage(undefined)
  }, [props.folderId, props.search, props.includeArchived])

  useEffect(() => {
    if (!contextMenu) return
    const close = (event: globalThis.MouseEvent) => {
      if ((event.target as HTMLElement | null)?.closest('.repository-context-menu')) return
      setContextMenu(null)
    }
    const closeImmediately = () => setContextMenu(null)
    document.addEventListener('pointerdown', close)
    window.addEventListener('resize', closeImmediately)
    window.addEventListener('scroll', closeImmediately, true)
    return () => {
      document.removeEventListener('pointerdown', close)
      window.removeEventListener('resize', closeImmediately)
      window.removeEventListener('scroll', closeImmediately, true)
    }
  }, [contextMenu])

  const tree = useMemo(() => buildFolderTree(props.folderOptions), [props.folderOptions])
  const folders = props.data?.folders || []
  const documents = props.data?.documents || []
  const orderedSelectionKeys = useMemo(
    () => [
      ...folders.map(folder => folderSelectionKey(folder.folderId)),
      ...documents.map(document => documentSelectionKey(document.documentId)),
    ],
    [folders, documents],
  )
  const selectedItems = useMemo<RepositorySelectedItem[]>(() => [
    ...folders
      .filter(folder => selection.has(folderSelectionKey(folder.folderId)))
      .map(item => ({ kind: 'folder' as const, item })),
    ...documents
      .filter(document => selection.has(documentSelectionKey(document.documentId)))
      .map(item => ({ kind: 'document' as const, item })),
  ], [documents, folders, selection])
  const selectedFolder = selectedItems.length === 1 && selectedItems[0].kind === 'folder'
    ? selectedItems[0].item
    : undefined
  const selectedDocument = selectedItems.length === 1 && selectedItems[0].kind === 'document'
    ? selectedItems[0].item
    : undefined
  const breadcrumbIds = props.data?.breadcrumbs.map(item => item.folderId) || []
  const currentName = props.data?.breadcrumbs.at(-1)?.name || props.roomName
  const folderCount = props.data?.folders.length || 0
  const documentCount = props.data?.totalDocuments || 0
  const visibleSize = props.data?.documents.reduce((sum, document) => sum + document.sizeBytes, 0) || 0

  const publishSelection = (requested: Set<string>) => {
    const next = requested.size > maxBatchSelection
      ? new Set(Array.from(requested).slice(0, maxBatchSelection))
      : requested
    if (requested.size > maxBatchSelection) {
      setOperationError(`Select up to ${maxBatchSelection} items in one operation.`)
    }
    setSelection(next)
    const onlyKey = next.size === 1 ? Array.from(next)[0] : undefined
    props.onSelectDocument(onlyKey?.startsWith('document:') ? onlyKey.slice('document:'.length) : null)
  }

  const selectItem = (target: RepositorySelectedItem, event?: MouseEvent) => {
    const key = selectionKey(target)
    let next: Set<string>
    if (event?.shiftKey && selectionAnchor.current) {
      const anchorIndex = orderedSelectionKeys.indexOf(selectionAnchor.current)
      const targetIndex = orderedSelectionKeys.indexOf(key)
      if (anchorIndex >= 0 && targetIndex >= 0) {
        const range = orderedSelectionKeys.slice(
          Math.min(anchorIndex, targetIndex),
          Math.max(anchorIndex, targetIndex) + 1,
        )
        next = event.ctrlKey || event.metaKey ? new Set(selection) : new Set()
        range.forEach(itemKey => next.add(itemKey))
      } else {
        next = new Set([key])
      }
    } else if (event?.ctrlKey || event?.metaKey) {
      next = new Set(selection)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      selectionAnchor.current = key
    } else {
      next = new Set([key])
      selectionAnchor.current = key
    }
    publishSelection(next)
  }

  const selectFolder = (folder: RepositoryFolder, event?: MouseEvent) =>
    selectItem({ kind: 'folder', item: folder }, event)

  const selectDocument = (document: DocumentListItem, event?: MouseEvent) =>
    selectItem({ kind: 'document', item: document }, event)

  const openDocument = (document: DocumentListItem, openInNewTab = false) => {
    selectDocument(document)
    setOperationError(undefined)
    setContextMenu(null)
    props.onOpenDocument(document, openInNewTab)
  }

  const setDetailsVisibility = (open: boolean) => {
    setDetailsOpen(open)
    window.localStorage.setItem('contentverse.repository.details', String(open))
  }

  const toggleDetails = () => setDetailsVisibility(!detailsOpen)

  const updateDetailsWidth = (width: number) => {
    const nextWidth = Math.max(minimumRepositoryDetailsWidth, Math.min(maximumRepositoryDetailsWidth, width))
    setDetailsWidth(nextWidth)
    window.localStorage.setItem(repositoryDetailsWidthStorageKey, String(nextWidth))
  }

  const beginDetailsResize = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (event.button !== 0 || window.matchMedia('(max-width: 960px)').matches) return
    event.preventDefault()
    const startX = event.clientX
    const startWidth = detailsWidth
    const previousCursor = window.document.body.style.cursor
    const previousUserSelect = window.document.body.style.userSelect
    let latestWidth = startWidth
    window.document.body.style.cursor = 'col-resize'
    window.document.body.style.userSelect = 'none'

    const resize = (pointerEvent: globalThis.PointerEvent) => {
      latestWidth = Math.max(
        minimumRepositoryDetailsWidth,
        Math.min(maximumRepositoryDetailsWidth, startWidth + startX - pointerEvent.clientX),
      )
      setDetailsWidth(latestWidth)
    }
    const stop = () => {
      window.document.body.style.cursor = previousCursor
      window.document.body.style.userSelect = previousUserSelect
      window.removeEventListener('pointermove', resize)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
      window.localStorage.setItem(repositoryDetailsWidthStorageKey, String(latestWidth))
    }

    window.addEventListener('pointermove', resize)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
  }

  const setRepositoryClipboard = (value: RepositoryClipboard | null) => {
    setClipboard(value)
    if (value) window.sessionStorage.setItem(repositoryClipboardKey, JSON.stringify(value))
    else window.sessionStorage.removeItem(repositoryClipboardKey)
  }

  const refreshExplorer = () => {
    setRepositoryClipboard(null)
    setOperationError(undefined)
    setOperationMessage(undefined)
    setContextMenu(null)
    props.onRefresh()
  }

  const selectedTarget = (): ContextTarget | undefined =>
    selectedItems.length === 1 ? selectedItems[0] : undefined

  const targetsForContext = (target: ContextTarget): RepositorySelectedItem[] => {
    if (target.kind === 'background') return selectedItems
    return selection.has(selectionKey(target)) ? selectedItems : [target]
  }

  const placeInClipboard = (target: ContextTarget, operation: 'copy' | 'cut') => {
    if (target.kind === 'background' || (operation === 'cut' && !props.canModify)) return
    const targets = targetsForContext(target)
    if (targets.length === 0 || targets.some(value => value.item.status !== 'Active')) return
    setRepositoryClipboard({
      operation,
      roomId: props.roomId,
      items: targets.map(value => ({
        itemType: value.kind === 'folder' ? 'Folder' : 'Document',
        itemId: value.kind === 'folder' ? value.item.folderId : value.item.documentId,
        sourceFolderId: value.kind === 'folder' ? value.item.parentFolderId : value.item.folderId,
        name: value.item.name,
        rowVersion: value.item.rowVersion,
      })),
    })
    setOperationError(undefined)
    setOperationMessage(
      targets.length === 1
        ? `${targets[0].item.name} is ready to ${operation === 'cut' ? 'move' : 'copy'}.`
        : `${targets.length} items are ready to ${operation === 'cut' ? 'move' : 'copy'}.`,
    )
    setContextMenu(null)
  }

  const pasteClipboard = async () => {
    if (!clipboard || !props.canCreate || operationPending) return
    setContextMenu(null)
    setOperationError(undefined)
    setOperationMessage(undefined)
    if (clipboard.roomId !== props.roomId) {
      setOperationError('Items cannot be moved or copied between rooms.')
      return
    }
    if (
      clipboard.operation === 'cut'
      && clipboard.items.every(item => (item.sourceFolderId || undefined) === (props.folderId || undefined))
    ) {
      setOperationError('The selected items are already in this folder.')
      return
    }

    setOperationPending(true)
    try {
      const destinationFolderId = props.folderId || undefined
      const itemsToPaste = clipboard.operation === 'cut'
        ? clipboard.items.filter(
          item => (item.sourceFolderId || undefined) !== destinationFolderId)
        : clipboard.items
      const path = clipboard.operation === 'copy'
        ? '/api/repository/operations/batch/copy'
        : '/api/repository/operations/batch/move'
      await props.apiPost(path, {
        operationId: crypto.randomUUID(),
        roomId: props.roomId,
        destinationFolderId: destinationFolderId || null,
        items: itemsToPaste.map(item => ({
          itemType: item.itemType,
          itemId: item.itemId,
          rowVersion: item.rowVersion,
        })),
      })
      if (clipboard.operation === 'cut') setRepositoryClipboard(null)
      publishSelection(new Set())
      setOperationMessage(
        `${itemsToPaste.length} item${itemsToPaste.length === 1 ? '' : 's'} ${
          itemsToPaste.length === 1 ? 'was' : 'were'
        } ${clipboard.operation === 'cut' ? 'moved' : 'copied'} to ${currentName}.`)
      props.onRefresh()
    } catch (error) {
      setOperationError(error instanceof Error ? error.message : 'The repository operation failed.')
    } finally {
      setOperationPending(false)
    }
  }

  const editTarget = (target: ContextTarget) => {
    if (!props.canModify || target.kind === 'background') return
    if (target.kind === 'folder') props.onEditFolder(target.item)
    else props.onEditDocument(target.item)
    setContextMenu(null)
  }

  const openTarget = (target: ContextTarget) => {
    if (target.kind === 'folder') props.onNavigateFolder(target.item.folderId)
    else if (target.kind === 'document') openDocument(target.item)
    setContextMenu(null)
  }

  const toggleTargetDetails = (target: ContextTarget) => {
    if (target.kind !== 'document') return
    selectDocument(target.item)
    setDetailsVisibility(!detailsOpen)
    setContextMenu(null)
  }

  const openContextMenu = (event: MouseEvent, target: ContextTarget) => {
    event.preventDefault()
    event.stopPropagation()
    if (target.kind !== 'background' && !selection.has(selectionKey(target))) {
      selectItem(target)
    }
    setContextMenu({
      x: Math.max(8, Math.min(event.clientX, window.innerWidth - 226)),
      y: Math.max(8, Math.min(event.clientY, window.innerHeight - 300)),
      target,
    })
  }

  const handleExplorerKeyDown = (event: KeyboardEvent<HTMLElement>) => {
    const element = event.target as HTMLElement
    if (element.matches('input, textarea, select') || element.isContentEditable) return
    const target = selectedTarget()
    const key = event.key.toLowerCase()
    if ((event.ctrlKey || event.metaKey) && key === 'a') {
      event.preventDefault()
      publishSelection(new Set(orderedSelectionKeys))
    } else if ((event.ctrlKey || event.metaKey) && key === 'c' && selectedItems.length > 0) {
      event.preventDefault()
      placeInClipboard(selectedItems[0], 'copy')
    } else if ((event.ctrlKey || event.metaKey) && key === 'x' && selectedItems.length > 0) {
      event.preventDefault()
      placeInClipboard(selectedItems[0], 'cut')
    } else if ((event.ctrlKey || event.metaKey) && key === 'v') {
      event.preventDefault()
      void pasteClipboard()
    } else if (event.key === 'F2' && target) {
      event.preventDefault()
      editTarget(target)
    } else if (event.key === 'Delete' && selectedItems.length > 0) {
      event.preventDefault()
      if (props.canDelete && selectedItems.every(item => item.kind === 'document')) props.onDeleteDocuments(selectedItems)
    } else if (event.key === 'Enter' && target) {
      event.preventDefault()
      openTarget(target)
    } else if (event.shiftKey && event.key === 'F10') {
      event.preventDefault()
      setContextMenu({
        x: 260,
        y: 150,
        target: target || selectedItems[0] || { kind: 'background' },
      })
    } else if (event.key === 'Escape') {
      setContextMenu(null)
      publishSelection(new Set())
    }
  }

  const selectedStatuses = new Set(selectedItems.map(value => value.item.status))
  const canCopySelection = selectedItems.length > 0
    && selectedStatuses.size === 1
    && selectedStatuses.has('Active')
  const canCutSelection = props.canModify && canCopySelection
  const canLifecycleSelection = props.canDelete && selectedItems.length > 0 && selectedStatuses.size === 1
  const canDeleteSelection = props.canDelete
    && selectedItems.length > 0
    && selectedItems.every(item => item.kind === 'document')
  const canPasteClipboard = Boolean(
    props.canCreate
    && clipboard
    && clipboard.roomId === props.roomId
    && !(clipboard.operation === 'cut'
      && clipboard.items.every(
        item => (item.sourceFolderId || undefined) === (props.folderId || undefined))),
  )

  useEffect(() => {
    const move = (event: globalThis.PointerEvent) => {
      const drag = selectionDrag.current
      if (!drag || event.pointerId !== drag.pointerId) return
      const distance = Math.hypot(event.clientX - drag.startX, event.clientY - drag.startY)
      if (!drag.active && distance < 4) return
      drag.active = true

      const rectangle = normalizeRectangle(drag.startX, drag.startY, event.clientX, event.clientY)
      setSelectionRectangle(rectangle)
      const next = drag.additive ? new Set(drag.original) : new Set<string>()
      drag.surface.querySelectorAll<HTMLElement>('[data-repository-key]').forEach(element => {
        const key = element.dataset.repositoryKey
        if (key && rectanglesIntersect(rectangle, element.getBoundingClientRect())) next.add(key)
      })
      publishSelection(next)
    }
    const stop = (event: globalThis.PointerEvent) => {
      if (selectionDrag.current?.pointerId !== event.pointerId) return
      selectionDrag.current = undefined
      setSelectionRectangle(undefined)
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
    return () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
    }
  }, [documents, folders, selection])

  const startSelectionRectangle = (event: ReactPointerEvent<HTMLElement>) => {
    if (event.button !== 0 || event.pointerType !== 'mouse') return
    const target = event.target as HTMLElement
    if (target.closest('[data-repository-key], button, input, textarea, select, a')) return
    const surface = target.closest<HTMLElement>('.repository-list-scroll, .repository-grid')
    if (!surface) return
    const additive = event.ctrlKey || event.metaKey
    selectionDrag.current = {
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      additive,
      original: new Set(selection),
      active: false,
      surface,
    }
    if (!additive) publishSelection(new Set())
    event.currentTarget.setPointerCapture?.(event.pointerId)
  }

  return (
    <section
      className="repository-page"
      tabIndex={0}
      onMouseDown={event => {
        if (!(event.target as HTMLElement).closest('button, input, textarea, select, a')) {
          event.currentTarget.focus({ preventScroll: true })
        }
      }}
      onKeyDown={handleExplorerKeyDown}>
      <div className={`explorer-shell${detailsOpen ? ' has-details' : ''}`}>
        <div className="explorer-addressbar">
          <div className="explorer-history">
            <button className="icon-button" onClick={() => window.history.back()} aria-label="Back" title="Back"><ArrowLeft size={16} /></button>
            <button className="icon-button" onClick={() => window.history.forward()} aria-label="Forward" title="Forward"><ArrowRight size={16} /></button>
            <button
              className="icon-button"
              disabled={!props.folderId}
              onClick={() => props.onNavigateFolder(props.data?.breadcrumbs.at(-2)?.folderId)}
              aria-label="Up one folder"
              title="Up one folder">
              <ArrowUp size={16} />
            </button>
          </div>
          <nav className="explorer-path" aria-label="Folder path">
            <button onClick={() => props.onNavigateFolder()}><Home size={14} />{props.roomName}</button>
            {props.data?.breadcrumbs.map(item => (
              <span key={item.folderId}>
                <ChevronRight size={13} />
                <button onClick={() => props.onNavigateFolder(item.folderId)}>{item.name}</button>
              </span>
            ))}
          </nav>
          <form className="explorer-search" onSubmit={props.onSearch}>
            <Search size={15} />
            <input
              value={props.searchDraft}
              onChange={event => props.onSearchDraftChange(event.target.value)}
              placeholder={`Search ${currentName}`}
              aria-label="Search current room" />
          </form>
        </div>

        <div className="explorer-toolbar">
          <button className="explorer-command" onClick={props.onNewFolder} disabled={!props.canCreate}>
            <Plus size={16} />New folder
          </button>
          <button className="explorer-command explorer-command--primary" onClick={props.onUpload} disabled={!props.canCreate}>
            <HardDriveUpload size={16} />Upload
          </button>
          <span className="explorer-separator" />
          <button
            className="explorer-command explorer-command--icon"
             disabled={!canCutSelection}
             onClick={() => {
               if (selectedItems[0]) placeInClipboard(selectedItems[0], 'cut')
             }}
            aria-label="Cut"
            title="Cut (Ctrl+X)">
            <Scissors size={15} />
          </button>
          <button
            className="explorer-command explorer-command--icon"
             disabled={!canCopySelection}
             onClick={() => {
               if (selectedItems[0]) placeInClipboard(selectedItems[0], 'copy')
             }}
            aria-label="Copy"
            title="Copy (Ctrl+C)">
            <Copy size={15} />
          </button>
          <button
            className="explorer-command explorer-command--icon"
            disabled={!canPasteClipboard || operationPending}
            onClick={() => void pasteClipboard()}
            aria-label="Paste"
            title="Paste (Ctrl+V)">
            <ClipboardPaste size={15} />
          </button>
          <span className="explorer-separator" />
          <button
            className="explorer-command explorer-command--secondary"
            disabled={!props.canModify || selectedItems.length !== 1}
            onClick={() => selectedFolder
              ? props.onEditFolder(selectedFolder)
              : selectedDocument && props.onEditDocument(selectedDocument)}>
            <Pencil size={15} />Rename
          </button>
          <button
            className="explorer-command explorer-command--secondary"
            disabled={!canLifecycleSelection}
            onClick={() => props.onLifecycleItems(selectedItems)}>
            {selectedStatuses.has('Archived') ? <RotateCcw size={15} /> : <Archive size={15} />}
            {selectedStatuses.has('Archived') ? 'Restore' : 'Archive'}
          </button>
          <button
            className="explorer-command explorer-command--secondary explorer-command--danger"
            disabled={!canDeleteSelection}
            onClick={() => props.onDeleteDocuments(selectedItems)}
            title="Delete selected documents (Delete)">
            <Trash2 size={15} />Delete
          </button>
          <span className="explorer-separator" />
          <DropdownMenu.Root>
            <DropdownMenu.Trigger asChild>
              <button className="explorer-command"><SortAsc size={15} />Sort: {layoutSortLabel(props.listLayout, props.customColumns)}<ChevronDown size={13} /></button>
            </DropdownMenu.Trigger>
            <DropdownMenu.Portal>
              <DropdownMenu.Content className="dropdown-menu" align="start" sideOffset={4}>
                {(['system:name', 'system:modified', 'system:size', 'system:type'] as const).map(value => (
                  <DropdownMenu.Item key={value} onSelect={() => void props.onListLayoutChange(withSort(props.listLayout, value, 'asc'))}>
                    {props.listLayout.sort?.key === value ? <Check size={14} /> : <span className="menu-icon-placeholder" />}
                    {columnLabel(value, props.customColumns)}
                  </DropdownMenu.Item>
                ))}
              </DropdownMenu.Content>
            </DropdownMenu.Portal>
          </DropdownMenu.Root>
          <button className={`explorer-command${props.includeArchived ? ' is-active' : ''}`} onClick={props.onArchivedChange}>
            <Filter size={15} />{props.includeArchived ? 'All items' : 'Active'}
          </button>
          {props.viewMode === 'list' && (
            <>
              <DropdownMenu.Root>
                <DropdownMenu.Trigger asChild><button className={`explorer-command${props.customColumns.length || props.listLayout.columns.some(column => optionalWorkflowColumns.includes(column.key as typeof optionalWorkflowColumns[number])) ? ' is-active' : ''}`}><Columns3 size={15} />Columns<ChevronDown size={13} /></button></DropdownMenu.Trigger>
                <DropdownMenu.Portal><DropdownMenu.Content className="dropdown-menu" align="start" sideOffset={4}>
                  <DropdownMenu.Item onSelect={() => setColumnsOpen(true)}><Columns3 size={14} />Choose index fields...</DropdownMenu.Item>
                  <DropdownMenu.Separator className="dropdown-menu__separator" />
                  {optionalWorkflowColumns.map(key => { const selected = props.listLayout.columns.some(column => column.key === key); return <DropdownMenu.Item key={key} onSelect={() => void props.onListLayoutChange(toggleOptionalSystemColumn(props.listLayout, key))}>{selected ? <Check size={14} /> : <span className="menu-icon-placeholder" />}{columnLabel(key, props.customColumns)}</DropdownMenu.Item> })}
                </DropdownMenu.Content></DropdownMenu.Portal>
              </DropdownMenu.Root>
              <span className="repository-layout-source" title="Column order, widths, and sorting use this layout">
                {layoutSourceLabel(props.folderId, props.layoutSourceKind, props.layoutSourceName, props.hasLocalLayout, currentName)}
              </span>
            </>
          )}
          <span className="explorer-toolbar__spacer" />
          <div className="view-switcher" aria-label="Document view">
            <button className={props.viewMode === 'list' ? 'is-active' : ''} onClick={() => props.onViewChange('list')} aria-label="List view" title="List view"><List size={16} /></button>
            <button className={props.viewMode === 'grid' ? 'is-active' : ''} onClick={() => props.onViewChange('grid')} aria-label="Grid view" title="Grid view"><Grid2X2 size={16} /></button>
          </div>
          <button className="icon-button" onClick={refreshExplorer} aria-label="Refresh" title="Refresh"><RefreshCw size={16} /></button>
          <button className={`icon-button${detailsOpen ? ' is-active' : ''}`} onClick={toggleDetails} aria-label="Toggle details pane" title="Details pane"><PanelRight size={16} /></button>
        </div>

        <div
          className="explorer-body"
          style={{ '--repository-details-width': `${detailsWidth}px` } as CSSProperties}
        >
          <aside className="explorer-tree">
            <div className="explorer-pane-title"><span>Folders</span><Info size={14} /></div>
            <nav aria-label="Folder tree">
              <button className={!props.folderId ? 'is-active' : ''} onClick={() => props.onNavigateFolder()}>
                <ChevronDown size={13} /><Building2 size={16} /><span>{props.roomName}</span>
              </button>
              <FolderTree
                nodes={tree}
                currentFolderId={props.folderId}
                breadcrumbIds={breadcrumbIds}
                onNavigate={props.onNavigateFolder} />
            </nav>
            <div className="explorer-tree__footer">
              <button className={props.includeArchived ? 'is-active' : ''} onClick={props.onArchivedChange}>
                <Archive size={15} />Archived items
              </button>
            </div>
          </aside>

          <main
           
            className="explorer-content"
            onPointerDown={startSelectionRectangle}
            onContextMenu={event => openContextMenu(event, { kind: 'background' })}>
            <div className="explorer-location-heading">
              <div><FolderOpen size={18} /><strong>{currentName}</strong></div>
              <span>{folderCount} folder{folderCount === 1 ? '' : 's'} | {documentCount} document{documentCount === 1 ? '' : 's'}</span>
            </div>
            {props.loading && <RepositorySkeleton />}
            {props.error && (
              <div className="table-message table-message--error">
                <strong>Repository could not be loaded.</strong>
                <span>{props.error}</span>
                <button className="button" onClick={props.onRetry}>Retry</button>
              </div>
            )}
            {props.data && folders.length === 0 && documents.length === 0 && (
              <EmptyState
                icon={props.search ? FileSearch : FolderOpen}
                title={props.search ? 'No matching folders or documents' : 'This folder is empty'}
                action={!props.search && props.canCreate ? props.onUpload : undefined} />
            )}
            {props.data && (folders.length > 0 || documents.length > 0) && props.viewMode === 'list' && (
              <RepositoryList
                folders={folders}
                documents={documents}
                selection={selection}
                onOpenFolder={props.onNavigateFolder}
                onOpenDocument={openDocument}
                onSelectFolder={selectFolder}
               onSelectDocument={selectDocument}
                clipboard={clipboard}
                customColumns={props.customColumns}
                listLayout={props.listLayout}
                onListLayoutChange={props.onListLayoutChange}
                onContextMenu={openContextMenu} />
            )}
            {props.data && (folders.length > 0 || documents.length > 0) && props.viewMode === 'grid' && (
              <RepositoryGrid
                folders={folders}
                documents={documents}
                selection={selection}
                onOpenFolder={props.onNavigateFolder}
                onOpenDocument={openDocument}
                onSelectFolder={selectFolder}
               onSelectDocument={selectDocument}
                clipboard={clipboard}
                onContextMenu={openContextMenu} />
            )}
            <footer className="explorer-statusbar">
              <span>{folderCount + documentCount} items</span>
              <span className={operationError ? 'explorer-operation-error' : ''}>
                {operationError || operationMessage || (
                  selection.size > 0
                    ? `${selection.size} item${selection.size === 1 ? '' : 's'} selected`
                    : formatBytes(visibleSize)
                )}
              </span>
              <div>
                <button className="icon-button" disabled={props.page === 0} onClick={() => props.onPageChange(props.page - 1)} aria-label="Previous page"><ArrowLeft size={15} /></button>
                <span>Page {props.page + 1} of {props.totalPages}</span>
                <button className="icon-button" disabled={props.page + 1 >= props.totalPages} onClick={() => props.onPageChange(props.page + 1)} aria-label="Next page"><ArrowRight size={15} /></button>
              </div>
            </footer>
          </main>

          {detailsOpen && (
            <div className="explorer-details-pane">
              <div
                className="explorer-details-resize-handle"
                role="separator"
                tabIndex={0}
                aria-label="Resize repository details pane"
                aria-orientation="vertical"
                aria-valuemin={minimumRepositoryDetailsWidth}
                aria-valuemax={maximumRepositoryDetailsWidth}
                aria-valuenow={Math.round(detailsWidth)}
                onPointerDown={beginDetailsResize}
                onDoubleClick={() => updateDetailsWidth(defaultRepositoryDetailsWidth)}
                onKeyDown={event => {
                  if (event.key === 'ArrowLeft') {
                    event.preventDefault()
                    updateDetailsWidth(detailsWidth + 16)
                  } else if (event.key === 'ArrowRight') {
                    event.preventDefault()
                    updateDetailsWidth(detailsWidth - 16)
                  }
                }}
              />
              {selectedDocument && (
                <DocumentDetails
                  item={selectedDocument}
                  manifest={props.manifest}
                  loading={props.manifestLoading}
                  capabilities={props.capabilities}
                  capabilitiesLoading={props.capabilitiesLoading}
                  onRestored={props.onRefresh}
                  onClose={() => {
                    props.onSelectDocument(null)
                    setDetailsVisibility(false)
                  }} />
              )}
              {selectedFolder && <FolderDetails folder={selectedFolder} />}
              {selectedItems.length > 1 && <SelectionDetails items={selectedItems} />}
              {selectedItems.length === 0 && (
                <LocationDetails
                  name={currentName}
                  folderCount={folderCount}
                  documentCount={documentCount}
                  visibleSize={visibleSize} />
              )}
            </div>
          )}
        </div>
        {contextMenu && (
          <RepositoryContextMenu
            value={contextMenu}
            canCreate={props.canCreate}
            canModify={props.canModify}
            canManageAccess={props.canManageAccess}
            canPaste={canPasteClipboard}
            selectionCount={selectedItems.length}
            canCutSelection={canCutSelection}
            canCopySelection={canCopySelection}
            canLifecycleSelection={canLifecycleSelection}
            canDeleteSelection={props.canDelete && targetsForContext(contextMenu.target).length > 0
              && targetsForContext(contextMenu.target).every(item => item.kind === 'document')}
            selectionStatus={selectedStatuses.size === 1 ? Array.from(selectedStatuses)[0] : undefined}
            detailsOpen={detailsOpen}
            operationPending={operationPending}
            onOpen={() => openTarget(contextMenu.target)}
            onOpenNewTab={() => {
              if (contextMenu.target.kind === 'document') {
                openDocument(contextMenu.target.item, true)
              }
            }}
            onToggleDetails={() => toggleTargetDetails(contextMenu.target)}
            onCut={() => placeInClipboard(contextMenu.target, 'cut')}
            onCopy={() => placeInClipboard(contextMenu.target, 'copy')}
            onPaste={() => void pasteClipboard()}
            onEdit={() => editTarget(contextMenu.target)}
            onLifecycle={() => {
               props.onLifecycleItems(targetsForContext(contextMenu.target))
               setContextMenu(null)
            }}
            onDelete={() => {
              props.onDeleteDocuments(targetsForContext(contextMenu.target))
              setContextMenu(null)
            }}
            onManageAccess={() => {
              const target = contextMenu.target
              props.onManageAccess(target.kind === 'folder' ? target.item.folderId : props.folderId)
              setContextMenu(null)
            }}
            onRequestAccess={() => {
              const target = contextMenu.target
              props.onRequestAccess(target.kind === 'folder' ? target.item.folderId : props.folderId,
                target.kind === 'folder' ? target.item.name : currentName)
              setContextMenu(null)
            }}
            onNewFolder={() => { setContextMenu(null); props.onNewFolder() }}
            onUpload={() => { setContextMenu(null); props.onUpload() }}
            onRefresh={refreshExplorer} />
        )}
        {selectionRectangle && (
          <div className="repository-selection-rectangle" style={selectionRectangle} aria-hidden="true" />
        )}
        <CustomColumnsDialog
          open={columnsOpen}
          columns={props.customColumns}
          loadFields={props.loadColumnFields}
          onClose={() => setColumnsOpen(false)}
          onSave={props.onCustomColumnsChange}
          onReset={props.onResetListLayout}
          folderId={props.folderId}
          sourceKind={props.layoutSourceKind}
          sourceName={props.layoutSourceName}
          hasLocalLayout={props.hasLocalLayout}
          currentFolderName={currentName} />
      </div>
    </section>
  )
}

interface RepositoryItemsProps {
  folders: RepositoryFolder[]
  documents: DocumentListItem[]
  selection: ReadonlySet<string>
  onOpenFolder: (folderId: string) => void
  onOpenDocument: (document: DocumentListItem, openInNewTab?: boolean) => void
  onSelectFolder: (folder: RepositoryFolder, event: MouseEvent) => void
  onSelectDocument: (document: DocumentListItem, event: MouseEvent) => void
  clipboard: RepositoryClipboard | null
  customColumns?: RepositoryColumnField[]
  listLayout?: RepositoryListLayout
  onListLayoutChange?: (layout: RepositoryListLayout) => Promise<void>
  onContextMenu: (event: MouseEvent, target: ContextTarget) => void
}

function RepositoryList(props: RepositoryItemsProps) {
  const customColumns = props.customColumns || []
  const customByKey = new Map(customColumns.map(column => [`field:${column.fieldId}`, column]))
  const columns = (props.listLayout?.columns || []).filter(column =>
    column.key.startsWith('system:') || customByKey.has(column.key))
  const [widths, setWidths] = useState<Record<string, number>>(() =>
    Object.fromEntries(columns.map(column => [column.key, column.width])))
  const [draggedKey, setDraggedKey] = useState<string>()
  useEffect(() => {
    setWidths(Object.fromEntries(columns.map(column => [column.key, column.width])))
  }, [props.listLayout])

  const changeSort = (key: string) => {
    if (!props.listLayout || !props.onListLayoutChange) return
    const current = props.listLayout.sort
    const sort = current?.key !== key
      ? { key, direction: 'asc' as const }
      : current.direction === 'asc'
        ? { key, direction: 'desc' as const }
        : undefined
    void props.onListLayoutChange({ ...props.listLayout, sort })
  }
  const dropColumn = (event: DragEvent<HTMLTableCellElement>, targetKey: string) => {
    event.preventDefault()
    if (!props.listLayout || !props.onListLayoutChange || !draggedKey || draggedKey === targetKey || draggedKey === 'system:name') return
    const next = [...props.listLayout.columns]
    const sourceIndex = next.findIndex(column => column.key === draggedKey)
    if (sourceIndex < 0) return
    const [moved] = next.splice(sourceIndex, 1)
    let targetIndex = next.findIndex(column => column.key === targetKey)
    if (targetKey === 'system:name') targetIndex = 1
    else if (targetIndex < 0) targetIndex = next.length
    next.splice(targetIndex, 0, moved)
    setDraggedKey(undefined)
    void props.onListLayoutChange({ ...props.listLayout, columns: next })
  }
  const beginResize = (event: ReactPointerEvent<HTMLSpanElement>, key: string) => {
    if (!props.listLayout || !props.onListLayoutChange) return
    event.preventDefault()
    event.stopPropagation()
    const startX = event.clientX
    const startWidth = widths[key] || 180
    let finalWidth = startWidth
    const move = (pointerEvent: globalThis.PointerEvent) => {
      finalWidth = clampRepositoryColumnWidth(startWidth + pointerEvent.clientX - startX)
      setWidths(current => ({ ...current, [key]: finalWidth }))
    }
    const end = () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', end)
      const next = props.listLayout!.columns.map(column => column.key === key ? { ...column, width: finalWidth } : column)
      void props.onListLayoutChange!({ ...props.listLayout!, columns: next })
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', end, { once: true })
  }
  const totalWidth = columns.reduce((sum, column) => sum + (widths[column.key] || column.width), 0)
  return (
    <div className="repository-list-scroll">
      <table className={`data-table repository-table${customColumns.length ? ' has-custom-columns' : ''}`} style={{ width: totalWidth }}>
        <colgroup>
          {columns.map(column => <col key={column.key} style={{ width: widths[column.key] || column.width }} />)}
        </colgroup>
        <thead><tr>{columns.map(column => {
          const sort = props.listLayout?.sort?.key === column.key ? props.listLayout.sort.direction : undefined
          return (
            <th
              className={`${column.key === 'system:name' ? 'is-pinned ' : ''}${draggedKey === column.key ? 'is-dragging' : ''}`.trim()}
              draggable={column.key !== 'system:name'}
              key={column.key}
              onDragStart={event => { setDraggedKey(column.key); event.dataTransfer.effectAllowed = 'move' }}
              onDragEnd={() => setDraggedKey(undefined)}
              onDragOver={event => { if (draggedKey && draggedKey !== column.key) event.preventDefault() }}
              onDrop={event => dropColumn(event, column.key)}
              aria-sort={sort === 'asc' ? 'ascending' : sort === 'desc' ? 'descending' : 'none'}>
              <button className="repository-column-heading" onClick={() => changeSort(column.key)} title={`Sort by ${columnLabel(column.key, customColumns)}`}>
                <span>{columnLabel(column.key, customColumns)}</span>
                {sort === 'asc' && <ArrowUp size={12} />}
                {sort === 'desc' && <ArrowDown size={12} />}
              </button>
              <span className="repository-column-resizer" onPointerDown={event => beginResize(event, column.key)} aria-hidden="true" />
            </th>
          )
        })}</tr></thead>
        <tbody>
          {props.folders.map(folder => (
            <tr
              key={folder.folderId}
              data-repository-key={folderSelectionKey(folder.folderId)}
              aria-selected={props.selection.has(folderSelectionKey(folder.folderId))}
              className={[
                props.selection.has(folderSelectionKey(folder.folderId)) ? 'is-selected' : '',
                isClipboardCut(props.clipboard, 'Folder', folder.folderId) ? 'is-cut' : '',
              ].filter(Boolean).join(' ')}
              onClick={event => props.onSelectFolder(folder, event)}
              onDoubleClick={() => props.onOpenFolder(folder.folderId)}
              onContextMenu={event => props.onContextMenu(event, { kind: 'folder', item: folder })}>
              {columns.map(column => <td className={column.key === 'system:name' ? 'is-pinned' : undefined} key={column.key}>{repositoryFolderCell(folder, column.key)}</td>)}
            </tr>
          ))}
          {props.documents.map(document => (
            <tr
              key={document.documentId}
              data-repository-key={documentSelectionKey(document.documentId)}
              aria-selected={props.selection.has(documentSelectionKey(document.documentId))}
              className={[
                props.selection.has(documentSelectionKey(document.documentId)) ? 'is-selected' : '',
                isClipboardCut(props.clipboard, 'Document', document.documentId) ? 'is-cut' : '',
              ].filter(Boolean).join(' ')}
              onClick={event => props.onSelectDocument(document, event)}
              onDoubleClick={event => void props.onOpenDocument(
                document,
                event.ctrlKey || event.metaKey,
              )}
              onAuxClick={event => {
                if (event.button !== 1) return
                event.preventDefault()
                props.onOpenDocument(document, true)
              }}
              onContextMenu={event => props.onContextMenu(event, { kind: 'document', item: document })}>
              {columns.map(column => {
                const custom = customByKey.get(column.key)
                const value = custom ? formatCustomFieldValue(document, custom) : undefined
                return <td className={`${column.key === 'system:name' ? 'is-pinned ' : ''}${custom ? 'repository-custom-value' : ''}`.trim() || undefined} key={column.key} title={value}>{repositoryDocumentCell(document, column.key, custom)}</td>
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

function CustomColumnsDialog({ open, columns, loadFields, onClose, onSave, onReset, folderId, sourceKind, sourceName, hasLocalLayout, currentFolderName }: {
  open: boolean
  columns: RepositoryColumnField[]
  loadFields: (search: string, signal?: AbortSignal) => Promise<RepositoryColumnFieldPage>
  onClose: () => void
  onSave: (fieldIds: string[]) => Promise<void>
  onReset: () => Promise<void>
  folderId?: string
  sourceKind: 'Default' | 'Room' | 'Folder'
  sourceName?: string
  hasLocalLayout: boolean
  currentFolderName: string
}) {
  const [search, setSearch] = useState('')
  const [draft, setDraft] = useState<RepositoryColumnField[]>(columns)
  const [page, setPage] = useState<RepositoryColumnFieldPage>()
  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string>()

  useEffect(() => {
    if (!open) return
    setDraft(columns)
    setSearch('')
    setError(undefined)
  }, [columns, open])

  useEffect(() => {
    if (!open) return
    const controller = new AbortController()
    const timeout = window.setTimeout(() => {
      setError(undefined)
      setLoading(true)
      loadFields(search, controller.signal)
        .then(setPage)
        .catch(value => { if (!controller.signal.aborted) setError(value instanceof Error ? value.message : 'Fields could not be loaded.') })
        .finally(() => { if (!controller.signal.aborted) setLoading(false) })
    }, 180)
    return () => { window.clearTimeout(timeout); controller.abort() }
  }, [loadFields, open, search])

  const selected = new Set(draft.map(field => field.fieldId))
  const groups = groupColumnFields(page?.items || [])
  const toggle = (field: RepositoryColumnField) => {
    if (selected.has(field.fieldId)) setDraft(current => current.filter(value => value.fieldId !== field.fieldId))
    else if (field.isSensitive) return
    else if (draft.length < 20) setDraft(current => [...current, field])
  }
  const move = (index: number, offset: number) => {
    const target = index + offset
    if (target < 0 || target >= draft.length) return
    setDraft(current => {
      const next = [...current]
      ;[next[index], next[target]] = [next[target], next[index]]
      return next
    })
  }
  const save = async () => {
    setSaving(true)
    setError(undefined)
    try {
      await onSave(draft.map(field => field.fieldId))
      onClose()
    } catch (value) {
      setError(value instanceof Error ? value.message : 'Columns could not be saved.')
    } finally {
      setSaving(false)
    }
  }
  const reset = async () => {
    setSaving(true)
    setError(undefined)
    try {
      await onReset()
      onClose()
    } catch (value) {
      setError(value instanceof Error ? value.message : 'The column layout could not be reset.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={value => { if (!value && !saving) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="dialog-overlay" />
        <Dialog.Content className="dialog repository-columns-dialog">
          <div className="dialog__title-row">
            <div><Dialog.Title>Choose columns</Dialog.Title><Dialog.Description className="dialog__description">Add index fields to this list view. Folder changes are inherited by child folders.</Dialog.Description></div>
            <Dialog.Close className="icon-button" disabled={saving}><X size={18} /></Dialog.Close>
          </div>
          <div className="repository-columns-layout">
            <section className="repository-columns-selected">
              <div className="repository-columns-section-title"><strong>Displayed columns</strong><span>{draft.length} of 20</span></div>
              {draft.length === 0 ? <p>No custom columns selected.</p> : draft.map((field, index) => (
                <div className="repository-selected-column" key={field.fieldId}>
                  <span><strong>{field.label}</strong><small>{field.documentTypeName}</small></span>
                  <button className="icon-button" onClick={() => move(index, -1)} disabled={index === 0} aria-label={`Move ${field.label} up`}><ArrowUp size={14} /></button>
                  <button className="icon-button" onClick={() => move(index, 1)} disabled={index === draft.length - 1} aria-label={`Move ${field.label} down`}><ArrowDown size={14} /></button>
                  <button className="icon-button" onClick={() => toggle(field)} aria-label={`Remove ${field.label}`}><X size={14} /></button>
                </div>
              ))}
            </section>
            <section className="repository-columns-catalog">
              <label className="repository-column-search"><Search size={15} /><input autoFocus value={search} onChange={event => setSearch(event.target.value)} placeholder="Search field or document type" /></label>
              <div className="repository-column-groups">
                {loading && <p>Loading fields...</p>}
                {!loading && groups.length === 0 && <p>No matching index fields.</p>}
                {!loading && groups.map(group => (
                  <div className="repository-column-group" key={group.documentTypeId}>
                    <div><strong>{group.documentTypeName}</strong><span>{group.fields.length} field{group.fields.length === 1 ? '' : 's'}</span></div>
                    {group.fields.map(field => (
                      <label className={field.isSensitive ? 'is-disabled' : ''} key={field.fieldId} title={field.isSensitive ? 'Sensitive fields are hidden from repository lists.' : field.fieldKey}>
                        <input type="checkbox" checked={selected.has(field.fieldId)} disabled={field.isSensitive || (!selected.has(field.fieldId) && draft.length >= 20)} onChange={() => toggle(field)} />
                        <span><strong>{field.label}</strong><small>{field.fieldKey} · {field.fieldType}</small></span>
                        {field.isSensitive && <LockKeyhole size={13} />}
                      </label>
                    ))}
                  </div>
                ))}
              </div>
              {page && page.total > page.items.length && <small className="repository-columns-hint">Showing {page.items.length} of {page.total.toLocaleString()} fields. Search to narrow the catalog.</small>}
            </section>
          </div>
          <div className="repository-columns-scope">
            <span>{layoutSourceLabel(folderId, sourceKind, sourceName, hasLocalLayout, currentFolderName)}</span>
            <small>{folderId ? (hasLocalLayout ? 'Changes here override the parent layout.' : 'Your first change here creates a folder-specific layout.') : 'Changes here become the room default.'}</small>
          </div>
          {error && <p className="form-error">{error}</p>}
          <div className="dialog__actions">{(!folderId || hasLocalLayout) && <button className="button repository-columns-reset" onClick={() => void reset()} disabled={saving}><RotateCcw size={14} />{folderId ? 'Use parent layout' : 'Reset layout'}</button>}<button className="button" onClick={onClose} disabled={saving}>Cancel</button><button className="button button--primary" onClick={() => void save()} disabled={saving}>{saving ? 'Saving...' : 'Apply columns'}</button></div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function RepositoryGrid(props: RepositoryItemsProps) {
  return (
    <div className="repository-grid">
      {props.folders.map(folder => (
        <article
          key={folder.folderId}
          data-repository-key={folderSelectionKey(folder.folderId)}
          aria-selected={props.selection.has(folderSelectionKey(folder.folderId))}
          className={[
            'repository-card folder-card',
            props.selection.has(folderSelectionKey(folder.folderId)) ? 'is-selected' : '',
            isClipboardCut(props.clipboard, 'Folder', folder.folderId) ? 'is-cut' : '',
          ].filter(Boolean).join(' ')}
          onClick={event => props.onSelectFolder(folder, event)}
          onDoubleClick={() => props.onOpenFolder(folder.folderId)}
          onContextMenu={event => props.onContextMenu(event, { kind: 'folder', item: folder })}>
          <button className="repository-card__body">
            <Folder size={34} /><strong>{folder.name}</strong><small>{folder.childFolderCount + folder.documentCount} items</small>
          </button>
        </article>
      ))}
      {props.documents.map(document => (
        <article
          key={document.documentId}
          data-repository-key={documentSelectionKey(document.documentId)}
          aria-selected={props.selection.has(documentSelectionKey(document.documentId))}
          className={[
            'repository-card',
            props.selection.has(documentSelectionKey(document.documentId)) ? 'is-selected' : '',
            isClipboardCut(props.clipboard, 'Document', document.documentId) ? 'is-cut' : '',
          ].filter(Boolean).join(' ')}
          onClick={event => props.onSelectDocument(document, event)}
          onDoubleClick={event => void props.onOpenDocument(
            document,
            event.ctrlKey || event.metaKey,
          )}
          onAuxClick={event => {
            if (event.button !== 1) return
            event.preventDefault()
            props.onOpenDocument(document, true)
          }}
          onContextMenu={event => props.onContextMenu(event, { kind: 'document', item: document })}>
          <button className="repository-card__body">
            <File size={32} /><strong>{document.name}</strong><small>{formatBytes(document.sizeBytes)} | {formatDateShort(document.modifiedAt)}</small>
          </button>
        </article>
      ))}
    </div>
  )
}

function FolderTree({ nodes, currentFolderId, breadcrumbIds, onNavigate, depth = 0 }: {
  nodes: FolderTreeNode[]
  currentFolderId?: string
  breadcrumbIds: string[]
  onNavigate: (folderId: string) => void
  depth?: number
}) {
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set(breadcrumbIds))
  const breadcrumbKey = breadcrumbIds.join('|')
  useEffect(() => {
    setExpanded(current => {
      const next = new Set(current)
      breadcrumbIds.forEach(id => next.add(id))
      return next
    })
  }, [breadcrumbKey])

  return (
    <>
      {nodes.map(node => {
        const isExpanded = expanded.has(node.id)
        const hasChildren = node.children.length > 0
        return (
          <div key={node.id}>
            <div className={`folder-tree-row${currentFolderId === node.id ? ' is-active' : ''}`} style={{ paddingLeft: 12 + depth * 16 }}>
              <button
                className="folder-tree-toggle"
                disabled={!hasChildren}
                onClick={() => setExpanded(value => {
                  const next = new Set(value)
                  if (next.has(node.id)) next.delete(node.id)
                  else next.add(node.id)
                  return next
                })}
                aria-label={isExpanded ? 'Collapse folder' : 'Expand folder'}>
                {hasChildren && <ChevronRight className={isExpanded ? 'is-expanded' : ''} size={13} />}
              </button>
              <button className="folder-tree-name" onClick={() => onNavigate(node.id)}>
                {currentFolderId === node.id ? <FolderOpen size={15} /> : <Folder size={15} />}<span>{node.name}</span>
              </button>
            </div>
            {hasChildren && isExpanded && (
              <FolderTree
                nodes={node.children}
                currentFolderId={currentFolderId}
                breadcrumbIds={breadcrumbIds}
                onNavigate={onNavigate}
                depth={depth + 1} />
            )}
          </div>
        )
      })}
    </>
  )
}

function FolderDetails({ folder }: { folder: RepositoryFolder }) {
  return (
    <aside className="document-details explorer-details">
      <div className="document-details__header">
        <span className="file-icon file-icon--large folder-icon"><Folder size={22} /></span>
        <div><small>Folder</small><strong>{folder.name}</strong></div>
      </div>
      <div className="document-details__tabs app-tabs app-tabs--static"><span className="is-active">Details</span></div>
      <div className="document-details__body">
        <div className="inspector-section-title">Folder information</div>
        <MetadataRow label="Status" value={folder.status} />
        <MetadataRow label="Subfolders" value={String(folder.childFolderCount)} />
        <MetadataRow label="Documents" value={String(folder.documentCount)} />
        <MetadataRow label="Created" value={formatDate(folder.createdAt)} />
        <MetadataRow label="Modified" value={formatDate(folder.updatedAt)} />
        <MetadataRow label="Created by" value={folder.createdBy} />
        <MetadataRow label="Folder ID" value={folder.folderId} mono />
      </div>
    </aside>
  )
}

function SelectionDetails({ items }: { items: RepositorySelectedItem[] }) {
  const folders = items.filter(item => item.kind === 'folder').length
  const documents = items.filter(item => item.kind === 'document')
  const size = documents.reduce((total, item) => total + item.item.sizeBytes, 0)
  return (
    <aside className="document-details explorer-details">
      <div className="document-details__header">
        <span className="file-icon file-icon--large"><Check size={21} /></span>
        <div><small>Selection</small><strong>{items.length} items selected</strong></div>
      </div>
      <div className="document-details__tabs app-tabs app-tabs--static"><span className="is-active">Overview</span></div>
      <div className="document-details__body">
        <div className="location-details__summary">
          <div><strong>{folders}</strong><span>Folders</span></div>
          <div><strong>{documents.length}</strong><span>Documents</span></div>
        </div>
        <MetadataRow label="Document size" value={formatBytes(size)} />
        <p className="inspector-empty">Cut, copy, or change lifecycle status for the complete selection from the toolbar or context menu.</p>
      </div>
    </aside>
  )
}

function LocationDetails({ name, folderCount, documentCount, visibleSize }: {
  name: string
  folderCount: number
  documentCount: number
  visibleSize: number
}) {
  return (
    <aside className="document-details explorer-details">
      <div className="document-details__header">
        <span className="file-icon file-icon--large folder-icon"><FolderOpen size={22} /></span>
        <div><small>Current location</small><strong>{name}</strong></div>
      </div>
      <div className="document-details__tabs app-tabs app-tabs--static"><span className="is-active">Overview</span></div>
      <div className="document-details__body">
        <div className="location-details__summary">
          <div><strong>{folderCount}</strong><span>Folders</span></div>
          <div><strong>{documentCount}</strong><span>Documents</span></div>
        </div>
        <MetadataRow label="Visible content size" value={formatBytes(visibleSize)} />
        <p className="inspector-empty">Select a folder or document to view its metadata, lifecycle, versions, and file information.</p>
      </div>
    </aside>
  )
}

function MetadataRow({ label, value, mono }: { label: string; value: string; mono?: boolean }) {
  return <div className="metadata-row"><span>{label}</span><strong className={mono ? 'mono' : ''}>{value || '-'}</strong></div>
}

function RepositoryContextMenu({
  value,
  canCreate,
  canModify,
  canManageAccess,
  canPaste,
  selectionCount,
  canCutSelection,
  canCopySelection,
  canLifecycleSelection,
  canDeleteSelection,
  selectionStatus,
  detailsOpen,
  operationPending,
  onOpen,
  onOpenNewTab,
  onToggleDetails,
  onCut,
  onCopy,
  onPaste,
  onEdit,
  onLifecycle,
  onDelete,
  onManageAccess,
  onRequestAccess,
  onNewFolder,
  onUpload,
  onRefresh,
}: {
  value: ContextMenuState
  canCreate: boolean
  canModify: boolean
  canManageAccess: boolean
  canPaste: boolean
  selectionCount: number
  canCutSelection: boolean
  canCopySelection: boolean
  canLifecycleSelection: boolean
  canDeleteSelection: boolean
  selectionStatus?: string
  detailsOpen: boolean
  operationPending: boolean
  onOpen: () => void
  onOpenNewTab: () => void
  onToggleDetails: () => void
  onCut: () => void
  onCopy: () => void
  onPaste: () => void
  onEdit: () => void
  onLifecycle: () => void
  onDelete: () => void
  onManageAccess: () => void
  onRequestAccess: () => void
  onNewFolder: () => void
  onUpload: () => void
  onRefresh: () => void
}) {
  const itemStatus = value.target.kind === 'background' ? undefined : value.target.item.status
  const effectiveStatus = selectionCount > 1 ? selectionStatus : itemStatus
  const multiple = selectionCount > 1
  return (
    <div
      className="repository-context-menu"
      style={{ left: value.x, top: value.y }}
      role="menu"
      aria-label="Repository actions">
      {value.target.kind === 'background' ? (
        <>
          <button role="menuitem" onClick={onNewFolder} disabled={!canCreate}><Plus size={15} />New folder</button>
          <button role="menuitem" onClick={onUpload} disabled={!canCreate}><HardDriveUpload size={15} />Upload document</button>
          <button role="menuitem" onClick={onManageAccess} disabled={!canManageAccess}><LockKeyhole size={15} />Manage access</button>
          <button role="menuitem" onClick={onRequestAccess}><Send size={15} />Request access</button>
          <span className="repository-context-menu__separator" />
          <button role="menuitem" onClick={onPaste} disabled={!canCreate || !canPaste || operationPending}>
            <ClipboardPaste size={15} />Paste<span>Ctrl+V</span>
          </button>
          <span className="repository-context-menu__separator" />
          <button role="menuitem" onClick={onRefresh}><RefreshCw size={15} />Refresh</button>
        </>
      ) : (
        <>
          <button role="menuitem" onClick={onOpen}>
            <FolderOpen size={15} />Open<span>Enter</span>
          </button>
          {value.target.kind === 'document' && (
            <>
              <button
                role="menuitem"
                onClick={onOpenNewTab}>
                <ExternalLink size={15} />Open in new tab
              </button>
              <button role="menuitem" onClick={onToggleDetails}>
                <Info size={15} />{detailsOpen ? 'Hide details' : 'View details'}
              </button>
            </>
          )}
          <span className="repository-context-menu__separator" />
          <button role="menuitem" onClick={onCut} disabled={!canCutSelection}><Scissors size={15} />Cut<span>Ctrl+X</span></button>
          <button role="menuitem" onClick={onCopy} disabled={!canCopySelection}><Copy size={15} />Copy<span>Ctrl+C</span></button>
          <span className="repository-context-menu__separator" />
          <button role="menuitem" onClick={onEdit} disabled={!canModify || multiple}>
            <Pencil size={15} />Rename<span>F2</span>
          </button>
          {value.target.kind === 'folder' && <button role="menuitem" onClick={onManageAccess} disabled={!canManageAccess || multiple}><LockKeyhole size={15} />Manage access<span /></button>}
          {value.target.kind === 'folder' && <button role="menuitem" onClick={onRequestAccess} disabled={multiple}><Send size={15} />Request access<span /></button>}
          <button role="menuitem" onClick={onLifecycle} disabled={!canLifecycleSelection}>
            {effectiveStatus === 'Archived' ? <RotateCcw size={15} /> : <Archive size={15} />}
            {effectiveStatus === 'Archived' ? 'Restore' : 'Archive'}{multiple ? ` ${selectionCount} items` : ''}
            <span />
          </button>
          <button className="is-danger" role="menuitem" onClick={onDelete} disabled={!canDeleteSelection}>
            <Trash2 size={15} />Delete{multiple ? ` ${selectionCount} documents` : ''}<span>Delete</span>
          </button>
        </>
      )}
    </div>
  )
}

function Status({ value }: { value: string }) {
  const normalized = value.toLowerCase()
  const tone = normalized.includes('fail') || normalized.includes('quarant')
    ? 'danger'
    : normalized.includes('archiv') || normalized.includes('process')
      ? 'warning'
      : normalized.includes('active') || normalized.includes('commit')
        ? 'success'
        : 'neutral'
  return <span className={`status status--${tone}`}>{value}</span>
}

function EmptyState({ icon: Icon, title, action }: { icon: typeof FileSearch; title: string; action?: () => void }) {
  return (
    <div className="empty-state">
      <span><Icon size={22} /></span><strong>{title}</strong>
      {action && <button className="button button--primary" onClick={action}><HardDriveUpload size={16} />Upload document</button>}
    </div>
  )
}

function RepositorySkeleton() {
  return <div className="table-skeleton">{Array.from({ length: 7 }, (_, index) => <span key={index} />)}</div>
}

function buildFolderTree(options: RepositoryFolderOption[]) {
  const roots: FolderTreeNode[] = []
  const byPath = new Map<string, FolderTreeNode>()
  options.forEach(option => {
    const segments = option.path.split(' / ').map(value => value.trim()).filter(Boolean)
    const path = segments.join(' / ')
    const node: FolderTreeNode = { id: option.folderId, name: segments.at(-1) || option.path, children: [] }
    byPath.set(path, node)
  })
  options.forEach(option => {
    const segments = option.path.split(' / ').map(value => value.trim()).filter(Boolean)
    const path = segments.join(' / ')
    const node = byPath.get(path)!
    const parentPath = segments.slice(0, -1).join(' / ')
    const parent = byPath.get(parentPath)
    if (parent) parent.children.push(node)
    else roots.push(node)
  })
  const sort = (nodes: FolderTreeNode[]) => {
    nodes.sort((left, right) => left.name.localeCompare(right.name))
    nodes.forEach(node => sort(node.children))
  }
  sort(roots)
  return roots
}

function columnLabel(key: string, customColumns: RepositoryColumnField[]) {
  if (key === 'system:name') return 'Name'
  if (key === 'system:type') return 'Type'
  if (key === 'system:size') return 'Size'
  if (key === 'system:modified') return 'Date modified'
  if (key === 'system:status') return 'Status'
  if (key === 'system:document-type') return 'Document Type'
  if (key === 'system:workflow-status') return 'Workflow status'
  if (key === 'system:workflow-stage') return 'Workflow stage'
  if (key === 'system:workflow-owner') return 'Workflow owner'
  if (key === 'system:workflow-assignee') return 'Current assignee'
  if (key === 'system:workflow-due') return 'Workflow due'
  if (key === 'system:workflow-sla') return 'Workflow SLA'
  if (key === 'system:evidence-completion') return 'Evidence completion'
  if (key === 'system:missing-evidence') return 'Missing evidence'
  if (key === 'system:external-response') return 'External response'
  if (key === 'system:last-external-contact') return 'Last external contact'
  if (key === 'system:last-activity') return 'Last activity'
  return customColumns.find(column => `field:${column.fieldId}` === key)?.label || 'Index field'
}

function layoutSortLabel(layout: RepositoryListLayout, customColumns: RepositoryColumnField[]) {
  if (!layout.sort) return 'Default'
  return columnLabel(layout.sort.key, customColumns)
}

function layoutSourceLabel(folderId: string | undefined, sourceKind: 'Default' | 'Room' | 'Folder', sourceName: string | undefined, hasLocalLayout: boolean, currentFolderName?: string) {
  if (folderId && hasLocalLayout) return `${currentFolderName || 'Folder'} layout`
  if (sourceKind === 'Folder') return `Inherited from ${sourceName || 'parent folder'}`
  if (sourceKind === 'Room') return folderId ? `Inherited from ${sourceName || 'room'}` : 'Room layout'
  return 'Default layout'
}

function withSort(layout: RepositoryListLayout, key: string, direction: 'asc' | 'desc'): RepositoryListLayout {
  return { ...layout, sort: { key, direction } }
}

function toggleOptionalSystemColumn(layout: RepositoryListLayout, key: typeof optionalWorkflowColumns[number]): RepositoryListLayout {
  const exists = layout.columns.some(column => column.key === key)
  const columns = exists
    ? layout.columns.filter(column => column.key !== key)
    : [...layout.columns, { key, width: key === 'system:workflow-stage' ? 180 : 140 }]
  return { ...layout, columns, sort: layout.sort?.key === key && exists ? undefined : layout.sort }
}

function clampRepositoryColumnWidth(value: number) {
  return Math.max(72, Math.min(720, Math.round(value)))
}

function repositoryFolderCell(folder: RepositoryFolder, key: string) {
  if (key === 'system:name') return <div className="repository-name"><span className="file-icon folder-icon"><Folder size={17} /></span><span><strong>{folder.name}</strong><small>{folder.childFolderCount + folder.documentCount} items</small></span></div>
  if (key === 'system:type') return 'File folder'
  if (key === 'system:modified') return formatDate(folder.updatedAt)
  if (key === 'system:status') return <Status value={folder.status} />
  return '-'
}

function repositoryDocumentCell(document: DocumentListItem, key: string, custom?: RepositoryColumnField) {
  if (custom) return formatCustomFieldValue(document, custom)
  if (key === 'system:name') return <div className="repository-name"><span className="file-icon"><File size={16} /></span><span><strong>{document.name}</strong><small>{document.contentType}</small></span></div>
  if (key === 'system:type') return fileTypeLabel(document)
  if (key === 'system:size') return formatBytes(document.sizeBytes)
  if (key === 'system:modified') return formatDate(document.modifiedAt)
  if (key === 'system:status') return <Status value={document.status} />
  if (key === 'system:document-type') return document.documentTypeName || document.documentTypeCode || '-'
  if (key === 'system:workflow-status') return document.workflowStatus ? <Status value={document.workflowStatus} /> : '-'
  if (key === 'system:workflow-stage') return document.workflowStage || '-'
  if (key === 'system:workflow-owner') return document.workflowOwnerUserId || '-'
  if (key === 'system:workflow-assignee') return document.workflowCurrentAssignee || '-'
  if (key === 'system:workflow-due') return document.workflowDueAt ? formatDate(document.workflowDueAt) : '-'
  if (key === 'system:workflow-sla') return document.workflowSlaState ? <Status value={document.workflowSlaState} /> : '-'
  if (key === 'system:evidence-completion') return document.evidenceTotal == null
    ? '-'
    : `${document.evidenceAccepted || 0} of ${document.evidenceTotal}`
  if (key === 'system:missing-evidence') return document.missingEvidenceCount == null ? '-' : String(document.missingEvidenceCount)
  if (key === 'system:external-response') return document.externalResponseStatus ? <Status value={document.externalResponseStatus} /> : '-'
  if (key === 'system:last-external-contact') return document.lastExternalContactAt ? formatDate(document.lastExternalContactAt) : '-'
  if (key === 'system:last-activity') return document.lastActivityAt ? formatDate(document.lastActivityAt) : formatDate(document.modifiedAt)
  return '-'
}

const repositoryClipboardKey = 'contentverse.repository.clipboard'

function storedRepositoryDetailsWidth() {
  const stored = Number(window.localStorage.getItem(repositoryDetailsWidthStorageKey))
  return Number.isFinite(stored)
    ? Math.max(minimumRepositoryDetailsWidth, Math.min(maximumRepositoryDetailsWidth, stored))
    : defaultRepositoryDetailsWidth
}

function readRepositoryClipboard(): RepositoryClipboard | null {
  try {
    const value = window.sessionStorage.getItem(repositoryClipboardKey)
    if (!value) return null
    const parsed = JSON.parse(value) as Partial<RepositoryClipboard>
    if (
      (parsed.operation !== 'copy' && parsed.operation !== 'cut')
      || !parsed.roomId
      || !Array.isArray(parsed.items)
      || parsed.items.length === 0
      || parsed.items.length > 100
      || parsed.items.some(item =>
        (item.itemType !== 'Folder' && item.itemType !== 'Document')
        || !item.itemId
        || !item.name
        || typeof item.rowVersion !== 'number')
    ) {
      window.sessionStorage.removeItem(repositoryClipboardKey)
      return null
    }
    return parsed as RepositoryClipboard
  } catch {
    window.sessionStorage.removeItem(repositoryClipboardKey)
    return null
  }
}

function folderSelectionKey(id: string) {
  return `folder:${id}`
}

function documentSelectionKey(id: string) {
  return `document:${id}`
}

function selectionKey(target: RepositorySelectedItem) {
  return target.kind === 'folder'
    ? folderSelectionKey(target.item.folderId)
    : documentSelectionKey(target.item.documentId)
}

function isClipboardCut(
  clipboard: RepositoryClipboard | null,
  itemType: RepositoryItemType,
  itemId: string,
) {
  return clipboard?.operation === 'cut'
    && clipboard.items.some(item => item.itemType === itemType && item.itemId === itemId)
}

function normalizeRectangle(startX: number, startY: number, endX: number, endY: number): SelectionRectangle {
  return {
    left: Math.min(startX, endX),
    top: Math.min(startY, endY),
    width: Math.abs(endX - startX),
    height: Math.abs(endY - startY),
  }
}

function rectanglesIntersect(
  selection: SelectionRectangle,
  item: Pick<DOMRect, 'left' | 'top' | 'right' | 'bottom'>,
) {
  return selection.left < item.right
    && selection.left + selection.width > item.left
    && selection.top < item.bottom
    && selection.top + selection.height > item.top
}

function fileTypeLabel(document: DocumentListItem) {
  const extension = document.name.includes('.') ? document.name.split('.').pop()?.toUpperCase() : undefined
  return extension ? `${extension} file` : document.contentType
}

function groupColumnFields(fields: RepositoryColumnField[]) {
  const groups = new Map<string, { documentTypeId: string; documentTypeName: string; fields: RepositoryColumnField[] }>()
  fields.forEach(field => {
    const group = groups.get(field.documentTypeId) || {
      documentTypeId: field.documentTypeId,
      documentTypeName: field.documentTypeName,
      fields: [],
    }
    group.fields.push(field)
    groups.set(field.documentTypeId, group)
  })
  return Array.from(groups.values())
}

function formatCustomFieldValue(document: DocumentListItem, column: RepositoryColumnField) {
  const raw = document.customFieldValues?.[column.fieldId]
  if (raw === undefined || raw === null || document.documentTypeId !== column.documentTypeId) return '-'
  try {
    const value = JSON.parse(raw) as unknown
    if (value === null || value === '') return '-'
    if (Array.isArray(value)) return value.length ? value.join(', ') : '-'
    if (typeof value === 'boolean') return value ? 'Yes' : 'No'
    if (column.fieldType === 'Date' && typeof value === 'string')
      return new Intl.DateTimeFormat(undefined, { year: 'numeric', month: 'short', day: 'numeric' }).format(new Date(`${value}T00:00:00`))
    if (column.fieldType === 'DateTime' && typeof value === 'string') return formatDate(value)
    if (column.fieldType === 'Currency' && typeof value === 'number')
      return new Intl.NumberFormat(undefined, { maximumFractionDigits: 2, minimumFractionDigits: 2 }).format(value)
    return String(value)
  } catch {
    return raw
  }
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

function formatDateShort(value: string) {
  return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' }).format(new Date(value))
}
