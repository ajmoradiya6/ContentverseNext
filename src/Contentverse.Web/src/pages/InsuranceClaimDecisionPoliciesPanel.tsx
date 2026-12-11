import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Archive, Check, FileClock, Plus, Save, ShieldCheck, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type {
  InsuranceClaimDecision,
  InsuranceClaimDecisionPolicy,
  InsuranceClaimDecisionPolicyDefinition,
} from '../types'
import { useWorkspace } from '../workspace/workspace-context'

type PolicyDraft = {
  policyId: string
  policyCode: string
  name: string
  description: string
  definition: InsuranceClaimDecisionPolicyDefinition
  expectedVersion?: number
}

const emptyDefinition = (): InsuranceClaimDecisionPolicyDefinition => ({
  requirePolicyInForce: true,
  requireCoverageConfirmation: true,
  duplicateReviewScore: 75,
  duplicateRejectScore: 95,
  fraudReviewScore: 70,
  fraudRejectScore: 90,
  automaticallyRejectHighConfidenceDuplicates: false,
  automaticallyRejectHighFraudRisk: false,
  requireReserveWithinAuthority: true,
  requirePaymentWithinAuthority: true,
  maximumAutomaticPaymentAmount: undefined,
  allowedCurrencies: ['USD'],
  paymentEligibleClaimStatuses: ['Approved'],
  requirePaymentBusinessApprovalReference: true,
  automaticRejectionApprovalReference: undefined,
})

