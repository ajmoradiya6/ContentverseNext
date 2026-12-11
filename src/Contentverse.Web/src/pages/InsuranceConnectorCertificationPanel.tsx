import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, Check, FlaskConical, Plus, Save, ShieldCheck, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type {
  InsuranceConnectorAdapter,
  InsuranceConnectorCertificationEvent,
  InsuranceConnectorComplianceAssessment,
  InsuranceConnectorConformanceEvent,
  InsuranceConnectorConformanceSession,
  InsuranceConnectorContractDescriptor,
  IntegrationConnection,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type AdapterDraft = {
  adapterId: string
  connectionId: string
  adapterCode: string
  adapterVersion: string
  customerSystemProfile: string
  connectorSubject: string
  supportedOperations: string[]
  expectedVersion?: number
}

type LifecycleAction = {
  kind: 'activate' | 'suspend'
  adapter: InsuranceConnectorAdapter
}

export function InsuranceConnectorCertificationPanel({ connections }: { connections: IntegrationConnection[] }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState<AdapterDraft>()
  const [action, setAction] = useState<LifecycleAction>()
  const [historyAdapter, setHistoryAdapter] = useState<InsuranceConnectorAdapter>()
  const [selectedSession, setSelectedSession] = useState<InsuranceConnectorConformanceSession>()
  const contract = useQuery({
    queryKey: ['insurance-connector-contract'],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorContractDescriptor>(
      '/admin/integrations/insurance-connectors/contract', signal),
  })
  const adapters = useQuery({
    queryKey: ['insurance-connector-adapters', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorAdapter[]>(
      '/admin/integrations/insurance-connectors/adapters', signal),
  })
  const sessions = useQuery({
    queryKey: ['insurance-connector-conformance-sessions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorConformanceSession[]>(
      '/admin/integrations/insurance-connectors/conformance-sessions?limit=50', signal),
  })
  const compliance = useQuery({
    queryKey: ['insurance-connector-compliance-assessments', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorComplianceAssessment[]>(
      '/admin/integrations/insurance-connectors/adapters/compliance-assessments', signal),
  })
  const certificationEvents = useQuery({
    queryKey: ['insurance-connector-certification-events', historyAdapter?.adapterId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorCertificationEvent[]>(
      `/admin/integrations/insurance-connectors/adapters/${historyAdapter!.adapterId}/events`, signal),
    enabled: Boolean(historyAdapter),
  })
  const conformanceEvents = useQuery({
    queryKey: ['insurance-connector-conformance-events', selectedSession?.sessionId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceConnectorConformanceEvent[]>(
      `/admin/integrations/insurance-connectors/conformance-sessions/${selectedSession!.sessionId}/events`, signal),
    enabled: Boolean(selectedSession),
  })
  const refresh = async () => Promise.all([
    queryClient.invalidateQueries({ queryKey: ['insurance-connector-adapters'] }),
    queryClient.invalidateQueries({ queryKey: ['insurance-connector-compliance-assessments'] }),
    queryClient.invalidateQueries({ queryKey: ['insurance-connector-conformance-sessions'] }),
    queryClient.invalidateQueries({ queryKey: ['insurance-connector-certification-events'] }),
    queryClient.invalidateQueries({ queryKey: ['insurance-connector-conformance-events'] }),
  ])
  const save = useMutation({
    mutationFn: (value: AdapterDraft) => workspace.api.putJson<InsuranceConnectorAdapter>(
      `/admin/integrations/insurance-connectors/adapters/${value.adapterId}`, {
        connectionId: value.connectionId,
        adapterCode: value.adapterCode,
        adapterVersion: value.adapterVersion,
        customerSystemProfile: value.customerSystemProfile,
        connectorSubject: value.connectorSubject,
        supportedOperations: value.supportedOperations,
        expectedVersion: value.expectedVersion,
      }),
    onSuccess: async () => { setDraft(undefined); await refresh() },
  })
  const start = useMutation({
    mutationFn: (value: InsuranceConnectorAdapter) => workspace.api.postJson<InsuranceConnectorConformanceSession>(
      `/admin/integrations/insurance-connectors/adapters/${value.adapterId}/conformance-sessions`,
      { expectedAdapterVersion: value.version, maximumAttempts: 3 }),
    onSuccess: refresh,
  })
  const certify = useMutation({
    mutationFn: ({ adapter, session }: { adapter: InsuranceConnectorAdapter; session: InsuranceConnectorConformanceSession }) =>
      workspace.api.postJson<InsuranceConnectorAdapter>(
        `/admin/integrations/insurance-connectors/adapters/${adapter.adapterId}/certify`,
        { conformanceSessionId: session.sessionId, expectedVersion: adapter.version }),
    onSuccess: refresh,
  })
  const cancel = useMutation({
    mutationFn: (value: InsuranceConnectorConformanceSession) => workspace.api.postJson<InsuranceConnectorConformanceSession>(
      `/admin/integrations/insurance-connectors/conformance-sessions/${value.sessionId}/cancel`,
      { expectedVersion: value.version }),
    onSuccess: refresh,
  })

  const sessionsByAdapter = useMemo(() => {
    const result = new Map<string, InsuranceConnectorConformanceSession[]>()
    for (const session of sessions.data || []) {
      const values = result.get(session.adapterId) || []
      values.push(session)
      result.set(session.adapterId, values)
    }
    return result
  }, [sessions.data])
  const complianceByAdapter = useMemo(() => new Map(
    (compliance.data || []).map(value => [value.adapterId, value])), [compliance.data])
  const connectionNames = useMemo(() => new Map(connections.map(value => [
    value.connectionId, `${value.displayName} (${value.status})`,
  ])), [connections])
  const connectionVersions = useMemo(() => new Map(connections.map(value => [
    value.connectionId, value.version,
  ])), [connections])
  const loading = contract.isLoading || adapters.isLoading || sessions.isLoading || compliance.isLoading
  const error = contract.error || adapters.error || sessions.error || compliance.error

  const edit = (adapter?: InsuranceConnectorAdapter) => setDraft(adapter ? {
    adapterId: adapter.adapterId,
    connectionId: adapter.connectionId,
    adapterCode: adapter.adapterCode,
    adapterVersion: adapter.adapterVersion,
    customerSystemProfile: adapter.customerSystemProfile,
    connectorSubject: adapter.connectorSubject || '',
    supportedOperations: [...adapter.supportedOperations],
    expectedVersion: adapter.version,
  } : {
    adapterId: crypto.randomUUID(),
    connectionId: connections.find(value => value.status === 'Active')?.connectionId || '',
    adapterCode: '',
    adapterVersion: '1.0.0',
    customerSystemProfile: '',
    connectorSubject: '',
    supportedOperations: [...(contract.data?.requiredCoreOperations || [])],
  })

  return <div className="insurance-adapter-admin">
    <section className="admin-panel insurance-policy-intro">
      <span><ShieldCheck size={20} /></span><div><strong>Certified insurer adapters</strong><p>Prove each tenant adapter against the canonical contract in the insurer's non-production sandbox. Certification validates schemas, replay safety, sensitive-output controls, and the exact adapter version; insurer business rules remain governed separately under Claim policies.</p></div>
      <button className="button button--primary" disabled={!contract.data || !connections.length} onClick={() => edit()}><Plus size={14} />New adapter</button>
    </section>

    {contract.data && <section className="admin-panel insurance-contract-summary">
      <div><small>Canonical contract</small><strong>{contract.data.contractVersion}</strong></div>
      <div><small>Conformance suite</small><strong>{contract.data.conformanceSuiteVersion}</strong></div>
      <div><small>Required core operations</small><strong>{contract.data.requiredCoreOperations.length}</strong></div>
      <div><small>Available operations</small><strong>{contract.data.operations.length}</strong></div>
      <div><small>Canonical payloads</small><a href={contract.data.schemaCatalog} target="_blank" rel="noreferrer">JSON Schema 2020-12</a></div>
    </section>}
    {loading && <section className="admin-panel admin-empty"><strong>Loading adapter certification</strong><span>Reading manifests, contract, and sandbox evidence.</span></section>}
    {error && <section className="admin-panel admin-empty"><strong>Adapter certification is unavailable</strong><span>{error.message}</span></section>}
    {!loading && !error && !adapters.data?.length && <section className="admin-panel admin-empty"><strong>No insurer adapters</strong><span>Create a manifest for an active integration connection, then run the customer sandbox conformance suite.</span></section>}

    {adapters.data?.map(adapter => {
      const adapterSessions = sessionsByAdapter.get(adapter.adapterId) || []
      const assessment = complianceByAdapter.get(adapter.adapterId)
      const currentConnectionVersion = connectionVersions.get(adapter.connectionId)
      const activeSession = adapterSessions.find(value => value.status === 'Pending' || value.status === 'Running')
      const passedSession = adapterSessions.find(value => value.status === 'Succeeded' && value.attestation
        && value.contractVersion === contract.data?.contractVersion
        && value.conformanceSuiteVersion === contract.data?.conformanceSuiteVersion
        && value.connectionVersion === currentConnectionVersion
        && value.attestation.evidence.connectionVersion === currentConnectionVersion)
      const expiry = adapter.certificationExpiresAt ? new Date(adapter.certificationExpiresAt) : undefined
      const suiteCurrent = adapter.contractVersion === contract.data?.contractVersion
        && adapter.conformanceSuiteVersion === contract.data?.conformanceSuiteVersion
      const configurationCurrent = adapter.certifiedConnectionVersion === currentConnectionVersion
      const certificationCurrent = Boolean(expiry && expiry.getTime() > Date.now() && suiteCurrent && configurationCurrent)
      const displayStatus = adapter.status === 'Active' && !configurationCurrent ? 'ConfigurationChanged'
        : adapter.status === 'Active' && !suiteCurrent ? 'Outdated'
        : adapter.status === 'Active' && !certificationCurrent ? 'Expired' : adapter.status
      return <section className="admin-panel insurance-adapter-card" key={adapter.adapterId}>
        <header><div><strong>{adapter.customerSystemProfile}</strong><code>{adapter.adapterCode}@{adapter.adapterVersion}</code></div><Status value={displayStatus} /></header>
        <div className="insurance-adapter-card__body">
          <div><small>Connection</small><strong>{connectionNames.get(adapter.connectionId) || adapter.connectionId}</strong></div>
          <div><small>Connector identity</small><strong>{adapter.connectorSubject || 'Not configured'}</strong></div>
          <div><small>Contract coverage</small><strong>{adapter.certifiedOperations.length}/{adapter.supportedOperations.length} certified</strong></div>
          <div><small>Certification</small><strong>{adapter.certificationExpiresAt ? `${certificationCurrent ? 'Valid until' : 'Expired'} ${formatDate(adapter.certificationExpiresAt)}` : 'Not certified'}</strong></div>
          <div><small>Financial actions</small><strong>{adapter.financialActionsEnabled ? `Enabled · ${adapter.businessApprovalReference}` : 'Disabled'}</strong></div>
        </div>
        <div className="insurance-adapter-operations" aria-label="Supported canonical operations">
          {adapter.supportedOperations.map(operation => <code key={operation} className={adapter.certifiedOperations.includes(operation) ? 'is-certified' : ''}>{operation}</code>)}
        </div>
        {assessment && <p className={`insurance-adapter-progress${assessment.runtimeEligible ? '' : ' form-error'}`}><ShieldCheck size={14} />Compliance assessment: {splitWords(assessment.complianceState)}{assessment.issueCodes.length ? ` · ${assessment.issueCodes.map(splitWords).join(' · ')}` : ''}. Runtime {assessment.runtimeEligible ? 'eligible' : 'blocked'}{assessment.supportsFinancialActions ? ` · financial action ${assessment.financialActionsEligible ? 'eligible' : 'disabled'}` : ''}.</p>}
        {activeSession && <p className="insurance-adapter-progress"><FlaskConical size={14} />Sandbox session {splitWords(activeSession.status)}: {activeSession.succeededJobs}/{activeSession.totalJobs} jobs passed.</p>}
        <footer>
          <button className="button button--small" onClick={() => setHistoryAdapter(adapter)}>Certification history</button>
          {adapter.status !== 'Active' && <button className="button button--small" onClick={() => edit(adapter)}>Edit manifest</button>}
          <button className="button button--small" disabled={Boolean(activeSession) || start.isPending} onClick={() => start.mutate(adapter)}><FlaskConical size={13} />Run sandbox suite</button>
          {adapter.status !== 'Revoked' && passedSession && passedSession.attestation
            && new Date(passedSession.attestation.evidence.issuedAt).getTime() >= new Date(adapter.updatedAt).getTime()
            && <button className="button button--primary button--small" disabled={certify.isPending} onClick={() => certify.mutate({ adapter, session: passedSession })}><Check size={13} />{adapter.status === 'Active' ? 'Renew certification' : 'Certify evidence'}</button>}
          {adapter.status === 'Certified' && certificationCurrent && <button className="button button--primary button--small" onClick={() => setAction({ kind: 'activate', adapter })}><ShieldCheck size={13} />Activate</button>}
          {adapter.status === 'Active' && <button className="button button--danger-link button--small" onClick={() => setAction({ kind: 'suspend', adapter })}><Ban size={13} />Suspend</button>}
        </footer>
      </section>
    })}

    <section className="admin-panel insurance-conformance-history">
      <header><div><strong>Customer sandbox sessions</strong><small>Evidence is signed only after every declared operation and mutation replay passes.</small></div><i>{sessions.data?.length || 0}</i></header>
      {sessions.data?.map(session => <div key={session.sessionId}>
        <span><strong>{session.customerSystemProfile}</strong><small>{session.adapterCode}@{session.adapterVersion} · {formatDate(session.createdAt)}</small></span>
        <span>{session.succeededJobs}/{session.totalJobs} passed{session.failedJobs ? ` · ${session.failedJobs} failed` : ''}</span>
        <Status value={session.status} />
        <span>{session.attestation ? <code title={session.attestation.evidenceSha256}>{session.attestation.evidenceSha256.slice(0, 12)}…</code> : session.failureCode || 'Awaiting evidence'}</span>
        <span className="insurance-conformance-history__actions">
          <button className="button button--small" onClick={() => setSelectedSession(session)}>Details</button>
          {(session.status === 'Pending' || session.status === 'Running' || session.status === 'NeedsAttention') && <button className="button button--small" disabled={cancel.isPending} onClick={() => cancel.mutate(session)}>Cancel</button>}
        </span>
      </div>)}
      {!sessions.isLoading && !sessions.data?.length && <p className="field-empty">No sandbox conformance sessions have been started.</p>}
    </section>

    {(start.error || certify.error || cancel.error) && <p className="form-error">{(start.error || certify.error || cancel.error)?.message}</p>}
    <AdapterEditor draft={draft} contract={contract.data} connections={connections} saving={save.isPending}
      error={save.error?.message} onChange={setDraft} onClose={() => { setDraft(undefined); save.reset() }} onSave={() => draft && save.mutate(draft)} />
    <LifecycleDialog action={action} onClose={() => setAction(undefined)} onSaved={async () => { setAction(undefined); await refresh() }} />
    <CertificationHistoryDialog adapter={historyAdapter} events={certificationEvents.data || []}
      loading={certificationEvents.isLoading} error={certificationEvents.error?.message}
      onClose={() => setHistoryAdapter(undefined)} />
    <ConformanceSessionDetailsDialog session={selectedSession} events={conformanceEvents.data || []}
      loading={conformanceEvents.isLoading} error={conformanceEvents.error?.message}
      onClose={() => setSelectedSession(undefined)} />
  </div>
}

function AdapterEditor({ draft, contract, connections, saving, error, onChange, onClose, onSave }: {
  draft?: AdapterDraft
  contract?: InsuranceConnectorContractDescriptor
  connections: IntegrationConnection[]
  saving: boolean
  error?: string
  onChange: (value: AdapterDraft) => void
  onClose: () => void
  onSave: () => void
}) {
  const required = new Set(contract?.requiredCoreOperations || [])
  const valid = Boolean(draft?.connectionId && draft.adapterCode && /^\d+\.\d+\.\d+$/.test(draft.adapterVersion)
    && draft.customerSystemProfile.trim() && draft.connectorSubject.trim()
    && contract?.requiredCoreOperations.every(value => draft.supportedOperations.includes(value)))
  const update = (changes: Partial<AdapterDraft>) => draft && onChange({ ...draft, ...changes })
  const toggle = (operation: string, checked: boolean) => draft && update({ supportedOperations: checked
    ? [...new Set([...draft.supportedOperations, operation])]
    : draft.supportedOperations.filter(value => value !== operation) })
  return <Dialog.Root open={Boolean(draft)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog insurance-policy-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{draft?.expectedVersion ? 'Edit adapter manifest' : 'Create adapter manifest'}</Dialog.Title><Dialog.Description className="dialog__description">Bind one exact adapter version and customer system profile to the canonical insurer-neutral contract.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {draft && <div className="insurance-policy-form">
      <label className="field"><span>Integration connection</span><select value={draft.connectionId} disabled={Boolean(draft.expectedVersion)} onChange={event => update({ connectionId: event.target.value })}><option value="">Select an active connection</option>{connections.map(connection => <option key={connection.connectionId} value={connection.connectionId} disabled={connection.status !== 'Active'}>{connection.displayName} · {connection.providerCode} · {connection.status}</option>)}</select></label>
      <div className="insurance-policy-form__grid"><label className="field"><span>Adapter code</span><input value={draft.adapterCode} disabled={Boolean(draft.expectedVersion)} maxLength={80} placeholder="carrier.claims" onChange={event => update({ adapterCode: codeFrom(event.target.value) })} /></label><label className="field"><span>Adapter version</span><input value={draft.adapterVersion} maxLength={32} placeholder="1.0.0" onChange={event => update({ adapterVersion: event.target.value.trim() })} /></label></div>
      <label className="field"><span>Customer system profile</span><input value={draft.customerSystemProfile} maxLength={160} placeholder="Carrier Guidewire ClaimCenter sandbox" onChange={event => update({ customerSystemProfile: event.target.value })} /></label>
      <label className="field"><span>Dedicated connector identity subject</span><input value={draft.connectorSubject} maxLength={200} autoComplete="off" placeholder="OAuth subject for the non-human adapter worker" onChange={event => update({ connectorSubject: event.target.value.trim() })} /><small>Only this active canonical identity can claim or complete sandbox jobs. Do not use the tenant administrator who configures the adapter.</small></label>
      <fieldset><legend>Canonical operations</legend>{contract?.operations.map(operation => <label className="insurance-operation-choice" key={operation.operationCode}><input type="checkbox" checked={draft.supportedOperations.includes(operation.operationCode)} disabled={required.has(operation.operationCode)} onChange={event => toggle(operation.operationCode, event.target.checked)} /><span><strong>{operation.operationCode}</strong><small>{splitWords(operation.riskClass)}{operation.requiresIdempotencyKey ? ' · replay verified' : ''}{operation.requiresBusinessApproval ? ' · business approval required' : ''}</small></span></label>)}</fieldset>
      {error && <p className="form-error">{error}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!valid || saving} onClick={onSave}><Save size={14} />{saving ? 'Saving' : 'Save draft'}</button></div>
    </div>}
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function LifecycleDialog({ action, onClose, onSaved }: { action?: LifecycleAction; onClose: () => void; onSaved: () => Promise<void> }) {
  const workspace = useWorkspace()
  const [financial, setFinancial] = useState(false)
  const [reference, setReference] = useState('')
  const [reason, setReason] = useState('')
  useEffect(() => { setFinancial(false); setReference(''); setReason('') }, [action])
  const mutation = useMutation({
    mutationFn: async (value: LifecycleAction) => value.kind === 'activate'
      ? workspace.api.postJson<InsuranceConnectorAdapter>(`/admin/integrations/insurance-connectors/adapters/${value.adapter.adapterId}/activate`, { enableFinancialActions: financial, businessApprovalReference: financial ? reference.trim() : undefined, expectedVersion: value.adapter.version })
      : workspace.api.postJson<InsuranceConnectorAdapter>(`/admin/integrations/insurance-connectors/adapters/${value.adapter.adapterId}/suspend`, { reason: reason.trim(), expectedVersion: value.adapter.version }),
    onSuccess: onSaved,
  })
  const canSave = action?.kind === 'activate' ? (!financial || Boolean(reference.trim())) : Boolean(reason.trim())
  return <Dialog.Root open={Boolean(action)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{action?.kind === 'activate' ? 'Activate certified adapter?' : 'Suspend insurer adapter?'}</Dialog.Title><Dialog.Description className="dialog__description">{action?.kind === 'activate' ? 'Runtime execution will accept only certified operations for this exact adapter version and active connection.' : 'New runtime claims stop immediately; the signed certification evidence remains in history.'}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {action?.kind === 'activate' ? <><label className="check-row"><input type="checkbox" checked={financial} onChange={event => setFinancial(event.target.checked)} /><span>Enable irreversible approved-payment submission for this adapter.</span></label>{financial && <label className="field"><span>Insurer business approval reference</span><input value={reference} maxLength={200} onChange={event => setReference(event.target.value)} /><small>Technical certification alone cannot enable financial actions.</small></label>}</> : <label className="field"><span>Suspension reason</span><textarea value={reason} rows={3} maxLength={2000} onChange={event => setReason(event.target.value)} /></label>}
    {mutation.error && <p className="form-error">{mutation.error.message}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!canSave || mutation.isPending} onClick={() => action && mutation.mutate(action)}>{action?.kind === 'activate' ? <ShieldCheck size={14} /> : <Ban size={14} />}{mutation.isPending ? 'Saving' : action?.kind === 'activate' ? 'Activate adapter' : 'Suspend adapter'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function CertificationHistoryDialog({ adapter, events, loading, error, onClose }: {
  adapter?: InsuranceConnectorAdapter
  events: InsuranceConnectorCertificationEvent[]
  loading: boolean
  error?: string
  onClose: () => void
}) {
  return <Dialog.Root open={Boolean(adapter)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog insurance-certification-history-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Certification history</Dialog.Title><Dialog.Description className="dialog__description">Immutable tenant evidence for {adapter?.adapterCode}@{adapter?.adapterVersion}. Signatures remain server-managed; the ledger exposes only their evidence hash and signing-key identifier.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <div className="insurance-certification-events">
      {loading && <p className="field-empty">Loading certification evidence.</p>}
      {error && <p className="form-error">{error}</p>}
      {!loading && !error && events.map(event => <article key={event.eventId}>
        <header><Status value={event.eventType} /><time dateTime={event.occurredAt}>{formatDate(event.occurredAt)}</time></header>
        <div><span><small>Adapter</small><strong>{event.adapterCode}@{event.adapterVersion}</strong></span><span><small>System profile</small><strong>{event.customerSystemProfile}</strong></span><span><small>Contract / suite</small><strong>{event.contractVersion}{event.conformanceSuiteVersion ? ` / ${event.conformanceSuiteVersion}` : ''}</strong></span><span><small>Connection</small><strong>{event.connectionId}</strong></span><span><small>Tested connection version</small><strong>{event.certifiedConnectionVersion || 'Legacy event'}</strong></span><span><small>Certification expiry</small><strong>{event.certificationExpiresAt ? formatDate(event.certificationExpiresAt) : 'Not certified'}</strong></span><span><small>Actor</small><strong>{event.actorUserId}</strong></span><span><small>Financial actions</small><strong>{event.financialActionsEnabled ? 'Enabled' : 'Disabled'}</strong></span></div>
        {event.operationCodes.length > 0 && <p>{event.operationCodes.join(' · ')}</p>}
        {event.evidenceSha256 && <code title={event.evidenceSha256}>Evidence {event.evidenceSha256} · key {event.evidenceSigningKeyId || 'unavailable'}</code>}
        {event.businessApprovalReference && <p>Business approval: {event.businessApprovalReference}</p>}
        {event.reason && <p>Reason: {event.reason}</p>}
      </article>)}
      {!loading && !error && !events.length && <p className="field-empty">No certification lifecycle events are available.</p>}
    </div>
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Close</button></Dialog.Close></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function ConformanceSessionDetailsDialog({ session, events, loading, error, onClose }: {
  session?: InsuranceConnectorConformanceSession
  events: InsuranceConnectorConformanceEvent[]
  loading: boolean
  error?: string
  onClose: () => void
}) {
  const evidence = session?.attestation?.evidence
  return <Dialog.Root open={Boolean(session)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog insurance-conformance-details-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Sandbox conformance evidence</Dialog.Title><Dialog.Description className="dialog__description">Signed, point-in-time results for {session?.customerSystemProfile} · {session?.adapterCode}@{session?.adapterVersion}. Raw insurer payloads are not retained, and the server-managed signature is not displayed.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {session && <div className="insurance-conformance-summary">
      <span><small>Session status</small><Status value={session.status} /></span>
      <span><small>Contract / suite</small><strong>{session.contractVersion} / {session.conformanceSuiteVersion}</strong></span>
      <span><small>Connection version</small><strong>{session.connectionVersion}</strong></span>
      <span><small>Connector identity</small><strong>{session.connectorSubject}</strong></span>
      <span><small>Jobs</small><strong>{session.succeededJobs}/{session.totalJobs} passed{session.failedJobs ? ` · ${session.failedJobs} failed` : ''}</strong></span>
      <span><small>Completed</small><strong>{session.completedAt ? formatDate(session.completedAt) : 'Not completed'}</strong></span>
    </div>}
    {session?.attestation && <section className="insurance-conformance-attestation" aria-label="Signed evidence identity">
      <div><small>Evidence SHA-256</small><code title={session.attestation.evidenceSha256}>{session.attestation.evidenceSha256}</code></div>
      <div><small>Signing key</small><code>{session.attestation.signingKeyId}</code></div>
      <div><small>Tested connection version</small><strong>{evidence?.connectionVersion}</strong></div>
      <div><small>Issued</small><strong>{formatDate(evidence?.issuedAt)}</strong></div>
      <div><small>Expires</small><strong>{formatDate(evidence?.expiresAt)}</strong></div>
    </section>}
    <section className="insurance-conformance-scenarios" aria-labelledby="conformance-scenarios-title">
      <header><div><strong id="conformance-scenarios-title">Canonical operation results</strong><small>Every certified operation must validate its schema, replay behavior, and sensitive-output controls.</small></div><i>{evidence?.scenarios.length || 0}</i></header>
      {evidence?.scenarios.map(scenario => <article key={scenario.operationCode}>
        <header><code>{scenario.operationCode}</code><Status value={scenario.passed ? 'Passed' : 'Failed'} /></header>
        <div>
          <ResultCheck label="Schema valid" passed={scenario.schemaValid} />
          <ResultCheck label="Replay safe" passed={scenario.idempotencyVerified} />
          <ResultCheck label="Sensitive output absent" passed={scenario.sensitiveOutputAbsent} />
        </div>
        {scenario.failureCode && <p>Failure code: <code>{scenario.failureCode}</code></p>}
      </article>)}
      {!evidence && <p className="field-empty">This session has not produced a signed attestation.</p>}
    </section>
    <section className="insurance-conformance-timeline" aria-labelledby="conformance-timeline-title">
      <header><div><strong id="conformance-timeline-title">Immutable event timeline</strong><small>Session and job state transitions recorded for this tenant.</small></div><i>{events.length}</i></header>
      {loading && <p className="field-empty">Loading conformance events.</p>}
      {error && <p className="form-error">{error}</p>}
      {!loading && !error && events.map(event => <article key={event.eventId}>
        <span aria-hidden="true" />
        <div><header><strong>{event.operationCode || splitWords(event.entityType)}</strong><time dateTime={event.occurredAt}>{formatDate(event.occurredAt)}</time></header><p>{event.previousStatus ? `${splitWords(event.previousStatus)} → ` : ''}{splitWords(event.currentStatus)}{event.attempt ? ` · attempt ${event.attempt}` : ''}</p><small>Actor {event.actorUserId} · {event.entityType} {event.entityId}</small></div>
      </article>)}
      {!loading && !error && !events.length && <p className="field-empty">No conformance events are available.</p>}
    </section>
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Close</button></Dialog.Close></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function ResultCheck({ label, passed }: { label: string; passed: boolean }) {
  return <span className={passed ? 'is-passed' : 'is-failed'}>{passed ? <Check size={13} /> : <X size={13} />}<small>{label}</small></span>
}

function Status({ value }: { value: string }) {
  const tone = value === 'Active' || value === 'Activated' || value === 'Succeeded' || value === 'Passed' || value === 'Certified' ? 'success'
    : value === 'Pending' || value === 'Running' || value === 'Draft' || value === 'DraftSaved' ? 'warning'
      : value === 'Suspended' || value === 'Failed' || value === 'Expired' || value === 'Outdated' || value === 'ConfigurationChanged' || value === 'Revoked' || value === 'Cancelled' || value === 'NeedsAttention' ? 'danger' : 'neutral'
  return <i className={`status status--${tone}`}>{splitWords(value)}</i>
}
function formatDate(value?: string) { return value ? new Date(value).toLocaleString() : 'Never' }
function splitWords(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function codeFrom(value: string) { return value.toLowerCase().replace(/[^a-z0-9.-]+/g, '-').replace(/^-+|-+$/g, '') }
