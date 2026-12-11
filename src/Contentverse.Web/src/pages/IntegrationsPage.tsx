import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Activity, ArrowRight, CheckCircle2, Cloud, Database, FileCheck2, Mail, Play, Plug,
  RefreshCw, Save, Settings2, ShieldCheck, TestTube2, Workflow, X,
} from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import type {
  CaptureProfile, IntegrationAuthenticationMode, IntegrationConnection, IntegrationConnectionStatus,
  IntegrationExecution, IntegrationExecutionHealth, IntegrationExecutionStatus,
  IntegrationProviderDescriptor, SecretReferenceRecord,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type IntegrationTab = 'connected' | 'catalog' | 'activity'
const powerAutomateEvents = [
  ['document.created', 'Document created'], ['document_version.created', 'New document version'],
  ['document.archived', 'Document archived'], ['document.restored', 'Document restored'],
  ['document.organization_changed', 'Document moved or reorganized'],
  ['workflow.instance_started', 'Workflow started'], ['workflow.task_completed', 'Workflow task completed'],
  ['workflow.task_reassigned', 'Workflow task reassigned'], ['workflow.task_signed', 'Workflow task signed'],
  ['workflow.instance_terminated', 'Workflow completed'], ['workflow.instance_cancelled', 'Workflow cancelled'],
  ['capture.session_completed', 'Capture completed'],
] as const
const powerAutomateActions = [
  ['get-document-status', 'Get document status and metadata'],
  ['start-workflow', 'Start assigned workflow'],
  ['create-document-link', 'Create Contentverse document link'],
] as const
const teamsEvents = [
  ['workflow.instance_started', 'Workflow started'],
  ['workflow.task_completed', 'Workflow task completed'],
  ['workflow.task_reassigned', 'Workflow task reassigned'],
  ['workflow.task_signed', 'Workflow task signed'],
  ['workflow.instance_terminated', 'Workflow completed'],
  ['workflow.instance_cancelled', 'Workflow cancelled'],
] as const

export function IntegrationsPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [tab, setTab] = useState<IntegrationTab>('connected')
  const [selectedProvider, setSelectedProvider] = useState<IntegrationProviderDescriptor>()
  const [selectedConnection, setSelectedConnection] = useState<IntegrationConnection>()

  const catalog = useQuery({
    queryKey: ['integration-catalog'],
    queryFn: ({ signal }) => workspace.api.get<IntegrationProviderDescriptor[]>('/admin/integrations/catalog', signal),
  })
  const connections = useQuery({
    queryKey: ['integration-connections'],
    queryFn: ({ signal }) => workspace.api.get<IntegrationConnection[]>('/admin/integrations/connections', signal),
  })
  const secrets = useQuery({
    queryKey: ['secret-references'],
    queryFn: ({ signal }) => workspace.api.get<SecretReferenceRecord[]>('/admin/secret-references', signal),
  })
  const captureProfiles = useQuery({
    queryKey: ['capture-profiles', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<CaptureProfile[]>('/admin/capture/profiles', signal),
    enabled: Boolean(workspace.selection?.tenantId),
  })
  const executions = useQuery({
    queryKey: ['integration-executions'],
    queryFn: ({ signal }) => workspace.api.get<IntegrationExecution[]>('/admin/integrations/executions?limit=50', signal),
  })
  const executionHealth = useQuery({
    queryKey: ['integration-execution-health'],
    queryFn: ({ signal }) => workspace.api.get<IntegrationExecutionHealth>('/admin/integrations/executions/health', signal),
  })
  const saveConnection = useMutation({
    mutationFn: (value: SaveConnectionValue) => workspace.api.putJson<IntegrationConnection>(
      `/admin/integrations/connections/${value.connectionId}`,
      value.request,
    ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['integration-connections'] })
      setSelectedProvider(undefined)
      setSelectedConnection(undefined)
      setTab('connected')
    },
  })
  const testConnection = useMutation({
    mutationFn: (connectionId: string) => workspace.api.request(`/admin/integrations/connections/${connectionId}/test`, { method: 'POST' }),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['integration-connections'] }) },
  })
  const runConnection = useMutation({
    mutationFn: (connectionId: string) => workspace.api.request(`/admin/integrations/connections/${connectionId}/run`, { method: 'POST' }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['integration-connections'] })
      await queryClient.invalidateQueries({ queryKey: ['integration-executions'] })
    },
  })

  const providerByCode = useMemo(() => new Map(
    (catalog.data || []).map(provider => [provider.providerCode, provider]),
  ), [catalog.data])
  const activeCount = connections.data?.filter(value => value.status === 'Active').length || 0
  const attentionCount = connections.data?.filter(value => value.status === 'NeedsAttention').length || 0
  const inBuildCount = catalog.data?.filter(value => value.availability === 'InBuild').length || 0
  const loading = catalog.isLoading || connections.isLoading
  const error = catalog.error || connections.error

  const configure = (provider: IntegrationProviderDescriptor, connection?: IntegrationConnection) => {
    if (provider.existingRoute && !connection) {
      navigate(provider.existingRoute)
      return
    }
    setSelectedProvider(provider)
    setSelectedConnection(connection)
  }

  return <AppShell pageTitle="Integrations" showDocumentTools={false}>
    <section className="access-page integrations-page">
      <div className="page-heading access-page__heading"><div><h1>Integrations</h1><p>Connect approved business systems to governed capture, workflow, and documents.</p></div><button className="button button--primary" onClick={() => setTab('catalog')}><Plug size={15} />Add integration</button></div>

      <div className="metric-strip integration-metrics">
        <Metric icon={CheckCircle2} label="Active connections" value={activeCount} detail="Provider workers enabled" />
        <Metric icon={Workflow} label="Connectors in build" value={inBuildCount} detail="Visible without overpromising readiness" />
        <Metric icon={ShieldCheck} label="Needs attention" value={attentionCount} detail="Credential or delivery health" />
      </div>

      <div className="admin-tabs integration-tabs" role="tablist" aria-label="Integration sections">
        <button className={tab === 'connected' ? 'is-active' : ''} onClick={() => setTab('connected')}><Plug size={15} />Connected<i>{connections.data?.length || 0}</i></button>
        <button className={tab === 'catalog' ? 'is-active' : ''} onClick={() => setTab('catalog')}><Database size={15} />Catalog<i>{catalog.data?.length || 0}</i></button>
        <button className={tab === 'activity' ? 'is-active' : ''} onClick={() => setTab('activity')}><Activity size={15} />Activity &amp; health</button>
        <button className="integration-refresh" aria-label="Refresh integrations" onClick={() => void Promise.all([catalog.refetch(), connections.refetch(), executions.refetch(), executionHealth.refetch()])}><RefreshCw size={14} /></button>
      </div>

      {loading && <div className="admin-panel admin-empty"><strong>Loading integrations</strong><span>Reading the tenant integration registry.</span></div>}
      {error && <div className="admin-panel admin-empty"><strong>Integrations are unavailable</strong><span>{error.message}</span></div>}
      {!loading && !error && tab === 'connected' && <ConnectedPanel
        connections={connections.data || []}
        providers={providerByCode}
        onSelect={configure}
        onOpenCatalog={() => setTab('catalog')}
      />}
      {!loading && !error && tab === 'catalog' && <CatalogPanel
        providers={catalog.data || []}
        connections={connections.data || []}
        onSelect={configure}
      />}
      {!loading && !error && tab === 'activity' && <ActivityPanel
        executions={executions.data || []}
        health={executionHealth.data}
        loading={executions.isLoading || executionHealth.isLoading}
        error={executions.error || executionHealth.error}
      />}
    </section>

    <IntegrationConnectionDialog
      open={Boolean(selectedProvider)}
      provider={selectedProvider}
      connection={selectedConnection}
      secretReferences={secrets.data || []}
      captureProfiles={(captureProfiles.data || []).filter(value => value.isEnabled)}
      saving={saveConnection.isPending}
      testing={testConnection.isPending}
      running={runConnection.isPending}
      error={saveConnection.error?.message || testConnection.error?.message || runConnection.error?.message}
      onOpenChange={open => { if (!open) { setSelectedProvider(undefined); setSelectedConnection(undefined); saveConnection.reset() } }}
      onSave={(connectionId, request) => saveConnection.mutate({ connectionId, request })}
      onTest={connectionId => testConnection.mutate(connectionId)}
      onRun={connectionId => runConnection.mutate(connectionId)}
    />
  </AppShell>
}

