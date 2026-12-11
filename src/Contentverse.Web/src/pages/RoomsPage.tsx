import * as Dialog from '@radix-ui/react-dialog'
import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Archive, Boxes, Check, CircleCheck, LockKeyhole, MoreHorizontal, Pencil, Plus,
  RefreshCw, RotateCcw, Search, Settings2, UsersRound, X,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { RepositoryAccessDialog } from '../components/access/RepositoryAccessDialog'
import type { RoomRecord, SaasRoomOverview, SaasRoomOverviewItem } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type RoomInput = { displayName: string; description?: string }

export function RoomsPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [searchParams] = useSearchParams()
  const [search, setSearch] = useState('')
  const [editingRoom, setEditingRoom] = useState<SaasRoomOverviewItem | null | undefined>()
  const [statusRoom, setStatusRoom] = useState<SaasRoomOverviewItem>()
  const [accessRoom, setAccessRoom] = useState<SaasRoomOverviewItem>()
  const overview = useQuery({
    queryKey: ['saas-room-overview'],
    queryFn: ({ signal }) => workspace.api.get<SaasRoomOverview>('/admin/saas/rooms/overview', signal),
  })
  const refreshRooms = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['saas-room-overview'] }),
      queryClient.invalidateQueries({ queryKey: ['saas-rooms'] }),
    ])
    await workspace.refresh()
  }
  const create = useMutation({
    mutationFn: (request: RoomInput) => workspace.api.postJson<RoomRecord>('/admin/saas/rooms', request),
    onSuccess: async () => { setEditingRoom(undefined); await refreshRooms() },
  })
  const update = useMutation({
    mutationFn: ({ roomId, request }: { roomId: string; request: RoomInput }) =>
      workspace.api.putJson<RoomRecord>(`/admin/saas/rooms/${roomId}`, request),
    onSuccess: async () => { setEditingRoom(undefined); await refreshRooms() },
  })
  const changeStatus = useMutation({
    mutationFn: ({ room, status }: { room: SaasRoomOverviewItem; status: 'Active' | 'Archived' }) =>
      workspace.api.putJson<RoomRecord>(`/admin/saas/rooms/${room.roomId}/status`, { status }),
    onSuccess: async () => { setStatusRoom(undefined); await refreshRooms() },
  })
  const filteredRooms = useMemo(() => {
    const value = search.trim().toLowerCase()
    if (!value) return overview.data?.rooms || []
    return (overview.data?.rooms || []).filter(room =>
      [room.displayName, room.roomCode, room.description, room.status]
        .some(field => field?.toLowerCase().includes(value)))
  }, [overview.data?.rooms, search])
  const summary = overview.data?.summary

  return <AppShell pageTitle="Rooms" showDocumentTools={false}>
    <section className="access-page rooms-page">
      <div className="page-heading access-page__heading">
        <div><h1>Rooms</h1><p>Separate documents by company, department, client, or security boundary</p></div>
        <div className="heading-actions">
          <button className="button" onClick={() => void overview.refetch()} disabled={overview.isFetching}><RefreshCw size={16} className={overview.isFetching ? 'spin' : ''} />Refresh</button>
          <button className="button button--primary" onClick={() => { create.reset(); setEditingRoom(null) }}><Plus size={16} />New room</button>
        </div>
      </div>

      {searchParams.get('onboarding') === '1' && <div className="onboarding-note">
        <Boxes size={20} />
        <div><strong>Create rooms now, or continue without one</strong><p>A room is a secure document workspace. Use rooms for departments, companies, clients, or data boundaries.</p></div>
        <Link className="button" to="/administration/billing">Skip for now</Link>
      </div>}

      <section className="room-summary-strip" aria-label="Room overview">
        <RoomMetric icon={Boxes} label="Total rooms" value={summary?.totalRooms} />
        <RoomMetric icon={CircleCheck} label="Active rooms" value={summary?.activeRooms} />
        <RoomMetric icon={Archive} label="Archived rooms" value={summary?.archivedRooms} />
        <RoomMetric icon={UsersRound} label="Assigned users" value={summary?.assignedUsers} />
      </section>

      <section className="admin-panel room-overview-panel">
        <div className="admin-panel__header">
          <div><h2>Organization rooms</h2><p>Members and content remain isolated by room. Archived rooms retain documents and audit history.</p></div>
          <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search rooms" aria-label="Search rooms" /></label>
        </div>
        {overview.error && <div className="inline-error">{overview.error.message}</div>}
        <div className="room-overview-table">
          <div className="room-overview-table__head">
            <span>Room</span><span>Members</span><span>Documents</span><span>Current size</span>
            <span>Configuration</span><span>Updated</span><span>Status</span><span />
          </div>
          {overview.isLoading ? <div className="admin-loading">Loading rooms...</div> :
            filteredRooms.length ? filteredRooms.map(room => <div className="room-overview-table__row" key={room.roomId}>
              <span className="room-name-cell">
                <span className="room-mark"><Boxes size={17} /></span>
                <span><button onClick={() => { update.reset(); setEditingRoom(room) }}>{room.displayName}</button><small>{room.description || `Room code: ${room.roomCode}`}</small></span>
              </span>
              <span>{room.memberCount}</span>
              <span>{room.documentCount.toLocaleString()}</span>
              <span>{formatBytes(room.storageBytes)}</span>
              <span>{room.configurationOverrideCount ? `${room.configurationOverrideCount} overrides` : 'Organization defaults'}</span>
              <span title={new Date(room.lastActivityAt).toLocaleString()}>{formatDate(room.lastActivityAt)}</span>
              <span><i className={`status ${room.status === 'Active' ? 'status--success' : 'status--neutral'}`}>{room.status}</i></span>
              <span><RoomActions room={room} onEdit={() => { update.reset(); setEditingRoom(room) }} onManageAccess={() => setAccessRoom(room)} onStatus={() => setStatusRoom(room)} /></span>
            </div>) :
              <div className="admin-empty room-empty"><Boxes size={24} /><strong>{search ? 'No rooms match your search' : 'No rooms yet'}</strong><span>{search ? 'Try a different name, code, or status.' : 'Create a room when you are ready to organize documents.'}</span></div>}
        </div>
      </section>
    </section>

    <RoomDialog
      open={editingRoom !== undefined}
      room={editingRoom || undefined}
      saving={create.isPending || update.isPending}
      error={(create.error || update.error)?.message}
      onOpenChange={open => { if (!open) setEditingRoom(undefined) }}
      onSave={request => editingRoom
        ? update.mutate({ roomId: editingRoom.roomId, request })
        : create.mutate(request)}
    />
    <RoomStatusDialog
      room={statusRoom}
      saving={changeStatus.isPending}
      error={changeStatus.error?.message}
      onOpenChange={open => { if (!open) setStatusRoom(undefined) }}
      onConfirm={() => statusRoom && changeStatus.mutate({
        room: statusRoom,
        status: statusRoom.status === 'Archived' ? 'Active' : 'Archived',
      })}
    />
    {accessRoom && <RepositoryAccessDialog
      open
      roomId={accessRoom.roomId}
      administrativeEntry
      onClose={() => setAccessRoom(undefined)}
      onSaved={refreshRooms}
    />}
  </AppShell>
}

