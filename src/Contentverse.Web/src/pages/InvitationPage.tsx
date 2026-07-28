import { useMutation, useQuery } from '@tanstack/react-query'
import { Building2, CheckCircle2, LoaderCircle, LogIn, ShieldCheck, UserRound, XCircle } from 'lucide-react'
import { useEffect, useRef } from 'react'
import type { ReactNode } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { useAuth } from '../auth/auth-context'
import { clearPendingInvitation, rememberPendingInvitation } from '../auth/pending-invitation'
import { Brand } from '../components/Brand'
import type { SaasInvitationPreview, SaasOrganizationMembership } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function InvitationPage() {
  const { token = '' } = useParams()
  const auth = useAuth()
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const acceptanceStarted = useRef(false)
  const invitation = useQuery({
    queryKey: ['saas-invitation', token],
    queryFn: ({ signal }) => workspace.api.get<SaasInvitationPreview>(`/api/saas/invitations/${encodeURIComponent(token)}`, signal),
    retry: false,
  })
  const accept = useMutation({
    mutationFn: () => workspace.api.postJson<SaasOrganizationMembership>(
      `/api/saas/invitations/${encodeURIComponent(token)}/accept`,
      {},
    ),
    onSuccess: organization => {
      clearPendingInvitation()
      workspace.setSelection({
        tenantId: organization.tenantId,
        tenantName: organization.tenantName,
      })
    },
  })

  useEffect(() => {
    if (!token) return
    rememberPendingInvitation(`/invite/${token}`)
  }, [token])

  useEffect(() => {
    if (!auth.user || invitation.data?.status !== 'Pending' || acceptanceStarted.current) return
    acceptanceStarted.current = true
    accept.mutate()
  }, [auth.user, invitation.data?.status])

  if (invitation.isLoading) return <div className="startup"><LoaderCircle className="spin" size={22} />Loading invitation</div>
  if (invitation.isError || !invitation.data) return <InvitationFrame><div className="invitation-result invitation-result--error"><XCircle size={28} /><h1>Invitation unavailable</h1><p>{invitation.error?.message || 'This invitation could not be found.'}</p></div></InvitationFrame>

  const value = invitation.data
  if (value.status !== 'Pending') {
    clearPendingInvitation()
    return <InvitationFrame><div className="invitation-result"><CheckCircle2 size={28} /><h1>Invitation {value.status.toLowerCase()}</h1><p>This invitation can no longer be used.</p></div></InvitationFrame>
  }
  if (accept.isSuccess) return <InvitationFrame><div className="invitation-result invitation-result--success"><CheckCircle2 size={30} /><h1>You joined {value.tenantName}</h1><p>Your membership is ready. No separate personal organization was created.</p><button className="button button--primary" onClick={() => navigate('/documents')}>Open Contentverse</button></div></InvitationFrame>

  return <InvitationFrame>
    <div className="invitation-icon"><Building2 size={22} /></div>
    <div className="invitation-copy"><small>Organization invitation</small><h1>Join {value.tenantName}</h1><p>You were invited as {accessLabel(value)}. Accept using the verified email address below.</p></div>
    <div className="invitation-email"><UserRound size={17} /><span><small>Invited email</small><strong>{value.email}</strong></span></div>
    <div className="invitation-note"><ShieldCheck size={16} /><span>Joining this organization does not create an organization or administration access of your own.</span></div>
    {accept.error && <p className="form-error">{accept.error.message}</p>}
    {!auth.user
      ? <button className="button button--primary button--full" onClick={() => void auth.signIn(`/invite/${token}`)}><LogIn size={17} />Sign in to accept</button>
      : <button className="button button--primary button--full" onClick={() => accept.mutate()} disabled={accept.isPending}>{accept.isPending ? <><LoaderCircle className="spin" size={17} />Accepting invitation...</> : <><CheckCircle2 size={17} />Accept invitation</>}</button>}
  </InvitationFrame>
}

function InvitationFrame({ children }: { children: ReactNode }) {
  return <main className="invitation-page"><section><Brand />{children}</section></main>
}

function accessLabel(value: SaasInvitationPreview) {
  return [
    value.contentRole === 'Member' ? 'a document member' : value.contentRole === 'Viewer' ? 'a document viewer' : undefined,
    value.isTenantAdministrator ? 'a tenant administrator' : undefined,
  ].filter(Boolean).join(' and ')
}