export function InsuranceClaimDecisionPoliciesPanel() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState<PolicyDraft>()
  const [activationTarget, setActivationTarget] = useState<InsuranceClaimDecisionPolicy>()
  const policies = useQuery({
    queryKey: ['insurance-claim-decision-policies', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceClaimDecisionPolicy[]>(
      '/admin/integrations/insurance-claim-decisions/policies', signal),
  })
  const decisions = useQuery({
    queryKey: ['insurance-claim-decisions', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<InsuranceClaimDecision[]>(
      '/admin/integrations/insurance-claim-decisions/decisions?limit=25', signal),
  })
  const refresh = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['insurance-claim-decision-policies'] }),
      queryClient.invalidateQueries({ queryKey: ['workflow-insurance-decision-policies'] }),
    ])
  }
  const save = useMutation({
    mutationFn: (value: PolicyDraft) => workspace.api.putJson<InsuranceClaimDecisionPolicy>(
      `/admin/integrations/insurance-claim-decisions/policies/${value.policyId}/draft`, {
        policyCode: value.policyCode,
        name: value.name,
        description: value.description || undefined,
        definition: value.definition,
        expectedVersion: value.expectedVersion,
      }),
    onSuccess: async () => { setDraft(undefined); await refresh() },
  })
  const activate = useMutation({
    mutationFn: (value: InsuranceClaimDecisionPolicy) => workspace.api.postJson<InsuranceClaimDecisionPolicy>(
      `/admin/integrations/insurance-claim-decisions/policies/${value.policyId}/activate`,
      { expectedVersion: value.version }),
    onSuccess: async () => { setActivationTarget(undefined); await refresh() },
  })
  const archive = useMutation({
    mutationFn: (value: InsuranceClaimDecisionPolicy) => workspace.api.postJson<InsuranceClaimDecisionPolicy>(
      `/admin/integrations/insurance-claim-decisions/policies/${value.policyId}/archive`,
      { expectedVersion: value.version }),
    onSuccess: refresh,
  })

  const grouped = useMemo(() => {
    const values = new Map<string, InsuranceClaimDecisionPolicy[]>()
    for (const policy of policies.data || []) {
      const group = values.get(policy.policyCode) || []
      group.push(policy)
      values.set(policy.policyCode, group)
    }
    return [...values.entries()]
  }, [policies.data])

  const edit = (policy?: InsuranceClaimDecisionPolicy, newRevision = false) => setDraft(policy ? {
    policyId: newRevision ? crypto.randomUUID() : policy.policyId,
    policyCode: policy.policyCode,
    name: policy.name,
    description: policy.description || '',
    definition: structuredClone(policy.definition),
    expectedVersion: newRevision ? undefined : policy.version,
  } : {
    policyId: crypto.randomUUID(), policyCode: '', name: '', description: '',
    definition: emptyDefinition(),
  })

  return <div className="insurance-policy-admin">
    <section className="admin-panel insurance-policy-intro">
      <span><ShieldCheck size={20} /></span><div><strong>Insurer-owned claim decisions</strong><p>Keep each insurer's approved thresholds and authority matrix separate from its technically certified adapter. Activated versions are immutable and every Workflow evaluation records bounded evidence.</p></div>
      <button className="button button--primary" onClick={() => edit()}><Plus size={14} />New policy</button>
    </section>

    {policies.isLoading && <section className="admin-panel admin-empty"><strong>Loading claim policies</strong><span>Reading tenant-governed versions.</span></section>}
    {policies.error && <section className="admin-panel admin-empty"><strong>Claim policies are unavailable</strong><span>{policies.error.message}</span></section>}
    {!policies.isLoading && !policies.error && !grouped.length && <section className="admin-panel admin-empty"><strong>No claim decision policies</strong><span>Create a draft before adding the Insurance claim decision node to a Workflow.</span></section>}
    {grouped.map(([code, versions]) => <section className="admin-panel insurance-policy-group" key={code}>
      <header><div><strong>{versions[0].name}</strong><code>{code}</code></div><span>{versions.length} version{versions.length === 1 ? '' : 's'}</span></header>
      {versions.map(policy => <div className="insurance-policy-row" key={policy.policyId}>
        <span><b>Version {policy.versionNumber}</b><small>Updated {formatDate(policy.updatedAt)} by {policy.updatedBy}</small></span>
        <i className={`status ${policy.status === 'Active' ? 'status--success' : policy.status === 'Draft' ? 'status--warning' : 'status--neutral'}`}>{policy.status}</i>
        <span className="insurance-policy-thresholds"><small>Duplicate {policy.definition.duplicateReviewScore}/{policy.definition.duplicateRejectScore}</small><small>Fraud {policy.definition.fraudReviewScore}/{policy.definition.fraudRejectScore}</small></span>
        <div>
          {policy.status === 'Draft' && <><button className="button button--small" onClick={() => edit(policy)}>Edit</button><button className="button button--primary button--small" onClick={() => setActivationTarget(policy)}><Check size={13} />Activate</button></>}
          {policy.status === 'Active' && <button className="button button--small" onClick={() => edit(policy, true)}><FileClock size={13} />New revision</button>}
          {(policy.status === 'Draft' || policy.status === 'Active') && <button className="button button--danger-link button--small" disabled={archive.isPending} onClick={() => archive.mutate(policy)}><Archive size={13} />Archive</button>}
        </div>
      </div>)}
    </section>)}

    <section className="admin-panel insurance-decision-history">
      <header><div><strong>Recent immutable decisions</strong><small>Raw claim input is not stored in this ledger.</small></div><i>{decisions.data?.length || 0}</i></header>
      {decisions.isLoading && <p className="field-empty">Loading decision evidence.</p>}
      {decisions.error && <p className="form-error">{decisions.error.message}</p>}
      {decisions.data?.map(decision => <div key={decision.decisionId}>
        <span><strong>{decision.claimId || decision.documentId || 'Unlinked evaluation'}</strong><small>{formatDate(decision.evaluatedAt)} · {decision.policyCode} v{decision.policyVersionNumber}</small></span>
        <i className={`status ${decision.outcome === 'Proceed' ? 'status--success' : decision.outcome === 'ManualReview' ? 'status--warning' : 'status--danger'}`}>{splitWords(decision.outcome)}</i>
        <code title={decision.contextSha256}>{decision.contextSha256.slice(0, 12)}…</code>
      </div>)}
      {!decisions.isLoading && !decisions.data?.length && <p className="field-empty">No governed decisions have been recorded.</p>}
    </section>

    <PolicyEditor draft={draft} saving={save.isPending} error={save.error?.message}
      onChange={setDraft} onClose={() => { setDraft(undefined); save.reset() }} onSave={() => draft && save.mutate(draft)} />
    <ActivationDialog policy={activationTarget} saving={activate.isPending} error={activate.error?.message}
      onClose={() => { setActivationTarget(undefined); activate.reset() }} onConfirm={() => activationTarget && activate.mutate(activationTarget)} />
  </div>
}

