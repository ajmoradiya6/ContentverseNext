import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Activity, Bell, Building2, CircleAlert, Clock3, FileText, LoaderCircle, MailCheck, Pencil, RefreshCw,
  RotateCcw, ShieldCheck, Trash2, UsersRound, X,
} from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type { NotificationDeliveryHealth, SaasOrganizationDetails } from '../types'
import { useWorkspace } from '../workspace/workspace-context'

export function OrganizationSettingsPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const tenantId = workspace.selection?.tenantId
  const [name, setName] = useState('')
  const [closeOpen, setCloseOpen] = useState(false)
  const organization = useQuery({
    queryKey: ['saas-organization', tenantId],
    queryFn: ({ signal }) => workspace.api.get<SaasOrganizationDetails>(
      `/api/saas/organizations/${encodeURIComponent(tenantId!)}`,
      signal,
    ),
    enabled: Boolean(tenantId),
  })
  const notificationHealth = useQuery({
    queryKey: ['notification-delivery-health', tenantId],
    queryFn: ({ signal }) => workspace.api.get<NotificationDeliveryHealth>('/api/admin/notifications/health', signal),
    enabled: Boolean(tenantId && organization.data?.isTenantAdministrator),
    refetchInterval: 60_000,
  })
  useEffect(() => {
    if (organization.data) setName(organization.data.tenantName)
  }, [organization.data])

  const rename = useMutation({
    mutationFn: (organizationName: string) => workspace.api.putJson<SaasOrganizationDetails>(
      `/api/saas/organizations/${encodeURIComponent(tenantId!)}`,
      { organizationName },
    ),
    onSuccess: async updated => {
      workspace.setSelection({ ...workspace.selection!, tenantName: updated.tenantName })
      setName(updated.tenantName)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['saas-organization', tenantId] }),
        queryClient.invalidateQueries({ queryKey: ['saas-organizations'] }),
      ])
      await workspace.refresh()
    },
  })
  const close = useMutation({
    mutationFn: (organizationName: string) => workspace.api.postJson<SaasOrganizationDetails>(
      `/api/saas/organizations/${encodeURIComponent(tenantId!)}/close`,
      { organizationName },
    ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['saas-organizations'] })
      workspace.clearSelection()
      navigate('/organizations', { replace: true })
    },
  })
  const restore = useMutation({
    mutationFn: () => workspace.api.postJson<SaasOrganizationDetails>(
      `/api/saas/organizations/${encodeURIComponent(tenantId!)}/restore`,
      {},
    ),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['saas-organization', tenantId] }),
        queryClient.invalidateQueries({ queryKey: ['saas-organizations'] }),
      ])
      await workspace.refresh()
    },
  })

  const submitRename = (event: FormEvent) => {
    event.preventDefault()
    const value = name.trim()
    if (value.length >= 2 && value !== organization.data?.tenantName) rename.mutate(value)
  }
  const data = organization.data

  return <AppShell pageTitle="Organization" showDocumentTools={false}>
    <section className="access-page organization-settings-page">
      <div className="page-heading access-page__heading">
        <div><h1>Organization</h1><p>Manage this organization, its ownership, and lifecycle</p></div>
        <button className="button" onClick={() => void organization.refetch()} disabled={organization.isFetching}>
          <RefreshCw size={16} className={organization.isFetching ? 'spin' : ''} />Refresh
        </button>
      </div>

      {organization.isLoading && <div className="admin-panel admin-loading"><LoaderCircle className="spin" size={18} />Loading organization...</div>}
      {organization.error && <div className="admin-panel inline-error">{organization.error.message}</div>}
      {data && <>
        {data.organizationStatus === 'PendingDeletion' && <div className="organization-closure-notice">
          <Trash2 size={18} />
          <div>
            <strong>This organization is scheduled for deletion</strong>
            <p>Access is paused. Restore it before {formatDate(data.scheduledDeletionAt)} to keep its rooms, documents, and audit history.</p>
          </div>
          {data.isTenantOwner && <button className="button button--primary" disabled={restore.isPending} onClick={() => restore.mutate()}>
            <RotateCcw size={15} />Restore organization
          </button>}
        </div>}

        <section className="organization-summary-strip" aria-label="Organization overview">
          <OrganizationMetric icon={ShieldCheck} label="Subscription" value={subscriptionLabel(data.subscriptionStatus)} />
          <OrganizationMetric icon={UsersRound} label="Active members" value={data.activeMembers.toLocaleString()} />
          <OrganizationMetric icon={Building2} label="Active rooms" value={data.activeRooms.toLocaleString()} />
          <OrganizationMetric icon={FileText} label="Documents" value={data.documentCount.toLocaleString()} />
        </section>

        <div className="organization-settings-grid">
          <section className="admin-panel organization-general-panel">
            <div className="admin-panel__header">
              <div><h2>General</h2><p>The organization name appears in workspace selection, invitations, and billing descriptions.</p></div>
            </div>
            <form className="organization-name-form" onSubmit={submitRename}>
              <label className="field">
                <span>Organization name</span>
                <input value={name} maxLength={200} disabled={data.organizationStatus !== 'Active'} onChange={event => setName(event.target.value)} />
              </label>
              <button className="button" disabled={
                rename.isPending
                || data.organizationStatus !== 'Active'
                || name.trim().length < 2
                || name.trim() === data.tenantName
              }>{rename.isPending ? <LoaderCircle className="spin" size={15} /> : <Pencil size={15} />}Save name</button>
            </form>
            {rename.error && <p className="form-error organization-form-error">{rename.error.message}</p>}
            <dl className="organization-metadata">
              <div><dt>Organization ID</dt><dd>{data.tenantId}</dd></div>
              <div><dt>Created</dt><dd>{formatDate(data.createdAt)}</dd></div>
              <div><dt>Your access</dt><dd>{data.isTenantOwner ? 'Organization owner' : data.isTenantAdministrator ? 'Tenant administrator' : 'Member'}</dd></div>
              <div><dt>Purchased seats</dt><dd>{data.purchasedSeats.toLocaleString()}</dd></div>
            </dl>
          </section>

          <section className="admin-panel organization-owner-panel">
            <div className="admin-panel__header">
              <div><h2>Ownership and billing</h2><p>The owner controls billing and organization closure. Tenant administrators manage day-to-day configuration.</p></div>
            </div>
            <div className="organization-owner-copy">
              <ShieldCheck size={20} />
              <div><strong>{data.isTenantOwner ? 'You are the organization owner' : 'Owner-only settings are protected'}</strong><p>Ownership does not consume a document seat. Content access is assigned separately under Members & Access.</p></div>
            </div>
          </section>
        </div>

        {data.isTenantAdministrator && <NotificationHealthPanel
          health={notificationHealth.data}
          loading={notificationHealth.isLoading}
          error={notificationHealth.error?.message}
          refreshing={notificationHealth.isFetching}
          onRefresh={() => void notificationHealth.refetch()}
        />}

        {data.isTenantOwner && <section className="admin-panel organization-danger-panel">
          <div>
            <h2>Close organization</h2>
            <p>Closing pauses access immediately and schedules permanent deletion after 30 days. You can restore it during that recovery period.</p>
            {!canClose(data.subscriptionStatus) && <small>Cancel the paid subscription and wait until it ends before closing this organization.</small>}
          </div>
          <button className="button button--danger" disabled={data.organizationStatus !== 'Active' || !canClose(data.subscriptionStatus)} onClick={() => setCloseOpen(true)}>
            <Trash2 size={15} />Close organization
          </button>
        </section>}
      </>}
    </section>

    {data && <CloseOrganizationDialog
      open={closeOpen}
      organizationName={data.tenantName}
      saving={close.isPending}
      error={close.error?.message}
      onOpenChange={open => { setCloseOpen(open); if (!open) close.reset() }}
      onConfirm={value => close.mutate(value)}
    />}
  </AppShell>
}

