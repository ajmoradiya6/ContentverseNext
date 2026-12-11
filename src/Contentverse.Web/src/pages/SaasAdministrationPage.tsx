import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  CalendarClock, History, Mail, Pencil, Plus, RefreshCw, Search, ShieldCheck,
  UserRound, UsersRound, X,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import type { CreateSaasInvitationRequest, UpdateSaasMemberRequest } from '../saas/models'
import type {
  SaasAdministrationOverview, SaasContentRole, SaasInvitationRecord,
  SaasMemberRecord, SaasMembershipStatus, SaasRoomAccessScope, RoomRecord,
  WorkspaceBootstrap,
} from '../types'
import { isTenantAdministrator, withoutTenantAdministratorAccess } from '../authorization'
import { AppShell } from '../components/AppShell'
import { useWorkspace } from '../workspace/workspace-context'

type View = 'members' | 'invitations'

export function SaasAdministrationPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [view, setView] = useState<View>('members')
  const [inviteOpen, setInviteOpen] = useState(false)
  const [selectedMember, setSelectedMember] = useState<SaasMemberRecord>()
  const user = workspace.bootstrap?.user
  const canAdminister = isTenantAdministrator(user)
  const overview = useQuery({
    queryKey: ['saas-administration'],
    queryFn: ({ signal }) => workspace.api.get<SaasAdministrationOverview>('/admin/saas/overview', signal),
    enabled: canAdminister,
  })
  const rooms = useQuery({
    queryKey: ['saas-rooms'],
    queryFn: ({ signal }) => workspace.api.get<RoomRecord[]>('/admin/saas/rooms', signal),
    enabled: canAdminister,
  })
  const invite = useMutation({
    mutationFn: (request: CreateSaasInvitationRequest) =>
      workspace.api.postJson<SaasInvitationRecord>('/admin/saas/invitations', request),
    onSuccess: async () => {
      setInviteOpen(false)
      await queryClient.invalidateQueries({ queryKey: ['saas-administration'] })
    },
  })
  const updateMember = useMutation({
    mutationFn: ({ member, request }: { member: SaasMemberRecord; request: UpdateSaasMemberRequest }) =>
      workspace.api.putJson<SaasMemberRecord>(`/admin/saas/members/${member.userId}`, request),
    onSuccess: async member => {
      setSelectedMember(undefined)

      const currentUserLostAdministration = member.userId === user?.userId
        && (!member.isTenantAdministrator || member.status !== 'Active')
      if (currentUserLostAdministration) {
        queryClient.setQueryData<WorkspaceBootstrap>(
          ['workspace-bootstrap', workspace.deploymentMode, workspace.selection?.tenantId],
          current => current
            ? { ...current, user: withoutTenantAdministratorAccess(current.user) }
            : current,
        )
      }

      await workspace.refresh()
      await queryClient.invalidateQueries({ queryKey: ['saas-administration'] })
    },
  })
  const revoke = useMutation({
    mutationFn: (invitationId: string) =>
      workspace.api.delete<SaasInvitationRecord>(`/admin/saas/invitations/${invitationId}`),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['saas-administration'] })
    },
  })
  const pendingInvitations = useMemo(
    () => overview.data?.invitations.filter(item => item.status === 'Pending') || [],
    [overview.data],
  )

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ['saas-administration'] })
  }

  return <AppShell pageTitle="Members & Access" showDocumentTools={false}>
    <section className="access-page saas-admin">
      <div className="page-heading access-page__heading">
        <div><h1>Members & Access</h1><p>Invite people and control who can use your organization</p></div>
        <button className="button" onClick={() => void refresh()} disabled={overview.isFetching}>
          <RefreshCw size={16} className={overview.isFetching ? 'spin' : ''} />Refresh
        </button>
      </div>

      {workspace.loading ? <div className="admin-loading admin-loading--page">Loading your workspace...</div>
        : !canAdminister ? <div className="admin-blocked"><span><ShieldCheck size={22} /></span><div><strong>Tenant administrator access required</strong><p>Your account cannot manage the subscription or members.</p></div></div>
          : overview.isError ? <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Plan and members could not be loaded</strong><p>{overview.error.message}</p></div></div>
            : overview.isLoading || !overview.data ? <div className="admin-loading admin-loading--page">Loading plan and members...</div>
              : <>
                <SubscriptionSummary overview={overview.data} />
                <div className="admin-tabs app-tabs" role="tablist" aria-label="SaaS administration views">
                  <button className={view === 'members' ? 'is-active' : ''} onClick={() => setView('members')}><UsersRound size={16} />Members <i>{overview.data.members.filter(member => member.status !== 'Removed').length}</i></button>
                  <button className={view === 'invitations' ? 'is-active' : ''} onClick={() => setView('invitations')}><Mail size={16} />Invitations <i>{pendingInvitations.length}</i></button>
                </div>
                {view === 'members'
                  ? <Members members={overview.data.members} onInvite={() => { invite.reset(); setInviteOpen(true) }} onEdit={member => { updateMember.reset(); setSelectedMember(member) }} />
                  : <Invitations invitations={overview.data.invitations} members={overview.data.members} revokingId={revoke.variables} error={revoke.error?.message} onInvite={() => { invite.reset(); setInviteOpen(true) }} onRevoke={id => revoke.mutate(id)} />}
              </>}
    </section>
    <InvitationDialog
      open={inviteOpen}
      availableSeats={overview.data?.subscription.availableSeats || 0}
      saving={invite.isPending}
      error={invite.error?.message}
      onOpenChange={setInviteOpen}
      rooms={(rooms.data || []).filter(room => room.status === 'Active')}
      onSave={request => invite.mutate(request)}
    />
    <MemberDialog
      member={selectedMember}
      saving={updateMember.isPending}
      error={updateMember.error?.message}
      onOpenChange={open => { if (!open) setSelectedMember(undefined) }}
      rooms={(rooms.data || []).filter(room => room.status === 'Active')}
      onSave={(member, request) => updateMember.mutate({ member, request })}
    />
  </AppShell>
}

