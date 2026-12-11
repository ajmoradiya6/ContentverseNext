import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  BadgeCheck, CircleGauge, Database, KeyRound, Link2, MoreHorizontal, Plus, RefreshCw,
  ShieldCheck, UsersRound,
} from 'lucide-react'
import { useEffect, useState } from 'react'
import type { SaveAccessProfileRequest, SaveGroupMappingRequest } from '../access/models'
import { canViewAdministration } from '../authorization'
import { AppShell } from '../components/AppShell'
import { AccessProfileDialog } from '../components/access/AccessProfileDialog'
import { GroupMappingDialog } from '../components/access/GroupMappingDialog'
import { SeatAssignments } from '../components/access/SeatAssignments'
import type {
  AccessProfileRecord, DirectorySyncPolicyRecord, DirectorySyncRunRecord, ExternalGroupMappingRecord, PermissionRecord, SeatPoolRecord,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { SaasAdministrationPage } from './SaasAdministrationPage'

type View = 'overview' | 'profiles' | 'mappings' | 'directory' | 'seats'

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
  const directoryPolicies = useQuery({ queryKey: ['directory-sync-policies'], queryFn: ({ signal }) => workspace.api.get<DirectorySyncPolicyRecord[]>('/admin/access/directory-sync', signal), enabled: canManageAccess })
  const directoryRuns = useQuery({ queryKey: ['directory-sync-runs'], queryFn: ({ signal }) => workspace.api.get<DirectorySyncRunRecord[]>('/admin/access/directory-sync-runs?limit=25', signal), enabled: canManageAccess })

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
      queryClient.invalidateQueries({ queryKey: ['directory-sync-policies'] }),
      queryClient.invalidateQueries({ queryKey: ['directory-sync-runs'] }),
    ])
  }

  const openNewProfile = () => { profileMutation.reset(); setSelectedProfile(undefined); setProfileDialogOpen(true) }
  const openProfile = (profile: AccessProfileRecord) => { profileMutation.reset(); setSelectedProfile(profile); setProfileDialogOpen(true) }
  const openNewMapping = () => { mappingMutation.reset(); setSelectedMapping(undefined); setMappingDialogOpen(true) }
  const openMapping = (mapping: ExternalGroupMappingRecord) => { mappingMutation.reset(); setSelectedMapping(mapping); setMappingDialogOpen(true) }
  const loading = permissions.isLoading || seatPools.isLoading || profiles.isLoading || mappings.isLoading || directoryPolicies.isLoading || directoryRuns.isLoading
  const error = permissions.error || seatPools.error || profiles.error || mappings.error || directoryPolicies.error || directoryRuns.error

  return <AppShell pageTitle="Licensing & Access" showDocumentTools={false}>
    <section className="access-page">
      <div className="page-heading access-page__heading"><div><h1>Licensing & Access</h1><p>Licensed permissions, identity mappings, and seat allocation</p></div><button className="button" onClick={() => void refresh()} disabled={!canManageAccess || loading}><RefreshCw size={16} className={loading ? 'spin' : ''} />Refresh</button></div>

      {workspace.loading ? <div className="admin-loading admin-loading--page">Resolving access profile...</div> : !canManageAccess ? <div className="admin-blocked"><span><ShieldCheck size={22} /></span><div><strong>Licensing administration permission required</strong><p>Your authenticated identity has no active access profile containing <code>licensing.manage</code>.</p></div></div> : error ? <div className="admin-blocked admin-blocked--error"><span><ShieldCheck size={22} /></span><div><strong>Administration data could not be loaded</strong><p>{error.message}</p></div></div> : <>
        <div className="admin-tabs app-tabs" role="tablist" aria-label="Licensing administration views">
          <button className={view === 'overview' ? 'is-active' : ''} onClick={() => setView('overview')}><CircleGauge size={16} />Overview</button>
          <button className={view === 'profiles' ? 'is-active' : ''} onClick={() => setView('profiles')}><BadgeCheck size={16} />Access profiles</button>
          <button className={view === 'mappings' ? 'is-active' : ''} onClick={() => setView('mappings')}><Link2 size={16} />Group mappings</button>
          <button className={view === 'directory' ? 'is-active' : ''} onClick={() => setView('directory')}><Database size={16} />Directory sync</button>
          <button className={view === 'seats' ? 'is-active' : ''} onClick={() => setView('seats')}><UsersRound size={16} />Seat assignments</button>
        </div>

        {loading ? <div className="admin-loading admin-loading--page">Loading licensing administration...</div> : <>
          {view === 'overview' && <Overview permissions={permissions.data || []} profiles={profiles.data || []} mappings={mappings.data || []} seatPools={seatPools.data || []} />}
          {view === 'profiles' && <Profiles profiles={profiles.data || []} onCreate={openNewProfile} onEdit={openProfile} />}
          {view === 'mappings' && <Mappings mappings={mappings.data || []} profiles={profiles.data || []} onCreate={openNewMapping} onEdit={openMapping} />}
          {view === 'directory' && <DirectorySynchronizationPanel policies={directoryPolicies.data || []} runs={directoryRuns.data || []} />}
          {view === 'seats' && <SeatAssignments seatPools={seatPools.data || []} />}
        </>}
      </>}
    </section>

    <AccessProfileDialog open={profileDialogOpen} profile={selectedProfile} permissions={permissions.data || []} seatPools={seatPools.data || []} saving={profileMutation.isPending} error={profileMutation.error?.message} onOpenChange={setProfileDialogOpen} onSave={(profileCode, request) => profileMutation.mutate({ profileCode, request })} />
    <GroupMappingDialog open={mappingDialogOpen} mapping={selectedMapping} profiles={profiles.data || []} groupSuggestions={user?.externalGroups || []} saving={mappingMutation.isPending} error={mappingMutation.error?.message} onOpenChange={setMappingDialogOpen} onSave={(mappingId, request) => mappingMutation.mutate({ mappingId, request })} />
  </AppShell>
}