function ActivityPanel({ executions, health, loading, error }: {
  executions: IntegrationExecution[]
  health?: IntegrationExecutionHealth
  loading: boolean
  error: Error | null
}) {
  if (loading) return <section className="admin-panel admin-empty"><strong>Loading delivery activity</strong><span>Reading the execution ledger and worker health.</span></section>
  if (error) return <section className="admin-panel admin-empty"><strong>Activity is unavailable</strong><span>{error.message}</span></section>
  return <div className="integration-activity">
    <div className="metric-strip integration-health-metrics">
      <Metric icon={Activity} label="Processing now" value={health?.processing || 0} detail={`${health?.retryScheduled || 0} awaiting retry`} />
      <Metric icon={CheckCircle2} label="Succeeded (24h)" value={health?.succeededLast24Hours || 0} detail={`Last success ${formatDate(health?.lastSucceededAt)}`} />
      <Metric icon={ShieldCheck} label="Needs attention" value={health?.deadLettered || 0} detail={`${health?.failedItemsLast24Hours || 0} failed items in 24h`} />
    </div>
    {!executions.length ? <section className="admin-panel integration-activity-empty admin-empty"><span className="integration-empty-icon"><Activity size={20} /></span><strong>No delivery runs yet</strong><span>Create a Cloud Import schedule or choose Run now. Worker activity will appear here.</span></section>
      : <section className="admin-panel integration-executions">
        <div className="integration-executions__head"><span>Provider / source</span><span>Trigger</span><span>Status</span><span>Items</span><span>Started</span><span>Duration</span></div>
        {executions.map(execution => <div className="integration-executions__row" key={execution.executionId}>
          <span><strong>{splitWords(execution.providerCode)}</strong><small>{execution.sourceType} · attempt {execution.attempt}/{execution.maximumAttempts}</small></span>
          <span>{execution.trigger}</span><span><ExecutionStatus value={execution.status} /></span>
          <span>{execution.succeededCount} delivered · {execution.skippedCount} skipped{execution.failedCount ? ` · ${execution.failedCount} failed` : ''}</span>
          <span>{formatDate(execution.startedAt)}</span><span>{formatDuration(execution.startedAt, execution.completedAt)}</span>
          {execution.errorMessage && <small className="integration-executions__error">{execution.errorMessage}</small>}
        </div>)}
      </section>}
  </div>
}

function ExecutionStatus({ value }: { value: IntegrationExecutionStatus }) {
  const tone = value === 'Succeeded' ? 'success' : value === 'Processing' ? 'info' : value === 'RetryScheduled' ? 'warning' : 'danger'
  return <i className={`status status--${tone}`}>{splitWords(value)}</i>
}

function Metric({ icon: Icon, label, value, detail }: { icon: typeof Activity; label: string; value: number; detail: string }) {
  return <div className="metric"><span><Icon size={17} /></span><div><small>{label}</small><strong>{value}</strong><p>{detail}</p></div></div>
}

function ConnectedPanel({ connections, providers, onSelect, onOpenCatalog }: {
  connections: IntegrationConnection[]
  providers: Map<string, IntegrationProviderDescriptor>
  onSelect: (provider: IntegrationProviderDescriptor, connection?: IntegrationConnection) => void
  onOpenCatalog: () => void
}) {
  if (!connections.length) return <section className="admin-panel integration-connected-empty admin-empty"><span className="integration-empty-icon"><Plug size={20} /></span><strong>No prepared connections</strong><span>Open the catalog to configure the first governed integration.</span><button className="button button--primary" onClick={onOpenCatalog}>Open catalog</button></section>
  return <section className="admin-panel integration-connections">
    <div className="integration-connections__head"><span>Connection</span><span>Provider</span><span>Authentication</span><span>Status</span><span>Last success</span><span></span></div>
    {connections.map(connection => {
      const provider = providers.get(connection.providerCode)
      return <button key={connection.connectionId} className="integration-connections__row" onClick={() => provider && onSelect(provider, connection)} disabled={!provider}>
        <span><strong>{connection.displayName}</strong><small>{connection.endpointUri || 'Provider-managed endpoint'}</small></span>
        <span>{provider?.displayName || connection.providerCode}</span>
        <span>{splitWords(connection.authenticationMode)}</span>
        <span><Status value={connection.status} /></span>
        <span>{formatDate(connection.lastSucceededAt)}</span>
        <ArrowRight size={15} />
      </button>
    })}
  </section>
}

function CatalogPanel({ providers, connections, onSelect }: {
  providers: IntegrationProviderDescriptor[]
  connections: IntegrationConnection[]
  onSelect: (provider: IntegrationProviderDescriptor, connection?: IntegrationConnection) => void
}) {
  return <div className="integration-catalog-groups">{groupProviders(providers).map(([category, values]) => <section key={category} className="integration-catalog-section"><div className="integration-catalog-section__heading"><h2>{category}</h2><span>{values.length} connector{values.length === 1 ? '' : 's'}</span></div><div className="configuration-capabilities">{values.map(provider => {
    const existing = connections.find(connection => connection.providerCode === provider.providerCode)
    const Icon = providerIcon(provider.providerCode)
    return <button key={provider.providerCode} className="configuration-capability integration-catalog-card" onClick={() => onSelect(provider, existing)}>
      <span><Icon size={19} /></span><div><strong>{provider.displayName}</strong><small>{provider.description}</small></div><i className={`integration-availability integration-availability--${provider.availability.toLowerCase()}`}>{existing ? statusLabel(existing.status) : availabilityLabel(provider.availability)}</i>
    </button>
  })}</div></section>)}</div>
}

interface SaveConnectionRequest {
  providerCode: string
  displayName: string
  status: IntegrationConnectionStatus
  authenticationMode: IntegrationAuthenticationMode
  endpointUri?: string
  secretReference?: string
  settings: Record<string, unknown>
  expectedVersion?: number
}
interface SaveConnectionValue { connectionId: string; request: SaveConnectionRequest }

