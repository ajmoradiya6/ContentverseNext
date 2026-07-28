import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  BadgeCheck, CircleGauge, KeyRound, Link2, MoreHorizontal, Plus, RefreshCw,
  ShieldCheck, UsersRound,
} from 'lucide-react'
import { useState } from 'react'
import type { SaveAccessProfileRequest, SaveGroupMappingRequest } from '../access/models'
import { canViewAdministration } from '../authorization'
import { AppShell } from '../components/AppShell'
import { AccessProfileDialog } from '../components/access/AccessProfileDialog'
import { GroupMappingDialog } from '../components/access/GroupMappingDialog'
import { SeatAssignments } from '../components/access/SeatAssignments'
import type {
  AccessProfileRecord, ExternalGroupMappingRecord, PermissionRecord, SeatPoolRecord,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { SaasAdministrationPage } from './SaasAdministrationPage'

type View = 'overview' | 'profiles' | 'mappings' | 'seats'

export function AccessAdministrationPage() {
  const workspace = useWorkspace()
  return workspace.bootstrap?.administrationExperience === 'Saas'
    ? <SaasAdministrationPage />
    : <OnPremisesAccessAdministrationPage />
}

function OnPremisesAccessAdministrationPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [view, setView] = useState<View>('overview')
  const [profileDialogOpen, setProfileDialogOpen] = useState(false)
  const [selectedProfile, setSelectedProfile] = useState<AccessProfileRecord>()
  const [mappingDialogOpen, setMappingDialogOpen] = useState(false)
  const [selectedMapping, setSelectedMapping] = useState<ExternalGroupMappingRecord>()
  const user = workspace.bootstrap?.user
  const canManageAccess = canViewAdministration(user)

  const permissions = useQuery({ queryKey: ['access-permissions'], queryFn: ({ signal }) => workspace.api.get<PermissionRecord[]>('/admin/access/permissions', signal), enabled: canManageAccess })
  const seatPools = useQuery({ queryKey: ['access-seat-pools'], queryFn: ({ signal }) => workspace.api.get<SeatPoolRecord[]>('/admin/access/seat-pools', signal), enabled: canManageAccess })
  const profiles = useQuery({ queryKey: ['access-profiles'], queryFn: ({ signal }) => workspace.api.get<AccessProfileRecord[]>('/admin/access/profiles', signal), enabled: canManageAccess })
  const mappings = useQuery({ queryKey: ['access-group-mappings'], queryFn: ({ signal }) => workspace.api.get<ExternalGroupMappingRecord[]>('/admin/access/group-mappings', signal), enabled: canManageAccess })

  const profileMutation = useMutation({
    mutationFn: ({ profileCode, request }: { profileCode: string; request: SaveAccessProfileRequest }) => workspace.api.putJson<AccessProfileRecord>(`/admin/access/profiles/${encodeURIComponent(profileCode)}`, request),
    onSuccess: async () => { setProfileDialogOpen(false); await queryClient.invalidateQueries({ queryKey: ['access-profiles'] }) },
  })
  const mappingMutation = useMutation({
    mutationFn: ({ mappingId, request }: { mappingId: string; request: SaveGroupMappingRequest }) => workspace.api.putJson<ExternalGroupMappingRecord>(`/admin/access/group-mappings/${mappingId}`, request),
    onSuccess: async () => { setMappingDialogOpen(false); await queryClient.invalidateQueries({ queryKey: ['access-group-mappings'] }); await workspace.refresh() },
  })

  const refresh = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['access-permissions'] }),
      queryClient.invalidateQueries({ queryKey: ['access-seat-pools'] }),
      queryClient.invalidateQueries({ queryKey: ['access-profiles'] }),
      queryClient.invalidateQueries({ queryKey: ['access-group-mappings'] }),
    ])
  }

  const openNewProfile = () => { profileMutation.reset(); setSelectedProfile(undefined); setProfileDialogOpen(true) }
  const openProfile = (profile: AccessProfileRecord) => { profileMutation.reset(); setSelectedProfile(profile); setProfileDialogOpen(true) }
  const openNewMapping = () => { mappingMutation.reset(); setSelectedMapping(undefined); setMappingDialogOpen(true) }
  const openMapping = (mapping: ExternalGroupMappingRecord) => { mappingMutation.reset(); setSelectedMapping(mapping); setMappingDialogOpen(true) }
  const loading = permissions.isLoading || seatPools.isLoading || profiles.isLoading || mappings.isLoading
  const error = permissions.error || seatPools.error || profiles.error || mappings.error

  return <AppShell pageTitle="Licensing & Access" showDocumentTools={false}>
    <section className="access-page">
      <div className="page-heading access-page__heading"><div><h1>Licensing & Access</h1><p>Licensed permissions, identity mappings, and seat allocation</p></div><button className="button" onClick={() => void refresh()} disabled={!canManageAccess || loading}><RefreshCw size={16} className={loading ? 'spin' : ''} />Refresh</button></div>

      {workspace.loading ? <div className="admin-loading admin-loading--page">Resolving access profile...</div> : !canManageAccess ? <div className="admin-blocked"><span><ShieldCheck size={22} /></span><div><strong>Licensing administration permission required</strong><p>Your authenticated identity has no active access profile containing <code>licensing.manage</code>.</p></div></div> : error ? <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Administration data could not be loaded</strong><p>{error.message}</p></div></div> : <>
        <div className="admin-tabs" role="tablist" aria-label="Licensing administration views">
          <button className={view === 'overview' ? 'is-active' : ''} onClick={() => setView('overview')}><CircleGauge size={16} />Overview</button>
          <button className={view === 'profiles' ? 'is-active' : ''} onClick={() => setView('profiles')}><BadgeCheck size={16} />Access profiles</button>
          <button className={view === 'mappings' ? 'is-active' : ''} onClick={() => setView('mappings')}><Link2 size={16} />Group mappings</button>
          <button className={view === 'seats' ? 'is-active' : ''} onClick={() => setView('seats')}><UsersRound size={16} />Seat assignments</button>
        </div>

        {loading ? <div className="admin-loading admin-loading--page">Loading licensing administration...</div> : <>
          {view === 'overview' && <Overview permissions={permissions.data || []} profiles={profiles.data || []} mappings={mappings.data || []} seatPools={seatPools.data || []} />}
          {view === 'profiles' && <Profiles profiles={profiles.data || []} onCreate={openNewProfile} onEdit={openProfile} />}
          {view === 'mappings' && <Mappings mappings={mappings.data || []} profiles={profiles.data || []} onCreate={openNewMapping} onEdit={openMapping} />}
          {view === 'seats' && <SeatAssignments seatPools={seatPools.data || []} />}
        </>}
      </>}
    </section>

    <AccessProfileDialog open={profileDialogOpen} profile={selectedProfile} permissions={permissions.data || []} seatPools={seatPools.data || []} saving={profileMutation.isPending} error={profileMutation.error?.message} onOpenChange={setProfileDialogOpen} onSave={(profileCode, request) => profileMutation.mutate({ profileCode, request })} />
    <GroupMappingDialog open={mappingDialogOpen} mapping={selectedMapping} profiles={profiles.data || []} groupSuggestions={user?.externalGroups || []} saving={mappingMutation.isPending} error={mappingMutation.error?.message} onOpenChange={setMappingDialogOpen} onSave={(mappingId, request) => mappingMutation.mutate({ mappingId, request })} />
  </AppShell>
}