function DirectorySynchronizationPanel({ policies, runs }: { policies: DirectorySyncPolicyRecord[]; runs: DirectorySyncRunRecord[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [providerId, setProviderId] = useState('')
  const selected = policies.find(policy => policy.providerId === providerId) || policies[0]
  const [enabled, setEnabled] = useState(false)
  const [missingAction, setMissingAction] = useState<'Keep' | 'Suspend'>('Keep')
  const [graceDays, setGraceDays] = useState(7)
  const [reactivate, setReactivate] = useState(true)
  const [releaseSeat, setReleaseSeat] = useState(true)
  const [snapshot, setSnapshot] = useState<{ source: string; isComplete: boolean; users: unknown[] } | null>(null)
  const [fileName, setFileName] = useState('')
  const [validation, setValidation] = useState('')
  useEffect(() => { if (!providerId && policies[0]) setProviderId(policies[0].providerId) }, [policies, providerId])
  useEffect(() => {
    if (!selected) return
    setEnabled(selected.isEnabled); setMissingAction(selected.missingUserAction); setGraceDays(selected.gracePeriodDays)
    setReactivate(selected.reactivateWhenFound); setReleaseSeat(selected.releaseNamedSeat); setSnapshot(null); setFileName(''); setValidation('')
  }, [selected?.providerId, selected?.version])
  const save = useMutation({
    mutationFn: () => workspace.api.putJson<DirectorySyncPolicyRecord>(`/admin/access/directory-sync/${encodeURIComponent(selected!.providerId)}`, { isEnabled: enabled, missingUserAction: missingAction, gracePeriodDays: graceDays, reactivateWhenFound: reactivate, releaseNamedSeat: releaseSeat, expectedVersion: selected!.version }),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['directory-sync-policies'] }) },
  })
  const apply = useMutation({
    mutationFn: () => workspace.api.postJson<DirectorySyncRunRecord>(`/admin/access/directory-sync/${encodeURIComponent(selected!.providerId)}/snapshot`, snapshot),
    onSuccess: async () => { setSnapshot(null); setFileName(''); await Promise.all([queryClient.invalidateQueries({ queryKey: ['directory-sync-policies'] }), queryClient.invalidateQueries({ queryKey: ['directory-sync-runs'] }), queryClient.invalidateQueries({ queryKey: ['access-users'] })]) },
  })
  const loadFile = async (file?: File) => {
    setValidation(''); setSnapshot(null); setFileName(file?.name || '')
    if (!file) return
    try {
      const parsed = JSON.parse(await file.text()) as { source?: string; isComplete?: boolean; users?: unknown[] } | unknown[]
      const users = Array.isArray(parsed) ? parsed : parsed.users
      if (!Array.isArray(users)) throw new Error('The file must contain a users array.')
      setSnapshot({ source: Array.isArray(parsed) ? 'Administrator JSON import' : parsed.source || 'Administrator JSON import', isComplete: Array.isArray(parsed) ? true : parsed.isComplete !== false, users })
    } catch (error) { setValidation(error instanceof Error ? error.message : 'The directory snapshot file is invalid.') }
  }
  const providerRuns = runs.filter(run => !selected || run.providerId === selected.providerId)
  if (!policies.length) return <section className="admin-panel"><div className="admin-empty"><Database size={24} /><strong>No identity provider configured</strong><span>Configure the Keycloak identity gateway before enabling AD/LDAP synchronization.</span></div></section>
  return <div className="admin-overview directory-sync-admin">
    <div className="metric-strip"><Metric icon={Database} label="Sync status" value={selected?.lastSyncStatus || 'Not run'} detail={selected?.lastSyncAt ? new Date(selected.lastSyncAt).toLocaleString() : 'Waiting for the first snapshot'} /><Metric icon={UsersRound} label="Directory users" value={selected?.lastUserCount || 0} detail={`${selected?.lastGroupCount || 0} groups in latest snapshot`} /><Metric icon={Link2} label="Identity gateway" value={selected?.providerName || selected?.providerId || 'None'} detail="Keycloak bridges AD/LDAP to Contentverse" /><Metric icon={ShieldCheck} label="Missing users" value={missingAction} detail={missingAction === 'Suspend' ? `${graceDays}-day grace period` : 'Access remains unchanged'} /></div>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Directory lifecycle policy</h2><p>The same snapshot contract supports an on-premises AD/LDAP agent and future SaaS SCIM provisioning.</p></div><button className="button button--primary" disabled={save.isPending || !selected} onClick={() => save.mutate()}>{save.isPending ? 'Saving...' : 'Save policy'}</button></div><div className="governance-policy__settings"><label className="field"><span>Identity provider</span><select value={selected?.providerId || ''} onChange={event => setProviderId(event.target.value)}>{policies.map(policy => <option key={policy.providerId} value={policy.providerId}>{policy.providerName}</option>)}</select></label><label className="field"><span>Missing user action</span><select value={missingAction} onChange={event => setMissingAction(event.target.value as 'Keep' | 'Suspend')}><option value="Keep">Keep access</option><option value="Suspend">Suspend user</option></select></label><label className="field"><span>Grace period</span><div className="field-with-suffix"><input type="number" min="0" max="90" value={graceDays} disabled={missingAction === 'Keep'} onChange={event => setGraceDays(Number(event.target.value))} /><em>days</em></div></label></div><div className="governance-policy__switches"><label className="switch-row"><input type="checkbox" checked={enabled} onChange={event => setEnabled(event.target.checked)} /><span><strong>Enable directory snapshots</strong><small>Reject imports until an administrator enables this provider.</small></span></label><label className="switch-row"><input type="checkbox" checked={reactivate} onChange={event => setReactivate(event.target.checked)} /><span><strong>Reactivate returning users</strong><small>Restore the canonical account when it reappears enabled.</small></span></label><label className="switch-row"><input type="checkbox" checked={releaseSeat} disabled={missingAction === 'Keep'} onChange={event => setReleaseSeat(event.target.checked)} /><span><strong>Release named seat</strong><small>Return purchased capacity when a directory user is suspended.</small></span></label></div>{save.error && <p className="inline-error">{save.error.message}</p>}</section>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Import directory snapshot</h2><p>Use this for testing or manual recovery. Production on-prem deployments post the same JSON from the sync agent.</p></div><button className="button button--primary" disabled={!enabled || !snapshot || apply.isPending} onClick={() => apply.mutate()}>{apply.isPending ? 'Importing...' : `Import ${snapshot?.users.length || 0} users`}</button></div><div className="directory-sync-import"><label className="field"><span>Snapshot JSON</span><input type="file" accept="application/json,.json" onChange={event => void loadFile(event.target.files?.[0])} /><small>{fileName || 'Expected fields: subject, displayName, email, isEnabled, groups[]'}</small></label><div className="admin-blocked"><span><ShieldCheck size={20} /></span><div><strong>{snapshot?.isComplete === false ? 'Incremental snapshot' : 'Complete snapshot'}</strong><p>A complete snapshot can apply the missing-user lifecycle policy. Incremental snapshots only add or update users.</p></div></div></div>{(validation || apply.error) && <p className="inline-error">{validation || apply.error?.message}</p>}</section>
    <section className="admin-panel admin-panel--table"><div className="admin-panel__header"><div><h2>Synchronization history</h2><p>Immutable summaries show lifecycle changes made by every directory snapshot.</p></div></div><div className="admin-data-table directory-sync-table"><div className="admin-data-table__head"><span>Completed</span><span>Source</span><span>Users</span><span>Changes</span><span>Status</span></div>{providerRuns.length ? providerRuns.map(run => <div key={run.runId} className="admin-data-table__row"><span><strong>{new Date(run.completedAt).toLocaleString()}</strong><small>{run.isComplete ? 'Complete snapshot' : 'Incremental'}</small></span><span>{run.source}</span><span>{run.receivedUsers}<small>{run.groupMemberships} memberships</small></span><span><strong>{run.createdUsers} created · {run.updatedUsers} updated</strong><small>{run.suspendedUsers} suspended · {run.reactivatedUsers} reactivated</small></span><span><i className={`status ${run.status === 'Succeeded' ? 'status--success' : 'status--danger'}`}>{run.status}</i></span></div>) : <div className="admin-empty admin-empty--small"><strong>No synchronization runs</strong><span>History appears after the first agent or manual snapshot.</span></div>}</div></section>
  </div>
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
