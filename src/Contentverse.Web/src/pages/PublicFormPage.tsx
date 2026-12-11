import { useMutation, useQuery } from '@tanstack/react-query'
import { CheckCircle2, FileCheck2, LoaderCircle, LockKeyhole, Mail, ShieldCheck } from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import { useParams } from 'react-router-dom'
import { Brand } from '../components/Brand'
import { FormRenderer } from '../forms/FormRenderer'
import { TurnstileChallenge } from '../forms/TurnstileChallenge'
import type { CanonicalFormDefinition } from '../forms/models'
import { useWorkspace } from '../workspace/workspace-context'

type PublicBrand = { organizationName: string; primaryColor: string; primaryForeground: string; supportText?: string; supportUrl?: string; logoPath?: string }
type Bootstrap = { publicationId: string; formVersionId: string; name: string; description?: string; accessMode: 'Public' | 'VerifiedEmail' | 'InvitationOnly'; definition: CanonicalFormDefinition; availableUntil?: string; confirmationTitle: string; confirmationMessage: string; receiptEmailEnabled: boolean; captchaRequired: boolean; captchaProvider?: string; captchaSiteKey?: string; invitation?: boolean; recipientEmail?: string; prefill?: Record<string, unknown>; invitationExpiresAt?: string; brand?: PublicBrand }
type Submission = { submissionId: string; status: string; expiresAt: string; answers?: Record<string, unknown> }
type Receipt = { submissionId: string; status: 'Submitted' | 'Processing' | 'Completed' | 'NeedsAttention'; submissionReference: string; completedAt?: string; message: string }
type UploadState = { id: string; uploadId?: string; name: string; progress: number; status: 'uploading' | 'scanning' | 'ready' | 'rejected' | 'cancelled' | 'failed' }