function IntegrationConnectionDialog({ open, provider, connection, secretReferences, captureProfiles, saving, testing, running, error, onOpenChange, onSave, onTest, onRun }: {
  open: boolean
  provider?: IntegrationProviderDescriptor
  connection?: IntegrationConnection
  secretReferences: SecretReferenceRecord[]
  captureProfiles: CaptureProfile[]
  saving: boolean
  testing: boolean
  running: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onSave: (connectionId: string, request: SaveConnectionRequest) => void
  onTest: (connectionId: string) => void
  onRun: (connectionId: string) => void
}) {
  const [displayName, setDisplayName] = useState('')
  const [authenticationMode, setAuthenticationMode] = useState<IntegrationAuthenticationMode>('None')
  const [endpointUri, setEndpointUri] = useState('')
  const [secretReference, setSecretReference] = useState('')
  const [status, setStatus] = useState<IntegrationConnectionStatus>('Draft')
  const [mailbox, setMailbox] = useState('')
  const [folderId, setFolderId] = useState('inbox')
  const [captureProfileId, setCaptureProfileId] = useState('')
  const [intervalMinutes, setIntervalMinutes] = useState(15)
  const [maximumMessagesPerRun, setMaximumMessagesPerRun] = useState(25)
  const [captureOriginalMessage, setCaptureOriginalMessage] = useState(false)
  const [captureAttachments, setCaptureAttachments] = useState(true)
  const [includeInlineAttachments, setIncludeInlineAttachments] = useState(false)
  const [driveId, setDriveId] = useState('')
  const [folderItemId, setFolderItemId] = useState('root')
  const [maximumItemsPerRun, setMaximumItemsPerRun] = useState(50)
  const [teamsTeamId, setTeamsTeamId] = useState('')
  const [teamsChannelId, setTeamsChannelId] = useState('')
  const [teamsContentverseBaseUri, setTeamsContentverseBaseUri] = useState('')
  const [teamsEventTypes, setTeamsEventTypes] = useState<string[]>(['workflow.instance_started', 'workflow.task_reassigned', 'workflow.instance_terminated'])
  const [teamsDeliveryInterval, setTeamsDeliveryInterval] = useState(1)
  const [teamsMaximumEvents, setTeamsMaximumEvents] = useState(25)
  const [docuSignAccountId, setDocuSignAccountId] = useState('')
  const [docuSignApiBaseUri, setDocuSignApiBaseUri] = useState('https://demo.docusign.net')
  const [docuSignOAuthBaseUri, setDocuSignOAuthBaseUri] = useState('https://account-d.docusign.com')
  const [docuSignStatusPollMinutes, setDocuSignStatusPollMinutes] = useState(5)
  const [adobeSignApiBaseUri, setAdobeSignApiBaseUri] = useState('https://api.na1.adobesign.com')
  const [adobeSignStatusPollMinutes, setAdobeSignStatusPollMinutes] = useState(5)
  const [salesforceLoginBaseUri, setSalesforceLoginBaseUri] = useState('https://login.salesforce.com')
  const [salesforceApiVersion, setSalesforceApiVersion] = useState('v65.0')
  const [hubSpotApiBaseUri, setHubSpotApiBaseUri] = useState('https://api.hubapi.com')
  const [hubSpotApiVersion, setHubSpotApiVersion] = useState('2026-03')
  const [hubSpotContentverseBaseUri, setHubSpotContentverseBaseUri] = useState('')
  const [hubSpotPortalId, setHubSpotPortalId] = useState('')
  const [hubSpotAppCardEnabled, setHubSpotAppCardEnabled] = useState(true)
  const [hubSpotSynchronizeStatus, setHubSpotSynchronizeStatus] = useState(true)
  const [hubSpotStatusSyncMinutes, setHubSpotStatusSyncMinutes] = useState(5)
  const [hubSpotStartWorkflow, setHubSpotStartWorkflow] = useState(false)
  const [hubSpotDealTriggerProperty, setHubSpotDealTriggerProperty] = useState('dealstage')
  const [hubSpotTicketTriggerProperty, setHubSpotTicketTriggerProperty] = useState('hs_pipeline_stage')
  const [quickBooksApiBaseUri, setQuickBooksApiBaseUri] = useState('https://quickbooks.api.intuit.com')
  const [quickBooksRealmId, setQuickBooksRealmId] = useState('')
  const [quickBooksContentverseBaseUri, setQuickBooksContentverseBaseUri] = useState('')
  const [quickBooksStatusSyncMinutes, setQuickBooksStatusSyncMinutes] = useState(15)
  const [quickBooksApprovedOutcomes, setQuickBooksApprovedOutcomes] = useState('Approved')
  const [businessCentralTenantId, setBusinessCentralTenantId] = useState('')
  const [businessCentralEnvironment, setBusinessCentralEnvironment] = useState('Production')
  const [businessCentralCompanyId, setBusinessCentralCompanyId] = useState('')
  const [businessCentralContentverseBaseUri, setBusinessCentralContentverseBaseUri] = useState('')
  const [businessCentralStatusSyncMinutes, setBusinessCentralStatusSyncMinutes] = useState(15)
  const [businessCentralApprovedOutcomes, setBusinessCentralApprovedOutcomes] = useState('Approved')
  const [netSuiteAccountId, setNetSuiteAccountId] = useState('')
  const [netSuiteContentverseBaseUri, setNetSuiteContentverseBaseUri] = useState('')
  const [netSuiteStatusSyncMinutes, setNetSuiteStatusSyncMinutes] = useState(15)
  const [netSuiteApprovedOutcomes, setNetSuiteApprovedOutcomes] = useState('Approved')
  const [xeroContentverseBaseUri, setXeroContentverseBaseUri] = useState('')
  const [xeroStatusSyncMinutes, setXeroStatusSyncMinutes] = useState(15)
  const [xeroApprovedOutcomes, setXeroApprovedOutcomes] = useState('Approved')
  const [xeroLineAmountType, setXeroLineAmountType] = useState('Inclusive')
  const [sageCompanyId, setSageCompanyId] = useState('')
  const [sageEntityId, setSageEntityId] = useState('')
  const [sageLocationId, setSageLocationId] = useState('')
  const [sageContentverseBaseUri, setSageContentverseBaseUri] = useState('')
  const [sageStatusSyncMinutes, setSageStatusSyncMinutes] = useState(15)
  const [sageApprovedOutcomes, setSageApprovedOutcomes] = useState('Approved')
  const [sapServiceBaseUri, setSapServiceBaseUri] = useState('')
  const [sapAttachmentEntityPath, setSapAttachmentEntityPath] = useState('AttachmentContentSet')
  const [sapSupplierInvoiceType, setSapSupplierInvoiceType] = useState('BUS2081')
  const [sapPurchaseOrderType, setSapPurchaseOrderType] = useState('BUS2012')
  const [sapBusinessPartnerType, setSapBusinessPartnerType] = useState('BUS1006')
  const [sapMaterialDocumentType, setSapMaterialDocumentType] = useState('BUS2017')
  const [powerAutomateEventTypes, setPowerAutomateEventTypes] = useState<string[]>(['document.created', 'document_version.created', 'workflow.instance_started', 'workflow.task_completed', 'workflow.instance_terminated', 'capture.session_completed'])
  const [powerAutomateActionsEnabled, setPowerAutomateActionsEnabled] = useState<string[]>(['get-document-status', 'start-workflow', 'create-document-link'])
  const [powerAutomateInterval, setPowerAutomateInterval] = useState(1)
  const [powerAutomateMaximum, setPowerAutomateMaximum] = useState(50)
  const [powerAutomateIncludeMetadata, setPowerAutomateIncludeMetadata] = useState(true)
  const [powerAutomateBaseUri, setPowerAutomateBaseUri] = useState('')
  const [workflowOperationsJson, setWorkflowOperationsJson] = useState('{}')
  const [validation, setValidation] = useState<string>()

  useEffect(() => {
    if (!open || !provider) return
    setDisplayName(connection?.displayName || provider.displayName)
    setAuthenticationMode(connection?.authenticationMode || provider.preferredAuthenticationMode)
    setEndpointUri(connection?.endpointUri || '')
    setSecretReference(connection?.secretReference || '')
    setStatus(connection?.status || 'Draft')
    const settings = connection?.settings || {}
    setMailbox(typeof settings.mailbox === 'string' ? settings.mailbox : '')
    setFolderId(typeof settings.folderId === 'string' ? settings.folderId :
      typeof settings.labelId === 'string' ? settings.labelId : provider.providerCode === 'gmail-ingestion' ? 'INBOX' : 'inbox')
    setCaptureProfileId(typeof settings.captureProfileId === 'string' ? settings.captureProfileId : '')
    setIntervalMinutes(typeof settings.intervalMinutes === 'number' ? settings.intervalMinutes : 15)
    setMaximumMessagesPerRun(typeof settings.maximumMessagesPerRun === 'number' ? settings.maximumMessagesPerRun : 25)
    setCaptureOriginalMessage(settings.captureOriginalMessage === true || !connection ||
      provider.providerCode === 'gmail-ingestion' && settings.captureOriginalMessage !== false)
    setCaptureAttachments(settings.captureAttachments !== false)
    setIncludeInlineAttachments(settings.includeInlineAttachments === true)
    setDriveId(typeof settings.driveId === 'string' ? settings.driveId : '')
    setFolderItemId(typeof settings.folderItemId === 'string' ? settings.folderItemId : 'root')
    setMaximumItemsPerRun(typeof settings.maximumItemsPerRun === 'number' ? settings.maximumItemsPerRun : 50)
    setTeamsTeamId(typeof settings.teamId === 'string' ? settings.teamId : '')
    setTeamsChannelId(typeof settings.channelId === 'string' ? settings.channelId : '')
    setTeamsContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setTeamsEventTypes(Array.isArray(settings.eventTypes) ? settings.eventTypes.filter((value): value is string => typeof value === 'string') : ['workflow.instance_started', 'workflow.task_reassigned', 'workflow.instance_terminated'])
    setTeamsDeliveryInterval(typeof settings.deliveryIntervalMinutes === 'number' ? settings.deliveryIntervalMinutes : 1)
    setTeamsMaximumEvents(typeof settings.maximumEventsPerRun === 'number' ? settings.maximumEventsPerRun : 25)
    setDocuSignAccountId(typeof settings.accountId === 'string' ? settings.accountId : '')
    setDocuSignApiBaseUri(typeof settings.apiBaseUri === 'string' ? settings.apiBaseUri : 'https://demo.docusign.net')
    setDocuSignOAuthBaseUri(typeof settings.oauthBaseUri === 'string' ? settings.oauthBaseUri : 'https://account-d.docusign.com')
    setDocuSignStatusPollMinutes(typeof settings.statusPollMinutes === 'number' ? settings.statusPollMinutes : 5)
    setAdobeSignApiBaseUri(typeof settings.apiBaseUri === 'string' ? settings.apiBaseUri : 'https://api.na1.adobesign.com')
    setAdobeSignStatusPollMinutes(typeof settings.statusPollMinutes === 'number' ? settings.statusPollMinutes : 5)
    setSalesforceLoginBaseUri(typeof settings.loginBaseUri === 'string' ? settings.loginBaseUri : 'https://login.salesforce.com')
    setSalesforceApiVersion(typeof settings.apiVersion === 'string' ? settings.apiVersion : 'v65.0')
    setHubSpotApiBaseUri(typeof settings.apiBaseUri === 'string' ? settings.apiBaseUri : 'https://api.hubapi.com')
    setHubSpotApiVersion(typeof settings.apiVersion === 'string' ? settings.apiVersion : '2026-03')
    setHubSpotContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setHubSpotPortalId(typeof settings.portalId === 'string' ? settings.portalId : '')
    setHubSpotAppCardEnabled(settings.appCardEnabled !== false)
    setHubSpotSynchronizeStatus(settings.synchronizeWorkflowStatus !== false)
    setHubSpotStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 5)
    setHubSpotStartWorkflow(settings.startAssignedWorkflow === true)
    setHubSpotDealTriggerProperty(typeof settings.dealTriggerProperty === 'string' ? settings.dealTriggerProperty : 'dealstage')
    setHubSpotTicketTriggerProperty(typeof settings.ticketTriggerProperty === 'string' ? settings.ticketTriggerProperty : 'hs_pipeline_stage')
    setQuickBooksApiBaseUri(typeof settings.apiBaseUri === 'string' ? settings.apiBaseUri : 'https://quickbooks.api.intuit.com')
    setQuickBooksRealmId(typeof settings.realmId === 'string' ? settings.realmId : '')
    setQuickBooksContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setQuickBooksStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 15)
    setQuickBooksApprovedOutcomes(Array.isArray(settings.approvedOutcomes) ? settings.approvedOutcomes.join(', ') : 'Approved')
    setBusinessCentralTenantId(typeof settings.microsoftTenantId === 'string' ? settings.microsoftTenantId : '')
    setBusinessCentralEnvironment(typeof settings.environment === 'string' ? settings.environment : 'Production')
    setBusinessCentralCompanyId(typeof settings.companyId === 'string' ? settings.companyId : '')
    setBusinessCentralContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setBusinessCentralStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 15)
    setBusinessCentralApprovedOutcomes(Array.isArray(settings.approvedOutcomes) ? settings.approvedOutcomes.join(', ') : 'Approved')
    setNetSuiteAccountId(typeof settings.accountId === 'string' ? settings.accountId : '')
    setNetSuiteContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setNetSuiteStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 15)
    setNetSuiteApprovedOutcomes(Array.isArray(settings.approvedOutcomes) ? settings.approvedOutcomes.join(', ') : 'Approved')
    setXeroContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setXeroStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 15)
    setXeroApprovedOutcomes(Array.isArray(settings.approvedOutcomes) ? settings.approvedOutcomes.join(', ') : 'Approved')
    setXeroLineAmountType(typeof settings.lineAmountType === 'string' ? settings.lineAmountType : 'Inclusive')
    setSageCompanyId(typeof settings.companyId === 'string' ? settings.companyId : '')
    setSageEntityId(typeof settings.entityId === 'string' ? settings.entityId : '')
    setSageLocationId(typeof settings.locationId === 'string' ? settings.locationId : '')
    setSageContentverseBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setSageStatusSyncMinutes(typeof settings.statusSyncIntervalMinutes === 'number' ? settings.statusSyncIntervalMinutes : 15)
    setSageApprovedOutcomes(Array.isArray(settings.approvedOutcomes) ? settings.approvedOutcomes.join(', ') : 'Approved')
    setSapServiceBaseUri(typeof settings.serviceBaseUri === 'string' ? settings.serviceBaseUri : '')
    setSapAttachmentEntityPath(typeof settings.attachmentEntityPath === 'string' ? settings.attachmentEntityPath : 'AttachmentContentSet')
    const sapMappings = typeof settings.objectTypeMappings === 'object' && settings.objectTypeMappings ? settings.objectTypeMappings as Record<string, unknown> : {}
    setSapSupplierInvoiceType(typeof sapMappings.SupplierInvoice === 'string' ? sapMappings.SupplierInvoice : 'BUS2081')
    setSapPurchaseOrderType(typeof sapMappings.PurchaseOrder === 'string' ? sapMappings.PurchaseOrder : 'BUS2012')
    setSapBusinessPartnerType(typeof sapMappings.BusinessPartner === 'string' ? sapMappings.BusinessPartner : 'BUS1006')
    setSapMaterialDocumentType(typeof sapMappings.MaterialDocument === 'string' ? sapMappings.MaterialDocument : 'BUS2017')
    setPowerAutomateEventTypes(Array.isArray(settings.eventTypes) ? settings.eventTypes.filter((value): value is string => typeof value === 'string') : ['document.created', 'document_version.created', 'workflow.instance_started', 'workflow.task_completed', 'workflow.instance_terminated', 'capture.session_completed'])
    setPowerAutomateActionsEnabled(Array.isArray(settings.enabledActions) ? settings.enabledActions.filter((value): value is string => typeof value === 'string') : ['get-document-status', 'start-workflow', 'create-document-link'])
    setPowerAutomateInterval(typeof settings.deliveryIntervalMinutes === 'number' ? settings.deliveryIntervalMinutes : 1)
    setPowerAutomateMaximum(typeof settings.maximumEventsPerRun === 'number' ? settings.maximumEventsPerRun : 50)
    setPowerAutomateIncludeMetadata(settings.includeMetadata !== false)
    setPowerAutomateBaseUri(typeof settings.contentverseBaseUri === 'string' ? settings.contentverseBaseUri : '')
    setWorkflowOperationsJson(JSON.stringify(
      typeof settings.workflowOperations === 'object' && settings.workflowOperations
        ? settings.workflowOperations : {}, null, 2))
    setValidation(undefined)
  }, [open, provider, connection])

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!provider || !displayName.trim()) { setValidation('Connection name is required.'); return }
    let workflowOperations: Record<string, unknown>
    try {
      const parsed = JSON.parse(workflowOperationsJson)
      if (!parsed || Array.isArray(parsed) || typeof parsed !== 'object') throw new Error()
      workflowOperations = parsed as Record<string, unknown>
    } catch {
      setValidation('Workflow operations must be a valid JSON object keyed by operation name.'); return
    }
    if (Object.keys(workflowOperations).length > 50) { setValidation('A connection can expose at most 50 Workflow operations.'); return }
    if (Object.keys(workflowOperations).length && !endpointUri.trim()) { setValidation('Workflow operations require an HTTPS endpoint URL.'); return }
    if (endpointUri) {
      try {
        const endpoint = new URL(endpointUri)
        if (endpoint.protocol !== 'https:' || endpoint.username || endpoint.password
          || endpoint.search || endpoint.hash || endpointUri.length > 2048) throw new Error()
      } catch {
        setValidation('Endpoint URL must be a bounded HTTPS base address without embedded credentials, a query string, or a fragment.'); return
      }
    }
    if (!['None', 'OAuth2'].includes(authenticationMode) && !secretReference) { setValidation('Select a managed secret reference.'); return }
    if (['email-ingestion', 'gmail-ingestion'].includes(provider.providerCode)) {
      if (!mailbox.includes('@')) { setValidation('Enter the ' + (provider.providerCode === 'gmail-ingestion' ? 'Gmail or Google Workspace' : 'Microsoft 365') + ' mailbox address.'); return }
      if (!captureOriginalMessage && !captureAttachments) { setValidation('Select original email, attachments, or both for capture.'); return }
      if (!captureProfileId) { setValidation('Select a Capture Profile for email content.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed ' + (provider.providerCode === 'gmail-ingestion' ? 'Gmail' : 'Microsoft Graph') + ' OAuth credential before activation.'); return }
    }
    if (provider.providerCode === 'microsoft-365') {
      if (!driveId.trim()) { setValidation('Enter the SharePoint or OneDrive drive ID.'); return }
      if (!captureProfileId) { setValidation('Select a Capture Profile for library files.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed Microsoft Graph OAuth credential before activation.'); return }
    }
    if (provider.providerCode === 'microsoft-teams') {
      if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(teamsTeamId.trim())) { setValidation('Enter a valid Microsoft Team GUID.'); return }
      if (!teamsChannelId.trim()) { setValidation('Enter the Microsoft Teams channel ID.'); return }
      if (!teamsContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if (teamsDeliveryInterval < 1 || teamsDeliveryInterval > 1440 || teamsMaximumEvents < 1 || teamsMaximumEvents > 100) { setValidation('Enter a delivery interval from 1 to 1,440 minutes and 1 to 100 events per run.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed Microsoft Teams credential before activation.'); return }
    }
    if (provider.providerCode === 'docusign') {
      if (!docuSignAccountId.trim()) { setValidation('Enter the DocuSign account ID.'); return }
      if (!docuSignApiBaseUri.startsWith('https://') || !docuSignOAuthBaseUri.startsWith('https://')) { setValidation('DocuSign service URLs must use HTTPS.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed DocuSign JWT credential before activation.'); return }
    }
    if (provider.providerCode === 'adobe-sign') {
      if (!adobeSignApiBaseUri.startsWith('https://')) { setValidation('Adobe Acrobat Sign API URL must use HTTPS.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed Adobe Acrobat Sign OAuth credential before activation.'); return }
    }
    if (provider.providerCode === 'salesforce') {
      if (!['https://login.salesforce.com', 'https://test.salesforce.com'].includes(salesforceLoginBaseUri.replace(/\/$/, ''))) { setValidation('Use the Salesforce production or sandbox login URL.'); return }
      if (!/^v\d{2,3}\.\d$/.test(salesforceApiVersion)) { setValidation('Enter an API version such as v65.0.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed Salesforce connected-app credential before activation.'); return }
    }
    if (provider.providerCode === 'hubspot') {
      if (!['https://api.hubapi.com', 'https://api.hubspot.com'].includes(hubSpotApiBaseUri.replace(/\/$/, ''))) { setValidation('Use an approved HubSpot API URL.'); return }
      if (!/^20\d{2}-(0[1-9]|1[0-2])$/.test(hubSpotApiVersion)) { setValidation('Enter a HubSpot API version such as 2026-03.'); return }
      if (!hubSpotContentverseBaseUri.startsWith('https://')) { setValidation('Enter the public HTTPS Contentverse base URL.'); return }
      if ((hubSpotAppCardEnabled || hubSpotStartWorkflow) && !/^\d{1,30}$/.test(hubSpotPortalId.trim())) { setValidation('Enter the numeric HubSpot account (portal) ID for the app card and webhooks.'); return }
      if (hubSpotStatusSyncMinutes < 1 || hubSpotStatusSyncMinutes > 1440) { setValidation('Workflow status synchronization must be between 1 and 1,440 minutes.'); return }
      if (![hubSpotDealTriggerProperty, hubSpotTicketTriggerProperty].every(value => /^[A-Za-z0-9_-]{1,100}$/.test(value))) { setValidation('Enter valid HubSpot internal property names.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed HubSpot OAuth credential before activation.'); return }
    }
    if (provider.providerCode === 'quickbooks-online') {
      if (!/^\d{1,30}$/.test(quickBooksRealmId.trim())) { setValidation('Enter the numeric QuickBooks company ID.'); return }
      if (!quickBooksContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed QuickBooks OAuth credential before activation.'); return }
    }
    if(provider.providerCode==='business-central') {
      const guid=/^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i
      if(!guid.test(businessCentralTenantId.trim())||!guid.test(businessCentralCompanyId.trim())) { setValidation('Enter valid Microsoft tenant and Business Central company GUIDs.'); return }
      if(!businessCentralContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if(status==='Active'&&!secretReference) { setValidation('Select a managed Business Central application credential before activation.'); return }
    }
    if(provider.providerCode==='netsuite') {
      if(!/^[A-Z0-9]+(?:_[A-Z0-9]+)?$/i.test(netSuiteAccountId.trim())) { setValidation('Enter a valid NetSuite account ID, such as 1234567 or 1234567_SB1.'); return }
      if(!netSuiteContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if(netSuiteStatusSyncMinutes < 1 || netSuiteStatusSyncMinutes > 1440) { setValidation('Payment status synchronization must be between 1 and 1,440 minutes.'); return }
      if(!netSuiteApprovedOutcomes.split(',').some(value => value.trim())) { setValidation('Enter at least one approved workflow outcome.'); return }
      if(status==='Active'&&!secretReference) { setValidation('Select a managed NetSuite certificate credential before activation.'); return }
    }
    if(provider.providerCode==='xero') {
      if(!xeroContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if(xeroStatusSyncMinutes < 1 || xeroStatusSyncMinutes > 1440) { setValidation('Payment status synchronization must be between 1 and 1,440 minutes.'); return }
      if(!xeroApprovedOutcomes.split(',').some(value => value.trim())) { setValidation('Enter at least one approved workflow outcome.'); return }
      if(status==='Active'&&!secretReference) { setValidation('Select a managed Xero Custom Connection credential before activation.'); return }
    }
    if(provider.providerCode==='sage-intacct') {
      if(!sageCompanyId.trim()||!sageLocationId.trim()) { setValidation('Enter the Sage Intacct company and posting location IDs.'); return }
      if(!sageContentverseBaseUri.startsWith('https://')) { setValidation('Public Contentverse URL must use HTTPS.'); return }
      if(sageStatusSyncMinutes < 1 || sageStatusSyncMinutes > 1440) { setValidation('Payment status synchronization must be between 1 and 1,440 minutes.'); return }
      if(status==='Active'&&!secretReference) { setValidation('Select a managed Sage Intacct Web Services credential before activation.'); return }
    }
    if (provider.providerCode === 'sap') {
      if (!sapServiceBaseUri.startsWith('https://') || !sapServiceBaseUri.toLowerCase().includes('/sap/opu/odata/')) { setValidation('Enter the HTTPS SAP OData attachment service URL.'); return }
      if (!sapAttachmentEntityPath.trim() || [sapSupplierInvoiceType, sapPurchaseOrderType, sapBusinessPartnerType, sapMaterialDocumentType].some(value => !value.trim())) { setValidation('Complete the SAP attachment entity and object mappings.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed SAP service-account credential before activation.'); return }
    }
    if (provider.providerCode === 'power-automate') {
      if (!powerAutomateEventTypes.length) { setValidation('Select at least one event trigger.'); return }
      if (status === 'Active' && !secretReference) { setValidation('Select a managed Power Automate webhook credential before activation.'); return }
      if (powerAutomateBaseUri && !powerAutomateBaseUri.startsWith('https://')) { setValidation('Contentverse base URL must use HTTPS.'); return }
    }
    onSave(connection?.connectionId || crypto.randomUUID(), {
      providerCode: provider.providerCode,
      displayName: displayName.trim(),
      status,
      authenticationMode,
      endpointUri: endpointUri.trim() || undefined,
      secretReference: secretReference || undefined,
      settings: { ...(provider.providerCode === 'email-ingestion' ? {
        mailProvider: 'Microsoft365', mailbox: mailbox.trim(), folderId: folderId.trim() || 'inbox', captureProfileId,
        intervalMinutes, maximumMessagesPerRun, captureOriginalMessage, captureAttachments, includeInlineAttachments,
      } : provider.providerCode === 'gmail-ingestion' ? {
        mailbox: mailbox.trim(), labelId: folderId.trim() || 'INBOX', captureProfileId,
        intervalMinutes, maximumMessagesPerRun, captureOriginalMessage, captureAttachments, includeInlineAttachments,
      } : provider.providerCode === 'microsoft-365' ? {
        driveId: driveId.trim(), folderItemId: folderItemId.trim() || 'root', captureProfileId,
        intervalMinutes, maximumItemsPerRun,
      } : provider.providerCode === 'microsoft-teams' ? {
        teamId: teamsTeamId.trim(), channelId: teamsChannelId.trim(),
        contentverseBaseUri: teamsContentverseBaseUri.trim().replace(/\/$/, ''),
        eventTypes: teamsEventTypes, deliveryIntervalMinutes: teamsDeliveryInterval,
        maximumEventsPerRun: teamsMaximumEvents,
      } : provider.providerCode === 'docusign' ? {
        accountId: docuSignAccountId.trim(), apiBaseUri: docuSignApiBaseUri.trim().replace(/\/$/, ''),
        oauthBaseUri: docuSignOAuthBaseUri.trim().replace(/\/$/, ''), statusPollMinutes: docuSignStatusPollMinutes,
      } : provider.providerCode === 'adobe-sign' ? {
        apiBaseUri: adobeSignApiBaseUri.trim().replace(/\/$/, ''), statusPollMinutes: adobeSignStatusPollMinutes,
      } : provider.providerCode === 'salesforce' ? {
        loginBaseUri: salesforceLoginBaseUri.trim().replace(/\/$/, ''), apiVersion: salesforceApiVersion.trim(),
      } : provider.providerCode === 'hubspot' ? {
        apiBaseUri: hubSpotApiBaseUri.trim().replace(/\/$/, ''), apiVersion: hubSpotApiVersion.trim(),
        contentverseBaseUri: hubSpotContentverseBaseUri.trim().replace(/\/$/, ''),
        portalId: hubSpotPortalId.trim() || undefined,
        appCardEnabled: hubSpotAppCardEnabled, synchronizeWorkflowStatus: hubSpotSynchronizeStatus,
        statusSyncIntervalMinutes: hubSpotStatusSyncMinutes, startAssignedWorkflow: hubSpotStartWorkflow,
        dealTriggerProperty: hubSpotDealTriggerProperty.trim(), ticketTriggerProperty: hubSpotTicketTriggerProperty.trim(),
      } : provider.providerCode === 'quickbooks-online' ? {
        apiBaseUri: quickBooksApiBaseUri, realmId: quickBooksRealmId.trim(),
        contentverseBaseUri: quickBooksContentverseBaseUri.trim().replace(/\/$/, ''),
        statusSyncIntervalMinutes: quickBooksStatusSyncMinutes,
        approvedOutcomes: quickBooksApprovedOutcomes.split(',').map(value => value.trim()).filter(Boolean),
      } : provider.providerCode === 'business-central' ? {
        microsoftTenantId: businessCentralTenantId.trim(), environment: businessCentralEnvironment.trim(),
        companyId: businessCentralCompanyId.trim(), contentverseBaseUri: businessCentralContentverseBaseUri.trim().replace(/\/$/, ''),
        statusSyncIntervalMinutes: businessCentralStatusSyncMinutes,
        approvedOutcomes: businessCentralApprovedOutcomes.split(',').map(value => value.trim()).filter(Boolean),
      } : provider.providerCode === 'netsuite' ? {
        accountId: netSuiteAccountId.trim().toUpperCase(),
        contentverseBaseUri: netSuiteContentverseBaseUri.trim().replace(/\/$/, ''),
        statusSyncIntervalMinutes: netSuiteStatusSyncMinutes,
        approvedOutcomes: netSuiteApprovedOutcomes.split(',').map(value => value.trim()).filter(Boolean),
      } : provider.providerCode === 'xero' ? {
        contentverseBaseUri: xeroContentverseBaseUri.trim().replace(/\/$/, ''),
        statusSyncIntervalMinutes: xeroStatusSyncMinutes,
        approvedOutcomes: xeroApprovedOutcomes.split(',').map(value => value.trim()).filter(Boolean),
        lineAmountType: xeroLineAmountType,
      } : provider.providerCode === 'sage-intacct' ? {
        companyId: sageCompanyId.trim(), entityId: sageEntityId.trim() || undefined, locationId: sageLocationId.trim(),
        contentverseBaseUri: sageContentverseBaseUri.trim().replace(/\/$/, ''), statusSyncIntervalMinutes: sageStatusSyncMinutes,
        approvedOutcomes: sageApprovedOutcomes.split(',').map(value => value.trim()).filter(Boolean),
      } : provider.providerCode === 'sap' ? {
        serviceBaseUri: sapServiceBaseUri.trim().replace(/\/$/, ''), attachmentEntityPath: sapAttachmentEntityPath.trim().replace(/^\/+|\/+$/g, ''),
        objectTypeMappings: { SupplierInvoice: sapSupplierInvoiceType.trim(), PurchaseOrder: sapPurchaseOrderType.trim(), BusinessPartner: sapBusinessPartnerType.trim(), MaterialDocument: sapMaterialDocumentType.trim() },
      } : provider.providerCode === 'power-automate' ? {
        eventTypes: powerAutomateEventTypes, enabledActions: powerAutomateActionsEnabled,
        deliveryIntervalMinutes: powerAutomateInterval, maximumEventsPerRun: powerAutomateMaximum,
        includeMetadata: powerAutomateIncludeMetadata, contentverseBaseUri: powerAutomateBaseUri.trim().replace(/\/$/, '') || undefined,
      } : Object.fromEntries(Object.entries(connection?.settings || {})
        .filter(([key]) => key !== 'workflowOperations'))),
      ...(Object.keys(workflowOperations).length ? { workflowOperations } : {}) },
      expectedVersion: connection?.version,
    })
  }

  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog integration-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{connection ? 'Edit connection' : 'Prepare connection'}</Dialog.Title><Dialog.Description className="dialog__description">{provider?.description}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {provider && <form onSubmit={submit}>
      <div className="integration-provider-summary"><span><Settings2 size={18} /></span><div><strong>{provider.displayName}</strong><small>{provider.capabilities.join(' · ')}</small></div><i className={`status status--${provider.availability === 'Available' ? 'success' : provider.availability === 'InBuild' ? 'info' : 'neutral'}`}>{availabilityLabel(provider.availability)}</i></div>
      <label className="field"><span>Connection name</span><input value={displayName} maxLength={160} onChange={event => setDisplayName(event.target.value)} /></label>
      <div className="form-grid"><label className="field"><span>Authentication</span><select value={authenticationMode} onChange={event => setAuthenticationMode(event.target.value as IntegrationAuthenticationMode)}><option value="OAuth2">OAuth 2.0</option><option value="ServiceAccount">Service account</option><option value="ApiKey">API key</option><option value="WebhookSecret">Webhook secret</option><option value="None">None</option></select></label><label className="field"><span>Status</span><select value={status} onChange={event => setStatus(event.target.value as IntegrationConnectionStatus)}><option value="Draft">Draft</option>{provider.availability === 'Available' && <option value="Active">Active</option>}<option value="Disabled">Disabled</option></select></label></div>
      {provider.providerCode !== 'power-automate' && <label className="field"><span>Endpoint URL <small>Optional</small></span><input type="url" maxLength={2048} value={endpointUri} placeholder="https://" onChange={event => setEndpointUri(event.target.value)} /></label>}
      <label className="field"><span>Managed secret reference</span><select value={secretReference} onChange={event => setSecretReference(event.target.value)}><option value="">{authenticationMode === 'OAuth2' ? 'Created during provider consent' : 'Select a secret reference'}</option>{secretReferences.map(value => <option key={value.secretReference} value={value.secretReference}>{value.secretReference} ({value.provider})</option>)}</select><small>Credentials remain in the central secret provider and are never copied into this connection.</small></label>
      {provider.providerCode !== 'power-automate' && <details className="integration-provider-fields">
        <summary>Advanced Workflow operations</summary>
        <label className="field"><span>Allowlisted operations (JSON)</span><textarea rows={9} spellCheck={false} value={workflowOperationsJson} onChange={event => setWorkflowOperationsJson(event.target.value)} placeholder={'{\n  "notify-system": {\n    "method": "POST",\n    "path": "/workflow/events",\n    "credentialMode": "ApiKey",\n    "apiKeyHeaderName": "X-Api-Key"\n  }\n}'} /><small>Each activated Integration Action or Webhook/API Call can invoke only a key declared here. Paths are relative to the HTTPS endpoint. Governed mappings accept bounded JSON Pointers; responseFieldReductions can derive Maximum, Minimum, Sum, Count, Any, All, SingleOrDefault, or SingleDistinct from a bounded array and may declare a typed emptyValue.</small></label>
      </details>}
      {provider.providerCode === 'email-ingestion' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Microsoft 365 mailbox</span><input type="email" value={mailbox} placeholder="invoices@company.com" onChange={event => setMailbox(event.target.value)} /></label><label className="field"><span>Mail folder</span><input value={folderId} placeholder="inbox" onChange={event => setFolderId(event.target.value)} /></label></div>
        <label className="field"><span>Email Capture Profile</span><select value={captureProfileId} onChange={event => setCaptureProfileId(event.target.value)}><option value="">Select profile</option>{captureProfiles.map(value => <option key={value.profileId} value={value.profileId}>{value.name}</option>)}</select><small>Original EML messages and supported attachments enter this governed Capture pipeline.</small></label>
        <div className="form-grid"><label className="field"><span>Polling interval (minutes)</span><input type="number" min={5} max={10080} value={intervalMinutes} onChange={event => setIntervalMinutes(Number(event.target.value))} /></label><label className="field"><span>Messages per run</span><input type="number" min={1} max={100} value={maximumMessagesPerRun} onChange={event => setMaximumMessagesPerRun(Number(event.target.value))} /></label></div>
        <div className="form-grid"><label className="field field--checkbox"><input type="checkbox" checked={captureOriginalMessage} onChange={event => setCaptureOriginalMessage(event.target.checked)} /><span>Capture original email (.eml)</span></label><label className="field field--checkbox"><input type="checkbox" checked={captureAttachments} onChange={event => setCaptureAttachments(event.target.checked)} /><span>Capture supported attachments</span></label></div>
        {captureAttachments && <label className="field field--checkbox"><input type="checkbox" checked={includeInlineAttachments} onChange={event => setIncludeInlineAttachments(event.target.checked)} /><span>Include inline image attachments</span></label>}
      </section>}
      {provider.providerCode === 'gmail-ingestion' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Gmail / Google Workspace mailbox</span><input type="email" value={mailbox} placeholder="invoices@company.com" onChange={event => setMailbox(event.target.value)} /></label><label className="field"><span>Gmail label</span><input value={folderId} placeholder="INBOX" onChange={event => setFolderId(event.target.value)} /><small>Use a system or custom label ID.</small></label></div>
        <label className="field"><span>Email Capture Profile</span><select value={captureProfileId} onChange={event => setCaptureProfileId(event.target.value)}><option value="">Select profile</option>{captureProfiles.map(value => <option key={value.profileId} value={value.profileId}>{value.name}</option>)}</select><small>Original EML messages and supported attachments enter this governed Capture pipeline.</small></label>
        <div className="form-grid"><label className="field"><span>Polling interval (minutes)</span><input type="number" min={5} max={10080} value={intervalMinutes} onChange={event => setIntervalMinutes(Number(event.target.value))} /></label><label className="field"><span>Messages per run</span><input type="number" min={1} max={100} value={maximumMessagesPerRun} onChange={event => setMaximumMessagesPerRun(Number(event.target.value))} /></label></div>
        <div className="form-grid"><label className="field field--checkbox"><input type="checkbox" checked={captureOriginalMessage} onChange={event => setCaptureOriginalMessage(event.target.checked)} /><span>Capture original email (.eml)</span></label><label className="field field--checkbox"><input type="checkbox" checked={captureAttachments} onChange={event => setCaptureAttachments(event.target.checked)} /><span>Capture supported attachments</span></label></div>
        {captureAttachments && <label className="field field--checkbox"><input type="checkbox" checked={includeInlineAttachments} onChange={event => setIncludeInlineAttachments(event.target.checked)} /><span>Include inline image attachments</span></label>}
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Google OAuth</strong><small>The managed secret contains clientId, clientSecret, and refreshToken with Gmail read-only access.</small></span></div>
      </section>}
      {provider.providerCode === 'microsoft-365' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>SharePoint / OneDrive drive ID</span><input value={driveId} placeholder="Drive ID from Microsoft Graph" onChange={event => setDriveId(event.target.value)} /></label><label className="field"><span>Folder item ID</span><input value={folderItemId} placeholder="root" onChange={event => setFolderItemId(event.target.value)} /></label></div>
        <label className="field"><span>File Capture Profile</span><select value={captureProfileId} onChange={event => setCaptureProfileId(event.target.value)}><option value="">Select profile</option>{captureProfiles.map(value => <option key={value.profileId} value={value.profileId}>{value.name}</option>)}</select><small>Supported library files enter the same governed Capture, workflow, and review pipeline.</small></label>
        <div className="form-grid"><label className="field"><span>Polling interval (minutes)</span><input type="number" min={5} max={10080} value={intervalMinutes} onChange={event => setIntervalMinutes(Number(event.target.value))} /></label><label className="field"><span>Items per run</span><input type="number" min={1} max={200} value={maximumItemsPerRun} onChange={event => setMaximumItemsPerRun(Number(event.target.value))} /></label></div>
      </section>}
      {provider.providerCode === 'microsoft-teams' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Microsoft Team ID</span><input value={teamsTeamId} placeholder="Team GUID" onChange={event => setTeamsTeamId(event.target.value)} /></label><label className="field"><span>Channel ID</span><input value={teamsChannelId} placeholder="19:...@thread.tacv2" onChange={event => setTeamsChannelId(event.target.value)} /></label></div>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={teamsContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setTeamsContentverseBaseUri(event.target.value)} /><small>Teams cards contain a secure link only. Users must still authenticate and have Contentverse document access.</small></label>
        <div className="form-grid"><label className="field"><span>Delivery interval (minutes)</span><input type="number" min={1} max={1440} value={teamsDeliveryInterval} onChange={event => setTeamsDeliveryInterval(Number(event.target.value))} /></label><label className="field"><span>Events per run</span><input type="number" min={1} max={100} value={teamsMaximumEvents} onChange={event => setTeamsMaximumEvents(Number(event.target.value))} /></label></div>
        <div className="integration-choice-group"><strong>Workflow notifications</strong><div className="form-grid">{teamsEvents.map(([value, label]) => <label key={value} className="field field--checkbox"><input type="checkbox" checked={teamsEventTypes.includes(value)} onChange={event => setTeamsEventTypes(current => event.target.checked ? [...current, value] : current.filter(item => item !== value))} /><span>{label}</span></label>)}</div></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Microsoft Graph and Teams Workflow</strong><small>The managed secret contains tenantId, clientId, clientSecret, and workflowWebhookUrl. Graph is read-only for team/channel validation; the secret Teams Workflow URL receives limited Adaptive Cards.</small></span></div>
      </section>}
      {provider.providerCode === 'docusign' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>DocuSign account ID</span><input value={docuSignAccountId} placeholder="Account GUID" onChange={event => setDocuSignAccountId(event.target.value)} /></label><label className="field"><span>Status polling (minutes)</span><input type="number" min={1} max={1440} value={docuSignStatusPollMinutes} onChange={event => setDocuSignStatusPollMinutes(Number(event.target.value))} /></label></div>
        <label className="field"><span>DocuSign API base URL</span><input type="url" value={docuSignApiBaseUri} onChange={event => setDocuSignApiBaseUri(event.target.value)} /><small>Use demo.docusign.net for development or your production DocuSign API host.</small></label>
        <label className="field"><span>DocuSign OAuth base URL</span><input type="url" value={docuSignOAuthBaseUri} onChange={event => setDocuSignOAuthBaseUri(event.target.value)} /><small>The managed credential contains the integration key, impersonated user, RSA key, and Connect HMAC secret.</small></label>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Connect webhook</strong><small>Configure DocuSign Connect to POST envelope events to /api/integrations/docusign/connect/{connection?.connectionId || 'CONNECTION_ID'}.</small></span></div>
      </section>}
      {provider.providerCode === 'adobe-sign' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Adobe Sign API base URL</span><input type="url" value={adobeSignApiBaseUri} onChange={event => setAdobeSignApiBaseUri(event.target.value)} /><small>Use the regional API access point assigned to your Acrobat Sign account.</small></label><label className="field"><span>Status polling (minutes)</span><input type="number" min={1} max={1440} value={adobeSignStatusPollMinutes} onChange={event => setAdobeSignStatusPollMinutes(Number(event.target.value))} /></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Adobe OAuth and webhook</strong><small>The managed secret contains clientId, clientSecret, and refreshToken. Configure Acrobat Sign to send agreement events to /api/integrations/adobe-sign/webhook/{connection?.connectionId || 'CONNECTION_ID'}.</small></span></div>
      </section>}
      {provider.providerCode === 'salesforce' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Salesforce environment</span><select value={salesforceLoginBaseUri} onChange={event => setSalesforceLoginBaseUri(event.target.value)}><option value="https://login.salesforce.com">Production</option><option value="https://test.salesforce.com">Sandbox</option></select></label><label className="field"><span>REST API version</span><input value={salesforceApiVersion} placeholder="v65.0" onChange={event => setSalesforceApiVersion(event.target.value)} /></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Connected app</strong><small>The managed secret must contain clientId and clientSecret for a Salesforce connected app with the client-credentials flow and ContentVersion access.</small></span></div>
      </section>}
      {provider.providerCode === 'hubspot' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>HubSpot API URL</span><select value={hubSpotApiBaseUri} onChange={event => setHubSpotApiBaseUri(event.target.value)}><option value="https://api.hubapi.com">api.hubapi.com</option><option value="https://api.hubspot.com">api.hubspot.com</option></select></label><label className="field"><span>CRM API version</span><input value={hubSpotApiVersion} placeholder="2026-03" onChange={event => setHubSpotApiVersion(event.target.value)} /></label></div>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={hubSpotContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setHubSpotContentverseBaseUri(event.target.value)} /><small>HubSpot notes receive governed links to Contentverse; document bytes remain in Contentverse.</small></label>
        <label className="field"><span>HubSpot account ID</span><input inputMode="numeric" value={hubSpotPortalId} placeholder="12345678" onChange={event => setHubSpotPortalId(event.target.value.replace(/\D/g, ''))} /><small>Used with HubSpot's signed portalId to route the shared app card and webhooks to this tenant.</small></label>
        <div className="form-grid"><label className="field field--checkbox"><input type="checkbox" checked={hubSpotAppCardEnabled} onChange={event => setHubSpotAppCardEnabled(event.target.checked)} /><span>Show governed documents in HubSpot app card</span></label><label className="field field--checkbox"><input type="checkbox" checked={hubSpotSynchronizeStatus} onChange={event => setHubSpotSynchronizeStatus(event.target.checked)} /><span>Synchronize workflow status to HubSpot</span></label></div>
        {hubSpotSynchronizeStatus && <label className="field"><span>Status synchronization interval (minutes)</span><input type="number" min={1} max={1440} value={hubSpotStatusSyncMinutes} onChange={event => setHubSpotStatusSyncMinutes(Number(event.target.value))} /></label>}
        <label className="field field--checkbox"><input type="checkbox" checked={hubSpotStartWorkflow} onChange={event => setHubSpotStartWorkflow(event.target.checked)} /><span>Start assigned Contentverse workflow from Deal and Ticket changes</span></label>
        {hubSpotStartWorkflow && <div className="form-grid"><label className="field"><span>Deal trigger property</span><input value={hubSpotDealTriggerProperty} onChange={event => setHubSpotDealTriggerProperty(event.target.value)} /><small>HubSpot internal property name</small></label><label className="field"><span>Ticket trigger property</span><input value={hubSpotTicketTriggerProperty} onChange={event => setHubSpotTicketTriggerProperty(event.target.value)} /><small>HubSpot internal property name</small></label></div>}
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>HubSpot native app</strong><small>Configure the 2026.03 app card and signed webhook for /api/integrations/hubspot/card and /api/integrations/hubspot/webhook. Signed portalId metadata selects this tenant.</small></span></div>
      </section>}
      {provider.providerCode === 'sap' && <section className="integration-provider-fields">
        <label className="field"><span>SAP attachment service base URL</span><input type="url" value={sapServiceBaseUri} placeholder="https://sap.example.com/sap/opu/odata/sap/API_CV_ATTACHMENT_SRV" onChange={event => setSapServiceBaseUri(event.target.value)} /><small>HTTPS SAP Gateway OData URL. Credentials stay in the managed secret provider.</small></label>
        <label className="field"><span>Attachment entity path</span><input value={sapAttachmentEntityPath} placeholder="AttachmentContentSet" onChange={event => setSapAttachmentEntityPath(event.target.value)} /></label>
        <div className="form-grid"><label className="field"><span>Supplier invoice mapping</span><input value={sapSupplierInvoiceType} onChange={event => setSapSupplierInvoiceType(event.target.value)} /></label><label className="field"><span>Purchase order mapping</span><input value={sapPurchaseOrderType} onChange={event => setSapPurchaseOrderType(event.target.value)} /></label></div>
        <div className="form-grid"><label className="field"><span>Business partner mapping</span><input value={sapBusinessPartnerType} onChange={event => setSapBusinessPartnerType(event.target.value)} /></label><label className="field"><span>Material document mapping</span><input value={sapMaterialDocumentType} onChange={event => setSapMaterialDocumentType(event.target.value)} /></label></div>
      </section>}
      {provider.providerCode === 'quickbooks-online' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>QuickBooks environment</span><select value={quickBooksApiBaseUri} onChange={event => setQuickBooksApiBaseUri(event.target.value)}><option value="https://quickbooks.api.intuit.com">Production</option><option value="https://sandbox-quickbooks.api.intuit.com">Sandbox</option></select></label><label className="field"><span>QuickBooks company ID</span><input inputMode="numeric" value={quickBooksRealmId} onChange={event => setQuickBooksRealmId(event.target.value.replace(/\D/g, ''))} /></label></div>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={quickBooksContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setQuickBooksContentverseBaseUri(event.target.value)} /><small>The bill receives a governed Contentverse link; the source document stays in Contentverse.</small></label>
        <div className="form-grid"><label className="field"><span>Payment status sync (minutes)</span><input type="number" min={1} max={1440} value={quickBooksStatusSyncMinutes} onChange={event => setQuickBooksStatusSyncMinutes(Number(event.target.value))} /></label><label className="field"><span>Approved outcomes</span><input value={quickBooksApprovedOutcomes} placeholder="Approved" onChange={event => setQuickBooksApprovedOutcomes(event.target.value)} /><small>Comma-separated final workflow outcomes.</small></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Accounting only</strong><small>The managed secret uses the QuickBooks Online Accounting scope. Contentverse never requests QuickBooks Payments access.</small></span></div>
      </section>}
      {provider.providerCode === 'business-central' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Microsoft Entra tenant ID</span><input value={businessCentralTenantId} placeholder="Tenant GUID" onChange={event => setBusinessCentralTenantId(event.target.value)} /></label><label className="field"><span>Business Central environment</span><input value={businessCentralEnvironment} placeholder="Production" onChange={event => setBusinessCentralEnvironment(event.target.value)} /></label></div>
        <label className="field"><span>Business Central company ID</span><input value={businessCentralCompanyId} placeholder="Company GUID" onChange={event => setBusinessCentralCompanyId(event.target.value)} /><small>Use the company id returned by the Business Central v2.0 companies endpoint.</small></label>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={businessCentralContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setBusinessCentralContentverseBaseUri(event.target.value)} /><small>A comment line on the purchase invoice links back to the governed document.</small></label>
        <div className="form-grid"><label className="field"><span>Payment status sync (minutes)</span><input type="number" min={1} max={1440} value={businessCentralStatusSyncMinutes} onChange={event => setBusinessCentralStatusSyncMinutes(Number(event.target.value))} /></label><label className="field"><span>Approved outcomes</span><input value={businessCentralApprovedOutcomes} placeholder="Approved" onChange={event => setBusinessCentralApprovedOutcomes(event.target.value)} /><small>Comma-separated final workflow outcomes.</small></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Microsoft Entra application</strong><small>The managed secret contains clientId and clientSecret. Grant Business Central API application permissions and company access. Payment execution remains in Business Central.</small></span></div>
      </section>}
      {provider.providerCode === 'netsuite' && <section className="integration-provider-fields">
        <label className="field"><span>NetSuite account ID</span><input value={netSuiteAccountId} placeholder="1234567 or 1234567_SB1" onChange={event => setNetSuiteAccountId(event.target.value.toUpperCase())} /><small>Use the account ID shown in NetSuite Company Information; sandbox suffixes such as _SB1 are supported.</small></label>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={netSuiteContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setNetSuiteContentverseBaseUri(event.target.value)} /><small>The vendor bill memo receives a governed Contentverse link; the source document stays in Contentverse.</small></label>
        <div className="form-grid"><label className="field"><span>Payment status sync (minutes)</span><input type="number" min={1} max={1440} value={netSuiteStatusSyncMinutes} onChange={event => setNetSuiteStatusSyncMinutes(Number(event.target.value))} /></label><label className="field"><span>Approved outcomes</span><input value={netSuiteApprovedOutcomes} placeholder="Approved" onChange={event => setNetSuiteApprovedOutcomes(event.target.value)} /><small>Comma-separated final workflow outcomes.</small></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>OAuth 2.0 machine-to-machine</strong><small>The managed secret contains clientId, certificateId, and privateKeyPem. Enable REST Web Services and map the certificate in NetSuite. Contentverse creates approved vendor bills and synchronizes payment state; payment execution remains in NetSuite.</small></span></div>
      </section>}
      {provider.providerCode === 'xero' && <section className="integration-provider-fields">
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={xeroContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setXeroContentverseBaseUri(event.target.value)} /><small>The Xero bill receives a governed URL; document bytes remain in Contentverse.</small></label>
        <div className="form-grid"><label className="field"><span>Payment status sync (minutes)</span><input type="number" min={1} max={1440} value={xeroStatusSyncMinutes} onChange={event => setXeroStatusSyncMinutes(Number(event.target.value))} /></label><label className="field"><span>Line amount type</span><select value={xeroLineAmountType} onChange={event => setXeroLineAmountType(event.target.value)}><option value="Inclusive">Tax inclusive</option><option value="Exclusive">Tax exclusive</option><option value="NoTax">No tax</option></select></label></div>
        <label className="field"><span>Approved outcomes</span><input value={xeroApprovedOutcomes} placeholder="Approved" onChange={event => setXeroApprovedOutcomes(event.target.value)} /><small>Comma-separated final workflow outcomes.</small></label>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Xero Custom Connection</strong><small>The managed secret contains clientId and clientSecret. Authorize one Xero organisation with accounting.invoices, accounting.contacts.read, and accounting.settings.read. Contentverse creates approved ACCPAY bills and synchronizes status; payment remains in Xero.</small></span></div>
      </section>}
      {provider.providerCode === 'sage-intacct' && <section className="integration-provider-fields">
        <div className="form-grid"><label className="field"><span>Company ID</span><input value={sageCompanyId} onChange={event => setSageCompanyId(event.target.value)} /></label><label className="field"><span>Entity ID <small>Optional</small></span><input value={sageEntityId} onChange={event => setSageEntityId(event.target.value)} /></label></div>
        <label className="field"><span>Posting location ID</span><input value={sageLocationId} onChange={event => setSageLocationId(event.target.value)} /><small>Required on AP bill lines for multi-entity companies; use the applicable top-level location for standalone configurations.</small></label>
        <label className="field"><span>Public Contentverse base URL</span><input type="url" value={sageContentverseBaseUri} placeholder="https://contentverse.company.com" onChange={event => setSageContentverseBaseUri(event.target.value)} /></label>
        <div className="form-grid"><label className="field"><span>Payment status sync (minutes)</span><input type="number" min={1} max={1440} value={sageStatusSyncMinutes} onChange={event => setSageStatusSyncMinutes(Number(event.target.value))} /></label><label className="field"><span>Approved outcomes</span><input value={sageApprovedOutcomes} onChange={event => setSageApprovedOutcomes(event.target.value)} /></label></div>
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Sage Intacct Web Services</strong><small>The managed secret contains senderId, senderPassword, userId, and userPassword. Authorize the sender and use a least-privilege Web Services user. Payments remain in Sage Intacct.</small></span></div>
      </section>}
      {provider.providerCode === 'power-automate' && <section className="integration-provider-fields">
        <div className="integration-build-notice"><Workflow size={16} /><span><strong>Managed trigger credential</strong><small>The selected secret contains webhookUrl, signatureSecret, and optional actionSecret. The signed Power Automate URL is never stored in this connection.</small></span></div>
        <div className="form-grid"><label className="field"><span>Delivery interval (minutes)</span><input type="number" min={1} max={1440} value={powerAutomateInterval} onChange={event => setPowerAutomateInterval(Number(event.target.value))} /></label><label className="field"><span>Events per run</span><input type="number" min={1} max={100} value={powerAutomateMaximum} onChange={event => setPowerAutomateMaximum(Number(event.target.value))} /></label></div>
        <label className="field"><span>Contentverse base URL <small>Required for document-link action</small></span><input type="url" value={powerAutomateBaseUri} placeholder="https://contentverse.company.com" onChange={event => setPowerAutomateBaseUri(event.target.value)} /></label>
        <div className="integration-choice-group"><strong>Event triggers</strong><div className="form-grid">{powerAutomateEvents.map(([value, label]) => <label key={value} className="field field--checkbox"><input type="checkbox" checked={powerAutomateEventTypes.includes(value)} onChange={event => setPowerAutomateEventTypes(current => event.target.checked ? [...current, value] : current.filter(item => item !== value))} /><span>{label}</span></label>)}</div></div>
        <label className="field field--checkbox"><input type="checkbox" checked={powerAutomateIncludeMetadata} onChange={event => setPowerAutomateIncludeMetadata(event.target.checked)} /><span>Include event metadata in outbound payloads</span></label>
        <div className="integration-choice-group"><strong>Governed actions</strong><div className="form-grid">{powerAutomateActions.map(([value, label]) => <label key={value} className="field field--checkbox"><input type="checkbox" checked={powerAutomateActionsEnabled.includes(value)} onChange={event => setPowerAutomateActionsEnabled(current => event.target.checked ? [...current, value] : current.filter(item => item !== value))} /><span>{label}</span></label>)}</div></div>
        {connection && <div className="integration-build-notice"><Workflow size={16} /><span><strong>Action endpoint</strong><small>/api/integrations/power-automate/{connection.tenantId}/{connection.connectionId}/actions/ACTION — send the actionSecret as a Bearer token.</small></span></div>}
      </section>}
      {provider.availability !== 'Available' && <div className="integration-build-notice"><Workflow size={16} /><span><strong>Provider worker in build</strong><small>You can prepare this connection, but activation remains blocked until the provider worker is deployed.</small></span></div>}
      {(validation || error) && <p className="form-error">{validation || error}</p>}
      <div className="dialog__actions">{connection && ['email-ingestion', 'gmail-ingestion', 'microsoft-365', 'microsoft-teams', 'adobe-sign', 'salesforce', 'hubspot', 'sap', 'power-automate', 'quickbooks-online', 'business-central', 'netsuite', 'xero', 'sage-intacct'].includes(provider.providerCode) && <button type="button" className="button" disabled={testing} onClick={() => onTest(connection.connectionId)}><TestTube2 size={15} />{testing ? 'Testing...' : 'Test'}</button>}{connection && ['email-ingestion', 'gmail-ingestion', 'microsoft-365', 'microsoft-teams', 'power-automate'].includes(provider.providerCode) && <button type="button" className="button" disabled={running} onClick={() => onRun(connection.connectionId)}><Play size={15} />{running ? 'Queuing...' : 'Run now'}</button>}<Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button type="submit" className="button button--primary" disabled={saving}><Save size={15} />{saving ? 'Saving...' : 'Save connection'}</button></div>
    </form>}
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function Status({ value }: { value: IntegrationConnectionStatus }) {
  const tone = value === 'Active' ? 'success' : value === 'NeedsAttention' ? 'danger' : value === 'Draft' ? 'info' : 'neutral'
  return <i className={`status status--${tone}`}>{statusLabel(value)}</i>
}
function statusLabel(value: IntegrationConnectionStatus) { return value === 'NeedsAttention' ? 'Needs attention' : value }
function availabilityLabel(value: IntegrationProviderDescriptor['availability']) { return value === 'InBuild' ? 'In build' : value }
function splitWords(value: string) { return value.replace(/([a-z])([A-Z0-9])/g, '$1 $2').replace('OAuth2', 'OAuth 2.0') }
function formatDate(value?: string) { return value ? new Date(value).toLocaleString() : 'Not yet' }
function formatDuration(startedAt: string, completedAt?: string) {
  if (!completedAt) return 'In progress'
  const seconds = Math.max(0, Math.round((new Date(completedAt).getTime() - new Date(startedAt).getTime()) / 1000))
  return seconds < 60 ? `${seconds}s` : `${Math.floor(seconds / 60)}m ${seconds % 60}s`
}
function groupProviders(values: IntegrationProviderDescriptor[]) {
  const groups = new Map<string, IntegrationProviderDescriptor[]>()
  for (const value of values) groups.set(value.category, [...(groups.get(value.category) || []), value])
  return [...groups.entries()]
}
function providerIcon(code: string) {
  if (code === 'cloud-storage') return Cloud
  if (code === 'email-ingestion' || code === 'microsoft-365' || code === 'microsoft-teams') return Mail
  if (code === 'docusign' || code === 'adobe-sign') return FileCheck2
  if (code === 'salesforce' || code === 'hubspot' || code === 'sap' || code === 'quickbooks-online' || code === 'business-central' || code === 'netsuite' || code === 'xero' || code === 'sage-intacct') return Database
  return Workflow
}
