import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, Boxes, CalendarCheck, Check, ChevronLeft, ChevronRight, CircleCheck, CircleX, ClipboardCheck, Copy, Download, FileSearch, History, KeyRound, LockKeyhole, MoreHorizontal, Plus, Printer, RefreshCw, Search, ShieldAlert, ShieldCheck, UsersRound, X } from 'lucide-react'
import { useCallback, useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import { AppShell } from '../components/AppShell'
import { RepositoryAccessDialog } from '../components/access/RepositoryAccessDialog'
import type {
  RepositoryAccessCertificationCampaign, RepositoryAccessCertificationItem, RepositoryAccessCertificationTemplate, RepositoryAccessGovernancePolicy, RepositoryAccessGrantReviewRecord, RepositoryAccessRequestRecord, RepositoryAccessRiskFinding, RepositoryAccessRiskScanResult, RepositoryApprovalDelegationResolution, RepositoryFolderOption, RepositoryGroupRecord, RepositoryPermissionAuditPage, RepositoryPermissionAuditRecord, RepositoryPermissionDefinition, RepositoryPrincipalRecord,
  RepositoryAccessSimulationResult, RepositoryAuthorizationReadiness, RepositoryRoleRecord, RepositoryRoomAccessOverview, RepositoryUserAccessReport, RoomRecord,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type View = 'rooms' | 'roles' | 'groups' | 'check' | 'governance' | 'certifications' | 'risks' | 'history'

export function RepositoryPermissionsPage({ initialView = 'rooms' }: { initialView?: View }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [view, setView] = useState<View>(initialView)
  const [role, setRole] = useState<RepositoryRoleRecord | 'new' | null>(null)
  const [group, setGroup] = useState<RepositoryGroupRecord | 'new' | null>(null)
  const definitions = useQuery({ queryKey: ['repository-permission-definitions'], queryFn: ({ signal }) => workspace.api.get<RepositoryPermissionDefinition[]>('/api/admin/repository-permissions/definitions', signal) })
  const roles = useQuery({ queryKey: ['repository-roles'], queryFn: ({ signal }) => workspace.api.get<RepositoryRoleRecord[]>('/api/admin/repository-permissions/roles', signal) })
  const groups = useQuery({ queryKey: ['repository-groups'], queryFn: ({ signal }) => workspace.api.get<RepositoryGroupRecord[]>('/api/admin/repository-permissions/groups', signal) })
  const principals = useQuery({ queryKey: ['repository-principals'], queryFn: ({ signal }) => workspace.api.get<RepositoryPrincipalRecord[]>('/api/admin/repository-permissions/principals', signal) })
  const administrativeRooms = useQuery({ queryKey: ['repository-administrative-rooms'], queryFn: ({ signal }) => workspace.api.get<RoomRecord[]>('/api/admin/repository-permissions/rooms', signal) })
  const users = (principals.data || []).filter(value => value.subjectType === 'User')

  const roleMutation = useMutation({
    mutationFn: ({ roleCode, body }: { roleCode: string; body: unknown }) => workspace.api.putJson<RepositoryRoleRecord>(`/api/admin/repository-permissions/roles/${encodeURIComponent(roleCode)}`, body),
    onSuccess: async () => { setRole(null); await queryClient.invalidateQueries({ queryKey: ['repository-roles'] }) },
  })
  const groupMutation = useMutation({
    mutationFn: ({ groupId, body }: { groupId?: string; body: unknown }) => groupId
      ? workspace.api.putJson<RepositoryGroupRecord>(`/api/admin/repository-permissions/groups/${groupId}`, body)
      : workspace.api.postJson<RepositoryGroupRecord>('/api/admin/repository-permissions/groups', body),
    onSuccess: async () => {
      setGroup(null)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['repository-groups'] }),
        queryClient.invalidateQueries({ queryKey: ['repository-principals'] }),
      ])
    },
  })
  const loading = definitions.isLoading || roles.isLoading || groups.isLoading || principals.isLoading || administrativeRooms.isLoading
  const error = definitions.error || roles.error || groups.error || principals.error || administrativeRooms.error
  const refresh = async () => Promise.all([
    queryClient.invalidateQueries({ queryKey: ['repository-permission-definitions'] }),
    queryClient.invalidateQueries({ queryKey: ['repository-roles'] }),
    queryClient.invalidateQueries({ queryKey: ['repository-groups'] }),
    queryClient.invalidateQueries({ queryKey: ['repository-principals'] }),
    queryClient.invalidateQueries({ queryKey: ['repository-administrative-rooms'] }),
  ])

  return <AppShell pageTitle="Access & Permissions" showDocumentTools={false}>
    <section className="access-page repository-permissions-page">
      <div className="page-heading access-page__heading"><div><h1>Access & Permissions</h1><p>Reusable repository roles and groups for rooms and folders</p></div><button className="button" onClick={() => void refresh()} disabled={loading}><RefreshCw size={16} className={loading ? 'spin' : ''} />Refresh</button></div>
      <div className="admin-tabs app-tabs" role="tablist" aria-label="Repository permission views">
        <button role="tab" aria-selected={view === 'rooms'} className={view === 'rooms' ? 'is-active' : ''} onClick={() => setView('rooms')}><Boxes size={16} />Room access</button>
        <button role="tab" aria-selected={view === 'roles'} className={view === 'roles' ? 'is-active' : ''} onClick={() => setView('roles')}><ShieldCheck size={16} />Permission roles</button>
        <button role="tab" aria-selected={view === 'groups'} className={view === 'groups' ? 'is-active' : ''} onClick={() => setView('groups')}><UsersRound size={16} />Groups</button>
        <button role="tab" aria-selected={view === 'check'} className={view === 'check' ? 'is-active' : ''} onClick={() => setView('check')}><FileSearch size={16} />Check access</button>
        <button role="tab" aria-selected={view === 'governance'} className={view === 'governance' ? 'is-active' : ''} onClick={() => setView('governance')}><ClipboardCheck size={16} />Requests & reviews</button>
        <button role="tab" aria-selected={view === 'certifications'} className={view === 'certifications' ? 'is-active' : ''} onClick={() => setView('certifications')}><CalendarCheck size={16} />Certifications</button>
        <button role="tab" aria-selected={view === 'risks'} className={view === 'risks' ? 'is-active' : ''} onClick={() => setView('risks')}><ShieldAlert size={16} />Access risks</button>
        <button role="tab" aria-selected={view === 'history'} className={view === 'history' ? 'is-active' : ''} onClick={() => setView('history')}><History size={16} />History</button>
      </div>
      {error ? <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Permission settings could not be loaded</strong><p>{error.message}</p></div></div>
        : loading ? <div className="admin-loading admin-loading--page">Loading access and permissions...</div>
          : view === 'rooms'
            ? <RoomAccessPanel />
            : view === 'roles'
              ? <RoleTable roles={roles.data || []} onCreate={() => setRole('new')} onOpen={setRole} />
            : view === 'groups'
              ? <GroupTable groups={groups.data || []} onCreate={() => setGroup('new')} onOpen={setGroup} />
              : view === 'check'
                ? <CheckAccessPanel users={users} roles={roles.data || []} rooms={administrativeRooms.data || []} />
                : view === 'governance'
                  ? <AccessGovernancePanel roles={roles.data || []} principals={principals.data || []} />
                  : view === 'certifications'
                    ? <AccessCertificationAdminPanel users={users} />
                    : view === 'risks'
                      ? <AccessRiskPanel />
                      : <PermissionHistoryPanel users={users} />}
    </section>
    <RepositoryRoleDialog open={role !== null} value={role} roles={roles.data || []} definitions={definitions.data || []} saving={roleMutation.isPending} error={roleMutation.error?.message} onClose={() => setRole(null)} onSave={(roleCode, body) => roleMutation.mutate({ roleCode, body })} />
    <RepositoryGroupDialog open={group !== null} value={group} users={users} saving={groupMutation.isPending} error={groupMutation.error?.message} onClose={() => setGroup(null)} onSave={(groupId, body) => groupMutation.mutate({ groupId, body })} />
  </AppShell>
}