function Overview({ permissions, profiles, mappings, seatPools }: { permissions: PermissionRecord[]; profiles: AccessProfileRecord[]; mappings: ExternalGroupMappingRecord[]; seatPools: SeatPoolRecord[] }) {
  const usedSeats = seatPools.reduce((sum, pool) => sum + pool.assignedOrLeased, 0)
  const totalSeats = seatPools.reduce((sum, pool) => sum + pool.capacity, 0)
  return <div className="admin-overview">
    <div className="metric-strip">
      <Metric icon={KeyRound} label="Available permissions" value={permissions.length} detail="Allowed by active entitlements" />
      <Metric icon={BadgeCheck} label="Active profiles" value={profiles.filter(profile => profile.isActive).length} detail={`${profiles.length} total profiles`} />
      <Metric icon={Link2} label="Active mappings" value={mappings.filter(mapping => mapping.isActive).length} detail={`${new Set(mappings.map(mapping => mapping.providerId)).size} identity providers`} />
      <Metric icon={UsersRound} label="Seat utilization" value={totalSeats ? `${usedSeats}/${totalSeats}` : 'None'} detail={`${seatPools.length} purchased pools`} />
    </div>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>License seat pools</h2><p>Current purchased capacity and active allocation.</p></div></div><div className="license-pool-table"><div className="license-pool-table__head"><span>Pool</span><span>Plan</span><span>Type</span><span>Utilization</span><span>Status</span></div>{seatPools.length ? seatPools.map(pool => <div key={pool.seatPoolId}><span><strong>{pool.displayName}</strong><small>{pool.poolCode}</small></span><span>{pool.planCode}</span><span>{pool.seatType}</span><span><span className="utilization"><i style={{ width: `${Math.min(100, pool.assignedOrLeased / pool.capacity * 100)}%` }} /></span><small>{pool.assignedOrLeased} of {pool.capacity}</small></span><span><i className={`status ${pool.status === 'Active' ? 'status--success' : 'status--warning'}`}>{pool.status}</i></span></div>) : <div className="admin-empty admin-empty--small"><strong>No seat pools</strong><span>No named or concurrent capacity is present in the current license.</span></div>}</div></section>
  </div>
}