export function PublicFormPage() {
  const { key = '', invitationToken = '' } = useParams()
  const workspace = useWorkspace()
  const [email, setEmail] = useState('')
  const [challengeId, setChallengeId] = useState('')
  const [code, setCode] = useState('')
  const [verificationToken, setVerificationToken] = useState('')
  const [submission, setSubmission] = useState<Submission>()
  const [mutationKey, setMutationKey] = useState('')
  const [values, setValues] = useState<Record<string, unknown>>({})
  const [uploads, setUploads] = useState<Record<string, UploadState[]>>({})
  const [complete, setComplete] = useState(false)
  const [reviewing, setReviewing] = useState(false)
  const [receiptRequested, setReceiptRequested] = useState(false)
  const [captchaToken, setCaptchaToken] = useState('')
  const [captchaResetKey, setCaptchaResetKey] = useState(0)
  const [sessionAccessKey, setSessionAccessKey] = useState('')
  const errorRef=useRef<HTMLDivElement>(null)
  const bootstrapPath = invitationToken ? `/api/public/forms/invitations/${invitationToken}` : `/api/public/forms/${key}`
  const bootstrap = useQuery({ queryKey: ['public-form', key, invitationToken], queryFn: () => workspace.api.get<Bootstrap>(bootstrapPath), retry: false })
  const base = `/api/public/forms/${sessionAccessKey || key}`
  const resetCaptcha = () => { setCaptchaToken(''); setCaptchaResetKey(value => value + 1) }
  const verificationBase = invitationToken ? `/api/public/forms/invitations/${invitationToken}` : base
  const verify = useMutation({ mutationFn: () => workspace.api.postJson<{ challengeId: string }>(`${verificationBase}/verification`, invitationToken ? { captchaToken: null } : { email, captchaToken }), onSuccess: data => setChallengeId(data.challengeId), onSettled: resetCaptcha })
  const confirm = useMutation({ mutationFn: () => workspace.api.postJson<{ verificationToken: string }>(`${verificationBase}/verification/complete`, { challengeId, code }), onSuccess: data => setVerificationToken(data.verificationToken) })
  const start = useMutation({ mutationFn: () => workspace.api.postJson<{ submission: Submission; mutationKey: string; accessKey?: string }>(invitationToken ? `/api/public/forms/invitations/${invitationToken}/submissions` : `${base}/submissions`, { verificationToken: verificationToken || null, captchaToken }), onSuccess: data => { setSubmission(data.submission); setMutationKey(data.mutationKey); if (data.submission.answers) setValues(data.submission.answers); if (data.accessKey) setSessionAccessKey(data.accessKey) }, onSettled: resetCaptcha })
  const save = useMutation({ mutationFn: () => workspace.api.putJson<Submission>(`${base}/submissions/${submission?.submissionId}/answers`, { answers: values, mutationKey }) })
  const submit = useMutation({ mutationFn: () => workspace.api.postJson(`${base}/submissions/${submission?.submissionId}/submit`, { mutationKey, idempotencyKey: crypto.randomUUID(), receiptRequested }), onSuccess: () => setComplete(true) })
  const receipt = useQuery({ queryKey: ['public-form-receipt', submission?.submissionId], enabled: complete && Boolean(submission && mutationKey), queryFn: () => workspace.api.postJson<Receipt>(`${base}/submissions/${submission?.submissionId}/receipt`, { mutationKey }), retry: false, refetchInterval: query => ['Completed', 'NeedsAttention'].includes(query.state.data?.status || '') ? false : 2000 })
  const busy = verify.isPending || confirm.isPending || start.isPending || save.isPending || submit.isPending
  const error = verify.error || confirm.error || start.error || save.error || submit.error
  const expires = useMemo(() => bootstrap.data?.availableUntil ? new Date(bootstrap.data.availableUntil).toLocaleString() : undefined, [bootstrap.data?.availableUntil])
  const uploadsPending = Object.values(uploads).flat().some(item => !['ready', 'cancelled'].includes(item.status))
  const captchaConfigured = !bootstrap.data?.captchaRequired || (bootstrap.data.captchaProvider === 'CloudflareTurnstile' && Boolean(bootstrap.data.captchaSiteKey))
  const captchaReady = !bootstrap.data?.captchaRequired || Boolean(captchaToken)
  const captcha = bootstrap.data?.captchaRequired
    ? captchaConfigured && bootstrap.data.captchaSiteKey
      ? <TurnstileChallenge siteKey={bootstrap.data.captchaSiteKey} resetKey={captchaResetKey} onToken={setCaptchaToken} />
      : <div className="inline-error" role="alert">The security check is temporarily unavailable. Please contact the organization that provided this form.</div>
    : null

  useEffect(()=>{if(error){if((error as Error & { code?: string }).code==='SubmissionValidationFailed')setReviewing(false);window.setTimeout(()=>errorRef.current?.focus(),0)}},[error])
  useEffect(()=>{if(reviewing)window.setTimeout(()=>document.getElementById('submission-review')?.focus(),0)},[reviewing])

  async function upload(fieldKey: string, files: FileList) {
    if (!submission) return
    for (const file of Array.from(files)) {
      const localId = crypto.randomUUID()
      const update = (change: Partial<UploadState>) => setUploads(current => ({ ...current, [fieldKey]: (current[fieldKey] || []).map(item => item.id === localId ? { ...item, ...change } : item) }))
      setUploads(current => ({ ...current, [fieldKey]: [...(current[fieldKey] || []), { id: localId, name: file.name, progress: 0, status: 'uploading' }] }))
      try {
        const started = await workspace.api.postJson<{ upload: { uploadId: string }; chunkSizeBytes: number }>(`${base}/submissions/${submission.submissionId}/uploads/start`, { fieldKey, fileName: file.name, mediaType: file.type || 'application/octet-stream', sizeBytes: file.size, mutationKey })
        update({ uploadId: started.upload.uploadId })
        let offset = 0
        while (offset < file.size) {
          const chunk = file.slice(offset, Math.min(file.size, offset + started.chunkSizeBytes))
          let result: { nextOffset: number } | undefined
          for (let attempt = 1; attempt <= 3 && !result; attempt += 1) {
            try { result = await workspace.api.putWithHeaders<{ nextOffset: number }>(`${base}/submissions/${submission.submissionId}/uploads/${started.upload.uploadId}/chunks/${offset}`, chunk, { 'Content-Type': 'application/octet-stream', 'X-Form-Mutation-Key': mutationKey }) }
            catch (error) { if (attempt === 3) throw error }
          }
          if (!result) throw new Error('The upload could not be resumed.')
          offset = result.nextOffset
          update({ progress: Math.round((offset / file.size) * 100) })
        }
        await workspace.api.postJson(`${base}/submissions/${submission.submissionId}/uploads/${started.upload.uploadId}/complete`, { mutationKey })
        update({ progress: 100, status: 'scanning' })
        void pollScan(started.upload.uploadId, update)
      } catch {
        update({ status: 'failed' })
      }
    }
  }

  async function pollScan(uploadId: string, update: (change: Partial<UploadState>) => void) {
    if (!submission) return
    for (let attempt = 0; attempt < 30; attempt += 1) {
      await new Promise(resolve => window.setTimeout(resolve, 2000))
      try {
        const result = await workspace.api.postJson<{ status: string }>(`${base}/submissions/${submission.submissionId}/uploads/${uploadId}/status`, { mutationKey })
        if (result.status === 'Ready') { update({ status: 'ready' }); return }
        if (result.status === 'Rejected') { update({ status: 'rejected' }); return }
      } catch { return }
    }
  }

  async function cancelUpload(fieldKey: string, item: UploadState) {
    if (!submission || !item.uploadId) return
    await workspace.api.postJson(`${base}/submissions/${submission.submissionId}/uploads/${item.uploadId}/cancel`, { mutationKey })
    setUploads(current => ({ ...current, [fieldKey]: (current[fieldKey] || []).map(upload => upload.id === item.id ? { ...upload, status: 'cancelled' } : upload) }))
  }

  async function openReview() { await save.mutateAsync(); setReviewing(true); window.scrollTo({ top: 0, behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches?'auto':'smooth' }) }

  if (bootstrap.isLoading) return <PublicShell><div className="public-form-state" role="status" aria-live="polite"><LoaderCircle className="spin" aria-hidden="true" /><strong>Opening secure form</strong></div></PublicShell>
  if (bootstrap.error || !bootstrap.data) return <PublicShell><div className="public-form-state"><LockKeyhole /><strong>This form is unavailable</strong><span>The link may be expired, paused, or replaced. Contact the organization that sent it.</span></div></PublicShell>
  if (complete) {
    const finalized = receipt.data?.status === 'Completed'
    const attention = receipt.data?.status === 'NeedsAttention'
    return <PublicShell brand={bootstrap.data.brand}><div className={`public-form-state${finalized ? ' public-form-success' : ''}`} role="status" aria-live="polite">
      {finalized ? <CheckCircle2 /> : attention ? <ShieldCheck /> : <LoaderCircle className="spin" />}
      <strong>{finalized ? bootstrap.data.confirmationTitle : attention ? 'Submission received' : 'Securely creating your document'}</strong>
      <span>{finalized ? bootstrap.data.confirmationMessage : receipt.data?.message || 'Your answers and files were received. Please keep this page open while Contentverse finishes the document.'}</span>
      {receipt.data?.submissionReference && <small>Reference: {receipt.data.submissionReference}</small>}
    </div></PublicShell>
  }

  const requiresVerification = (bootstrap.data.accessMode === 'VerifiedEmail' || bootstrap.data.invitation) && !verificationToken
  return <PublicShell brand={bootstrap.data.brand}>
    <main className="hosted-form-card" aria-busy={busy}>
      <header className="hosted-form-heading"><span><ShieldCheck size={18} />Secure document intake</span><h1>{bootstrap.data.name}</h1>{bootstrap.data.description && <p>{bootstrap.data.description}</p>}{expires && <small>Available until {expires}</small>}</header>
      {requiresVerification ? <section className="hosted-form-gate"><Mail size={24} /><h2>Verify your email</h2><p>{bootstrap.data.invitation ? `We’ll send a six-digit code to ${bootstrap.data.recipientEmail} before showing the form.` : 'We’ll send a six-digit code before showing the form.'}</p>
        {!challengeId ? <>{!bootstrap.data.invitation && <label className="field"><span>Email address</span><input type="email" value={email} onChange={event => setEmail(event.target.value)} autoComplete="email" /></label>}{captcha}<button className="button button--primary" disabled={(!bootstrap.data.invitation && !email) || busy || !captchaConfigured || !captchaReady} onClick={() => verify.mutate()}>Send code</button></>
          : <><label className="field"><span>Verification code</span><input inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code} onChange={event => setCode(event.target.value.replace(/\D/g, ''))} /></label><button className="button button--primary" disabled={code.length !== 6 || busy} onClick={() => confirm.mutate()}>Verify email</button><button className="button button--link" onClick={() => setChallengeId('')}>Use another email</button></>}
      </section> : !submission ? <section className="hosted-form-gate"><FileCheck2 size={24} /><h2>{bootstrap.data.invitation ? 'Invitation verified' : 'Ready to begin'}</h2><p>{bootstrap.data.invitation ? `This secure invitation is for ${bootstrap.data.recipientEmail}. Prefilled information will be applied when you begin.` : 'Your draft is private, encrypted, and expires after 24 hours.'}</p>{captcha}<button className="button button--primary" disabled={busy || !captchaConfigured || !captchaReady} onClick={() => start.mutate()}>Start form</button></section>
        : <>{reviewing ? <ReviewSubmission definition={bootstrap.data.definition} values={values} uploads={uploads} /> : <FormRenderer definition={bootstrap.data.definition} values={values} onChange={(field, value) => setValues(current => ({ ...current, [field]: value }))} onFiles={(field, files) => void upload(field, files)} />}
          {Object.keys(uploads).length > 0 && <div className="hosted-upload-summary" role="status" aria-live="polite" aria-atomic="false">{Object.entries(uploads).flatMap(([field, items]) => items.map(item => <span key={item.id}><FileCheck2 size={14} aria-hidden="true" />{item.name}<small>{item.status === 'failed' ? 'Upload failed—choose the file again' : item.status === 'rejected' ? 'Rejected by security scan' : item.status === 'cancelled' ? 'Cancelled' : item.status === 'scanning' ? 'Security scan pending' : item.status === 'ready' ? 'Ready' : `${item.progress}%`}</small>{item.uploadId && item.status !== 'ready' && item.status !== 'cancelled' && <button type="button" onClick={() => void cancelUpload(field, item)}>Cancel</button>}</span>))}</div>}
          {reviewing && bootstrap.data.receiptEmailEnabled && <label className="hosted-receipt-choice"><input type="checkbox" checked={receiptRequested} onChange={event => setReceiptRequested(event.target.checked)} />Email me a receipt when an email address is available</label>}
          <footer className="hosted-form-actions"><span><LockKeyhole size={14} />Encrypted in transit and staging</span>{reviewing ? <><button className="button" disabled={busy} onClick={() => setReviewing(false)}>Back to form</button><button className="button button--primary" disabled={busy || uploadsPending} onClick={() => submit.mutate()}>{submit.isPending ? 'Submitting…' : 'Confirm and submit'}</button></> : <><button className="button" disabled={busy} onClick={() => save.mutate()}>Save draft</button><button className="button button--primary" disabled={busy || uploadsPending} onClick={() => void openReview()}>Review</button></>}</footer></>}
      {error && <div ref={errorRef} className="inline-error" role="alert" tabIndex={-1}>{friendlyError(error)}</div>}
    </main>
  </PublicShell>
}