function RoomAccessPanel() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [search, setSearch] = useState('')
  const [selectedRoom, setSelectedRoom] = useState<RepositoryRoomAccessOverview>()
  const overview = useQuery({
    queryKey: ['repository-room-access-overview'],
    queryFn: ({ signal }) => workspace.api.get<RepositoryRoomAccessOverview[]>(
      '/api/admin/repository-permissions/room-access', signal),
  })
  const readiness = useQuery({
    queryKey: ['repository-authorization-readiness'],
    queryFn: ({ signal }) => workspace.api.get<RepositoryAuthorizationReadiness>(
      '/api/admin/repository-permissions/rollout-readiness', signal),
  })
  const rooms = overview.data || []
  const filteredRows = rooms.filter(room => {
    const value = search.trim().toLowerCase()
    return !value || [room.displayName, room.roomCode, room.description]
      .some(field => field?.toLowerCase().includes(value))
  })
  const configuredRooms = rooms.filter(room => room.isConfigured).length
  const groupAssignments = rooms.reduce((total, room) => total + room.groupAssignmentCount, 0)
  const userExceptions = rooms.reduce((total, room) => total + room.userExceptionCount, 0)
  const refresh = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['repository-access'] }),
      queryClient.invalidateQueries({ queryKey: ['repository-room-access-overview'] }),
      queryClient.invalidateQueries({ queryKey: ['repository-authorization-readiness'] }),
    ])
  }

  return <div className="repository-room-access">
    {readiness.data && <section className={`repository-readiness ${readiness.data.isReady ? 'repository-readiness--ready' : 'repository-readiness--blocked'}`} aria-live="polite">
      <span>{readiness.data.isReady ? <CircleCheck size={20} /> : <AlertTriangle size={20} />}</span>
      <div><strong>{readiness.data.isReady ? 'Authorization cutover ready' : 'Action required before production'}</strong>
        {readiness.data.isReady
          ? <p>Every active room and restricted folder has safe access settings. The location-based authorization migration is active.</p>
          : <><p>The current configuration is safe for setup, but production readiness remains blocked:</p><ul>{readiness.data.blockers.map(blocker => <li key={blocker}>{blocker}</li>)}</ul></>}
      </div>
    </section>}
    {readiness.error && <div className="inline-error">Production readiness could not be checked: {readiness.error.message}</div>}
    <section className="repository-room-access__summary" aria-label="Room access summary">
      <div><span><Boxes size={17} /></span><p>Active rooms<strong>{rooms.length}</strong></p></div>
      <div><span><LockKeyhole size={17} /></span><p>Configured rooms<strong>{configuredRooms}</strong></p></div>
      <div><span><UsersRound size={17} /></span><p>Group assignments<strong>{groupAssignments}</strong></p></div>
      <div><span><ShieldCheck size={17} /></span><p>User exceptions<strong>{userExceptions}</strong></p></div>
    </section>
    <section className="admin-panel repository-room-access__panel">
      <div className="admin-panel__header">
        <div><h2>Room access</h2><p>Choose who can enter each room. Folder restrictions are managed from the same access dialog.</p></div>
        <div className="repository-room-access__tools"><label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search rooms" aria-label="Search rooms" /></label><button className="button" onClick={() => void refresh()}><RefreshCw size={15} />Refresh</button></div>
      </div>
      <div className="repository-room-access__notice"><ShieldCheck size={15} /><span>A seat allows a member to use Contentverse. It does not grant entry to a room. Configure at least one group or user below.</span></div>
      <div className="repository-room-access__table">
        <div className="repository-room-access__head"><span>Room</span><span>Access</span><span>Groups</span><span>User exceptions</span><span>Assignments</span><span /></div>
        {overview.isLoading ? <div className="admin-loading">Loading room access...</div> : overview.error ? <div className="inline-error">{overview.error.message}</div> : filteredRows.length ? filteredRows.map(room =>
          <div className="repository-room-access__row" key={room.roomId}>
            <span className="repository-room-access__name"><i><Boxes size={16} /></i><span><strong>{room.displayName}</strong><small>{room.description || `Room code: ${room.roomCode}`}</small></span></span>
            <span><i className={`status ${room.isConfigured ? 'status--success' : 'status--warning'}`}>{room.isConfigured ? 'Configured' : 'Not configured'}</i></span>
            <span>{room.groupAssignmentCount}</span><span>{room.userExceptionCount}</span><span>{room.assignmentCount}<small>{room.restrictedFolderCount ? ` · ${room.restrictedFolderCount} restricted folders` : ''}</small></span>
            <span><button className="button button--small" onClick={() => setSelectedRoom(room)}><LockKeyhole size={14} />{room.isConfigured ? 'Manage access' : 'Set access'}</button></span>
          </div>
        ) : <div className="admin-empty"><Boxes size={24} /><strong>{search ? 'No rooms match your search' : 'No active rooms'}</strong><span>{search ? 'Try a different room name or code.' : 'Create a room before assigning repository access.'}</span></div>}
      </div>
    </section>
    {selectedRoom && <RepositoryAccessDialog open roomId={selectedRoom.roomId} administrativeEntry onClose={() => setSelectedRoom(undefined)} onSaved={refresh} />}
  </div>
}