function Metric({ icon: Icon, label, value, detail }: { icon: typeof KeyRound; label: string; value: string | number; detail: string }) {
  return <div className="metric"><span><Icon size={17} /></span><div><small>{label}</small><strong>{value}</strong><p>{detail}</p></div></div>
}

function Profiles({ profiles, onCreate, onEdit }: { profiles: AccessProfileRecord[]; onCreate: () => void; onEdit: (profile: AccessProfileRecord) => void }) {
  return <section className="admin-panel admin-panel--table"><div className="admin-panel__header"><div><h2>Access profiles</h2><p>Reusable permission and seat combinations assigned through identity groups.</p></div><button className="button button--primary" onClick={onCreate}><Plus size={16} />New profile</button></div><div className="admin-data-table profile-table"><div className="admin-data-table__head"><span>Profile</span><span>Permissions</span><span>Seat pool</span><span>Priority</span><span>Status</span><span /></div>{profiles.length ? profiles.map(profile => <button key={profile.accessProfileId} className="admin-data-table__row" onClick={() => onEdit(profile)}><span><strong>{profile.displayName}</strong><small>{profile.profileCode}</small></span><span>{profile.permissions.length}</span><span>{profile.seatPoolCode || 'None'}</span><span>{profile.priority}</span><span><i className={`status ${profile.isActive ? 'status--success' : 'status--neutral'}`}>{profile.isActive ? 'Active' : 'Inactive'}</i></span><span><MoreHorizontal size={17} /></span></button>) : <div className="admin-empty"><strong>No access profiles</strong><span>Create a profile before mapping an identity group.</span></div>}</div></section>
}

function Mappings({ mappings, profiles, onCreate, onEdit }: { mappings: ExternalGroupMappingRecord[]; profiles: AccessProfileRecord[]; onCreate: () => void; onEdit: (mapping: ExternalGroupMappingRecord) => void }) {
  const profileNames = new Map(profiles.map(profile => [profile.profileCode, profile.displayName]))
  return <section className="admin-panel admin-panel--table"><div className="admin-panel__header"><div><h2>External group mappings</h2><p>Exact validated group claims mapped to licensed access profiles.</p></div><button className="button button--primary" onClick={onCreate} disabled={!profiles.length}><Plus size={16} />New mapping</button></div><div className="admin-data-table mapping-table"><div className="admin-data-table__head"><span>External group</span><span>Provider</span><span>Access profile</span><span>Priority</span><span>Status</span><span /></div>{mappings.length ? mappings.map(mapping => <button key={mapping.mappingId} className="admin-data-table__row" onClick={() => onEdit(mapping)}><span><strong>{mapping.externalGroupPath || mapping.externalGroupId}</strong><small>{mapping.externalGroupId}</small></span><span>{mapping.providerId}</span><span>{profileNames.get(mapping.profileCode) || mapping.profileCode}</span><span>{mapping.priority}</span><span><i className={`status ${mapping.isActive ? 'status--success' : 'status--neutral'}`}>{mapping.isActive ? 'Active' : 'Inactive'}</i></span><span><MoreHorizontal size={17} /></span></button>) : <div className="admin-empty"><strong>No group mappings</strong><span>Create a profile, then map an identity-provider group.</span></div>}</div></section>
}
