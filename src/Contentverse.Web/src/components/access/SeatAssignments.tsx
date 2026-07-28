import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Search, UserMinus, UserPlus } from 'lucide-react'
import { useMemo, useState } from 'react'
import type { CanonicalUserRecord, NamedSeatAssignmentRecord, SeatPoolRecord } from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'

export function SeatAssignments({ seatPools }: { seatPools: SeatPoolRecord[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const namedPools = useMemo(() => seatPools.filter(pool => pool.seatType === 'Named'), [seatPools])
  const [poolId, setPoolId] = useState(namedPools[0]?.seatPoolId || '')
  const [search, setSearch] = useState('')
  const activePoolId = namedPools.some(pool => pool.seatPoolId === poolId) ? poolId : namedPools[0]?.seatPoolId || ''
  const assignments = useQuery({ queryKey: ['named-seat-assignments', activePoolId], queryFn: ({ signal }) => workspace.api.get<NamedSeatAssignmentRecord[]>(`/admin/access/seat-pools/${activePoolId}/named-assignments`, signal), enabled: Boolean(activePoolId) })
  const users = useQuery({ queryKey: ['access-users', search], queryFn: ({ signal }) => workspace.api.get<CanonicalUserRecord[]>(`/admin/access/users?search=${encodeURIComponent(search)}&limit=100`, signal), enabled: Boolean(activePoolId) })
  const assignedIds = new Set(assignments.data?.map(value => value.userId) || [])
  const assign = useMutation({ mutationFn: (userId: string) => workspace.api.postJson(`/admin/access/seat-pools/${activePoolId}/named-assignments/${userId}`, {}), onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['named-seat-assignments', activePoolId] }); await queryClient.invalidateQueries({ queryKey: ['access-seat-pools'] }) } })
  const release = useMutation({ mutationFn: (userId: string) => workspace.api.delete(`/admin/access/seat-pools/${activePoolId}/named-assignments/${userId}?reason=AdministratorReleased`), onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['named-seat-assignments', activePoolId] }); await queryClient.invalidateQueries({ queryKey: ['access-seat-pools'] }) } })

  if (!namedPools.length) return <div className="admin-empty"><strong>No named seat pools</strong><span>The active license currently contains no named-seat pool.</span></div>

  return <div className="seat-layout">
    <section className="admin-panel seat-pool-panel"><div className="admin-panel__header"><div><h2>Seat pool</h2><p>Select the purchased pool to administer.</p></div></div><div className="seat-pool-list">{namedPools.map(pool => <button key={pool.seatPoolId} className={pool.seatPoolId === activePoolId ? 'is-selected' : ''} onClick={() => setPoolId(pool.seatPoolId)}><span><strong>{pool.displayName}</strong><small>{pool.planCode}</small></span><b>{pool.assignedOrLeased}/{pool.capacity}</b></button>)}</div></section>
    <section className="admin-panel"><div className="admin-panel__header"><div><h2>Named assignments</h2><p>One active assignment consumes one purchased seat.</p></div><label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search users" aria-label="Search users" /></label></div>
      {(assign.error || release.error) && <div className="inline-error">{(assign.error || release.error)?.message}</div>}
      <div className="assignment-table"><div className="assignment-table__head"><span>User</span><span>Status</span><span /></div>{users.isLoading || assignments.isLoading ? <div className="admin-loading">Loading users...</div> : users.data?.length ? users.data.map(user => <div key={user.userId}><span className="user-cell"><span className="avatar avatar--small">{initials(user.displayName)}</span><span><strong>{user.displayName}</strong><small>{user.email}</small></span></span><span><i className={`status ${assignedIds.has(user.userId) ? 'status--success' : 'status--neutral'}`}>{assignedIds.has(user.userId) ? 'Assigned' : 'Available'}</i></span><span>{assignedIds.has(user.userId) ? <button className="icon-button table-action" onClick={() => release.mutate(user.userId)} aria-label={`Release seat for ${user.displayName}`}><UserMinus size={16} /></button> : <button className="icon-button table-action" onClick={() => assign.mutate(user.userId)} aria-label={`Assign seat to ${user.displayName}`}><UserPlus size={16} /></button>}</span></div>) : <div className="admin-empty admin-empty--small"><strong>No provisioned users</strong><span>Users appear after their first Contentverse login.</span></div>}</div>
    </section>
  </div>
}

function initials(name: string) { return name.split(/\s+/).filter(Boolean).slice(0, 2).map(value => value[0]?.toUpperCase()).join('') || 'CV' }
