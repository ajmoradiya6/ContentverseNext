import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Building2, Check, ChevronRight, LoaderCircle, LogOut, Plus, RotateCcw, ShieldCheck, UserRound } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { useAuth } from '../auth/auth-context'
import { Brand } from '../components/Brand'
import type { SaasOrganizationMembership } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function SaasOnboardingPage() {
  const auth = useAuth()
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const clearedPreviousWorkspace = useRef(false)
  const [creating, setCreating] = useState(false)
  const [organizationName, setOrganizationName] = useState('')
  const [validation, setValidation] = useState<string>()
  const organizations = useQuery({
    queryKey: ['saas-organizations'],
    queryFn: ({ signal }) => workspace.api.get<SaasOrganizationMembership[]>('/api/saas/organizations', signal),
  })
  useEffect(() => {
    if (clearedPreviousWorkspace.current) return
    clearedPreviousWorkspace.current = true
    if (workspace.selection) workspace.clearSelection()
  }, [workspace])
  const createOrganization = useMutation({
    mutationFn: (name: string) => workspace.api.postJson<SaasOrganizationMembership>(
      '/api/saas/organizations',
      { organizationName: name },
    ),
    onSuccess: async organization => {
      await queryClient.invalidateQueries({ queryKey: ['saas-organizations'] })
      selectOrganization(organization, '/administration/rooms?onboarding=1')
    },
  })
  const restoreOrganization = useMutation({
    mutationFn: (organization: SaasOrganizationMembership) =>
      workspace.api.postJson<SaasOrganizationMembership>(
        `/api/saas/organizations/${encodeURIComponent(organization.tenantId)}/restore`,
        {},
      ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['saas-organizations'] })
    },
  })

  const selectOrganization = (organization: SaasOrganizationMembership, destination = '/documents') => {
    if (organization.organizationStatus !== 'Active') return
    workspace.setSelection({
      tenantId: organization.tenantId,
      tenantName: organization.tenantName,
    })
    navigate(destination)
  }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    const name = organizationName.trim()
    if (name.length < 2) return setValidation('Enter your organization name.')
    setValidation(undefined)
    createOrganization.mutate(name)
  }

  return <main className="onboarding-page">
    <header className="onboarding-header">
      <Brand />
      <div><span>{profileName(auth.user?.profile) || 'Contentverse account'}</span>{auth.enabled && <button className="button" onClick={() => void auth.signOut()}><LogOut size={15} />Sign out</button>}</div>
    </header>
    <section className="organization-panel">
      <div className="organization-panel__heading">
        <span><Building2 size={20} /></span>
        <div><h1>Choose an organization</h1><p>Your access and administration permissions are separate for every organization.</p></div>
      </div>

      {organizations.isLoading
        ? <div className="onboarding-loading"><LoaderCircle className="spin" size={20} />Loading organizations</div>
        : organizations.isError
          ? <div className="onboarding-error"><strong>Organizations could not be loaded</strong><span>{organizations.error.message}</span><button className="button" onClick={() => void organizations.refetch()}>Retry</button></div>
          : <div className="organization-list">
              {organizations.data?.map(organization => {
                const closing = organization.organizationStatus === 'PendingDeletion'
                return <div className={`organization-option${closing ? ' organization-option--closing' : ''}`} key={organization.tenantId}>
                  <button disabled={closing} onClick={() => selectOrganization(organization)}>
                    <span className="organization-mark">{initials(organization.tenantName)}</span>
                    <span>
                      <strong>{organization.tenantName}</strong>
                      <small>{closing ? closureLabel(organization.scheduledDeletionAt) : membershipLabel(organization)}</small>
                    </span>
                    <i className={`status ${closing ? 'status--warning' : organization.subscriptionStatus === 'Setup' ? 'status--neutral' : 'status--success'}`}>
                      {closing ? 'Closing' : organization.subscriptionStatus === 'Setup' ? 'Plan required' : organization.subscriptionStatus}
                    </i>
                    {!closing && <ChevronRight size={17} />}
                  </button>
                  {closing && organization.isTenantOwner && <button
                    className="button organization-restore"
                    disabled={restoreOrganization.isPending}
                    onClick={() => restoreOrganization.mutate(organization)}
                  ><RotateCcw size={14} />Restore</button>}
                </div>
              })}
              {!organizations.data?.length && !creating && <div className="organization-empty"><UserRound size={22} /><strong>No organization yet</strong><p>Create your organization to administer a plan, or open an invitation link sent by another organization.</p></div>}
            </div>}

      {!creating
        ? <button className="create-organization-button" onClick={() => setCreating(true)}><Plus size={17} /><span><strong>{organizations.data?.length ? 'Create another organization' : 'Create your organization'}</strong><small>Each organization has separate members, rooms, billing, and administration.</small></span></button>
        : <form className="create-organization-form" onSubmit={submit}>
            <div><ShieldCheck size={19} /><span><strong>Create your organization</strong><small>No subscription or document seat is created until you choose a plan.</small></span></div>
            <label className="field"><span>Organization name</span><input autoFocus value={organizationName} onChange={event => setOrganizationName(event.target.value)} placeholder="Acme Corporation" maxLength={200} /></label>
            {(validation || createOrganization.error) && <p className="form-error">{validation || createOrganization.error?.message}</p>}
            <div className="dialog__actions"><button type="button" className="button" onClick={() => setCreating(false)}>Cancel</button><button className="button button--primary" disabled={createOrganization.isPending}>{createOrganization.isPending ? <LoaderCircle className="spin" size={15} /> : <Check size={15} />}Create organization</button></div>
          </form>}
    </section>
  </main>
}

function membershipLabel(value: SaasOrganizationMembership) {
  const labels = [
    value.isTenantAdministrator ? 'Tenant administrator' : undefined,
    value.contentRole === 'Member' ? 'Document member' : value.contentRole === 'Viewer' ? 'Document viewer' : undefined,
  ].filter(Boolean)
  return labels.join(' + ') || 'Organization member'
}

function initials(value: string) {
  return value.split(/\s+/).filter(Boolean).slice(0, 2).map(part => part[0].toUpperCase()).join('')
}

function closureLabel(value?: string) {
  return value
    ? `Scheduled for deletion on ${new Date(value).toLocaleDateString()}`
    : 'Scheduled for deletion'
}

function profileName(profile?: Record<string, unknown>) {
  const value = profile?.name ?? profile?.preferred_username ?? profile?.email
  return typeof value === 'string' ? value : undefined
}