function RoomMetric({ icon: Icon, label, value }: { icon: typeof Boxes; label: string; value?: number }) {
  return <div><span><Icon size={17} /></span><p>{label}<strong>{value ?? '-'}</strong></p></div>
}

function RoomActions({ room, onEdit, onManageAccess, onStatus }: { room: SaasRoomOverviewItem; onEdit: () => void; onManageAccess: () => void; onStatus: () => void }) {
  return <DropdownMenu.Root>
    <DropdownMenu.Trigger asChild><button className="icon-button table-action" aria-label={`Actions for ${room.displayName}`}><MoreHorizontal size={17} /></button></DropdownMenu.Trigger>
    <DropdownMenu.Portal><DropdownMenu.Content className="menu room-actions-menu" align="end">
      <DropdownMenu.Item onSelect={onEdit}><Pencil size={14} />Edit room details</DropdownMenu.Item>
      <DropdownMenu.Item onSelect={onManageAccess} disabled={room.status !== 'Active'}><LockKeyhole size={14} />Manage repository access</DropdownMenu.Item>
      <DropdownMenu.Separator />
      <DropdownMenu.Item onSelect={onStatus}>{room.status === 'Archived' ? <RotateCcw size={14} /> : <Archive size={14} />}{room.status === 'Archived' ? 'Restore room' : 'Archive room'}</DropdownMenu.Item>
    </DropdownMenu.Content></DropdownMenu.Portal>
  </DropdownMenu.Root>
}

