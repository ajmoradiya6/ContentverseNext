import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, Clock3, LoaderCircle, LockKeyhole, UploadCloud } from 'lucide-react'
import { useMemo, useState } from 'react'
import { useParams } from 'react-router-dom'
import { Brand } from '../components/Brand'
import { useWorkspace } from '../workspace/workspace-context'

interface ExternalRequestView {
  externalRequestId: string
  requestKind: 'Information' | 'Evidence' | 'Correction' | 'Signature'
  state: 'Pending' | 'Queued' | 'Delivered' | 'Viewed' | 'PartiallyCompleted' | 'Completed' | 'Expired' | 'Revoked' | 'DeliveryFailed' | 'NoResponse' | 'NeedsResolution'
  allowedAction: string
  evidenceLabel?: string
  correctionRound: number
  maximumCorrectionRounds: number
  dueAt?: string
  expiresAt: string
  completedAt?: string
  instructions?: string
  verificationRequired?: boolean
  requestedItems?: Array<{ requirementId: string; name: string; kind: 'Document' | 'InformationUpdate' | 'Answer' | 'Confirmation'; required: boolean; instructions?: string; supplied: boolean }>
  informationFields: Array<{
    key: string
    label: string
    fieldType: 'Text' | 'Email' | 'Number' | 'Date' | 'Boolean' | 'Confirmation'
    required: boolean
    maximumLength: number
  }>
}

const terminalStates = new Set(['Completed', 'Expired', 'Revoked', 'DeliveryFailed', 'NoResponse', 'NeedsResolution'])

export function ExternalWorkflowRequestPage() {
  const { capability = '' } = useParams()
  return <ExternalWorkflowRequestSession key={capability} capability={capability} />
}

function ExternalWorkflowRequestSession({ capability }: { capability: string }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const request = useQuery({
    queryKey: ['external-workflow-request', capability],
    queryFn: () => workspace.api.get<ExternalRequestView>(`/api/public/workflow-requests/${encodeURIComponent(capability)}`),
    retry: false,
    enabled: Boolean(capability)
  })
  const idempotencyKey = useMemo(() => {
    const storageKey = `contentverse.external-request.${capability}.completion`
    const existing = window.sessionStorage.getItem(storageKey)
    if (existing) return existing
    const value = window.crypto.randomUUID()
    window.sessionStorage.setItem(storageKey, value)
    return value
  }, [capability])
  const [evidenceFile, setEvidenceFile] = useState<File | null>(null)
  const [evidenceRequirementId, setEvidenceRequirementId] = useState<string | undefined>()
  const [informationValues, setInformationValues] = useState<Record<string, string>>({})
  const [uploadKey, setUploadKey] = useState(() => window.crypto.randomUUID())
  const verify = useMutation({
    mutationFn: () => workspace.api.postJson<ExternalRequestView>(`/api/public/workflow-requests/${encodeURIComponent(capability)}/verify`, {}),
    onSuccess: value => queryClient.setQueryData(['external-workflow-request', capability], value),
  })
  const complete = useMutation({
    mutationFn: () => workspace.api.postJson<ExternalRequestView>(
      `/api/public/workflow-requests/${encodeURIComponent(capability)}/complete`,
      { idempotencyKey, values: informationValues }),
    onSuccess: value => queryClient.setQueryData(['external-workflow-request', capability], value)
  })
  const uploadEvidence = useMutation({
    mutationFn: async () => {
      if (!evidenceFile) throw new Error('Choose a file to upload.')
      const form = new FormData()
      form.set('file', evidenceFile)
      form.set('idempotencyKey', uploadKey)
      return workspace.api.request<ExternalRequestView>(
        `/api/public/workflow-requests/${encodeURIComponent(capability)}/evidence${evidenceRequirementId ? `?requirementId=${encodeURIComponent(evidenceRequirementId)}` : ''}`,
        { method: 'POST', body: form })
    },
    onSuccess: value => {
      queryClient.setQueryData(['external-workflow-request', capability], value)
      setEvidenceFile(null)
      setEvidenceRequirementId(undefined)
      setUploadKey(window.crypto.randomUUID())
    }
  })

  return <div className="public-form-host external-request-host">
    <div className="public-form-brand"><Brand /></div>
    {request.isLoading
      ? <ExternalState icon={<LoaderCircle className="spin" />} title="Opening secure request" detail="Checking this private link…" />
      : request.error || !request.data
        ? <ExternalState icon={<LockKeyhole />} title="This request is unavailable" detail="The link may be invalid, expired, revoked, or already replaced. Contact the organization that sent it." />
        : <ExternalRequestCard value={request.data}
          pending={complete.isPending || uploadEvidence.isPending || verify.isPending}
          failed={complete.isError || uploadEvidence.isError || verify.isError}
          errorMessage={complete.error?.message || uploadEvidence.error?.message || verify.error?.message}
          onVerify={() => verify.mutate()}
          evidenceFile={evidenceFile}
          evidenceRequirementId={evidenceRequirementId}
          informationValues={informationValues}
          onInformationValue={(key, value) => setInformationValues(current => ({ ...current, [key]: value }))}
          onEvidenceFile={(file, requirementId) => { setEvidenceFile(file); setEvidenceRequirementId(requirementId); setUploadKey(window.crypto.randomUUID()) }}
          onComplete={() => complete.mutate()}
          onUpload={() => uploadEvidence.mutate()} />}
    <footer><small>Powered by Contentverse · Secure document coordination</small></footer>
  </div>
}

