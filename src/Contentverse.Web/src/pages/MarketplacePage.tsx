import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  ArrowRight, Boxes, Check, FileText, Mail, PackageCheck, Plug, RefreshCw,
  Save, Settings2, ShieldCheck, ShoppingBag, Sparkles, Workflow, X,
} from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type {
  IntegrationConnection, MarketplaceInstallationDetail, MarketplacePackDefinition,
  MarketplacePackDetail, MarketplacePackInstallation, MarketplacePackSummary, MarketplacePackUpdatePreview,
  MarketplaceConnectionCompatibility, MarketplaceOutputBindingRequirement, MarketplaceResourceCandidate,
  MarketplacePackSetupPreview, MarketplaceSetupPlan, MarketplaceSetupStep, MarketplaceSetupStepKind,
  MarketplaceWorkflowTemplate, WorkflowDefinition,
  RepositoryGroupRecord, SaasMemberRecord,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { InsuranceClaimDecisionPoliciesPanel } from './InsuranceClaimDecisionPoliciesPanel'
import { InsuranceConnectorCertificationPanel } from './InsuranceConnectorCertificationPanel'

type MarketplaceTab = 'browse' | 'installed' | 'updates'
type InsuranceTool = 'setup' | 'adapters' | 'policies'

interface CreateWorkflowDraft {
  template: MarketplaceWorkflowTemplate
  name: string
  workflowCode: string
  description: string
}

export function MarketplacePage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [tab, setTab] = useState<MarketplaceTab>('browse')
  const [packCode, setPackCode] = useState<string>()
  const [installationId, setInstallationId] = useState<string>()
  const [workflowDraft, setWorkflowDraft] = useState<CreateWorkflowDraft>()
  const [installReviewPack, setInstallReviewPack] = useState<MarketplacePackDefinition>()

  const packs = useQuery({
    queryKey: ['marketplace-packs'],
    queryFn: ({ signal }) => workspace.api.get<MarketplacePackSummary[]>('/admin/marketplace/packs', signal),
  })
  const installations = useQuery({
    queryKey: ['marketplace-installations'],
    queryFn: ({ signal }) => workspace.api.get<MarketplacePackInstallation[]>('/admin/marketplace/installations', signal),
  })
  const packDetail = useQuery({
    queryKey: ['marketplace-pack', packCode],
    queryFn: ({ signal }) => workspace.api.get<MarketplacePackDetail>(`/admin/marketplace/packs/${encodeURIComponent(packCode!)}`, signal),
    enabled: Boolean(packCode),
  })
  const installationDetail = useQuery({
    queryKey: ['marketplace-installation', installationId],
    queryFn: ({ signal }) => workspace.api.get<MarketplaceInstallationDetail>(`/admin/marketplace/installations/${installationId}`, signal),
    enabled: Boolean(installationId),
  })
  const installPreview = useQuery({
    queryKey: ['marketplace-install-preview', installReviewPack?.packCode, installReviewPack?.version],
    queryFn: ({ signal }) => workspace.api.get<MarketplacePackSetupPreview>(
      `/admin/marketplace/packs/${encodeURIComponent(installReviewPack!.packCode)}/setup-preview?version=${encodeURIComponent(installReviewPack!.version)}`,
      signal),
    enabled: Boolean(installReviewPack),
  })
  const connections = useQuery({
    queryKey: ['integration-connections'],
    queryFn: ({ signal }) => workspace.api.get<IntegrationConnection[]>('/admin/integrations/connections', signal),
  })
  const generationTemplates = useQuery({
    queryKey: ['marketplace-generation-templates'],
    queryFn: ({ signal }) => workspace.api.get<MarketplaceResourceCandidate[]>(
      '/admin/marketplace/resources/generation-templates', signal),
  })
  const workflowParticipants = useQuery({
    queryKey: ['workflow-participants'],
    queryFn: ({ signal }) => workspace.api.get<SaasMemberRecord[]>('/admin/workflows/participants', signal),
  })
  const assignmentGroups = useQuery({
    queryKey: ['repository-permission-groups'],
    queryFn: ({ signal }) => workspace.api.get<RepositoryGroupRecord[]>('/api/admin/repository-permissions/groups', signal),
  })

  useEffect(() => {
    if (tab === 'browse' && !packCode && packs.data?.length) setPackCode(packs.data[0].packCode)
  }, [packCode, packs.data, tab])

  useEffect(() => {
    if (tab === 'installed' && !installationId) {
      const current = installations.data?.find(value => value.status !== 'Archived')
      if (current) setInstallationId(current.installationId)
    }
  }, [installationId, installations.data, tab])

  const install = useMutation({
    mutationFn: (pack: MarketplacePackDefinition) => workspace.api.postJson<MarketplacePackInstallation>(
      `/admin/marketplace/packs/${encodeURIComponent(pack.packCode)}/install`,
      { version: pack.version, manifestSha256: pack.manifestSha256 },
    ),
    onSuccess: async value => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['marketplace-packs'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-installations'] }),
      ])
      setInstallationId(value.installationId)
      setTab('installed')
      setInstallReviewPack(undefined)
    },
  })
  const createWorkflow = useMutation({
    mutationFn: (value: CreateWorkflowDraft) => workspace.api.postJson<{ workflow: WorkflowDefinition }>(
      `/admin/marketplace/installations/${installationId}/workflows`,
      {
        templateKey: value.template.templateKey,
        workflowCode: value.workflowCode,
        name: value.name,
        description: value.description || null,
      },
    ),
    onSuccess: async result => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['marketplace-installation', installationId] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-setup-plan', installationId] }),
      ])
      setWorkflowDraft(undefined)
      void result
    },
  })

  const activeInstallations = installations.data?.filter(value => value.status !== 'Archived') || []
  const updates = packs.data?.filter(value => value.installed && value.installedVersion !== value.version) || []
  const loading = packs.isLoading || installations.isLoading
  const error = packs.error || installations.error

  return <AppShell pageTitle="Marketplace" showDocumentTools={false}>
    <section className="access-page marketplace-page">
      <div className="page-heading access-page__heading">
        <div><h1>Marketplace</h1><p>Install ready-to-configure solution packs without adding industry clutter to your workspace.</p></div>
        <button className="button" onClick={() => void Promise.all([packs.refetch(), installations.refetch()])}><RefreshCw size={14} />Refresh</button>
      </div>

      <div className="admin-tabs marketplace-tabs" role="tablist" aria-label="Marketplace sections">
        <button className={tab === 'browse' ? 'is-active' : ''} onClick={() => setTab('browse')}><ShoppingBag size={15} />Browse<i>{packs.data?.length || 0}</i></button>
        <button className={tab === 'installed' ? 'is-active' : ''} onClick={() => setTab('installed')}><PackageCheck size={15} />Installed<i>{activeInstallations.length}</i></button>
        <button className={tab === 'updates' ? 'is-active' : ''} onClick={() => setTab('updates')}><Sparkles size={15} />Updates<i>{updates.length}</i></button>
      </div>

      {loading && <section className="admin-panel admin-empty"><strong>Loading Marketplace</strong><span>Reading available and installed solution packs.</span></section>}
      {error && <section className="admin-panel admin-empty"><strong>Marketplace is unavailable</strong><span>{error.message}</span></section>}

      {!loading && !error && tab === 'browse' && <BrowsePacks
        packs={packs.data || []}
        selectedCode={packCode}
        detail={packDetail.data}
        loadingDetail={packDetail.isLoading}
        installing={install.isPending}
        error={install.error?.message}
        onSelect={setPackCode}
        onInstall={setInstallReviewPack}
        onOpenInstalled={value => {
          const found = activeInstallations.find(item => item.packCode === value)
          if (found) { setInstallationId(found.installationId); setTab('installed') }
        }}
      />}

      {!loading && !error && tab === 'installed' && <InstalledPacks
        installations={activeInstallations}
        selectedId={installationId}
        detail={installationDetail.data}
        detailLoading={installationDetail.isLoading}
        connections={connections.data || []}
        resources={generationTemplates.data || []}
        participants={(workflowParticipants.data || []).filter(value => value.status === 'Active')}
        groups={(assignmentGroups.data || []).filter(value => value.isActive)}
        onSelect={setInstallationId}
        onBrowse={() => setTab('browse')}
        onCreateWorkflow={template => setWorkflowDraft({
          template,
          name: template.name,
          workflowCode: template.suggestedWorkflowCode,
          description: template.description,
        })}
      />}

      {!loading && !error && tab === 'updates' && <UpdatesPanel packs={updates} onOpenInstalled={code => {
        const found = activeInstallations.find(item => item.packCode === code)
        if (found) { setInstallationId(found.installationId); setTab('installed') }
      }} />}
    </section>

    <CreateWorkflowDialog
      draft={workflowDraft}
      saving={createWorkflow.isPending}
      error={createWorkflow.error?.message}
      onChange={setWorkflowDraft}
      onClose={() => { setWorkflowDraft(undefined); createWorkflow.reset() }}
      onCreate={() => workflowDraft && createWorkflow.mutate(workflowDraft)}
    />
    <MarketplaceInstallReviewDialog
      pack={installReviewPack}
      preview={installPreview.data}
      loading={installPreview.isLoading}
      installing={install.isPending}
      error={installPreview.error?.message || install.error?.message}
      onClose={() => { if (!install.isPending) setInstallReviewPack(undefined) }}
      onInstall={() => installReviewPack && install.mutate(installReviewPack)}
    />
  </AppShell>
}