function NotificationHealthPanel({ health, loading, error, refreshing, onRefresh }: {
  health?: NotificationDeliveryHealth
  loading: boolean
  error?: string
  refreshing: boolean
  onRefresh: () => void
}) {
  const pending = health ? health.queuedEmails + health.processingEmails + health.retryScheduledEmails : 0
  const oldestPendingMinutes = health?.oldestPendingEmailAt
    ? Math.max(0, Math.floor((Date.now() - new Date(health.oldestPendingEmailAt).getTime()) / 60_000))
    : 0
  const state = !health || health.deadLetteredEmails > 0
    ? 'Needs attention'
    : oldestPendingMinutes >= 15
      ? 'Delayed'
      : 'Healthy'

  return <section className="admin-panel notification-health-panel">
    <div className="admin-panel__header">
      <div><h2>Notification delivery</h2><p>Aggregate delivery health for this organization. Message content and recipients are never shown here.</p></div>
      <div className={`notification-health-state is-${state.toLowerCase().replace(' ', '-')}`}>
        {state === 'Healthy' ? <Activity size={14} /> : <CircleAlert size={14} />}{state}
      </div>
      <button className="button" onClick={onRefresh} disabled={refreshing}><RefreshCw size={14} className={refreshing ? 'spin' : ''} />Refresh</button>
    </div>
    {loading && <div className="admin-loading"><LoaderCircle className="spin" size={18} />Loading notification health...</div>}
    {error && <div className="inline-error">{error}</div>}
    {health && <>
      <div className="notification-health-metrics">
        <NotificationHealthMetric icon={Bell} label="Created in 24 hours" value={health.generatedLast24Hours} detail={`${health.unreadInApp} unread`} />
        <NotificationHealthMetric icon={Clock3} label="Needs action" value={health.actionRequiredInApp} detail="Open in notification center" />
        <NotificationHealthMetric icon={MailCheck} label="Email delivered in 24 hours" value={health.deliveredLast24Hours} detail={`${pending} currently pending`} />
        <NotificationHealthMetric icon={CircleAlert} label="Email delivery failures" value={health.deadLetteredEmails} detail={health.lastFailureCode || 'No failures'} warning={health.deadLetteredEmails > 0} />
      </div>
      <dl className="notification-health-details">
        <div><dt>Oldest pending email</dt><dd>{health.oldestPendingEmailAt ? `${oldestPendingMinutes} min ago` : 'None'}</dd></div>
        <div><dt>Last email delivered</dt><dd>{formatDateTime(health.lastDeliveredEmailAt)}</dd></div>
        <div><dt>Last email failure</dt><dd>{formatDateTime(health.lastFailedEmailAt)}</dd></div>
      </dl>
    </>}
  </section>
}