function PublicShell({ children, brand }: { children: React.ReactNode; brand?: PublicBrand }) { return <div className="public-form-host" style={brand?{'--primary':brand.primaryColor,'--form-brand-foreground':brand.primaryForeground} as React.CSSProperties:undefined}><div className="public-form-brand">{brand?<>{brand.logoPath&&<img src={brand.logoPath} alt=""/>}<span><strong>{brand.organizationName}</strong><small>Secure document intake</small></span></>:<Brand />}</div>{children}<footer>{brand?.supportText&&(brand.supportUrl?<a href={brand.supportUrl} target="_blank" rel="noreferrer">{brand.supportText}</a>:<span>{brand.supportText}</span>)}<small>Powered by Contentverse · Secure document management</small></footer></div> }

function ReviewSubmission({ definition, values, uploads }: { definition: CanonicalFormDefinition; values: Record<string, unknown>; uploads: Record<string, UploadState[]> }) {
  const fields = definition.pages.flatMap(page => page.elements).filter(element => !['heading', 'instructions', 'section', 'pageBreak', 'fileUpload'].includes(element.kind))
  return <section id="submission-review" className="hosted-form-review" tabIndex={-1}><div><ShieldCheck size={22} aria-hidden="true" /><h2>Review your submission</h2><p>Confirm these details before sending them to the organization.</p></div><dl>{fields.map(field => <div key={field.elementKey}><dt>{field.label}</dt><dd>{reviewValue(values[field.elementKey], field.kind)}</dd></div>)}</dl>{Object.values(uploads).flat().some(item => item.status === 'ready') && <div className="hosted-review-files"><h3>Supporting files</h3>{Object.values(uploads).flat().filter(item => item.status === 'ready').map(item => <span key={item.id}><FileCheck2 size={14} aria-hidden="true" />{item.name}</span>)}</div>}</section>
}