function MarketplaceInstallReviewDialog({ pack, preview, loading, installing, error, onClose, onInstall }: {
  pack?: MarketplacePackDefinition
  preview?: MarketplacePackSetupPreview
  loading: boolean
  installing: boolean
  error?: string
  onClose: () => void
  onInstall: () => void
}) {
  return <Dialog.Root open={Boolean(pack)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal>
    <Dialog.Overlay className="dialog-overlay" />
    <Dialog.Content className="dialog marketplace-install-review">
      <div className="dialog__title-row"><div><Dialog.Title>Install {pack?.name}</Dialog.Title><Dialog.Description className="dialog__description">Review the exact setup journey before anything is created. Contentverse will guide you through these steps in this order.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close" disabled={installing}><X size={17} /></button></Dialog.Close></div>
      {loading && <div className="admin-empty admin-empty--small"><strong>Preparing installation steps…</strong></div>}
      {preview && <div className="marketplace-install-steps">{preview.steps.map(step => <article key={step.stepKey}>
        <i>{step.position}</i><div><span><strong>{step.title}</strong>{step.performedAutomatically && <em>Contentverse does this</em>}</span><p>{step.why}</p><small><b>Your part:</b> {step.customerAction}</small>{step.includes.length > 0 && <details><summary>What is included</summary><ul>{step.includes.map(value => <li key={value}>{value}</li>)}</ul></details>}</div>
      </article>)}</div>}
      {error && <p className="form-error">{error}</p>}
      <div className="marketplace-install-safety"><ShieldCheck size={17} /><span><strong>Your existing work is protected</strong><small>Installed assets become tenant-owned editable copies. Future pack updates will not overwrite your changes.</small></span></div>
      <div className="dialog__actions"><Dialog.Close asChild><button className="button" disabled={installing}>Not now</button></Dialog.Close><button className="button button--primary" disabled={installing || !preview} onClick={onInstall}><PackageCheck size={14} />{installing ? 'Creating tenant-owned assets…' : 'Begin guided installation'}</button></div>
    </Dialog.Content>
  </Dialog.Portal></Dialog.Root>
}

function BrowsePacks({ packs, selectedCode, detail, loadingDetail, installing, error, onSelect, onInstall, onOpenInstalled }: {
  packs: MarketplacePackSummary[]
  selectedCode?: string
  detail?: MarketplacePackDetail
  loadingDetail: boolean
  installing: boolean
  error?: string
  onSelect: (code: string) => void
  onInstall: (pack: MarketplacePackDefinition) => void
  onOpenInstalled: (code: string) => void
}) {
  if (!packs.length) return <section className="admin-panel admin-empty"><ShoppingBag size={24} /><strong>No solution packs are published</strong><span>Published first-party and approved partner packs will appear here.</span></section>
  return <div className="marketplace-layout">
    <div className="marketplace-pack-list">
      {packs.map(pack => <button key={pack.packCode} className={`marketplace-pack-card${selectedCode === pack.packCode ? ' is-selected' : ''}`} onClick={() => onSelect(pack.packCode)}>
        <span className="marketplace-pack-card__icon"><PackIcon category={pack.category} /></span>
        <span><strong>{pack.name}</strong><small>{pack.description}</small><em>{categoryLabel(pack.category)} · {pack.publisher}</em></span>
        <i className={`status status--${pack.installed ? 'success' : 'info'}`}>{pack.installed ? 'Installed' : `v${pack.version}`}</i>
      </button>)}
    </div>
    <section className="admin-panel marketplace-pack-detail">
      {loadingDetail && <div className="admin-empty admin-empty--small"><strong>Loading pack</strong></div>}
      {!loadingDetail && detail && <>
        <div className="marketplace-detail-heading"><span><PackIcon category={detail.pack.category} /></span><div><small>{categoryLabel(detail.pack.category)}</small><h2>{detail.pack.name}</h2><p>{detail.pack.description}</p></div></div>
        <PackContents pack={detail.pack} />
        {error && <p className="form-error">{error}</p>}
        <div className="marketplace-detail-actions">
          {detail.installation
            ? <button className="button button--primary" onClick={() => onOpenInstalled(detail.pack.packCode)}>Open installed pack<ArrowRight size={14} /></button>
            : <button className="button button--primary" disabled={installing} onClick={() => onInstall(detail.pack)}><PackageCheck size={14} />{installing ? 'Installing...' : 'Install pack'}</button>}
          <small>Version {detail.pack.version} · Requires Contentverse {detail.pack.minimumPlatformVersion}+</small>
        </div>
      </>}
    </section>
  </div>
}

function InstalledPacks({ installations, selectedId, detail, detailLoading, connections, resources, participants, groups, onSelect, onBrowse, onCreateWorkflow }: {
  installations: MarketplacePackInstallation[]
  selectedId?: string
  detail?: MarketplaceInstallationDetail
  detailLoading: boolean
  connections: IntegrationConnection[]
  resources: MarketplaceResourceCandidate[]
  participants: SaasMemberRecord[]
  groups: RepositoryGroupRecord[]
  onSelect: (id: string) => void
  onBrowse: () => void
  onCreateWorkflow: (template: MarketplaceWorkflowTemplate) => void
}) {
  if (!installations.length) return <section className="admin-panel admin-empty"><PackageCheck size={24} /><strong>No solution packs installed</strong><span>Choose only the workflows your organization needs.</span><button className="button button--primary" onClick={onBrowse}>Browse Marketplace</button></section>
  return <div className="marketplace-layout marketplace-installed-layout">
    <div className="marketplace-installation-list">{installations.map(value => <button key={value.installationId} className={`marketplace-installation-row${selectedId === value.installationId ? ' is-selected' : ''}`} onClick={() => onSelect(value.installationId)}><span><strong>{packName(value.packCode)}</strong><small>Version {value.installedVersion}</small></span><Status value={value.status} /></button>)}</div>
    <section className="marketplace-installed-detail">
      {detailLoading && <div className="admin-panel admin-empty admin-empty--small"><strong>Loading installed pack</strong></div>}
      {!detailLoading && detail && <InstalledPackDetail detail={detail} connections={connections} resources={resources} participants={participants} groups={groups} onCreateWorkflow={onCreateWorkflow} />}
    </section>
  </div>
}

function InstalledPackDetail({ detail, connections, resources, participants, groups, onCreateWorkflow }: {
  detail: MarketplaceInstallationDetail
  connections: IntegrationConnection[]
  resources: MarketplaceResourceCandidate[]
  participants: SaasMemberRecord[]
  groups: RepositoryGroupRecord[]
  onCreateWorkflow: (template: MarketplaceWorkflowTemplate) => void
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [connectionBindings, setConnectionBindings] = useState<Record<string, string>>(detail.installation.connectionBindings)
  const [roleBindings, setRoleBindings] = useState<Record<string, string>>(detail.installation.roleBindings)
  const [resourceBindings, setResourceBindings] = useState<Record<string, string>>(detail.installation.resourceBindings)
  const [insuranceTool, setInsuranceTool] = useState<InsuranceTool>('setup')
  const [sandboxConnectorSubject, setSandboxConnectorSubject] = useState('')
  const [selectedSetupStep, setSelectedSetupStep] = useState<string | undefined>('review')

  const setupPlan = useQuery({
    queryKey: ['marketplace-setup-plan', detail.installation.installationId, detail.installation.rowVersion],
    queryFn: ({ signal }) => workspace.api.get<MarketplaceSetupPlan>(
      `/admin/marketplace/installations/${detail.installation.installationId}/setup-plan`, signal),
  })

  const compatibleConnections = useQuery({
    queryKey: ['marketplace-compatible-connections', detail.pack.packCode, detail.pack.version],
    queryFn: ({ signal }) => workspace.api.get<MarketplaceConnectionCompatibility[]>(
      `/admin/marketplace/packs/${encodeURIComponent(detail.pack.packCode)}/compatible-connections?version=${encodeURIComponent(detail.pack.version)}`,
      signal),
  })
  const provisionReferenceSandbox = useMutation({
    mutationFn: () => workspace.api.postJson<unknown>(
      '/admin/integrations/insurance-connectors/reference-sandbox/provision',
      { connectorSubject: sandboxConnectorSubject.trim() }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['integration-connections'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-compatible-connections'] }),
      ])
    },
  })

  const updatePreview = useQuery({
    queryKey: ['marketplace-update-preview', detail.installation.installationId, detail.installation.installedVersion],
    queryFn: ({ signal }) => workspace.api.get<MarketplacePackUpdatePreview>(
      `/admin/marketplace/installations/${detail.installation.installationId}/update-preview`, signal),
    enabled: detail.updateAvailable,
  })

  useEffect(() => {
    setConnectionBindings(detail.installation.connectionBindings)
    setRoleBindings(detail.installation.roleBindings)
    setResourceBindings(detail.installation.resourceBindings)
  }, [detail.installation])

  useEffect(() => setSelectedSetupStep('review'), [detail.installation.installationId])

  useEffect(() => {
    if (!setupPlan.data?.steps.length) return
    if (selectedSetupStep && setupPlan.data.steps.some(step => step.stepKey === selectedSetupStep)) return
    setSelectedSetupStep(setupPlan.data.steps.find(step => step.status === 'Current')?.stepKey
      || setupPlan.data.steps[0].stepKey)
  }, [selectedSetupStep, setupPlan.data])

  const configure = useMutation({
    mutationFn: () => workspace.api.putJson<{ installation: MarketplacePackInstallation; isReady: boolean; issues: string[] }>(
      `/admin/marketplace/installations/${detail.installation.installationId}/configuration`,
      { rowVersion: detail.installation.rowVersion, connectionBindings, roleBindings, resourceBindings },
    ),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['marketplace-installation', detail.installation.installationId] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-installations'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-packs'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-setup-plan', detail.installation.installationId] }),
      ])
      setSelectedSetupStep(undefined)
    },
  })
  const applyUpdate = useMutation({
    mutationFn: (preview: MarketplacePackUpdatePreview) => workspace.api.postJson<{
      installation: MarketplacePackInstallation
      preview: MarketplacePackUpdatePreview
      configurationIssues: string[]
      preservedAssets: number
    }>(`/admin/marketplace/installations/${detail.installation.installationId}/update`, {
      rowVersion: detail.installation.rowVersion,
      targetVersion: preview.targetVersion,
      manifestSha256: preview.targetManifestSha256,
    }),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['marketplace-installation', detail.installation.installationId] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-installations'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-packs'] }),
        queryClient.invalidateQueries({ queryKey: ['marketplace-update-preview', detail.installation.installationId] }),
      ])
    },
  })

  const isInsurance = detail.pack.packCode === 'insurance-claims'
  const activeSetupStep = setupPlan.data?.steps.find(step => step.stepKey === selectedSetupStep)
    || setupPlan.data?.steps.find(step => step.status === 'Current')
  const showStep = (...kinds: MarketplaceSetupStepKind[]) => !activeSetupStep || kinds.includes(activeSetupStep.kind)
  return <>
    <section className="admin-panel marketplace-installed-summary">
      <div className="marketplace-installed-heading"><div><small>{categoryLabel(detail.pack.category)}</small><h2>{detail.pack.name}</h2><p>{detail.pack.description}</p></div><Status value={detail.installation.status} /></div>
      {isInsurance && <div className="admin-tabs marketplace-pack-tools" role="tablist" aria-label="Insurance Claims pack tools">
        <button className={insuranceTool === 'setup' ? 'is-active' : ''} onClick={() => setInsuranceTool('setup')}><Settings2 size={14} />Setup &amp; workflows</button>
        <button className={insuranceTool === 'adapters' ? 'is-active' : ''} onClick={() => setInsuranceTool('adapters')}><Plug size={14} />Claims adapters</button>
        <button className={insuranceTool === 'policies' ? 'is-active' : ''} onClick={() => setInsuranceTool('policies')}><ShieldCheck size={14} />Decision policies</button>
      </div>}
    </section>

    {(!isInsurance || insuranceTool === 'setup') && <MarketplaceSetupGuide
      plan={setupPlan.data}
      loading={setupPlan.isLoading}
      error={setupPlan.error?.message}
      selected={activeSetupStep}
      onSelect={step => setSelectedSetupStep(step.stepKey)}
      onFinish={() => {
        const workflow = detail.workflows[0]
        if (workflow) navigate(`/administration/configuration/workflows?workflow=${workflow.workflowId}`)
      }}
    />}

    {detail.updateAvailable && <section className="admin-panel marketplace-update-review">
      <div className="marketplace-section-heading"><div><h3>Pack update available</h3><p>Review template changes before moving this installation forward. Existing tenant assets will not be overwritten.</p></div><i className="status status--info">{detail.installation.installedVersion} → {detail.latestPack.version}</i></div>
      {updatePreview.isLoading && <div className="admin-empty admin-empty--small"><strong>Preparing update review</strong></div>}
      {updatePreview.error && <p className="form-error">{updatePreview.error.message}</p>}
      {updatePreview.data && <>
        <div className="marketplace-update-diff">
          <UpdateDiff label="New workflows" values={updatePreview.data.addedWorkflowTemplates} />
          <UpdateDiff label="Improved workflows" values={updatePreview.data.changedWorkflowTemplates} />
          <UpdateDiff label="Retired templates" values={updatePreview.data.removedWorkflowTemplates} />
          <UpdateDiff label="New document types" values={updatePreview.data.addedDocumentTypeTemplates} />
          <UpdateDiff label="Improved document types" values={updatePreview.data.changedDocumentTypeTemplates} />
          <UpdateDiff label="Retired document types" values={updatePreview.data.removedDocumentTypeTemplates} />
          <UpdateDiff label="New notification templates" values={updatePreview.data.addedNotificationTemplates} />
          <UpdateDiff label="Improved notifications" values={updatePreview.data.changedNotificationTemplates} />
          <UpdateDiff label="Retired notifications" values={updatePreview.data.removedNotificationTemplates} />
        </div>
        <div className="marketplace-update-preservation"><ShieldCheck size={17} /><span><strong>Your work is preserved</strong><small>{updatePreview.data.preservedWorkflowCount} created workflows, {updatePreview.data.preservedDocumentTypeCount} document types, and {updatePreview.data.preservedNotificationTemplateCount} notification templates remain unchanged. Only future creations use version {updatePreview.data.targetVersion}.</small></span></div>
        {updatePreview.data.requiresConfiguration && <p className="form-warning">This version introduces required mappings. The pack will return to Setup required until they are configured.</p>}
        {applyUpdate.error && <p className="form-error">{applyUpdate.error.message}</p>}
        <div className="marketplace-detail-actions"><button className="button button--primary" disabled={applyUpdate.isPending} onClick={() => applyUpdate.mutate(updatePreview.data!)}><Sparkles size={14} />{applyUpdate.isPending ? 'Applying update...' : `Update to ${updatePreview.data.targetVersion}`}</button><small>Manifest {updatePreview.data.targetManifestSha256.slice(0, 12)}…</small></div>
      </>}
    </section>}

    {(!isInsurance || insuranceTool === 'setup') && <>
      {showStep('PeopleAndGroups', 'ConnectionsAndAdapters', 'FormsAndTemplates') && <section className="admin-panel marketplace-configuration">
        <div className="marketplace-section-heading"><div><h3>{activeSetupStep?.title || 'Pack configuration'}</h3><p>{activeSetupStep?.whatWillHappen || 'Map pack requirements to stable tenant resources.'}</p></div><Status value={detail.installation.status} /></div>
        {isInsurance && <div className="marketplace-update-preservation"><ShieldCheck size={17} /><span><strong>Need a safe test connection?</strong><small>The Contentverse reference sandbox uses synthetic policies, claims, and payments. Enter the dedicated agent token's OAuth <code>sub</code>; production still requires your certified customer or vendor connection.</small><input aria-label="Reference sandbox connector OAuth subject" value={sandboxConnectorSubject} onChange={event => setSandboxConnectorSubject(event.target.value)} placeholder="Dedicated connector OAuth subject (sub)" /></span><button className="button button--small" disabled={provisionReferenceSandbox.isPending || !sandboxConnectorSubject.trim()} onClick={() => provisionReferenceSandbox.mutate()}>{provisionReferenceSandbox.isPending ? 'Adding sandbox...' : 'Add reference sandbox'}</button></div>}
        {provisionReferenceSandbox.error && <p className="form-error">{provisionReferenceSandbox.error.message}</p>}
        {!detail.pack.connectionSlots.length && !detail.pack.roleSlots.length && !detail.pack.resourceSlots.length && <div className="admin-empty admin-empty--small"><Check size={20} /><strong>No configuration required</strong></div>}
        <div className="marketplace-binding-grid">
          {showStep('ConnectionsAndAdapters') && detail.pack.connectionSlots.map(slot => {
            const assessments = compatibleConnections.data?.filter(value => value.slotKey === slot.slotKey) || []
            const compatibleIds = new Set(assessments.filter(value => value.compatible).map(value => value.connectionId))
            const selectedId = connectionBindings[slot.slotKey]
            const choices = connections.filter(connection => compatibleIds.has(connection.connectionId) || connection.connectionId === selectedId)
            const selectedAssessment = assessments.find(value => value.connectionId === selectedId)
            return <label className="field" key={slot.slotKey}><span>{slot.name}{slot.required && <small>Required</small>}</span><select value={selectedId || ''} onChange={event => setConnectionBindings(value => ({ ...value, [slot.slotKey]: event.target.value }))}><option value="">Choose a compatible connection</option>{choices.map(connection => { const assessment = assessments.find(value => value.connectionId === connection.connectionId); return <option key={connection.connectionId} value={connection.connectionId}>{connection.displayName} ({connection.providerCode}){assessment?.syntheticDataOnly ? ' — synthetic' : ''}{assessment && !assessment.compatible ? ' — needs attention' : ''}</option> })}</select><small>{slot.description}</small>{selectedAssessment && !selectedAssessment.compatible && <small className="form-warning">{selectedAssessment.issues.join(' ')}</small>}{compatibleConnections.data && !choices.length && <small className="form-warning">No compatible connection is configured. Add and activate one under Integrations, then return here.</small>}<details className="marketplace-output-requirements"><summary>Advanced: information this connection must support</summary><ul>{slot.requiredOperations.map(operation => <li key={operation}>{friendlyOperation(operation)}</li>)}{slot.requiredOutputMappings?.map(requirement => <li key={`${requirement.operationKey}:${requirement.targetFieldKey}`}><span><strong>{splitWords(requirement.targetFieldKey)}</strong>{requirement.description}{requirement.requiredBinding && <small>{outputBindingLabel(requirement.requiredBinding)}</small>}</span></li>)}</ul></details></label>
          })}
          {showStep('PeopleAndGroups') && detail.pack.roleSlots.map(slot => {
            const selected = roleBindings[slot.slotKey] || ''
            const legacy = selected && !selected.startsWith('user:') && !selected.startsWith('group:')
            return <label className="field" key={slot.slotKey}><span>{slot.name}{slot.required && <small>Required</small>}</span><select value={selected} onChange={event => setRoleBindings(value => ({ ...value, [slot.slotKey]: event.target.value }))}><option value="">Choose a tenant user or group</option>{legacy && <option value={selected}>Legacy role binding (preserved)</option>}<optgroup label="Groups">{groups.map(group => <option key={group.groupId} value={`group:${group.groupId}`}>{group.displayName} ({group.memberUserIds.length} people)</option>)}</optgroup><optgroup label="Users">{participants.map(participant => <option key={participant.userId} value={`user:${participant.userId}`}>{participant.displayName} — {participant.email}</option>)}</optgroup></select><small>{slot.description}. Existing role-based definitions remain compatible, but new setup stores a stable tenant identifier.</small></label>
          })}
          {showStep('PeopleAndGroups') && detail.pack.assignmentSlots.map(slot => {
            const selected = roleBindings[slot.slotKey] || ''
            const legacy = selected && !selected.startsWith('user:') && !selected.startsWith('group:')
            return <label className="field" key={slot.slotKey}><span>{slot.name}{slot.required && <small>Required</small>}</span><select value={selected} onChange={event => setRoleBindings(value => ({ ...value, [slot.slotKey]: event.target.value }))}><option value="">Choose a tenant user or group</option>{legacy && <option value={selected}>Previous role binding — choose a replacement</option>}<optgroup label="Groups">{groups.map(group => <option key={group.groupId} value={`group:${group.groupId}`}>{group.displayName} ({group.memberUserIds.length} people)</option>)}</optgroup><optgroup label="Users">{participants.map(participant => <option key={participant.userId} value={`user:${participant.userId}`}>{participant.displayName} — {participant.email}</option>)}</optgroup></select>{legacy && <small className="form-warning">Choose a real tenant user or group for new Workflow variations. Existing Workflows keep their original role assignment.</small>}<small>{slot.description} · {splitWords(slot.recommendedCompletionRule)}. The stable tenant identifier is saved, not the display name.</small></label>
          })}
          {showStep('FormsAndTemplates') && detail.pack.resourceSlots.map(slot => <label className="field" key={slot.slotKey}><span>{slot.name}{slot.required && <small>Required</small>}</span><select value={resourceBindings[slot.slotKey] || ''} onChange={event => setResourceBindings(value => ({ ...value, [slot.slotKey]: event.target.value }))}><option value="">Choose a governed template</option>{resources.filter(resource => resource.kind === slot.resourceKind).map(resource => <option key={resource.resourceId} value={resource.resourceId}>{resource.name}</option>)}</select><small>{slot.description}</small></label>)}
        </div>
        {configure.error && <p className="form-error">{configure.error.message}</p>}
        <div className="marketplace-configuration-actions"><button className="button button--primary" disabled={configure.isPending} onClick={() => configure.mutate()}><Save size={14} />{configure.isPending ? 'Saving...' : 'Save and continue'}</button><small>Stable tenant references are stored. Credentials remain in the integration vault.</small></div>
      </section>}

      {showStep('WorkflowVariations', 'WorkflowPreview') && <section className="admin-panel marketplace-templates">
        <div className="marketplace-section-heading"><div><h3>{showStep('WorkflowPreview') ? 'What will happen?' : 'Choose a Workflow starting point'}</h3><p>{showStep('WorkflowPreview') ? 'Review each route in plain language, then open the existing Designer for detailed changes.' : 'Create as many independent editable workflows as your organization needs.'}</p></div><span>{detail.workflows.length} created</span></div>
        <div className="marketplace-template-grid">{detail.pack.workflowTemplates.map(template => {
          const created = detail.workflows.filter(value => value.templateKey === template.templateKey)
          const count = created.length
          const configured = detail.installation.status === 'Ready' || detail.installation.status === 'Active'
          return <article className="marketplace-template-card" key={template.templateKey}><span><Workflow size={18} /></span><div><strong>{template.name}</strong><p>{template.description}</p>{showStep('WorkflowPreview') && count > 0 ? <WorkflowPlainPreview template={template} /> : <small>{template.graph.nodes.length} steps · {count} workflow{count === 1 ? '' : 's'} created</small>}{showStep('WorkflowPreview') && created.map((workflow, index) => <button key={workflow.workflowId} className="button button--small marketplace-open-workflow" onClick={() => navigate(`/administration/configuration/workflows?workflow=${workflow.workflowId}`)}>Open {count > 1 ? `variation ${index + 1}` : 'in Designer'}<ArrowRight size={13} /></button>)}</div>{showStep('WorkflowVariations') && <button className="button button--small" disabled={!configured} title={configured ? 'Create an editable workflow draft' : 'Complete pack configuration first'} onClick={() => onCreateWorkflow(template)}>Create workflow<ArrowRight size={13} /></button>}</article>
        })}</div>
      </section>}

      {showStep('Review') && <section className="admin-panel marketplace-pack-detail"><PackContents pack={detail.pack} /></section>}

      {showStep('DocumentTypes') && <section className="admin-panel marketplace-pack-assets">
        <div className="marketplace-section-heading"><div><h3>Included document types</h3><p>Definitions supplied by this pack remain editable tenant assets.</p></div></div>
        {detail.pack.documentTypes.map(documentType => {
          const created = detail.documentTypes.some(value => value.templateKey === documentType.templateKey)
          return <article key={documentType.templateKey}><FileText size={17} /><span><strong>{documentType.name}</strong><small>{documentType.description} · {documentType.fields.length} metadata fields</small></span><i className={`status status--${created ? 'success' : 'warning'}`}>{created ? 'Created' : 'Needs repair'}</i></article>
        })}
      </section>}

      {showStep('NotificationsAndReminders') && detail.pack.notificationTemplates.length > 0 && <section className="admin-panel marketplace-pack-assets">
        <div className="marketplace-section-heading"><div><h3>Included notification templates</h3><p>Governed defaults are installed as editable tenant-owned templates.</p></div></div>
        {detail.pack.notificationTemplates.map(template => {
          const created = detail.notificationTemplates.some(value => value.templateKey === template.templateKey)
          return <article key={template.templateKey}><Mail size={17} /><span><strong>{template.name}</strong><small>{template.subjectTemplate} · {template.bodyFormat}</small></span><i className={`status status--${created ? 'success' : 'warning'}`}>{created ? 'Created' : 'Needs repair'}</i></article>
        })}
      </section>}

      {showStep('Finish') && <section className="admin-panel marketplace-pack-assets"><div className="admin-empty admin-empty--small"><PackageCheck size={22} /><strong>{setupPlan.data?.readyToFinish ? 'Pack setup is ready' : 'Complete the remaining required steps'}</strong><span>{setupPlan.data?.readyToFinish ? 'You can now create and activate tenant-owned Workflow variations.' : activeSetupStep?.issues.join(' ')}</span></div></section>}
    </>}

    {isInsurance && insuranceTool === 'adapters' && <InsuranceConnectorCertificationPanel connections={connections} />}
    {isInsurance && insuranceTool === 'policies' && <InsuranceClaimDecisionPoliciesPanel />}
  </>
}

