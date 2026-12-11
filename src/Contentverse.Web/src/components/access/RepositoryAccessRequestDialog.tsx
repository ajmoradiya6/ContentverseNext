import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Clock3, Send, X } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import type { RepositoryAccessRequestRecord, RepositoryRoleRecord } from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'

export function RepositoryAccessRequestDialog({ open, roomId, folderId, resourceName, onClose }: {
  open: boolean; roomId: string; folderId?: string; resourceName: string; onClose: () => void
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [roleId, setRoleId] = useState('')
  const [justification, setJustification] = useState('')
  const [duration, setDuration] = useState('90')
  const roles = useQuery({ queryKey: ['repository-request-roles'], queryFn: ({ signal }) => workspace.api.get<RepositoryRoleRecord[]>('/api/repository/access-requests/roles', signal), enabled: open })
  const mine = useQuery({ queryKey: ['repository-access-requests-mine'], queryFn: ({ signal }) => workspace.api.get<RepositoryAccessRequestRecord[]>('/api/repository/access-requests/mine', signal), enabled: open })
  useEffect(() => { if (open && !roleId && roles.data?.[0]) setRoleId(roles.data[0].repositoryRoleId) }, [open, roleId, roles.data])
  const pending = mine.data?.find(value => value.status === 'Pending' && value.roomId === roomId && (value.folderId || '') === (folderId || ''))
  const mutation = useMutation({
    mutationFn: () => {
      const desiredExpiresAt = new Date(); desiredExpiresAt.setDate(desiredExpiresAt.getDate() + Number(duration))
      return workspace.api.postJson<RepositoryAccessRequestRecord>('/api/repository/access-requests/', {
        roomId, folderId, repositoryRoleId: roleId, justification: justification.trim(), desiredExpiresAt: desiredExpiresAt.toISOString(),
      })
    },
    onSuccess: async () => { setJustification(''); await queryClient.invalidateQueries({ queryKey: ['repository-access-requests-mine'] }) },
  })
  const submit = (event: FormEvent) => { event.preventDefault(); if (roleId && justification.trim().length >= 5) mutation.mutate() }
  return <Dialog.Root open={open} onOpenChange={next => { if (!next) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-access-request-dialog"><div className="dialog__title-row"><div><Dialog.Title>Request access</Dialog.Title><Dialog.Description className="dialog__description">Ask an administrator for time-limited access without changing inherited permissions.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div><div className="repository-access-location"><span><Clock3 size={17} /></span><div><small>Location</small><strong>{resourceName}</strong></div></div>{pending ? <div className="admin-blocked"><span><Clock3 size={20} /></span><div><strong>Request awaiting review</strong><p>{pending.roleName} requested {new Date(pending.requestedAt).toLocaleString()}</p></div></div> : <form onSubmit={submit}><label className="field"><span>Access role</span><select value={roleId} onChange={event => setRoleId(event.target.value)}>{(roles.data || []).map(role => <option key={role.repositoryRoleId} value={role.repositoryRoleId}>{role.displayName}</option>)}</select></label><label className="field"><span>Requested duration</span><select value={duration} onChange={event => setDuration(event.target.value)}><option value="30">30 days</option><option value="90">90 days</option><option value="180">180 days</option><option value="365">1 year</option></select></label><label className="field"><span>Business reason</span><textarea rows={4} maxLength={1000} value={justification} onChange={event => setJustification(event.target.value)} placeholder="Explain why you need this access..." /></label>{mutation.error && <p className="form-error">{mutation.error.message}</p>}<div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!roleId || justification.trim().length < 5 || mutation.isPending}><Send size={14} />{mutation.isPending ? 'Sending...' : 'Send request'}</button></div></form>}</Dialog.Content></Dialog.Portal></Dialog.Root>
}