function SubscriptionSummary({ overview }: { overview: SaasAdministrationOverview }) {
  const { subscription } = overview
  const used = subscription.assignedSeats + subscription.pendingSeats
  const percentage = subscription.purchasedSeats ? Math.min(100, used / subscription.purchasedSeats * 100) : 0
  return <section className="member-capacity">
    <div><span><UsersRound size={18} /></span><div><small>User capacity</small><strong>{used} of {subscription.purchasedSeats} seats used</strong></div></div>
    <div className="member-capacity__bar"><i style={{ width: `${percentage}%` }} /></div>
    <p><b>{subscription.assignedSeats}</b> assigned <span /><b>{subscription.pendingSeats}</b> pending <span /><strong>{subscription.availableSeats} available</strong></p>
  </section>
}

function Members({ members, onInvite, onEdit }: { members: SaasMemberRecord[]; onInvite: () => void; onEdit: (member: SaasMemberRecord) => void }) {
  const visible = members.filter(member => member.status !== 'Removed')
  return <section className="admin-panel admin-panel--table">
    <div className="admin-panel__header"><div><h2>Members</h2><p>Administrators manage the tenant. Content access consumes one user seat.</p></div><button className="button button--primary" onClick={onInvite}><Plus size={16} />Invite member</button></div>
    <div className="saas-member-table">
      <div className="saas-member-table__head"><span>Member</span><span>Content access</span><span>Administration</span><span>Status</span><span /></div>
      {visible.length ? visible.map(member => <div key={member.userId}>
        <span className="user-cell"><i className="avatar avatar--small">{initials(member.displayName)}</i><span><strong>{member.displayName}</strong><small>{member.email}</small></span></span>
        <span className="access-summary">{member.contentRole ? <><i className="access-label">{roleLabel(member.contentRole)}</i><small className="room-summary">{roomSummary(member.roomAccessScope, member.rooms)}</small></> : <span className="muted">No content access</span>}</span>
        <span>{member.isTenantOwner ? <i className="status status--info">Organization owner</i> : member.isTenantAdministrator ? <i className="status status--info">Tenant administrator</i> : <span className="muted">Standard user</span>}</span>
        <span><i className={`status ${membershipStatusClass(member.status)}`}>{member.status}</i></span>
        <span><button className="icon-button table-action" aria-label={`Edit ${member.displayName}`} onClick={() => onEdit(member)}><Pencil size={15} /></button></span>
      </div>) : <div className="admin-empty"><strong>No members</strong><span>Invite the first user to this tenant.</span></div>}
    </div>
  </section>
}