function MarketplaceSetupGuide({ plan, loading, error, selected, onSelect, onFinish }: {
  plan?: MarketplaceSetupPlan
  loading: boolean
  error?: string
  selected?: MarketplaceSetupStep
  onSelect: (step: MarketplaceSetupStep) => void
  onFinish: () => void
}) {
  if (loading) return <section className="admin-panel marketplace-setup-guide"><strong>Preparing your setup steps…</strong></section>
  if (error) return <section className="admin-panel marketplace-setup-guide"><p className="form-error">{error}</p></section>
  if (!plan || !selected) return null
  const index = plan.steps.findIndex(step => step.stepKey === selected.stepKey)
  const previous = index > 0 ? plan.steps[index - 1] : undefined
  const next = index + 1 < plan.steps.length ? plan.steps[index + 1] : undefined
  const nextBlocked = next?.status === 'Blocked'
  const isFinish = selected.kind === 'Finish'
  return <section className="admin-panel marketplace-setup-guide" aria-labelledby="marketplace-setup-title">
    <div className="marketplace-setup-progress">
      <span>Step {selected.position} of {plan.totalSteps}</span>
      <div aria-label={`${selected.position} of ${plan.totalSteps} setup steps complete`}><i style={{ width: `${(selected.position / plan.totalSteps) * 100}%` }} /></div>
    </div>
    <div className="marketplace-setup-step-list" aria-label="Pack setup steps">
      {plan.steps.map(step => <button key={step.stepKey} className={step.stepKey === selected.stepKey ? 'is-active' : ''} disabled={step.status === 'Blocked'} title={step.status === 'Blocked' ? 'Complete the earlier required step first' : undefined} onClick={() => onSelect(step)} aria-current={step.stepKey === selected.stepKey ? 'step' : undefined}>
        <i className={`status status--${step.status === 'Complete' ? 'success' : step.status === 'Current' ? 'info' : 'neutral'}`}>{step.status === 'Complete' ? <Check size={11} /> : step.position}</i>
        <span>{step.title}<small>{step.performedAutomatically ? 'Created automatically' : step.status === 'Blocked' ? 'Waiting for earlier step' : step.status === 'Current' ? 'Action needed' : 'Review'}</small></span>
      </button>)}
    </div>
    <div className="marketplace-setup-direction">
      <small>{selected.required ? 'Required step' : 'Optional step'}</small>
      <h3 id="marketplace-setup-title">{selected.title}</h3>
      <div><strong>Why am I doing this?</strong><p>{selected.why}</p></div>
      <div><strong>What will happen?</strong><p>{selected.whatWillHappen}</p></div>
      <div className="marketplace-customer-action"><strong>What do I need to do?</strong><p>{selected.customerAction}</p></div>
      {selected.includes.length > 0 && <details><summary>Items in this step ({selected.includes.length})</summary><ul>{selected.includes.map(value => <li key={value}>{value}</li>)}</ul></details>}
      {selected.issues.length > 0 && <div className="marketplace-setup-issues"><strong>Before you continue</strong><ul>{selected.issues.map(issue => <li key={issue}>{issue}</li>)}</ul></div>}
    </div>
    <div className="marketplace-setup-navigation">
      <button className="button" disabled={!previous} onClick={() => previous && onSelect(previous)}>Back</button>
      <button className="button button--primary"
        disabled={isFinish ? !plan.readyToFinish : !next || nextBlocked}
        onClick={() => isFinish ? onFinish() : next && !nextBlocked && onSelect(next)}>
        {isFinish ? 'Open workflow in Designer' : nextBlocked ? 'Complete this step below' : 'Next step'}
        {!nextBlocked && <ArrowRight size={14} />}
      </button>
    </div>
  </section>
}