function PolicyEditor({ draft, saving, error, onChange, onClose, onSave }: {
  draft?: PolicyDraft; saving: boolean; error?: string
  onChange: (value: PolicyDraft) => void; onClose: () => void; onSave: () => void
}) {
  const update = (changes: Partial<PolicyDraft>) => draft && onChange({ ...draft, ...changes })
  const definition = draft?.definition
  const updateDefinition = (changes: Partial<InsuranceClaimDecisionPolicyDefinition>) =>
    draft && onChange({ ...draft, definition: { ...draft.definition, ...changes } })
  const automaticReject = Boolean(definition?.automaticallyRejectHighConfidenceDuplicates
    || definition?.automaticallyRejectHighFraudRisk)
  const valid = Boolean(draft?.policyCode.trim() && draft.name.trim()
    && definition?.allowedCurrencies.length && definition.paymentEligibleClaimStatuses.length
    && (!automaticReject || definition?.automaticRejectionApprovalReference?.trim()))
  return <Dialog.Root open={Boolean(draft)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog insurance-policy-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{draft?.expectedVersion ? 'Edit policy draft' : 'Create policy draft'}</Dialog.Title><Dialog.Description className="dialog__description">Define the insurer-approved business boundary. Scores use one consistent 0–100 scale.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    {draft && definition && <div className="insurance-policy-form">
      <div className="insurance-policy-form__grid"><label className="field"><span>Permanent policy code</span><input value={draft.policyCode} maxLength={80} disabled={Boolean(draft.expectedVersion)} placeholder="auto-claims-us" onChange={event => update({ policyCode: codeFrom(event.target.value) })} /></label><label className="field"><span>Name</span><input value={draft.name} maxLength={160} onChange={event => update({ name: event.target.value })} /></label></div>
      <label className="field"><span>Description <em>Optional</em></span><textarea rows={2} maxLength={1000} value={draft.description} onChange={event => update({ description: event.target.value })} /></label>
      <fieldset><legend>Coverage</legend><Toggle label="Require policy to be in force" checked={definition.requirePolicyInForce} onChange={value => updateDefinition({ requirePolicyInForce: value })} /><Toggle label="Require coverage confirmation" checked={definition.requireCoverageConfirmation} onChange={value => updateDefinition({ requireCoverageConfirmation: value })} /></fieldset>
      <fieldset><legend>Duplicate and fraud scores</legend><div className="insurance-policy-form__grid"><NumberField label="Duplicate review" value={definition.duplicateReviewScore} onChange={value => updateDefinition({ duplicateReviewScore: value })} /><NumberField label="Duplicate reject" value={definition.duplicateRejectScore} onChange={value => updateDefinition({ duplicateRejectScore: value })} /><NumberField label="Fraud review" value={definition.fraudReviewScore} onChange={value => updateDefinition({ fraudReviewScore: value })} /><NumberField label="Fraud reject" value={definition.fraudRejectScore} onChange={value => updateDefinition({ fraudRejectScore: value })} /></div><Toggle label="Automatically reject high-confidence duplicates" checked={definition.automaticallyRejectHighConfidenceDuplicates} onChange={value => updateDefinition({ automaticallyRejectHighConfidenceDuplicates: value })} /><Toggle label="Automatically reject high fraud risk" checked={definition.automaticallyRejectHighFraudRisk} onChange={value => updateDefinition({ automaticallyRejectHighFraudRisk: value })} />{automaticReject && <label className="field"><span>Governance approval reference</span><input maxLength={200} value={definition.automaticRejectionApprovalReference || ''} placeholder="Claims governance approval or change ticket" onChange={event => updateDefinition({ automaticRejectionApprovalReference: event.target.value })} /><small>Required before a policy with automatic rejection can be activated.</small></label>}</fieldset>
      <fieldset><legend>Reserve and payment authority</legend><Toggle label="Require reserve within authority" checked={definition.requireReserveWithinAuthority} onChange={value => updateDefinition({ requireReserveWithinAuthority: value })} /><Toggle label="Require payment within authority" checked={definition.requirePaymentWithinAuthority} onChange={value => updateDefinition({ requirePaymentWithinAuthority: value })} /><Toggle label="Require payment business approval reference" checked={definition.requirePaymentBusinessApprovalReference} onChange={value => updateDefinition({ requirePaymentBusinessApprovalReference: value })} /><label className="field"><span>Maximum automatic payment <em>Optional</em></span><input type="number" min="0" max="1000000000" value={definition.maximumAutomaticPaymentAmount ?? ''} onChange={event => updateDefinition({ maximumAutomaticPaymentAmount: event.target.value ? Number(event.target.value) : undefined })} /></label><div className="insurance-policy-form__grid"><ListField label="Allowed currencies" value={definition.allowedCurrencies} placeholder="USD, CAD" onChange={value => updateDefinition({ allowedCurrencies: value.map(item => item.toUpperCase()) })} /><ListField label="Payment-eligible statuses" value={definition.paymentEligibleClaimStatuses} placeholder="Approved, Settled" onChange={value => updateDefinition({ paymentEligibleClaimStatuses: value })} /></div></fieldset>
      {error && <p className="form-error">{error}</p>}
      <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!valid || saving} onClick={onSave}><Save size={14} />{saving ? 'Saving' : 'Save draft'}</button></div>
    </div>}
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function ActivationDialog({ policy, saving, error, onClose, onConfirm }: {
  policy?: InsuranceClaimDecisionPolicy; saving: boolean; error?: string; onClose: () => void; onConfirm: () => void
}) {
  const [confirmed, setConfirmed] = useState(false)
  useEffect(() => setConfirmed(false), [policy])
  return <Dialog.Root open={Boolean(policy)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog"><div className="dialog__title-row"><div><Dialog.Title>Activate claim decision policy?</Dialog.Title><Dialog.Description className="dialog__description">Version {policy?.versionNumber} becomes immutable and supersedes the current active version for future evaluations.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div><label className="check-row"><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)} /><span>I confirm this policy matches the insurer's approved claim procedures and authority matrix.</span></label>{error && <p className="form-error">{error}</p>}<div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!confirmed || saving} onClick={onConfirm}><ShieldCheck size={14} />{saving ? 'Activating' : 'Activate version'}</button></div></Dialog.Content></Dialog.Portal></Dialog.Root>
}

function Toggle({ label, checked, onChange }: { label: string; checked: boolean; onChange: (value: boolean) => void }) {
  return <label className="check-row"><input type="checkbox" checked={checked} onChange={event => onChange(event.target.checked)} /><span>{label}</span></label>
}
function NumberField({ label, value, onChange }: { label: string; value: number; onChange: (value: number) => void }) {
  return <label className="field"><span>{label}</span><input type="number" min="0" max="100" step="0.01" value={value} onChange={event => onChange(Number(event.target.value))} /></label>
}
function ListField({ label, value, placeholder, onChange }: { label: string; value: string[]; placeholder: string; onChange: (value: string[]) => void }) {
  return <label className="field"><span>{label}</span><input value={value.join(', ')} placeholder={placeholder} onChange={event => onChange(event.target.value.split(',').map(item => item.trim()).filter(Boolean))} /></label>
}
function formatDate(value?: string) { return value ? new Date(value).toLocaleString() : 'Never' }
function splitWords(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function codeFrom(value: string) { return value.toLowerCase().replace(/[^a-z0-9._-]+/g, '-').replace(/^-+|-+$/g, '') }