function Invitations({ invitations, members, revokingId, error, onInvite, onRevoke }: { invitations: SaasInvitationRecord[]; members: SaasMemberRecord[]; revokingId?: string; error?: string; onInvite: () => void; onRevoke: (id: string) => void }) {
  const [invitationView, setInvitationView] = useState<'pending' | 'history'>('pending')
  const [search, setSearch] = useState('')
  const pending = invitations.filter(invitation => invitation.status === 'Pending')
  const history = invitations.filter(invitation => invitation.status !== 'Pending')
  const membersByEmail = new Map(members.map(member => [member.email.trim().toLowerCase(), member]))
  const source = invitationView === 'pending' ? pending : history
  const normalizedSearch = search.trim().toLowerCase()
  const visible = normalizedSearch
    ? source.filter(invitation =>
      [invitation.displayName, invitation.email, invitation.status]
        .some(value => value?.toLowerCase().includes(normalizedSearch)))
    : source
  return <section className="admin-panel admin-panel--table">
    <div className="admin-panel__header"><div><h2>Invitations</h2><p>Pending invitations reserve a seat until accepted, revoked, or expired.</p></div><button className="button button--primary" onClick={onInvite}><Plus size={16} />Invite member</button></div>
    <div className="invitation-toolbar">
      <div className="view-switch" role="tablist" aria-label="Invitation views">
        <button className={invitationView === 'pending' ? 'is-active' : ''} onClick={() => setInvitationView('pending')}><Mail size={14} />Pending <i>{pending.length}</i></button>
        <button className={invitationView === 'history' ? 'is-active' : ''} onClick={() => setInvitationView('history')}><History size={14} />History <i>{history.length}</i></button>
      </div>
      <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder={`Search ${invitationView}`} aria-label={`Search ${invitationView} invitations`} /></label>
    </div>
    {invitationView === 'history' && <div className="invitation-history-note"><History size={14} /><span>History records each invitation outcome. Removing a member later does not change an accepted invitation.</span></div>}
    {error && <div className="inline-error">{error}</div>}
    <div className="saas-invitation-table">
      <div className="saas-invitation-table__head"><span>Invited user</span><span>Access</span><span>{invitationView === 'pending' ? 'Expires' : 'Invited'}</span><span>Status</span><span /></div>
      {visible.length ? visible.map(invitation => {
        const member = membersByEmail.get(invitation.email.trim().toLowerCase())
        const lifecycleNote = invitation.status === 'Accepted' && member?.status === 'Removed'
          ? 'Member later removed'
          : invitation.status === 'Accepted' && member?.status === 'Suspended'
            ? 'Member currently suspended'
            : undefined
        return <div key={invitation.invitationId}>
          <span><strong>{invitation.displayName || invitation.email}</strong><small>{invitation.displayName ? invitation.email : 'Invited by email'}</small></span>
          <span className="access-summary"><strong>{accessDescription(invitation.contentRole, invitation.isTenantAdministrator)}</strong><small className="room-summary">{roomSummary(invitation.roomAccessScope, invitation.rooms)}</small></span>
          <span>{formatDate(invitationView === 'pending' ? invitation.expiresAt : invitation.createdAt)}</span>
          <span className="invitation-status-summary"><i className={`status ${invitationStatusClass(invitation.status)}`}>{invitation.status}</i>{lifecycleNote && <small>{lifecycleNote}</small>}</span>
          <span>{invitation.status === 'Pending' && <button className="button button--danger-link" disabled={revokingId === invitation.invitationId} onClick={() => onRevoke(invitation.invitationId)}>Revoke</button>}</span>
        </div>
      }) : <div className="admin-empty"><strong>{normalizedSearch ? 'No matching invitations' : invitationView === 'pending' ? 'No pending invitations' : 'No invitation history'}</strong><span>{normalizedSearch ? 'Try a different name, email, or status.' : invitationView === 'pending' ? 'New invitations requiring action will appear here.' : 'Completed invitation attempts will appear here.'}</span></div>}
    </div>
  </section>
}