function WorkflowPlainPreview({ template }: { template: MarketplaceWorkflowTemplate }) {
  const nodes = [...template.graph.nodes].sort((left, right) => left.positionX - right.positionX || left.positionY - right.positionY)
  return <ol className="marketplace-workflow-preview">{nodes.map(node => {
    const routes = template.graph.edges.filter(edge => edge.sourceNodeId === node.nodeId)
      .map(edge => edge.label).filter((label): label is string => Boolean(label?.trim()))
    return <li key={node.nodeId}><span>{node.name}</span>{routes.length > 1 && <small>Routes: {routes.map(splitWords).join(' or ')}</small>}</li>
  })}</ol>
}

function PackContents({ pack }: { pack: MarketplacePackDefinition }) {
  return <div className="marketplace-pack-contents">
    <div><Workflow size={18} /><span><strong>{pack.workflowTemplates.length} workflow templates</strong><small>{pack.workflowTemplates.map(value => value.name).join(', ')}</small></span></div>
    <div><FileText size={18} /><span><strong>{pack.documentTypes.length} document type templates</strong><small>{pack.documentTypes.map(value => value.name).join(', ')}</small></span></div>
    <div><Mail size={18} /><span><strong>{pack.notificationTemplates.length} notification templates</strong><small>{pack.notificationTemplates.length ? pack.notificationTemplates.map(value => value.name).join(', ') : 'No notification templates included.'}</small></span></div>
    <div><Plug size={18} /><span><strong>{pack.connectionSlots.length} connection slots</strong><small>{pack.connectionSlots.length ? 'Choose an approved tenant connection during setup.' : 'No external connection required.'}</small></span></div>
    <div><FileText size={18} /><span><strong>{pack.resourceSlots.length} governed resource slots</strong><small>{pack.resourceSlots.length ? 'Choose tenant-owned templates during setup.' : 'No additional governed resource required.'}</small></span></div>
    <div><Boxes size={18} /><span><strong>Editable tenant assets</strong><small>Create separate workflows for teams, regions, products, or claim types.</small></span></div>
  </div>
}