function AccessCertificationAdminPanel({ users }: { users: RepositoryPrincipalRecord[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const rooms = workspace.bootstrap?.rooms || []
  const [roomId, setRoomId] = useState(rooms[0]?.roomId || '')
  const [folderId, setFolderId] = useState('')
  const [name, setName] = useState('Quarterly access certification')
  const [startsAt, setStartsAt] = useState(() => new Date(Date.now() + 60000).toISOString().slice(0, 16))
  const [dueAt, setDueAt] = useState(() => new Date(Date.now() + 14 * 86400000).toISOString().slice(0, 16))
  const [selectedId, setSelectedId] = useState('')
  const [templateName, setTemplateName] = useState('Quarterly access review')
  const [intervalMonths, setIntervalMonths] = useState<1 | 3 | 6 | 12>(3)
  const [reviewWindowDays, setReviewWindowDays] = useState(14)
  const [nextRunAt, setNextRunAt] = useState(() => new Date(Date.now() + 86400000).toISOString().slice(0, 16))
  const [editingTemplate, setEditingTemplate] = useState<RepositoryAccessCertificationTemplate | null>(null)
  const [reviewerUserIds, setReviewerUserIds] = useState<string[]>([])
  const [selectedItemIds, setSelectedItemIds] = useState<string[]>([])
  const [cancellationNote, setCancellationNote] = useState('')
  useEffect(() => { if (!roomId && rooms[0]) setRoomId(rooms[0].roomId) }, [roomId, rooms])
  const folders = useQuery({ queryKey: ['repository-certification-folders', roomId], queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(`/api/admin/repository-permissions/folders?roomId=${roomId}`, signal), enabled: Boolean(roomId) })
  const campaigns = useQuery({ queryKey: ['repository-certifications'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessCertificationCampaign[]>('/api/admin/repository-permissions/certifications', signal) })
  const templates = useQuery({ queryKey: ['repository-certification-templates'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessCertificationTemplate[]>('/api/admin/repository-permissions/certification-templates', signal) })
  useEffect(() => { if (!selectedId && campaigns.data?.[0]) setSelectedId(campaigns.data[0].campaignId) }, [campaigns.data, selectedId])
  const items = useQuery({ queryKey: ['repository-certification-items', selectedId], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessCertificationItem[]>(`/api/admin/repository-permissions/certifications/${selectedId}/items`, signal), enabled: Boolean(selectedId) })
  const create = useMutation({
    mutationFn: () => workspace.api.postJson<RepositoryAccessCertificationCampaign>('/api/admin/repository-permissions/certifications', { name: name.trim(), roomId, folderId: folderId || undefined, startsAt: new Date(startsAt).toISOString(), dueAt: new Date(dueAt).toISOString() }),
    onSuccess: async value => { setSelectedId(value.campaignId); await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-certifications'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const saveTemplate = useMutation({
    mutationFn: ({ template, toggle = false }: { template?: RepositoryAccessCertificationTemplate; toggle?: boolean }) => {
      const body = toggle && template
        ? { ...template, isActive: !template.isActive, expectedVersion: template.version }
        : { name: templateName.trim(), roomId, folderId: folderId || undefined, intervalMonths, reviewWindowDays, nextRunAt: new Date(nextRunAt).toISOString(), isActive: editingTemplate?.isActive ?? true, expectedVersion: editingTemplate?.version }
      const target = toggle ? template : editingTemplate
      return target
        ? workspace.api.putJson<RepositoryAccessCertificationTemplate>(`/api/admin/repository-permissions/certification-templates/${target.templateId}`, body)
        : workspace.api.postJson<RepositoryAccessCertificationTemplate>('/api/admin/repository-permissions/certification-templates', body)
    },
    onSuccess: async () => { setEditingTemplate(null); await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-certification-templates'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const bulkAttest = useMutation({
    mutationFn: (itemIds: string[]) => workspace.api.postJson<{ attestedCount: number }>(`/api/repository/access-approvals/certifications/${selectedId}/bulk-attest`, { itemIds, note: 'Bulk attested from certification dashboard' }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-certification-items'] }), queryClient.invalidateQueries({ queryKey: ['repository-certifications'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const saveReviewers = useMutation({
    mutationFn: (campaign: RepositoryAccessCertificationCampaign) => workspace.api.putJson<RepositoryAccessCertificationCampaign>(`/api/admin/repository-permissions/certifications/${campaign.campaignId}/reviewers`, { reviewerUserIds, expectedVersion: campaign.version }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-certifications'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const cancelCampaign = useMutation({
    mutationFn: (campaign: RepositoryAccessCertificationCampaign) => workspace.api.postJson<RepositoryAccessCertificationCampaign>(`/api/admin/repository-permissions/certifications/${campaign.campaignId}/cancel`, { note: cancellationNote.trim(), expectedVersion: campaign.version }),
    onSuccess: async () => { setCancellationNote(''); await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-certifications'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const exportReport = async (campaign: RepositoryAccessCertificationCampaign, format: 'csv' | 'pdf') => {
    const blob = await workspace.api.download(`/api/admin/repository-permissions/certifications/${campaign.campaignId}/export?format=${format}`)
    const url = URL.createObjectURL(blob); const link = document.createElement('a'); link.href = url; link.download = `access-certification-${campaign.campaignId}.${format}`; link.click(); URL.revokeObjectURL(url)
  }
  const selected = campaigns.data?.find(value => value.campaignId === selectedId)
  const pendingItems = (items.data || []).filter(item => item.decision === 'Pending')
  useEffect(() => { setReviewerUserIds(selected?.reviewerUserIds || []); setSelectedItemIds([]); setCancellationNote('') }, [selectedId, selected?.version])
  const editTemplate = (template: RepositoryAccessCertificationTemplate) => {
    setEditingTemplate(template); setTemplateName(template.name); setRoomId(template.roomId); setFolderId(template.folderId || '')
    setIntervalMonths(template.intervalMonths); setReviewWindowDays(template.reviewWindowDays); setNextRunAt(new Date(template.nextRunAt).toISOString().slice(0, 16))
  }
  const allCampaigns = campaigns.data || []
  const totalEntries = allCampaigns.reduce((sum, value) => sum + value.totalItems, 0)
  const decidedEntries = allCampaigns.reduce((sum, value) => sum + value.totalItems - value.pendingItems, 0)
  const completion = totalEntries ? Math.round(decidedEntries * 100 / totalEntries) : 0
  return <div className="repository-governance">
    <div className="metric-strip"><div className="metric"><span><CalendarCheck size={17} /></span><div><small>Active campaigns</small><strong>{allCampaigns.filter(value => value.status === 'Active' || value.status === 'Overdue').length}</strong><p>{allCampaigns.filter(value => value.status === 'Overdue').length} overdue</p></div></div><div className="metric"><span><ClipboardCheck size={17} /></span><div><small>Pending decisions</small><strong>{allCampaigns.reduce((sum, value) => sum + value.pendingItems, 0)}</strong><p>Across all certification campaigns</p></div></div><div className="metric"><span><CircleCheck size={17} /></span><div><small>Completion</small><strong>{completion}%</strong><p>{decidedEntries} of {totalEntries} entries decided</p></div></div><div className="metric"><span><RefreshCw size={17} /></span><div><small>Recurring schedules</small><strong>{(templates.data || []).filter(value => value.isActive).length}</strong><p>{templates.data?.length || 0} templates configured</p></div></div></div>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Schedule access certification</h2><p>Snapshot effective access for a room or folder. Child folders are included automatically.</p></div><button className="button button--primary" disabled={!name.trim() || !roomId || create.isPending} onClick={() => create.mutate()}><Plus size={15} />{create.isPending ? 'Creating...' : 'Create campaign'}</button></div><div className="governance-policy__settings"><label className="field"><span>Campaign name</span><input value={name} onChange={event => setName(event.target.value)} /></label><label className="field"><span>Room</span><select value={roomId} onChange={event => { setRoomId(event.target.value); setFolderId('') }}><option value="">Select room</option>{rooms.map(room => <option key={room.roomId} value={room.roomId}>{room.displayName}</option>)}</select></label><label className="field"><span>Folder</span><select value={folderId} onChange={event => setFolderId(event.target.value)} disabled={!roomId}><option value="">Room root</option>{(folders.data || []).map(folder => <option key={folder.folderId} value={folder.folderId}>{folder.path}</option>)}</select></label><label className="field"><span>Starts</span><input type="datetime-local" value={startsAt} onChange={event => setStartsAt(event.target.value)} /></label><label className="field"><span>Due</span><input type="datetime-local" value={dueAt} onChange={event => setDueAt(event.target.value)} /></label></div>{create.error && <p className="inline-error">{create.error.message}</p>}</section>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>{editingTemplate ? 'Edit recurring schedule' : 'Recurring schedules'}</h2><p>Automatically create a fresh access snapshot on a monthly, quarterly, semiannual, or annual cadence.</p></div><div className="repository-history__exports">{editingTemplate && <button className="button" onClick={() => setEditingTemplate(null)}>Cancel edit</button>}<button className="button button--primary" disabled={!templateName.trim() || !roomId || saveTemplate.isPending} onClick={() => saveTemplate.mutate({})}><Plus size={15} />{editingTemplate ? 'Save schedule' : 'Create schedule'}</button></div></div><div className="governance-policy__settings"><label className="field"><span>Schedule name</span><input value={templateName} onChange={event => setTemplateName(event.target.value)} /></label><label className="field"><span>Cadence</span><select value={intervalMonths} onChange={event => setIntervalMonths(Number(event.target.value) as 1 | 3 | 6 | 12)}><option value={1}>Monthly</option><option value={3}>Quarterly</option><option value={6}>Every 6 months</option><option value={12}>Annually</option></select></label><label className="field"><span>Review window</span><div className="field-with-suffix"><input type="number" min="1" max="90" value={reviewWindowDays} onChange={event => setReviewWindowDays(Number(event.target.value))} /><em>days</em></div></label><label className="field"><span>{editingTemplate ? 'Next run' : 'First run'}</span><input type="datetime-local" value={nextRunAt} onChange={event => setNextRunAt(event.target.value)} /></label></div>{templates.data?.length ? <div className="repository-governance__list">{templates.data.map(template => <div key={template.templateId} className="repository-governance__row"><span><strong>{template.name}</strong><small>{template.resourceName}</small></span><span><strong>{template.intervalMonths === 1 ? 'Monthly' : template.intervalMonths === 3 ? 'Quarterly' : template.intervalMonths === 6 ? 'Every 6 months' : 'Annually'}</strong><small>{template.reviewWindowDays}-day review window</small></span><span><i className={`status ${template.isActive ? 'status--success' : 'status--neutral'}`}>{template.isActive ? 'Active' : 'Paused'}</i><small>Next {new Date(template.nextRunAt).toLocaleString()}</small></span><span><button className="button" disabled={saveTemplate.isPending} onClick={() => editTemplate(template)}>Edit</button><button className="button" disabled={saveTemplate.isPending} onClick={() => saveTemplate.mutate({ template, toggle: true })}>{template.isActive ? 'Pause' : 'Resume'}</button></span></div>)}</div> : <div className="admin-empty admin-empty--small"><RefreshCw size={22} /><strong>No recurring schedules</strong><span>Create a reusable schedule above.</span></div>}{saveTemplate.error && <p className="inline-error">{saveTemplate.error.message}</p>}</section>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Certification campaigns</h2><p>Progress is preserved as compliance evidence even when live access is revoked.</p></div><div className="repository-history__exports">{selected && selectedItemIds.length > 0 && <button className="button button--primary" disabled={bulkAttest.isPending} onClick={() => { if (window.confirm(`Attest the ${selectedItemIds.length} selected access entries?`)) bulkAttest.mutate(selectedItemIds) }}><Check size={15} />Attest selected ({selectedItemIds.length})</button>}{selected && <button className="button" onClick={() => void exportReport(selected, 'csv')}><Download size={15} />CSV</button>}{selected && <button className="button" onClick={() => void exportReport(selected, 'pdf')}><Printer size={15} />PDF</button>}</div></div>{campaigns.isLoading ? <div className="admin-loading">Loading campaigns...</div> : campaigns.data?.length ? <><div className="repository-governance__list">{campaigns.data.map(campaign => <button key={campaign.campaignId} className={`repository-governance__row ${selectedId === campaign.campaignId ? 'is-selected' : ''}`} onClick={() => setSelectedId(campaign.campaignId)}><span><strong>{campaign.name}</strong><small>{campaign.resourceName}{campaign.templateId ? ' · Recurring' : ''}</small></span><span><strong>{campaign.pendingItems} pending of {campaign.totalItems}</strong><small>Due {new Date(campaign.dueAt).toLocaleDateString()}</small></span><span><i className={`status ${campaign.status === 'Completed' ? 'status--success' : campaign.status === 'Overdue' || campaign.status === 'Cancelled' ? 'status--danger' : 'status--info'}`}>{campaign.status}</i><small>{campaign.attestedItems} attested · {campaign.extendedItems} extended · {campaign.revokedItems} revoked</small></span></button>)}</div>{selected && <><div className="certification-admin-tools"><div><strong>Campaign reviewers</strong><p>{reviewerUserIds.length ? 'Only selected members can review this campaign.' : 'No override: room or folder approvers are inherited.'}</p><div className="repository-reviewer-picker">{users.map(user => <label key={user.subjectId}><input type="checkbox" checked={reviewerUserIds.includes(user.subjectId)} disabled={!['Scheduled', 'Active', 'Overdue'].includes(selected.status)} onChange={event => setReviewerUserIds(current => event.target.checked ? [...current, user.subjectId] : current.filter(id => id !== user.subjectId))} /><span>{user.displayName}</span></label>)}</div><button className="button" disabled={saveReviewers.isPending || !['Scheduled', 'Active', 'Overdue'].includes(selected.status)} onClick={() => saveReviewers.mutate(selected)}>Save reviewers</button></div>{['Scheduled', 'Active', 'Overdue'].includes(selected.status) && <div><strong>Cancel campaign</strong><p>Completed decisions remain available as evidence.</p><input value={cancellationNote} maxLength={500} onChange={event => setCancellationNote(event.target.value)} placeholder="Cancellation reason" /><button className="button" disabled={cancelCampaign.isPending || cancellationNote.trim().length < 5} onClick={() => { if (window.confirm(`Cancel “${selected.name}”?`)) cancelCampaign.mutate(selected) }}>Cancel campaign</button></div>}</div>{pendingItems.length > 0 && <label className="certification-select-all"><input type="checkbox" checked={selectedItemIds.length === pendingItems.length} onChange={event => setSelectedItemIds(event.target.checked ? pendingItems.map(item => item.certificationItemId) : [])} />Select all pending entries</label>}<div className="repository-governance__list">{items.data?.map(item => <div key={item.certificationItemId} className="repository-governance__row"><span>{item.decision === 'Pending' && <input type="checkbox" aria-label={`Select ${item.subjectName}`} checked={selectedItemIds.includes(item.certificationItemId)} onChange={event => setSelectedItemIds(current => event.target.checked ? [...current, item.certificationItemId] : current.filter(id => id !== item.certificationItemId))} />}<strong>{item.subjectName}</strong><small>{item.subjectType} · {item.itemType === 'TemporaryGrant' ? 'Temporary' : 'Permanent'}</small></span><span><strong>{item.roleName}</strong><small>From {item.sourceResourceName}</small></span><span><i className={`status ${item.decision === 'Pending' ? 'status--info' : item.decision === 'Revoked' ? 'status--danger' : 'status--success'}`}>{item.decision}</i><small>{item.decidedByName ? `by ${item.decidedByName}` : item.accessExpiresAt ? `Expires ${new Date(item.accessExpiresAt).toLocaleDateString()}` : 'Awaiting reviewer'}</small></span></div>)}</div></>}</> : <div className="admin-empty admin-empty--small"><CalendarCheck size={22} /><strong>No certification campaigns</strong><span>Create one to review all effective access at a room or folder.</span></div>}{(bulkAttest.error || saveReviewers.error || cancelCampaign.error) && <p className="inline-error">{(bulkAttest.error || saveReviewers.error || cancelCampaign.error)?.message}</p>}</section>
  </div>
}

function AccessRiskPanel() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [status, setStatus] = useState<'Active' | 'Open' | 'Acknowledged' | 'Resolved' | 'All'>('Active')
  const [severity, setSeverity] = useState('')
  const [category, setCategory] = useState('')
  const [groupsByFinding, setGroupsByFinding] = useState<Record<string, string>>({})
  const risks = useQuery({ queryKey: ['repository-access-risks'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessRiskFinding[]>('/api/admin/repository-permissions/risks', signal) })
  const principals = useQuery({ queryKey: ['repository-principals'], queryFn: ({ signal }) => workspace.api.get<RepositoryPrincipalRecord[]>('/api/admin/repository-permissions/principals', signal) })
  const groups = (principals.data || []).filter(value => value.subjectType === 'Group')
  const scan = useMutation({
    mutationFn: () => workspace.api.postJson<RepositoryAccessRiskScanResult>('/api/admin/repository-permissions/risks/scan', {}),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-access-risks'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const triage = useMutation({
    mutationFn: ({ finding, next }: { finding: RepositoryAccessRiskFinding; next: 'Open' | 'Acknowledged' }) => workspace.api.putJson<RepositoryAccessRiskFinding>(`/api/admin/repository-permissions/risks/${finding.findingId}/status`, { status: next, expectedVersion: finding.version }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-access-risks'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const remediate = useMutation({
    mutationFn: ({ finding, action }: { finding: RepositoryAccessRiskFinding; action: 'Revoke' | 'MoveToGroup' | 'StartCertification' }) => workspace.api.postJson(`/api/admin/repository-permissions/risks/${finding.findingId}/remediate`, { action, groupId: action === 'MoveToGroup' ? groupsByFinding[finding.findingId] : undefined, expectedVersion: finding.version }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-access-risks'] }), queryClient.invalidateQueries({ queryKey: ['repository-certifications'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const all = risks.data || []
  const visible = all.filter(value => (status === 'All' || status === 'Active' ? status !== 'Active' || value.status !== 'Resolved' : value.status === status) && (!severity || value.severity === severity) && (!category || value.category === category))
  const active = all.filter(value => value.status !== 'Resolved')
  const categoryLabel = (value: string) => ({ InactiveAccount: 'Inactive account', DormantAccount: 'Dormant account', PrivilegedAccess: 'Privileged access', SensitiveRole: 'Sensitive role', DirectAssignment: 'Direct assignment', ConflictingRules: 'Conflicting rules', OverdueTemporaryAccess: 'Overdue temporary access' }[value] || value)
  return <div className="repository-governance">
    <div className="metric-strip"><div className="metric"><span><ShieldAlert size={17} /></span><div><small>Critical risks</small><strong>{active.filter(value => value.severity === 'Critical').length}</strong><p>Immediate administrator review</p></div></div><div className="metric"><span><AlertTriangle size={17} /></span><div><small>High risks</small><strong>{active.filter(value => value.severity === 'High').length}</strong><p>Prioritize in this review cycle</p></div></div><div className="metric"><span><KeyRound size={17} /></span><div><small>Privileged or sensitive</small><strong>{active.filter(value => value.category === 'PrivilegedAccess' || value.category === 'SensitiveRole').length}</strong><p>Elevated repository capabilities</p></div></div><div className="metric"><span><CircleCheck size={17} /></span><div><small>Acknowledged</small><strong>{all.filter(value => value.status === 'Acknowledged').length}</strong><p>{all.filter(value => value.status === 'Resolved').length} automatically resolved</p></div></div></div>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Permission-risk analysis</h2><p>Explainable findings from current assignments, account state, governance policy, audit activity, and temporary grants.</p></div><button className="button button--primary" disabled={scan.isPending} onClick={() => scan.mutate()}><RefreshCw size={15} className={scan.isPending ? 'spin' : ''} />{scan.isPending ? 'Scanning...' : 'Scan now'}</button></div><div className="repository-history__filters"><label className="field"><span>Status</span><select value={status} onChange={event => setStatus(event.target.value as typeof status)}><option value="Active">Open and acknowledged</option><option value="Open">Open</option><option value="Acknowledged">Acknowledged</option><option value="Resolved">Resolved</option><option value="All">All findings</option></select></label><label className="field"><span>Severity</span><select value={severity} onChange={event => setSeverity(event.target.value)}><option value="">All severities</option><option value="Critical">Critical</option><option value="High">High</option><option value="Medium">Medium</option><option value="Low">Low</option></select></label><label className="field"><span>Risk type</span><select value={category} onChange={event => setCategory(event.target.value)}><option value="">All risk types</option><option value="InactiveAccount">Inactive account</option><option value="DormantAccount">Dormant account</option><option value="PrivilegedAccess">Privileged access</option><option value="SensitiveRole">Sensitive role</option><option value="DirectAssignment">Direct assignment</option><option value="ConflictingRules">Conflicting rules</option><option value="OverdueTemporaryAccess">Overdue temporary access</option></select></label></div>{risks.isLoading ? <div className="admin-loading">Loading access risks...</div> : visible.length ? <div className="repository-governance__list">{visible.map(finding => <details key={finding.findingId} className="repository-governance__row"><summary><span><strong>{finding.title}</strong><small>{categoryLabel(finding.category)} · {finding.subjectName || 'Repository'}</small></span><span><strong>{finding.resourceName || 'Tenant-wide'}</strong><small>{finding.roleName || finding.sourceType}</small></span><span><i className={`status ${finding.severity === 'Critical' || finding.severity === 'High' ? 'status--danger' : finding.severity === 'Medium' ? 'status--info' : 'status--neutral'}`}>{finding.severity}</i><small>{finding.status}</small></span><span>{finding.status !== 'Resolved' && <button className="button" disabled={triage.isPending} onClick={event => { event.preventDefault(); triage.mutate({ finding, next: finding.status === 'Acknowledged' ? 'Open' : 'Acknowledged' }) }}>{finding.status === 'Acknowledged' ? 'Reopen' : 'Acknowledge'}</button>}</span></summary><div className="admin-blocked"><span><ShieldAlert size={20} /></span><div><strong>{finding.description}</strong><p>{finding.recommendation}</p><small>Evidence: {Object.entries(finding.evidence).map(([key, value]) => `${key}: ${value}`).join(' · ')} · Last detected {new Date(finding.lastDetectedAt).toLocaleString()}</small>{finding.remediationAction && <small>Remediation: {finding.remediationAction} by {finding.remediatedBy} · {finding.remediatedAt ? new Date(finding.remediatedAt).toLocaleString() : ''}</small>}{finding.status !== 'Resolved' && <div className="repository-risk-actions"><button className="button" disabled={remediate.isPending} onClick={() => { if (window.confirm(`Revoke the access referenced by “${finding.title}”?`)) remediate.mutate({ finding, action: 'Revoke' }) }}>Revoke access</button>{finding.roomId && <button className="button" disabled={remediate.isPending} onClick={() => { if (window.confirm(`Start a focused 14-day certification for ${finding.resourceName}?`)) remediate.mutate({ finding, action: 'StartCertification' }) }}>Start focused certification</button>}{finding.category === 'DirectAssignment' && <><select value={groupsByFinding[finding.findingId] || ''} onChange={event => setGroupsByFinding(current => ({ ...current, [finding.findingId]: event.target.value }))}><option value="">Choose replacement group</option>{groups.map(group => <option key={group.subjectId} value={group.subjectId}>{group.displayName}</option>)}</select><button className="button button--primary" disabled={remediate.isPending || !groupsByFinding[finding.findingId]} onClick={() => { if (window.confirm(`Move this direct assignment to the selected group?`)) remediate.mutate({ finding, action: 'MoveToGroup' }) }}>Move to group</button></>}</div>}</div></div></details>)}</div> : <div className="admin-empty admin-empty--small"><CircleCheck size={22} /><strong>No matching access risks</strong><span>Run a scan or adjust the filters.</span></div>}{(risks.error || scan.error || triage.error || remediate.error) && <p className="inline-error">{(risks.error || scan.error || triage.error || remediate.error)?.message}</p>}</section>
  </div>
}

function AccessGovernancePanel({ roles, principals }: { roles: RepositoryRoleRecord[]; principals: RepositoryPrincipalRecord[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [showAllGrants, setShowAllGrants] = useState(false)
  const [notes, setNotes] = useState<Record<string, string>>({})
  const users = principals.filter(value => value.subjectType === 'User')
  const requests = useQuery({ queryKey: ['repository-access-requests-admin'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessRequestRecord[]>('/api/admin/repository-permissions/requests', signal) })
  const reviews = useQuery({ queryKey: ['repository-access-grant-reviews', showAllGrants], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessGrantReviewRecord[]>(`/api/admin/repository-permissions/grant-reviews?dueOnly=${!showAllGrants}`, signal) })
  const policy = useQuery({ queryKey: ['repository-governance-policy'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessGovernancePolicy>('/api/admin/repository-permissions/governance-policy', signal) })
  const decision = useMutation({
    mutationFn: ({ requestId, value, accessExpiresAt, note }: { requestId: string; value: 'Approved' | 'Rejected'; accessExpiresAt?: string; note?: string }) => {
      return workspace.api.postJson(`/api/admin/repository-permissions/requests/${requestId}/decision`, { decision: value, accessExpiresAt, note: note?.trim() || undefined })
    },
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-access-requests-admin'] }), queryClient.invalidateQueries({ queryKey: ['repository-access-grant-reviews'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const review = useMutation({
    mutationFn: ({ grantId, value, expiresAt, note }: { grantId: string; value: 'Extend' | 'Revoke'; expiresAt?: string; note?: string }) => workspace.api.postJson(`/api/admin/repository-permissions/grant-reviews/${grantId}`, { decision: value, note: note?.trim() || undefined, expiresAt }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-access-grant-reviews'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const pending = (requests.data || []).filter(value => value.status === 'Pending')
  const maximumDaysForRole = (repositoryRoleId: string) => {
    const role = roles.find(value => value.repositoryRoleId === repositoryRoleId)
    return role && policy.data?.roleMaximumDurationDays[role.roleCode]
      ? policy.data.roleMaximumDurationDays[role.roleCode]
      : policy.data?.defaultMaximumDurationDays || 90
  }
  const approvalExpiration = (request: RepositoryAccessRequestRecord) => request.desiredExpiresAt
    || new Date(Date.now() + maximumDaysForRole(request.repositoryRoleId) * 86400000).toISOString()
  const extensionExpiration = (grant: RepositoryAccessGrantReviewRecord) =>
    new Date(Date.now() + maximumDaysForRole(grant.repositoryRoleId) * 86400000).toISOString()
  return <div className="repository-governance">
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Access requests</h2><p>Approve only the role and duration the user needs. Every decision is recorded.</p></div><i className="status status--info">{pending.length} pending</i></div>{requests.isLoading ? <div className="admin-loading">Loading requests...</div> : pending.length ? <div className="repository-governance__list">{pending.map(request => <div key={request.requestId} className="repository-governance__row"><span><strong>{request.requesterName}</strong><small>{request.requiredApprovalSteps === 2 ? `Stage ${request.completedApprovalSteps + 1} of 2` : new Date(request.requestedAt).toLocaleString()}</small></span><span><strong>{request.resourceName}</strong><small>{request.roleName} · requested until {request.desiredExpiresAt ? new Date(request.desiredExpiresAt).toLocaleDateString() : `policy maximum (${maximumDaysForRole(request.repositoryRoleId)} days)`}</small></span><span className="repository-governance__reason"><span title={request.justification}>{request.completedApprovalSteps > 0 ? `Approved by ${request.firstApproverName || 'stage-one approver'} · ${request.justification}` : request.justification}</span><input value={notes[request.requestId] || ''} onChange={event => setNotes(value => ({ ...value, [request.requestId]: event.target.value }))} placeholder={policy.data?.requireDecisionNote ? 'Decision note required' : 'Decision note (optional)'} /></span><span><button className="button" disabled={decision.isPending || Boolean(policy.data?.requireDecisionNote && !notes[request.requestId]?.trim())} onClick={() => decision.mutate({ requestId: request.requestId, value: 'Rejected', note: notes[request.requestId] })}>Reject</button><button className="button button--primary" disabled={decision.isPending || Boolean(policy.data?.requireDecisionNote && !notes[request.requestId]?.trim())} onClick={() => decision.mutate({ requestId: request.requestId, value: 'Approved', accessExpiresAt: approvalExpiration(request), note: notes[request.requestId] })}>{request.completedApprovalSteps > 0 ? 'Complete approval' : request.requiredApprovalSteps === 2 ? 'Approve stage 1' : 'Approve requested'}</button></span></div>)}</div> : <div className="admin-empty admin-empty--small"><ClipboardCheck size={22} /><strong>No pending requests</strong><span>New user requests will appear here.</span></div>}{decision.error && <p className="inline-error">{decision.error.message}</p>}</section>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Periodic access reviews</h2><p>Temporary grants approaching the configured review date appear here automatically.</p></div><label className="switch-row switch-row--compact"><input type="checkbox" checked={showAllGrants} onChange={event => setShowAllGrants(event.target.checked)} /><span><strong>Show all grants</strong></span></label></div>{reviews.isLoading ? <div className="admin-loading">Loading reviews...</div> : reviews.data?.length ? <div className="repository-governance__list">{reviews.data.map(grant => <div key={grant.grantId} className="repository-governance__row repository-governance__row--review"><span><strong>{grant.userName}</strong><small>{grant.roleName}</small></span><span><strong>{grant.resourceName}</strong><small>Expires {new Date(grant.expiresAt).toLocaleDateString()}</small></span><span><i className={`status ${grant.status === 'Active' ? 'status--success' : 'status--neutral'}`}>{grant.status}</i><small>Review {new Date(grant.reviewDueAt).toLocaleDateString()}</small><input value={notes[grant.grantId] || ''} onChange={event => setNotes(value => ({ ...value, [grant.grantId]: event.target.value }))} placeholder={policy.data?.requireDecisionNote ? 'Review note required' : 'Review note (optional)'} /></span><span><button className="button" disabled={grant.status !== 'Active' || review.isPending || Boolean(policy.data?.requireDecisionNote && !notes[grant.grantId]?.trim())} onClick={() => review.mutate({ grantId: grant.grantId, value: 'Revoke', note: notes[grant.grantId] })}>Revoke</button><button className="button button--primary" disabled={grant.status !== 'Active' || review.isPending || Boolean(policy.data?.requireDecisionNote && !notes[grant.grantId]?.trim())} onClick={() => review.mutate({ grantId: grant.grantId, value: 'Extend', expiresAt: extensionExpiration(grant), note: notes[grant.grantId] })}>Extend access</button></span></div>)}</div> : <div className="admin-empty admin-empty--small"><CircleCheck size={22} /><strong>No reviews due</strong><span>Temporary grants are currently within policy.</span></div>}{review.error && <p className="inline-error">{review.error.message}</p>}</section>
    <GovernancePolicyPanel policy={policy.data} roles={roles} users={users} loading={policy.isLoading} error={policy.error?.message} />
    <ApprovalDelegationPanel principals={principals} />
  </div>
}

function GovernancePolicyPanel({ policy, roles, users, loading, error }: {
  policy?: RepositoryAccessGovernancePolicy; roles: RepositoryRoleRecord[]; users: RepositoryPrincipalRecord[]; loading: boolean; error?: string
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState<RepositoryAccessGovernancePolicy>()
  useEffect(() => { if (policy) setDraft(policy) }, [policy])
  const mutation = useMutation({
    mutationFn: () => workspace.api.putJson<RepositoryAccessGovernancePolicy>('/api/admin/repository-permissions/governance-policy', {
      ...draft, expectedVersion: draft?.version,
    }),
    onSuccess: async saved => { setDraft(saved); await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-governance-policy'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const updateNumber = (key: 'defaultMaximumDurationDays' | 'reviewIntervalDays' | 'reminderDays' | 'escalationDays', value: string) => setDraft(current => current ? { ...current, [key]: Number(value) } : current)
  if (loading || !draft) return <section className="admin-panel"><div className="admin-loading">Loading governance policy...</div></section>
  const requestableRoles = roles.filter(role => role.isActive && !role.permissions.includes('repository.access.manage'))
  return <section className="admin-panel governance-policy"><div className="admin-panel__header"><div><h2>Governance policy</h2><p>One policy controls SaaS and on-premises request duration, review cadence, reminders, and escalation.</p></div><button className="button button--primary" disabled={mutation.isPending} onClick={() => mutation.mutate()}>{mutation.isPending ? 'Saving...' : 'Save policy'}</button></div>
    <div className="governance-policy__settings"><label className="field"><span>Default maximum access</span><div className="field-with-suffix"><input type="number" min="1" max="365" value={draft.defaultMaximumDurationDays} onChange={event => updateNumber('defaultMaximumDurationDays', event.target.value)} /><em>days</em></div></label><label className="field"><span>Review every</span><div className="field-with-suffix"><input type="number" min="1" max="365" value={draft.reviewIntervalDays} onChange={event => updateNumber('reviewIntervalDays', event.target.value)} /><em>days</em></div></label><label className="field"><span>Reminder after / before due</span><div className="field-with-suffix"><input type="number" min="1" max="90" value={draft.reminderDays} onChange={event => updateNumber('reminderDays', event.target.value)} /><em>days</em></div></label><label className="field"><span>Escalate overdue after</span><div className="field-with-suffix"><input type="number" min="1" max="90" value={draft.escalationDays} onChange={event => updateNumber('escalationDays', event.target.value)} /><em>days</em></div></label></div>
    <div className="governance-policy__switches"><label className="switch-row"><input type="checkbox" checked={draft.requireDecisionNote} onChange={event => setDraft({ ...draft, requireDecisionNote: event.target.checked })} /><span><strong>Require decision and review notes</strong><small>Approvers must explain approvals, rejections, extensions, and revocations.</small></span></label><label className="switch-row"><input type="checkbox" checked={draft.notifyAdministrators} onChange={event => setDraft({ ...draft, notifyAdministrators: event.target.checked })} /><span><strong>Notify governance reviewers</strong><small>Send new-request, reminder, and overdue escalation notifications.</small></span></label></div>
    <div className="governance-policy__columns"><section><h3>Maximum duration by role</h3>{requestableRoles.map(role => <label key={role.repositoryRoleId} className="governance-policy__role"><span><strong>{role.displayName}</strong><small>Blank uses {draft.defaultMaximumDurationDays} days</small></span><input type="number" min="1" max="365" value={draft.roleMaximumDurationDays[role.roleCode] || ''} placeholder={String(draft.defaultMaximumDurationDays)} onChange={event => { const next = { ...draft.roleMaximumDurationDays }; if (event.target.value) next[role.roleCode] = Number(event.target.value); else delete next[role.roleCode]; setDraft({ ...draft, roleMaximumDurationDays: next }) }} /></label>)}</section><section><h3>Governance reviewers</h3><div className="governance-policy__reviewers">{users.map(user => <label key={user.subjectId} className="permission-option"><input type="checkbox" checked={draft.reviewerUserIds.includes(user.subjectId)} onChange={() => setDraft({ ...draft, reviewerUserIds: draft.reviewerUserIds.includes(user.subjectId) ? draft.reviewerUserIds.filter(id => id !== user.subjectId) : [...draft.reviewerUserIds, user.subjectId] })} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{user.displayName}</strong><small>{user.detail}</small></span></label>)}</div><h3 className="governance-policy__subheading">Roles requiring two approvals</h3><div className="governance-policy__reviewers">{requestableRoles.map(role => <label key={role.repositoryRoleId} className="permission-option"><input type="checkbox" checked={draft.sensitiveRoleCodes.includes(role.roleCode)} onChange={() => setDraft({ ...draft, sensitiveRoleCodes: draft.sensitiveRoleCodes.includes(role.roleCode) ? draft.sensitiveRoleCodes.filter(code => code !== role.roleCode) : [...draft.sensitiveRoleCodes, role.roleCode] })} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{role.displayName}</strong><small>Room approver, then independent governance reviewer</small></span></label>)}</div></section></div>
    {(error || mutation.error) && <p className="inline-error">{error || mutation.error?.message}</p>}
  </section>
}

function ApprovalDelegationPanel({ principals }: { principals: RepositoryPrincipalRecord[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const rooms = workspace.bootstrap?.rooms || []
  const [roomId, setRoomId] = useState(rooms[0]?.roomId || '')
  const [folderId, setFolderId] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const [requireSecondApproval, setRequireSecondApproval] = useState(false)
  useEffect(() => { if (!roomId && rooms[0]) setRoomId(rooms[0].roomId) }, [roomId, rooms])
  const folders = useQuery({
    queryKey: ['repository-approval-folders', roomId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(`/api/admin/repository-permissions/folders?roomId=${roomId}`, signal),
    enabled: Boolean(roomId),
  })
  const location = new URLSearchParams({ roomId })
  if (folderId) location.set('folderId', folderId)
  const delegation = useQuery({
    queryKey: ['repository-approval-delegation', roomId, folderId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryApprovalDelegationResolution>(`/api/admin/repository-permissions/approval-delegation?${location}`, signal),
    enabled: Boolean(roomId),
  })
  useEffect(() => {
    if (delegation.data) { setSelected(delegation.data.assignments.map(value => `${value.subjectType}:${value.subjectId}`)); setRequireSecondApproval(delegation.data.requireSecondApproval) }
  }, [delegation.data])
  const save = useMutation({
    mutationFn: () => workspace.api.putJson<RepositoryApprovalDelegationResolution>('/api/admin/repository-permissions/approval-delegation', {
      roomId, folderId: folderId || undefined,
      assignments: selected.map(value => { const [subjectType, subjectId] = value.split(':'); return { subjectType, subjectId } }),
      requireSecondApproval,
      expectedVersion: delegation.data?.hasLocalOverride ? delegation.data.localVersion : 0,
    }),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-approval-delegation'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const reset = useMutation({
    mutationFn: () => workspace.api.delete<RepositoryApprovalDelegationResolution>(`/api/admin/repository-permissions/approval-delegation?roomId=${roomId}&folderId=${folderId}&expectedVersion=${delegation.data?.localVersion || 0}`),
    onSuccess: async () => { await Promise.all([queryClient.invalidateQueries({ queryKey: ['repository-approval-delegation'] }), queryClient.invalidateQueries({ queryKey: ['repository-permission-history'] })]) },
  })
  const toggle = (key: string) => setSelected(values => values.includes(key) ? values.filter(value => value !== key) : [...values, key])
  return <section className="admin-panel approval-delegation">
    <div className="admin-panel__header"><div><h2>Delegated approvers</h2><p>Let room owners or groups approve requests without giving them tenant-administrator access.</p></div><div className="repository-history__exports">{folderId && delegation.data?.hasLocalOverride && <button className="button" disabled={reset.isPending} onClick={() => reset.mutate()}>Restore inheritance</button>}<button className="button button--primary" disabled={!roomId || save.isPending} onClick={() => save.mutate()}>{save.isPending ? 'Saving...' : 'Save approvers'}</button></div></div>
    <div className="approval-delegation__layout">
      <div className="approval-delegation__location"><label className="field"><span>Room</span><select value={roomId} onChange={event => { setRoomId(event.target.value); setFolderId('') }}><option value="">Select room</option>{rooms.map(room => <option key={room.roomId} value={room.roomId}>{room.displayName}</option>)}</select></label><label className="field"><span>Folder</span><select value={folderId} onChange={event => setFolderId(event.target.value)} disabled={!roomId || folders.isLoading}><option value="">Room root</option>{(folders.data || []).map(folder => <option key={folder.folderId} value={folder.folderId}>{folder.path}</option>)}</select></label><label className="switch-row"><input type="checkbox" checked={requireSecondApproval} onChange={event => setRequireSecondApproval(event.target.checked)} /><span><strong>Require two approvals at this location</strong><small>All roles require a room/folder approver followed by a different governance reviewer.</small></span></label>{delegation.data && <div className="approval-delegation__source"><small>{delegation.data.hasLocalOverride ? 'Local approval scope' : 'Inherited approval scope'}</small><strong>{delegation.data.sourceName || 'Tenant administrators'}</strong><span>{delegation.data.hasLocalOverride ? 'Child folders inherit these approvers and stage rules until overridden.' : 'Saving creates an override at this location.'}</span></div>}</div>
      <div className="approval-delegation__principals"><div><strong>Who can approve here?</strong><span>{selected.length} selected</span></div><div>{principals.map(principal => { const key = `${principal.subjectType}:${principal.subjectId}`; return <label key={key} className="permission-option"><input type="checkbox" checked={selected.includes(key)} onChange={() => toggle(key)} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{principal.displayName}</strong><small>{principal.subjectType === 'Group' ? `${principal.source} group · ${principal.detail || 'Group members'}` : principal.detail}</small></span></label> })}</div></div>
    </div>
    {(folders.error || delegation.error || save.error || reset.error) && <p className="inline-error">{folders.error?.message || delegation.error?.message || save.error?.message || reset.error?.message}</p>}
  </section>
}

function PermissionHistoryPanel({ users }: { users: RepositoryPrincipalRecord[] }) {
  const workspace = useWorkspace()
  const [action, setAction] = useState('')
  const [userId, setUserId] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const [page, setPage] = useState(0)
  const [downloading, setDownloading] = useState<string>()
  const take = 50
  useEffect(() => setPage(0), [action, userId, from, to])
  const queryString = useMemo(() => {
    const query = new URLSearchParams({ skip: String(page * take), take: String(take) })
    if (action) query.set('action', action)
    if (userId) query.set('userId', userId)
    if (from) query.set('occurredFrom', new Date(`${from}T00:00:00`).toISOString())
    if (to) { const exclusive = new Date(`${to}T00:00:00`); exclusive.setDate(exclusive.getDate() + 1); query.set('occurredTo', exclusive.toISOString()) }
    return query.toString()
  }, [action, userId, from, to, page])
  const history = useQuery({
    queryKey: ['repository-permission-history', queryString],
    queryFn: ({ signal }) => workspace.api.get<RepositoryPermissionAuditPage>(`/api/admin/repository-permissions/history?${queryString}`, signal),
  })
  const exportReport = async (format: 'csv' | 'pdf') => {
    setDownloading(format)
    try {
      const exportQuery = new URLSearchParams(queryString)
      exportQuery.delete('skip'); exportQuery.delete('take'); exportQuery.set('format', format)
      const blob = await workspace.api.download(`/api/admin/repository-permissions/history/export?${exportQuery}`)
      const link = document.createElement('a')
      link.href = URL.createObjectURL(blob)
      link.download = `contentverse-permission-history-${new Date().toISOString().slice(0, 10)}.${format}`
      document.body.appendChild(link); link.click(); link.remove(); URL.revokeObjectURL(link.href)
      await history.refetch()
    } finally { setDownloading(undefined) }
  }
  const lastPage = Math.max(0, Math.ceil((history.data?.total || 0) / take) - 1)
  return <section className="admin-panel repository-permission-history">
    <div className="admin-panel__header"><div><h2>Permission history</h2><p>See who changed roles, groups, and room or folder access. Export the filtered record for review.</p></div><div className="repository-history__exports"><button className="button" disabled={Boolean(downloading)} onClick={() => void exportReport('csv')}><Download size={15} />CSV</button><button className="button button--primary" disabled={Boolean(downloading)} onClick={() => void exportReport('pdf')}><Download size={15} />{downloading === 'pdf' ? 'Preparing...' : 'PDF report'}</button></div></div>
    <div className="repository-history__filters">
      <label className="field"><span>Change type</span><select value={action} onChange={event => setAction(event.target.value)}><option value="">All permission changes</option><option value="repository_role.saved">Role saved</option><option value="repository_group.saved">Group saved</option><option value="repository_access.changed">Access changed</option><option value="repository_access.inherited">Inheritance restored</option><option value="repository_access.requested">Access requested</option><option value="repository_access_request.decided">Request decided</option><option value="repository_access_grant.reviewed">Grant reviewed</option><option value="repository_governance_policy.saved">Policy saved</option><option value="repository_approval_delegation.saved">Approvers saved</option><option value="repository_approval_delegation.inherited">Approver inheritance restored</option><option value="repository_access_certification.created">Certification created</option><option value="repository_access_certification.item_decided">Access certified</option><option value="repository_access_certification.bulk_attested">Access bulk attested</option><option value="repository_access_certification_template.saved">Certification schedule saved</option><option value="repository_access_certification.report_exported">Certification exported</option><option value="repository_access_risk.scanned">Access risks scanned</option><option value="repository_access_risk.triaged">Access risk triaged</option><option value="repository_access_risk.remediated">Access risk remediated</option><option value="repository_permission.simulated">Permission simulated</option><option value="repository_permission.report_exported">Report exported</option></select></label>
      <label className="field"><span>Administrator</span><select value={userId} onChange={event => setUserId(event.target.value)}><option value="">All administrators</option>{users.map(user => <option key={user.subjectId} value={user.subjectId}>{user.displayName}</option>)}</select></label>
      <label className="field"><span>From</span><input type="date" value={from} onChange={event => setFrom(event.target.value)} /></label>
      <label className="field"><span>To</span><input type="date" value={to} min={from || undefined} onChange={event => setTo(event.target.value)} /></label>
    </div>
    {history.error && <p className="inline-error">{history.error.message}</p>}
    {history.isLoading ? <div className="admin-loading">Loading permission history...</div> : history.data?.items.length
      ? <div className="repository-history__table"><div className="repository-history__head"><span>Date</span><span>Administrator</span><span>Change</span><span>Target and details</span><span>Result</span></div>{history.data.items.map(record => <HistoryRow key={record.auditEventId} record={record} />)}</div>
      : <div className="admin-empty"><History size={24} /><strong>No permission changes found</strong><span>Try a wider date range or different filters.</span></div>}
    <footer className="repository-history__footer"><span>{history.data?.total || 0} records</span><div><button className="icon-button" aria-label="Previous page" disabled={page === 0} onClick={() => setPage(value => value - 1)}><ChevronLeft size={16} /></button><span>Page {page + 1} of {lastPage + 1}</span><button className="icon-button" aria-label="Next page" disabled={page >= lastPage} onClick={() => setPage(value => value + 1)}><ChevronRight size={16} /></button></div></footer>
  </section>
}

function HistoryRow({ record }: { record: RepositoryPermissionAuditRecord }) {
  const labels: Record<string, string> = { 'repository_role.saved': 'Role saved', 'repository_group.saved': 'Group saved', 'repository_access.changed': 'Access changed', 'repository_access.inherited': 'Inheritance restored', 'repository_access.requested': 'Access requested', 'repository_access_request.decided': 'Request decided', 'repository_access_grant.reviewed': 'Grant reviewed', 'repository_governance_policy.saved': 'Policy saved', 'repository_approval_delegation.saved': 'Approvers saved', 'repository_approval_delegation.inherited': 'Approver inheritance restored', 'repository_access_certification.created': 'Certification created', 'repository_access_certification.item_decided': 'Access certified', 'repository_access_certification.bulk_attested': 'Access bulk attested', 'repository_access_certification_template.saved': 'Certification schedule saved', 'repository_access_certification.report_exported': 'Certification exported', 'repository_access_risk.scanned': 'Access risks scanned', 'repository_access_risk.triaged': 'Access risk triaged', 'repository_access_risk.remediated': 'Access risk remediated', 'repository_permission.simulated': 'Permission simulated', 'repository_permission.report_exported': 'Report exported' }
  const target = record.metadata.displayName || record.metadata.resourceName || record.metadata.sourceName || record.metadata.roleCode || record.metadata.groupCode || record.entityType
  const hidden = new Set(['displayName', 'resourceName', 'sourceName'])
  const details = Object.entries(record.metadata).filter(([key]) => !hidden.has(key)).map(([key, value]) => `${key.replace(/[A-Z]/g, letter => ` ${letter.toLowerCase()}`)}: ${value}`).join(' · ')
  return <div className="repository-history__row"><span><strong>{new Date(record.occurredAt).toLocaleDateString()}</strong><small>{new Date(record.occurredAt).toLocaleTimeString()}</small></span><span><strong>{record.actorDisplayName}</strong><small>{record.userId || 'System'}</small></span><span><i className="status status--info">{labels[record.action] || record.action}</i></span><span><strong>{target}</strong><small title={details}>{details || record.entityId}</small></span><span><i className={`status ${record.succeeded ? 'status--success' : 'status--danger'}`}>{record.succeeded ? 'Succeeded' : 'Failed'}</i></span></div>
}

function CheckAccessPanel({ users, roles, rooms }: { users: RepositoryPrincipalRecord[]; roles: RepositoryRoleRecord[]; rooms: RoomRecord[] }) {
  const workspace = useWorkspace()
  const [userId, setUserId] = useState('')
  const [roomId, setRoomId] = useState('')
  const [folderId, setFolderId] = useState('')
  const activeRoles = roles.filter(value => value.isActive)
  const [simulationEffect, setSimulationEffect] = useState<'Allow' | 'NoAccess'>('Allow')
  const [simulationRoleId, setSimulationRoleId] = useState('')
  const [simulateInactive, setSimulateInactive] = useState(false)
  const [expandedPermission, setExpandedPermission] = useState('')
  useEffect(() => {
    if (!userId && users[0]) setUserId(users[0].subjectId)
  }, [userId, users])
  useEffect(() => {
    if (!roomId && rooms[0]) setRoomId(rooms[0].roomId)
  }, [roomId, rooms])
  useEffect(() => {
    if (!simulationRoleId && activeRoles[0]) setSimulationRoleId(activeRoles[0].repositoryRoleId)
  }, [activeRoles, simulationRoleId])
  const folders = useQuery({
    queryKey: ['repository-check-access-folders', roomId],
    queryFn: ({ signal }) => workspace.api.get<RepositoryFolderOption[]>(
      `/api/admin/repository-permissions/folders?roomId=${roomId}`, signal),
    enabled: Boolean(roomId),
  })
  const report = useQuery({
    queryKey: ['repository-check-access', userId, roomId, folderId],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ userId, roomId })
      if (folderId) query.set('folderId', folderId)
      return workspace.api.get<RepositoryUserAccessReport>(
        `/api/admin/repository-permissions/check-access?${query}`, signal)
    },
    enabled: Boolean(userId && roomId),
  })
  const simulation = useMutation({
    mutationFn: () => workspace.api.postJson<RepositoryAccessSimulationResult>(
      '/api/admin/repository-permissions/simulate-access', {
        userId, roomId, folderId: folderId || null, effect: simulationEffect,
        repositoryRoleId: simulationEffect === 'Allow' ? simulationRoleId : null,
        simulateInactive,
      }),
  })
  const allowed = report.data?.permissions.filter(value => value.allowed).length || 0
  const selectedRoom = rooms.find(value => value.roomId === roomId)
  return <section className="admin-panel repository-access-check">
    <div className="admin-panel__header repository-access-check__header">
      <div><h2>Check effective access</h2><p>See exactly what a user can do and which inherited assignment produced the result.</p></div>
      <button className="button" disabled={!report.data} onClick={() => window.print()}><Printer size={15} />Print report</button>
    </div>
    <div className="repository-access-check__controls">
      <label className="field"><span>User</span><select value={userId} onChange={event => { setUserId(event.target.value); simulation.reset() }}><option value="">Select user</option>{users.map(user => <option key={user.subjectId} value={user.subjectId}>{user.displayName} · {user.detail}</option>)}</select></label>
      <label className="field"><span>Room</span><select value={roomId} onChange={event => { setRoomId(event.target.value); setFolderId(''); simulation.reset() }}><option value="">Select room</option>{rooms.map(room => <option key={room.roomId} value={room.roomId}>{room.displayName}</option>)}</select></label>
      <label className="field"><span>Folder</span><select value={folderId} onChange={event => { setFolderId(event.target.value); simulation.reset() }} disabled={!roomId || folders.isLoading}><option value="">Room root</option>{(folders.data || []).map(folder => <option key={folder.folderId} value={folder.folderId}>{folder.path}</option>)}</select></label>
      <button className="button button--primary" disabled={!userId || !roomId || report.isFetching} onClick={() => void report.refetch()}><FileSearch size={15} />{report.isFetching ? 'Checking...' : 'Check access'}</button>
    </div>
    {folders.error && <p className="form-error">{folders.error.message}</p>}
    {report.error && <div className="admin-blocked admin-blocked--error"><span><CircleX size={21} /></span><div><strong>Access could not be checked</strong><p>{report.error.message}</p></div></div>}
    {report.isLoading && <div className="admin-loading admin-loading--page">Evaluating roles and inherited permissions...</div>}
    {!report.isLoading && !report.data && <div className="admin-empty"><FileSearch size={24} /><strong>Select a user and location</strong><span>The report uses current SaaS membership or the latest on-premises directory-group snapshot.</span></div>}
    {report.data && <div className="repository-access-report" role="region" aria-label="Effective access report">
      <div className="repository-access-report__title"><div><small>Effective access report</small><h3>{report.data.userDisplayName}</h3><p>{report.data.userEmail}</p></div><div className="repository-access-report__score"><strong>{allowed}/{report.data.permissions.length}</strong><span>permissions allowed</span></div></div>
      <div className="repository-access-report__summary">
        <span><small>Location</small><strong>{report.data.resourceName}</strong><em>{selectedRoom?.displayName}</em></span>
        <span><small>Inherited from</small><strong>{report.data.hasSecurityScope ? `${report.data.sourceType}: ${report.data.sourceName}` : 'No room access configured'}</strong><em>{report.data.hasSecurityScope ? 'Nearest configured scope' : 'Denied by default'}</em></span>
        <span><small>Identity source</small><strong>{report.data.accessProfiles.join(', ') || 'No active access profile'}</strong><em>{report.data.repositoryGroups.join(', ') || 'No matching repository groups'}</em></span>
      </div>
      {report.data.externalGroups.length > 0 && <div className="repository-access-report__directory"><strong>Directory groups</strong><span>{report.data.externalGroups.join(' · ')}</span><small>Observed {report.data.externalGroupsObservedAt ? new Date(report.data.externalGroupsObservedAt).toLocaleString() : 'during the latest sign-in'}</small></div>}
      <section className="repository-access-simulator">
        <div className="repository-access-simulator__heading"><div><small>What-if simulator</small><strong>Preview an access change before saving it</strong></div><span><ShieldCheck size={14} />Preview only · no access changes are saved</span></div>
        <div className="repository-access-simulator__controls">
          <label className="field"><span>Direct assignment</span><select value={simulationEffect} onChange={event => { setSimulationEffect(event.target.value as 'Allow' | 'NoAccess'); simulation.reset() }}><option value="Allow">Allow with role</option><option value="NoAccess">No Access</option></select></label>
          <label className="field"><span>Repository role</span><select value={simulationRoleId} disabled={simulationEffect !== 'Allow'} onChange={event => { setSimulationRoleId(event.target.value); simulation.reset() }}>{activeRoles.map(role => <option key={role.repositoryRoleId} value={role.repositoryRoleId}>{role.displayName}</option>)}</select></label>
          <label className="repository-access-simulator__check"><input type="checkbox" checked={simulateInactive} onChange={event => { setSimulateInactive(event.target.checked); simulation.reset() }} /><span><strong>Inactive account</strong><small>Also preview account deactivation</small></span></label>
          <button className="button button--primary" disabled={simulation.isPending || !report.data || (simulationEffect === 'Allow' && !simulationRoleId)} onClick={() => simulation.mutate()}>{simulation.isPending ? 'Simulating...' : 'Run simulation'}</button>
        </div>
        {simulation.error && <p className="form-error" role="alert">{simulation.error.message}</p>}
        {simulation.data && <div className="repository-access-simulator__result" role="status" aria-live="polite"><span><small>Current</small><strong>{simulation.data.allowedBefore}</strong></span><i aria-hidden="true">→</i><span><small>Simulated</small><strong>{simulation.data.allowedAfter}</strong></span><p><strong>{simulation.data.scenario}</strong>{simulation.data.newlyAllowed.length > 0 && <small>Newly allowed: {simulation.data.newlyAllowed.join(', ')}</small>}{simulation.data.newlyDenied.length > 0 && <small>Newly denied: {simulation.data.newlyDenied.join(', ')}</small>}{simulation.data.newlyAllowed.length === 0 && simulation.data.newlyDenied.length === 0 && <small>No permission result changes.</small>}</p></div>}
      </section>
      <div className="repository-access-report__permissions">
        <div className="repository-access-report__permissions-head"><span>Permission</span><span>Result</span><span>Explanation</span></div>
        {(simulation.data?.simulatedPermissions || report.data.permissions).map(permission => {
          const current = report.data.permissions.find(value => value.permissionCode === permission.permissionCode)
          const changed = Boolean(simulation.data && current && current.allowed !== permission.allowed)
          const traceId = `permission-trace-${permission.permissionCode.replace(/[^a-z0-9]/gi, '-')}`
          return <div key={permission.permissionCode} className={`${permission.allowed ? 'is-allowed' : 'is-denied'}${changed ? ' is-changed' : ''}`}><span><strong>{permission.displayName}</strong><small>{permission.permissionCode}{changed ? ' · Changed by simulation' : ''}</small></span><span><i className={`status ${permission.allowed ? 'status--success' : 'status--danger'}`}>{permission.allowed ? <CircleCheck size={13} aria-hidden="true" /> : <CircleX size={13} aria-hidden="true" />}{permission.allowed ? 'Allowed' : 'Denied'}</i></span><span><strong>{permission.reason}</strong>{permission.matchedAssignments.map(value => <small key={value}>{value}</small>)}<button className="repository-access-report__why" aria-expanded={expandedPermission === permission.permissionCode} aria-controls={traceId} onClick={() => setExpandedPermission(expandedPermission === permission.permissionCode ? '' : permission.permissionCode)}>{expandedPermission === permission.permissionCode ? 'Hide decision path' : 'Why this result?'}</button>{expandedPermission === permission.permissionCode && <div id={traceId} className="repository-access-report__trace">{(permission.trace || []).map((step, index) => <div key={`${step.stage}-${index}`}><i aria-hidden="true">{index + 1}</i><span><strong>{step.stage}<em>{step.result}</em></strong><small>{step.summary}</small>{step.evidence.map(value => <small key={value}>{value}</small>)}</span></div>)}</div>}</span></div>
        })}
      </div>
      <footer>Generated {new Date(report.data.generatedAt).toLocaleString()} · Effective permissions can change when roles, groups, memberships, or inherited access settings change.</footer>
    </div>}
  </section>
}

function RoleTable({ roles, onCreate, onOpen }: { roles: RepositoryRoleRecord[]; onCreate: () => void; onOpen: (role: RepositoryRoleRecord) => void }) {
  return <section className="admin-panel admin-panel--table"><div className="admin-panel__header"><div><h2>Repository roles</h2><p>Contentverse defaults stay protected. Create custom roles for customer-specific responsibilities.</p></div><button className="button button--primary" onClick={onCreate}><Plus size={16} />New custom role</button></div><div className="admin-data-table repository-role-table"><div className="admin-data-table__head"><span>Role</span><span>Type</span><span>Permissions</span><span>Status</span><span /></div>{roles.map(role => <button key={role.repositoryRoleId} className="admin-data-table__row" onClick={() => onOpen(role)}><span><strong>{role.displayName}</strong><small>{role.description || role.roleCode}</small></span><span><i className={`status ${role.isSystem ? 'status--info' : 'status--neutral'}`}>{role.isSystem ? 'Built-in' : 'Custom'}</i></span><span>{role.permissions.length}</span><span><i className={`status ${role.isActive ? 'status--success' : 'status--neutral'}`}>{role.isActive ? 'Active' : 'Inactive'}</i></span><span><MoreHorizontal size={17} /></span></button>)}</div></section>
}

function GroupTable({ groups, onCreate, onOpen }: { groups: RepositoryGroupRecord[]; onCreate: () => void; onOpen: (group: RepositoryGroupRecord) => void }) {
  return <section className="admin-panel admin-panel--table"><div className="admin-panel__header"><div><h2>Repository groups</h2><p>SaaS groups are managed here. On-premises directory groups are synchronized from identity mappings.</p></div><button className="button button--primary" onClick={onCreate}><Plus size={16} />New group</button></div><div className="admin-data-table repository-group-table"><div className="admin-data-table__head"><span>Group</span><span>Source</span><span>Members</span><span>Status</span><span /></div>{groups.length ? groups.map(group => <button key={group.groupId} className="admin-data-table__row" onClick={() => onOpen(group)}><span><strong>{group.displayName}</strong><small>{group.source === 'External' ? group.externalGroupId : group.description || group.groupCode}</small></span><span><i className={`status ${group.source === 'External' ? 'status--info' : 'status--neutral'}`}>{group.source === 'External' ? 'Directory' : 'Contentverse'}</i></span><span>{group.source === 'External' ? 'Directory managed' : group.memberUserIds.length}</span><span><i className={`status ${group.isActive ? 'status--success' : 'status--neutral'}`}>{group.isActive ? 'Active' : 'Inactive'}</i></span><span><MoreHorizontal size={17} /></span></button>) : <div className="admin-empty"><strong>No groups</strong><span>Create a Contentverse group or configure an on-premises directory mapping.</span></div>}</div></section>
}

function RepositoryRoleDialog({ open, value, roles, definitions, saving, error, onClose, onSave }: { open: boolean; value: RepositoryRoleRecord | 'new' | null; roles: RepositoryRoleRecord[]; definitions: RepositoryPermissionDefinition[]; saving: boolean; error?: string; onClose: () => void; onSave: (roleCode: string, body: unknown) => void }) {
  const current = value === 'new' || value === null ? undefined : value
  const readOnly = Boolean(current?.isSystem)
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [active, setActive] = useState(true)
  const [selected, setSelected] = useState<string[]>([])
  const [validation, setValidation] = useState<string>()
  const availablePermissionCodes = useMemo(
    () => new Set(definitions.map(permission => permission.permissionCode)),
    [definitions],
  )
  const availableOnly = useCallback(
    (permissions: string[]) => permissions.filter(code => availablePermissionCodes.has(code)),
    [availablePermissionCodes],
  )
  useEffect(() => {
    if (!open) return
    setCode(current?.roleCode || '')
    setName(current?.displayName || '')
    setDescription(current?.description || '')
    setActive(current?.isActive ?? true)
    setSelected(availableOnly(current?.permissions || roles.find(role => role.roleCode === 'contributor')?.permissions || []))
    setValidation(undefined)
  }, [current, open, roles, availableOnly])
  const groups = useMemo(() => {
    const result = new Map<string, RepositoryPermissionDefinition[]>()
    definitions.forEach(permission => result.set(permission.category, [...(result.get(permission.category) || []), permission]))
    return [...result.entries()]
  }, [definitions])
  const applyPreset = (roleId: string) => {
    const preset = roles.find(role => role.repositoryRoleId === roleId)
    if (preset) setSelected(availableOnly(preset.permissions))
  }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (readOnly) { onClose(); return }
    if (!/^[a-z0-9][a-z0-9._-]{1,99}$/.test(code)) { setValidation('Use 2-100 lowercase letters, numbers, dots, underscores, or hyphens.'); return }
    if (!name.trim()) { setValidation('Role name is required.'); return }
    onSave(code, { displayName: name.trim(), description: description.trim() || undefined, isActive: active, permissions: availableOnly(selected), expectedVersion: current?.version })
  }
  return <Dialog.Root open={open} onOpenChange={next => { if (!next) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog access-dialog repository-role-dialog"><div className="dialog__title-row"><div><Dialog.Title>{readOnly ? current?.displayName : current ? 'Edit custom role' : 'Create custom role'}</Dialog.Title><Dialog.Description className="dialog__description">{readOnly ? 'Built-in roles are protected Contentverse defaults.' : 'Choose what users with this role can do in assigned rooms and folders.'}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div><form onSubmit={submit}><div className="form-grid"><label className="field"><span>Role name</span><input value={name} onChange={event => setName(event.target.value)} disabled={readOnly} placeholder="HR Contributor" /></label><label className="field"><span>Role code</span><input value={code} onChange={event => setCode(event.target.value.toLowerCase())} disabled={Boolean(current)} placeholder="hr-contributor" /></label></div>{!current && <label className="field"><span>Start from</span><select defaultValue="contributor" onChange={event => applyPreset(event.target.value)}>{roles.filter(role => role.isActive).map(role => <option key={role.repositoryRoleId} value={role.repositoryRoleId}>{role.displayName}</option>)}</select></label>}<label className="field"><span>Description</span><textarea rows={2} value={description} onChange={event => setDescription(event.target.value)} disabled={readOnly} /></label>{!readOnly && <label className="switch-row"><input type="checkbox" checked={active} onChange={event => setActive(event.target.checked)} /><span><strong>Active role</strong><small>Inactive roles remain visible but cannot be assigned.</small></span></label>}<div className="permission-picker"><div className="permission-picker__heading"><strong>Permissions</strong><span>{selected.length} selected</span></div>{groups.map(([category, permissions]) => <section key={category}><h3>{category}</h3>{permissions.map(permission => <label key={permission.permissionCode} className="permission-option"><input type="checkbox" checked={selected.includes(permission.permissionCode)} disabled={readOnly} onChange={() => setSelected(values => values.includes(permission.permissionCode) ? values.filter(code => code !== permission.permissionCode) : [...values, permission.permissionCode])} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{permission.displayName}</strong><small>{permission.description}</small></span></label>)}</section>)}</div>{(validation || error) && <p className="form-error">{validation || error}</p>}<div className="dialog__actions">{!readOnly && current && <button type="button" className="button" onClick={() => { setCode(`${current.roleCode}-copy`); setName(`${current.displayName} copy`) }}><Copy size={14} />Duplicate values</button>}<Dialog.Close asChild><button type="button" className="button">{readOnly ? 'Close' : 'Cancel'}</button></Dialog.Close>{!readOnly && <button className="button button--primary" disabled={saving}>{saving ? 'Saving...' : current ? 'Save changes' : 'Create role'}</button>}</div></form></Dialog.Content></Dialog.Portal></Dialog.Root>
}

function RepositoryGroupDialog({ open, value, users, saving, error, onClose, onSave }: { open: boolean; value: RepositoryGroupRecord | 'new' | null; users: RepositoryPrincipalRecord[]; saving: boolean; error?: string; onClose: () => void; onSave: (groupId: string | undefined, body: unknown) => void }) {
  const current = value === 'new' || value === null ? undefined : value
  const readOnly = current?.source === 'External'
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [active, setActive] = useState(true)
  const [members, setMembers] = useState<string[]>([])
  const [validation, setValidation] = useState<string>()
  useEffect(() => { if (open) { setCode(current?.groupCode || ''); setName(current?.displayName || ''); setDescription(current?.description || ''); setActive(current?.isActive ?? true); setMembers(current?.memberUserIds || []); setValidation(undefined) } }, [current, open])
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (readOnly) { onClose(); return }
    if (!/^[a-z0-9][a-z0-9._-]{1,99}$/.test(code)) { setValidation('Use 2-100 lowercase letters, numbers, dots, underscores, or hyphens.'); return }
    if (!name.trim()) { setValidation('Group name is required.'); return }
    onSave(current?.groupId, { groupCode: code, displayName: name.trim(), description: description.trim() || undefined, isActive: active, memberUserIds: members, expectedVersion: current?.version })
  }
  return <Dialog.Root open={open} onOpenChange={next => { if (!next) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog access-dialog repository-group-dialog"><div className="dialog__title-row"><div><Dialog.Title>{readOnly ? 'Directory group' : current ? 'Edit group' : 'Create group'}</Dialog.Title><Dialog.Description className="dialog__description">{readOnly ? 'Membership is controlled by the connected identity provider.' : 'Group users so repository access can be assigned once.'}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div><form onSubmit={submit}><div className="form-grid"><label className="field"><span>Group name</span><input value={name} onChange={event => setName(event.target.value)} disabled={readOnly} placeholder="Human Resources" /></label><label className="field"><span>Group code</span><input value={code} onChange={event => setCode(event.target.value.toLowerCase())} disabled={Boolean(current)} placeholder="human-resources" /></label></div><label className="field"><span>Description</span><textarea rows={2} value={description} onChange={event => setDescription(event.target.value)} disabled={readOnly} /></label>{!readOnly && <><label className="switch-row"><input type="checkbox" checked={active} onChange={event => setActive(event.target.checked)} /><span><strong>Active group</strong><small>Inactive groups grant no repository access.</small></span></label><div className="permission-picker repository-member-picker"><div className="permission-picker__heading"><strong>Members</strong><span>{members.length} selected</span></div><section><h3>Contentverse users</h3>{users.length ? users.map(user => <label key={user.subjectId} className="permission-option"><input type="checkbox" checked={members.includes(user.subjectId)} onChange={() => setMembers(values => values.includes(user.subjectId) ? values.filter(id => id !== user.subjectId) : [...values, user.subjectId])} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{user.displayName}</strong><small>{user.detail}</small></span></label>) : <div className="admin-empty admin-empty--small"><span>No provisioned users are available.</span></div>}</section></div></>}{readOnly && <div className="admin-blocked"><span><UsersRound size={20} /></span><div><strong>{current?.displayName}</strong><p>{current?.externalGroupId}</p></div></div>}{(validation || error) && <p className="form-error">{validation || error}</p>}<div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">{readOnly ? 'Close' : 'Cancel'}</button></Dialog.Close>{!readOnly && <button className="button button--primary" disabled={saving}>{saving ? 'Saving...' : current ? 'Save changes' : 'Create group'}</button>}</div></form></Dialog.Content></Dialog.Portal></Dialog.Root>
}