function InvitationDialog({ open, availableSeats, rooms, saving, error, onOpenChange, onSave }: { open: boolean; availableSeats: number; rooms: RoomRecord[]; saving: boolean; error?: string; onOpenChange: (open: boolean) => void; onSave: (request: CreateSaasInvitationRequest) => void }) {
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [contentRole, setContentRole] = useState<SaasContentRole | ''>('Member')
  const [isAdmin, setIsAdmin] = useState(false)
  const [roomScope, setRoomScope] = useState<SaasRoomAccessScope>('Selected')
  const [roomIds, setRoomIds] = useState<string[]>([])
  const [validation, setValidation] = useState<string>()
  useEffect(() => {
    if (!open) return
    setEmail('')
    setDisplayName('')
    setContentRole('Member')
    setIsAdmin(false)
    setRoomScope('Selected')
    setRoomIds([])
    setValidation(undefined)
  }, [open])
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!email.trim() || !email.includes('@')) return setValidation('Enter a valid email address.')
    if (!contentRole && !isAdmin) return setValidation('Choose content access or tenant administrator access.')
    if (contentRole && roomScope === 'Selected' && !roomIds.length) return setValidation('Choose at least one room.')
    onSave({ email: email.trim(), displayName: displayName.trim() || undefined, contentRole: contentRole || undefined, isTenantAdministrator: isAdmin, roomAccessScope: contentRole ? roomScope : 'None', roomIds: contentRole && roomScope === 'Selected' ? roomIds : [] })
  }
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Invite a member</Dialog.Title><Dialog.Description className="dialog__description">The invitation must be accepted using this verified email address.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <form onSubmit={submit}>
      <div className="form-grid"><label className="field"><span>Email address</span><input type="email" autoFocus value={email} onChange={event => setEmail(event.target.value)} placeholder="name@company.com" /></label><label className="field"><span>Name <small>Optional</small></span><input value={displayName} onChange={event => setDisplayName(event.target.value)} placeholder="Full name" /></label></div>
      <label className="field"><span>Access preset <small>Uses one seat when enabled</small></span><select value={contentRole} onChange={event => setContentRole(event.target.value as SaasContentRole | '')}><option value="Member">Contributor - create and manage documents</option><option value="Viewer">Viewer - view and download documents</option><option value="">Administrator only - no document access</option></select></label>
      {contentRole && <RoomAccessFields rooms={rooms} scope={roomScope} roomIds={roomIds} onScope={setRoomScope} onRooms={setRoomIds} />}
      <label className="switch-row"><input type="checkbox" checked={isAdmin} onChange={event => setIsAdmin(event.target.checked)} /><span><strong>Tenant administrator</strong><small>Can manage the tenant and members. Administration alone does not use a seat.</small></span></label>
      <div className="seat-note"><UserRound size={16} /><span><strong>{contentRole ? 'This invitation reserves one user seat.' : 'This invitation does not reserve a user seat.'}</strong><small>{availableSeats} seats currently available</small></span></div>
      {(validation || error) && <p className="form-error">{validation || error}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || (Boolean(contentRole) && availableSeats < 1)}>{saving ? 'Sending...' : 'Send invitation'}</button></div>
    </form>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function MemberDialog({ member, rooms, saving, error, onOpenChange, onSave }: { member?: SaasMemberRecord; rooms: RoomRecord[]; saving: boolean; error?: string; onOpenChange: (open: boolean) => void; onSave: (member: SaasMemberRecord, request: UpdateSaasMemberRequest) => void }) {
  const [contentRole, setContentRole] = useState<SaasContentRole | ''>('')
  const [isAdmin, setIsAdmin] = useState(false)
  const [status, setStatus] = useState<SaasMembershipStatus>('Active')
  const [roomScope, setRoomScope] = useState<SaasRoomAccessScope>('None')
  const [roomIds, setRoomIds] = useState<string[]>([])
  const [validation, setValidation] = useState<string>()
  useEffect(() => {
    if (!member) return
    setContentRole(member.contentRole || '')
    setIsAdmin(member.isTenantAdministrator)
    setStatus(member.status)
    setRoomScope(member.roomAccessScope)
    setRoomIds(member.rooms.map(room => room.roomId))
    setValidation(undefined)
  }, [member])
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!member) return
    if (!contentRole && !isAdmin && status !== 'Removed') return setValidation('Choose content access or tenant administrator access.')
    if (contentRole && roomScope === 'Selected' && !roomIds.length) return setValidation('Choose at least one room.')
    onSave(member, {
      contentRole: status === 'Removed' ? member.contentRole : contentRole || undefined,
      isTenantAdministrator: status === 'Removed' ? member.isTenantAdministrator : isAdmin,
      roomAccessScope: contentRole ? roomScope : 'None',
      roomIds: contentRole && roomScope === 'Selected' ? roomIds : [],
      status,
      expectedVersion: member.version,
    })
  }
  return <Dialog.Root open={Boolean(member)} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Edit member</Dialog.Title><Dialog.Description className="dialog__description">{member?.displayName}<br />{member?.email}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <form onSubmit={submit}>
      <label className="field"><span>Access preset <small>Uses one seat when enabled</small></span><select value={contentRole} disabled={status === 'Removed' || member?.isTenantOwner} onChange={event => setContentRole(event.target.value as SaasContentRole | '')}><option value="Member">Contributor - create and manage documents</option><option value="Viewer">Viewer - view and download documents</option><option value="">Administrator only - no document access</option></select></label>
      {contentRole && <RoomAccessFields rooms={rooms} scope={roomScope} roomIds={roomIds} onScope={setRoomScope} onRooms={setRoomIds} />}
      <label className="switch-row"><input type="checkbox" checked={isAdmin} disabled={status === 'Removed' || member?.isTenantOwner} onChange={event => setIsAdmin(event.target.checked)} /><span><strong>Tenant administrator</strong><small>Can manage the tenant, subscription, and members.</small></span></label>
      <label className="field"><span>Account status</span><select value={status} disabled={member?.isTenantOwner} onChange={event => setStatus(event.target.value as SaasMembershipStatus)}><option value="Active">Active</option><option value="Suspended">Suspended</option><option value="Removed">Remove from tenant</option></select></label>
      {member?.isTenantOwner && <div className="seat-note"><ShieldCheck size={16} /><span><strong>Organization owner is protected.</strong><small>Transfer ownership before removing or demoting this account.</small></span></div>}
      {status === 'Suspended' && <div className="seat-note seat-note--warning"><CalendarClock size={16} /><span><strong>Suspended users cannot sign in.</strong><small>Their user seat remains reserved.</small></span></div>}
      {status === 'Removed' && <div className="seat-note seat-note--danger"><X size={16} /><span><strong>This user will lose tenant access.</strong><small>Their user seat will become available.</small></span></div>}
      {(validation || error) && <p className="form-error">{validation || error}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving}>{saving ? 'Saving...' : 'Save changes'}</button></div>
    </form>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function roleLabel(role: SaasContentRole) {
  return role === 'Member' ? 'Contributor' : 'Viewer'
}