function UpdatesPanel({ packs, onOpenInstalled }: { packs: MarketplacePackSummary[]; onOpenInstalled: (code: string) => void }) {
  if (!packs.length) return <section className="admin-panel admin-empty"><Check size={24} /><strong>Everything is current</strong><span>Installed solution packs are on their latest available versions.</span></section>
  return <section className="admin-panel marketplace-update-list">{packs.map(pack => <article key={pack.packCode}><Sparkles size={18} /><span><strong>{pack.name}</strong><small>{pack.installedVersion} → {pack.version}</small></span><button className="button button--small" onClick={() => onOpenInstalled(pack.packCode)}>Review update</button></article>)}</section>
}

function UpdateDiff({ label, values }: { label: string; values: string[] }) {
  return <div className={values.length ? 'has-changes' : ''}><span>{values.length}</span><strong>{label}</strong><small>{values.length ? values.map(splitWords).join(', ') : 'No changes'}</small></div>
}

function CreateWorkflowDialog({ draft, saving, error, onChange, onClose, onCreate }: {
  draft?: CreateWorkflowDraft
  saving: boolean
  error?: string
  onChange: (value: CreateWorkflowDraft) => void
  onClose: () => void
  onCreate: () => void
}) {
  const submit = (event: FormEvent) => { event.preventDefault(); onCreate() }
  return <Dialog.Root open={Boolean(draft)} onOpenChange={open => { if (!open && !saving) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog marketplace-workflow-dialog"><div className="dialog__title-row"><div><Dialog.Title>Create workflow</Dialog.Title><Dialog.Description className="dialog__description">Create an independent editable draft from {draft?.template.name}. You can use this template again.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>{draft && <form onSubmit={submit}><label className="field"><span>Name</span><input autoFocus value={draft.name} onChange={event => onChange({ ...draft, name: event.target.value })} required maxLength={200} /></label><label className="field"><span>Workflow code</span><input value={draft.workflowCode} onChange={event => onChange({ ...draft, workflowCode: codeFrom(event.target.value) })} required maxLength={100} /></label><label className="field"><span>Description <small>Optional</small></span><textarea value={draft.description} onChange={event => onChange({ ...draft, description: event.target.value })} rows={3} maxLength={1000} /></label>{error && <p className="form-error">{error}</p>}<div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || !draft.name.trim() || !draft.workflowCode.trim()}><Workflow size={14} />{saving ? 'Creating...' : 'Create and edit'}</button></div></form>}</Dialog.Content></Dialog.Portal></Dialog.Root>
}

function PackIcon({ category }: { category: MarketplacePackSummary['category'] }) {
  return category === 'Insurance' ? <ShieldCheck size={20} /> : category === 'Transportation' ? <Boxes size={20} /> : <Sparkles size={20} />
}

function Status({ value }: { value: MarketplacePackInstallation['status'] }) {
  const tone = value === 'Ready' || value === 'Active' ? 'success' : value === 'SetupRequired' || value === 'UpdateAvailable' ? 'warning' : 'neutral'
  return <i className={`status status--${tone}`}>{splitWords(value)}</i>
}

function categoryLabel(value: MarketplacePackSummary['category']) { return splitWords(value) }
function outputBindingLabel(value: MarketplaceOutputBindingRequirement) {
  if (value.bindingKind === 'Direct') return `Direct: ${value.sourcePath}`
  const selected = value.valuePath ? ` → ${value.valuePath}` : ''
  const fallback = value.emptyValueJson === undefined || value.emptyValueJson === null ? '' : ` · empty ${value.emptyValueJson}`
  return `${value.reductionOperator}: ${value.sourcePath}${selected}${fallback}`
}
function friendlyOperation(value: string) { return splitWords(value.split(/[.:/_-]/).filter(Boolean).slice(-3).join(' ')) }
function packName(value: string) { return value.split(/[-_.]/).map(word => word.charAt(0).toUpperCase() + word.slice(1)).join(' ') }
function splitWords(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function codeFrom(value: string) { return value.toLowerCase().trim().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '') }