function RoomDialog({ open, room, saving, error, onOpenChange, onSave }: {
  open: boolean
  room?: SaasRoomOverviewItem
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onSave: (request: RoomInput) => void
}) {
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  useEffect(() => {
    if (!open) return
    setName(room?.displayName || '')
    setDescription(room?.description || '')
  }, [open, room])
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (name.trim().length < 2) return
    onSave({ displayName: name.trim(), description: description.trim() || undefined })
  }
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog room-dialog">
    <div className="dialog__title-row">
      <div><Dialog.Title>{room ? 'Edit room' : 'Create room'}</Dialog.Title><Dialog.Description className="dialog__description">{room ? 'Update the room name and description. Its permanent room code will not change.' : 'Create a secure document workspace that inherits organization defaults.'}</Dialog.Description></div>
      <Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close>
    </div>
    <form onSubmit={submit}>
      <label className="field"><span>Room name</span><input autoFocus value={name} onChange={event => setName(event.target.value)} placeholder="Finance" maxLength={200} /></label>
      <label className="field"><span>Description <small>Optional</small></span><textarea value={description} onChange={event => setDescription(event.target.value)} placeholder="Documents for the finance department" maxLength={500} /></label>
      {room && <div className="room-code-note"><Settings2 size={15} /><span><small>Permanent room code</small><code>{room.roomCode}</code></span></div>}
      {error && <p className="form-error">{error}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || name.trim().length < 2}><Check size={15} />{room ? 'Save changes' : 'Create room'}</button></div>
    </form>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function RoomStatusDialog({ room, saving, error, onOpenChange, onConfirm }: {
  room?: SaasRoomOverviewItem
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onConfirm: () => void
}) {
  const restoring = room?.status === 'Archived'
  return <Dialog.Root open={room !== undefined} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog">
    <div className="dialog__title-row">
      <div><Dialog.Title>{restoring ? 'Restore room?' : 'Archive room?'}</Dialog.Title><Dialog.Description className="dialog__description">{restoring ? `${room?.displayName} will become available to its assigned members again.` : `${room?.displayName} will be hidden from document access. Its documents, settings, and audit history will be retained.`}</Dialog.Description></div>
      <Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close>
    </div>
    {error && <p className="form-error">{error}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className={`button ${restoring ? 'button--primary' : 'button--danger'}`} disabled={saving} onClick={onConfirm}>{restoring ? <RotateCcw size={15} /> : <Archive size={15} />}{restoring ? 'Restore room' : 'Archive room'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function formatBytes(value: number) {
  if (!value) return '0 B'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  const index = Math.min(Math.floor(Math.log(value) / Math.log(1024)), units.length - 1)
  return `${(value / 1024 ** index).toFixed(index === 0 ? 0 : 1)} ${units[index]}`
}

function formatDate(value: string) {
  const date = new Date(value)
  const today = new Date()
  return date.toDateString() === today.toDateString()
    ? `Today, ${date.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`
    : date.toLocaleDateString([], { month: 'short', day: 'numeric', year: date.getFullYear() === today.getFullYear() ? undefined : 'numeric' })
}