function NotificationHealthMetric({ icon: Icon, label, value, detail, warning = false }: {
  icon: typeof Bell
  label: string
  value: number
  detail: string
  warning?: boolean
}) {
  return <div className={warning ? 'is-warning' : ''}><span><Icon size={17} /></span><p><small>{label}</small><strong>{value.toLocaleString()}</strong><em>{detail}</em></p></div>
}

function OrganizationMetric({ icon: Icon, label, value }: {
  icon: typeof Building2
  label: string
  value: string
}) {
  return <div><span><Icon size={17} /></span><p><small>{label}</small><strong>{value}</strong></p></div>
}

function CloseOrganizationDialog({ open, organizationName, saving, error, onOpenChange, onConfirm }: {
  open: boolean
  organizationName: string
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onConfirm: (value: string) => void
}) {
  const [confirmation, setConfirmation] = useState('')
  useEffect(() => {
    if (!open) setConfirmation('')
  }, [open])
  const matches = confirmation === organizationName

  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal>
    <Dialog.Overlay className="dialog-overlay" />
    <Dialog.Content className="dialog confirm-dialog">
      <div className="dialog__title-row">
        <div><Dialog.Title>Close organization</Dialog.Title><Dialog.Description className="dialog__description">This pauses access immediately. Permanent deletion is scheduled after a 30-day recovery period.</Dialog.Description></div>
        <Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close>
      </div>
      <div className="organization-close-warning"><Trash2 size={17} /><span><strong>Rooms and documents will become unavailable</strong><small>Billing must already be cancelled. Audit records remain intact during recovery.</small></span></div>
      <label className="field"><span>Enter <strong>{organizationName}</strong> to confirm</span><input autoFocus value={confirmation} onChange={event => setConfirmation(event.target.value)} /></label>
      {error && <p className="form-error">{error}</p>}
      <div className="dialog__actions">
        <Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close>
        <button className="button button--danger" disabled={!matches || saving} onClick={() => onConfirm(confirmation)}>
          {saving ? <LoaderCircle className="spin" size={15} /> : <Trash2 size={15} />}Close organization
        </button>
      </div>
    </Dialog.Content>
  </Dialog.Portal></Dialog.Root>
}

function subscriptionLabel(status: SaasOrganizationDetails['subscriptionStatus']) {
  return status === 'Setup' ? 'Plan required' : status
}

function canClose(status: SaasOrganizationDetails['subscriptionStatus']) {
  return status === 'Setup' || status === 'Cancelled'
}

function formatDate(value?: string) {
  return value ? new Date(value).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) : 'Not scheduled'
}

function formatDateTime(value?: string) {
  return value ? new Date(value).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) : 'None'
}