function reviewValue(value: unknown, kind: string) {
  if (kind === 'signature' || kind === 'initials') return value ? 'Captured' : 'Not provided'
  if (Array.isArray(value)) return value.join(', ') || 'Not provided'
  if (typeof value === 'boolean') return value ? 'Yes' : 'No'
  return String(value ?? '').trim() || 'Not provided'
}

function friendlyError(error: Error & { code?: string }) {
  const messages: Record<string, string> = { SubmissionValidationFailed: 'Some required information is missing. Return to the form and complete every required field.', SubmissionNotReady: 'Wait for every supporting file to finish its security scan.', FormUnavailable: 'This form is no longer accepting submissions.', VerificationFailed: 'That verification code is incorrect.', VerificationExpired: 'That verification code expired. Request a new one.', CaptchaRequired: 'Complete the security check before continuing.', CaptchaRejected: 'The security check expired or was rejected. Complete it again.', InvitationRequired: 'Verify the invited email before continuing.', InvitationUnavailable: 'This invitation is expired, revoked, or already used.', CaptchaProviderUnavailable: 'The security check is temporarily unavailable. Please try again later.' }
  if (error.code === 'AnswersInvalid') return error.message || 'Review the highlighted answer and try again.'
  return error.code && messages[error.code] ? messages[error.code] : 'We could not complete that action. Your saved draft is unchanged; please try again.'
}