function RoomAccessFields({ rooms, scope, roomIds, onScope, onRooms }: { rooms: RoomRecord[]; scope: SaasRoomAccessScope; roomIds: string[]; onScope: (scope: SaasRoomAccessScope) => void; onRooms: (ids: string[]) => void }) {
  const toggle = (roomId: string) => onRooms(roomIds.includes(roomId) ? roomIds.filter(id => id !== roomId) : [...roomIds, roomId])
  return <fieldset className="room-access-fields"><legend>Room access</legend>
    <label><input type="radio" checked={scope === 'Selected'} onChange={() => onScope('Selected')} /><span><strong>Selected rooms</strong><small>Access only the rooms checked below.</small></span></label>
    {scope === 'Selected' && <div className="room-checks">{rooms.map(room => <label key={room.roomId}><input type="checkbox" checked={roomIds.includes(room.roomId)} onChange={() => toggle(room.roomId)} />{room.displayName}</label>)}</div>}
    <label><input type="radio" checked={scope === 'AllCurrentAndFuture'} onChange={() => onScope('AllCurrentAndFuture')} /><span><strong>All rooms</strong><small>Includes every current room and any room created later.</small></span></label>
  </fieldset>
}

function roomSummary(scope: SaasRoomAccessScope, rooms: { displayName: string }[]) {
  if (scope === 'AllCurrentAndFuture') return 'All current and future rooms'
  if (scope === 'Selected') return rooms.map(room => room.displayName).join(', ')
  return 'No rooms'
}

function accessDescription(role: SaasContentRole | undefined, isAdmin: boolean) {
  return [role ? roleLabel(role) : undefined, isAdmin ? 'Tenant administrator' : undefined].filter(Boolean).join(' + ')
}

function initials(name: string) {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map(value => value[0].toUpperCase()).join('')
}

function formatDate(value: string) {
  return new Intl.DateTimeFormat(undefined, { month: 'short', day: 'numeric', year: 'numeric' }).format(new Date(value))
}

function membershipStatusClass(status: SaasMembershipStatus) {
  return status === 'Active' ? 'status--success' : status === 'Suspended' ? 'status--warning' : 'status--neutral'
}

function invitationStatusClass(status: string) {
  return status === 'Pending' ? 'status--warning' : status === 'Accepted' ? 'status--success' : 'status--neutral'
}