export function ExternalRequestCard({ value, pending, failed, errorMessage, evidenceFile, evidenceRequirementId, informationValues, onInformationValue, onEvidenceFile, onComplete, onUpload, onVerify }: {
  value: ExternalRequestView
  pending: boolean
  failed: boolean
  errorMessage?: string
  evidenceFile: File | null
  evidenceRequirementId?: string
  informationValues: Record<string, string>
  onInformationValue: (key: string, value: string) => void
  onEvidenceFile: (file: File | null, requirementId?: string) => void
  onComplete: () => void
  onUpload: () => void
  onVerify?: () => void
}) {
  if (value.state === 'Completed') {
    return <ExternalState icon={<CheckCircle2 />} title="Request completed" detail="Thank you. Your response has been securely recorded on the document." success />
  }
  if (terminalStates.has(value.state)) {
    return <ExternalState icon={<LockKeyhole />} title="This request is closed" detail="This secure link can no longer accept a response. Contact the organization if you still need help." />
  }
  if (value.verificationRequired) return <main className="external-request-card" aria-labelledby="verification-title">
    <LockKeyhole aria-hidden="true" /><h1 id="verification-title">Verify and open your request</h1>
    <p>Confirm that you received this private invitation. Your requested task will open immediately on this page.</p>
    <p>This confirms access to the invitation, not your identity. Do not continue with a link forwarded to you.</p>
    <small>Verification does not submit the task or extend its deadline. {value.dueAt && <>Response due: {formatDate(value.dueAt)}.</>}</small>
    {failed && <p className="form-error" role="alert">{errorMessage || 'Verification could not be completed. Try again or contact the sender.'}</p>}
    <button className="button button--primary button--full" disabled={pending || !onVerify} onClick={onVerify}>{pending ? 'Verifying…' : 'Verify and open request'}</button>
  </main>
  const title = value.evidenceLabel || requestKindLabel(value.requestKind)
  return <main className="external-request-card" aria-labelledby="external-request-title">
    <div className="external-request-card__security"><LockKeyhole size={18} aria-hidden="true" /> Secure request</div>
    <h1 id="external-request-title">{title}</h1>
    <p>{actionDescription(value)}</p>
    {value.instructions && <p className="external-request-instructions">{value.instructions}</p>}
    <dl className="external-request-facts">
      <div><dt>Request</dt><dd>{requestKindLabel(value.requestKind)}</dd></div>
      {value.dueAt && <div><dt>Due</dt><dd><Clock3 size={16} aria-hidden="true" /> {formatDate(value.dueAt)}</dd></div>}
      <div><dt>Link expires</dt><dd>{formatDate(value.expiresAt)}</dd></div>
      {value.requestKind === 'Correction' && <div><dt>Correction</dt><dd>Round {value.correctionRound + 1} of {value.maximumCorrectionRounds}</dd></div>}
    </dl>
    {value.requestedItems?.filter(item => item.kind === 'Document').map(item => <section className="external-request-upload" key={item.requirementId}>
      <label htmlFor={`requested-file-${item.requirementId}`}><strong>{item.name}{item.required ? ' *' : ' (optional)'}</strong>{item.instructions && <span>{item.instructions}</span>}</label>
      {item.supplied ? <p role="status"><CheckCircle2 size={16} aria-hidden="true" /> File received</p> : <>
        <input id={`requested-file-${item.requirementId}`} type="file" disabled={pending} onChange={event => onEvidenceFile(event.target.files?.[0] ?? null, item.requirementId)} />
        <button type="button" className="button button--small" disabled={pending || !evidenceFile || evidenceRequirementId !== item.requirementId} onClick={onUpload}>Upload {item.name}</button>
      </>}
    </section>)}
    {value.requestKind === 'Evidence' || value.requestKind === 'Correction'
      ? <div className="external-request-upload">
          <label htmlFor="external-evidence-file"><strong>Choose a file</strong><span>The file is encrypted and attached as an immutable supporting item on this document.</span></label>
          <input id="external-evidence-file" type="file" disabled={pending}
            onChange={event => onEvidenceFile(event.target.files?.[0] ?? null)} />
          {evidenceFile && <small>{evidenceFile.name} · {formatBytes(evidenceFile.size)}</small>}
        </div>
      : null}
    {value.requestKind === 'Information' && value.informationFields.length > 0
      ? <div className="external-request-information">
          {value.informationFields.map(field => {
            const id = `external-information-${field.key.replace(/[^A-Za-z0-9_-]/g, '-')}`
            return <label className="field" htmlFor={id} key={field.key}><span>{field.label}{field.required ? ' *' : ''}</span>
              {field.fieldType === 'Confirmation'
                ? <input id={id} type="checkbox" required={field.required} disabled={pending} checked={informationValues[field.key] === 'true'} onChange={event => onInformationValue(field.key, event.target.checked ? 'true' : '')} />
                : field.fieldType === 'Boolean'
                ? <select id={id} required={field.required} disabled={pending} value={informationValues[field.key] || ''} onChange={event => onInformationValue(field.key, event.target.value)}><option value="">Choose</option><option value="true">Yes</option><option value="false">No</option></select>
                : <input id={id} required={field.required} disabled={pending}
                    type={field.fieldType === 'Email' ? 'email' : field.fieldType === 'Number' ? 'number' : field.fieldType === 'Date' ? 'date' : 'text'}
                    maxLength={field.fieldType === 'Number' ? undefined : field.maximumLength}
                    value={informationValues[field.key] || ''}
                    onChange={event => onInformationValue(field.key, event.target.value)} />}
              {value.requestedItems?.find(item => item.requirementId.replaceAll('-', '') === field.key)?.instructions && <small>{value.requestedItems.find(item => item.requirementId.replaceAll('-', '') === field.key)?.instructions}</small>}
            </label>
          })}
        </div>
      : null}
    {failed && <div className="form-message form-message--error" role="alert">{errorMessage || 'Your response was not recorded. Check the requested items and your connection, then try again.'}</div>}
    <button className="button button--primary button--full" disabled={pending
      || ((value.requestKind === 'Evidence' || value.requestKind === 'Correction') && !evidenceFile)
      || Boolean(value.requestedItems?.some(item => item.kind === 'Document' && item.required && !item.supplied))
      || (value.requestKind === 'Information' && value.informationFields.some(field => field.required && !informationValues[field.key]?.trim()))}
      onClick={value.requestKind === 'Evidence' || value.requestKind === 'Correction' ? onUpload : onComplete}>
      {pending ? <><LoaderCircle className="spin" size={18} /> Recording response</>
        : value.requestKind === 'Evidence' || value.requestKind === 'Correction'
          ? <><UploadCloud size={18} /> Upload securely</>
          : value.requestedItems ? 'Submit response' : value.allowedAction.replace(/([a-z])([A-Z])/g, '$1 $2')}
    </button>
    {value.state === 'PartiallyCompleted' && <div className="form-message" role="status">{value.requestedItems ? 'Uploads received. Complete the remaining requested items, then submit your response.' : 'File received. Add the remaining requested file or files to complete this request.'}</div>}
    <small className="external-request-card__privacy">Only information needed for this request is shown. This link is private—do not forward it.</small>
  </main>
}

function ExternalState({ icon, title, detail, success = false }: {
  icon: React.ReactNode
  title: string
  detail: string
  success?: boolean
}) {
  return <main className={`public-form-state${success ? ' public-form-success' : ''}`} role="status" aria-live="polite">
    {icon}<strong>{title}</strong><span>{detail}</span>
  </main>
}

function requestKindLabel(kind: ExternalRequestView['requestKind']) {
  if (kind === 'Evidence') return 'Supporting evidence'
  if (kind === 'Correction') return 'Correction requested'
  if (kind === 'Signature') return 'Signature requested'
  return 'Information requested'
}

function actionDescription(value: ExternalRequestView) {
  if (value.requestKind === 'Evidence') return 'Provide the requested supporting evidence for this document.'
  if (value.requestKind === 'Correction') return 'Review and correct the information requested by the organization.'
  if (value.requestKind === 'Signature') return 'Review the request before continuing to the governed signature step.'
  return 'Provide the requested information to continue this document workflow.'
}

function formatDate(value: string) {
  return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value))
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / (1024 * 1024)).toFixed(1)} MB`
}
