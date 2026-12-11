import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Archive, ArrowLeft, Check, ChevronRight, Copy, ExternalLink, Eye, FileInput, Files, LayoutTemplate, Link2, Plus, RefreshCw,
  Monitor, Save, Search, Settings, ShieldCheck, Smartphone, Tablet, Upload, X,
} from 'lucide-react'
import { lazy, Suspense, useEffect, useMemo, useRef, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import { useLocation, useNavigate, useParams } from 'react-router-dom'
import { AppShell } from '../components/AppShell'
import { isTenantAdministrator } from '../authorization'
import { FormDesigner } from '../forms/FormDesigner'
import { FormRenderer } from '../forms/FormRenderer'
import { FormSubmissionsPanel } from '../forms/FormSubmissionsPanel'
import { FormInvitationsPanel } from '../forms/FormInvitationsPanel'
import { FormBrandingPanel } from '../forms/FormBrandingPanel'
import { FormDistributionPanel } from '../forms/FormDistributionPanel'
import { AccessPanel, DestinationPanel, emptyGovernance, MappingPanel, ReviewPanel } from '../forms/FormGovernancePanels'
import type { FormConfigurationOptions, FormGovernanceState, PublishReview } from '../forms/FormGovernancePanels'
import { allElements, normalizeDefinition } from '../forms/models'
import type { CanonicalFormDefinition, FormSchemaValidationResult } from '../forms/models'
import { useWorkspace } from '../workspace/workspace-context'

const PdfFormDesigner = lazy(async () => {
  const module = await import('../forms/PdfFormDesigner')
  return { default: module.PdfFormDesigner }
})

type FormStatus = 'DraftOnly' | 'Published' | 'Paused' | 'Archived'
type StartMode = 'BlankWeb' | 'UploadPdf' | 'Template'
type EditorTab = 'design' | 'mapping' | 'destination' | 'access' | 'review' | 'submissions'

interface FormSummary {
  formId: string
  formCode: string
  name: string
  description?: string
  status: FormStatus
  accessMode?: 'Public' | 'VerifiedEmail' | 'InvitationOnly'
  submissionCount: number
  rowVersion: number
  updatedAt: string
}

interface FormDistributionSummary { publicPath?: string; linkAvailable: boolean }

interface FormVersion {
  formVersionId: string
  versionNumber: number
  lifecycle: string
  schemaVersion: string
  definition: Record<string, unknown>
  mapping: Record<string, unknown>
  accessPolicy: Record<string, unknown>
  roomId?: string
  baseFolderId?: string
  documentTypeId?: string
  documentTypeRowVersion?: number
  workflowId?: string
  workflowVersion?: number
  destinationPattern?: string
  rowVersion: number
}

interface FormDefinition extends FormSummary {
  tenantId: string
  currentDraftVersionId?: string
  currentPublishedVersionId?: string
  draft?: FormVersion
  createdAt: string
}

interface FormTemplateSummary {
  templateId: string
  templateCode: string
  name: string
  description?: string
  sourceFormId: string
  hasPdfTemplate: boolean
  createdBy: string
  createdAt: string
}

export function FormsPage() {
  const workspace = useWorkspace()
  const canManage = isTenantAdministrator(workspace.bootstrap?.user) || Boolean(workspace.bootstrap?.user.permissions.includes('forms.manage'))
  const canPublish = isTenantAdministrator(workspace.bootstrap?.user) || Boolean(workspace.bootstrap?.user.permissions.includes('forms.publish'))
  const canViewSubmissions = isTenantAdministrator(workspace.bootstrap?.user) || Boolean(workspace.bootstrap?.user.permissions.some(permission => ['forms.submissions.view', 'forms.submissions.retry'].includes(permission)))
  const canRetrySubmissions = isTenantAdministrator(workspace.bootstrap?.user) || Boolean(workspace.bootstrap?.user.permissions.includes('forms.submissions.retry'))
  const navigate = useNavigate()
  const location = useLocation()
  const { formId } = useParams()
  const queryClient = useQueryClient()
  const [search, setSearch] = useState('')
  const [createOpen, setCreateOpen] = useState(location.pathname === '/forms/new')
  const [tab, setTab] = useState<EditorTab>('design')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [designerDefinition, setDesignerDefinition] = useState<CanonicalFormDefinition>()
  const [governance, setGovernance] = useState<FormGovernanceState>(emptyGovernance)
  const [designSurface, setDesignSurface] = useState<'web' | 'pdf'>('web')
  const [validationDefinition, setValidationDefinition] = useState<CanonicalFormDefinition>()
  const [dirty, setDirty] = useState(false)
  const [previewOpen, setPreviewOpen] = useState(false)
  const [previewDevice, setPreviewDevice] = useState<'desktop' | 'tablet' | 'mobile'>('desktop')
  const [previewValues, setPreviewValues] = useState<Record<string, unknown>>({})
  const [duplicateOpen, setDuplicateOpen] = useState(false)
  const [templateOpen, setTemplateOpen] = useState(false)
  const [archiveOpen, setArchiveOpen] = useState(false)
  const [publishOpen, setPublishOpen] = useState(false)
  const [publishedPath, setPublishedPath] = useState('')
  const [warningsAcknowledged, setWarningsAcknowledged] = useState(false)
  const hydratedDraft = useRef<string | undefined>(undefined)

  const forms = useQuery({
    queryKey: ['forms'],
    queryFn: ({ signal }) => workspace.api.get<FormSummary[]>('/api/forms', signal),
    enabled: !formId,
  })
  const form = useQuery({
    queryKey: ['form', formId],
    queryFn: ({ signal }) => workspace.api.get<FormDefinition>(`/api/forms/${formId}`, signal),
    enabled: Boolean(formId),
  })
  const persistentDistribution = useQuery({
    queryKey: ['form-distribution', formId],
    queryFn: ({ signal }) => workspace.api.get<FormDistributionSummary>(`/api/forms/${formId}/distribution`, signal),
    enabled: Boolean(formId && form.data?.status === 'Published'),
    retry: false,
  })
  useEffect(() => {
    if (new URLSearchParams(location.search).get('tab') === 'submissions' && canViewSubmissions) {
      setTab('submissions')
    }
  }, [location.search, canViewSubmissions])
  useEffect(() => {
    if (!form.data) return
    setName(form.data.name)
    setDescription(form.data.description || '')
    if (form.data.draft && hydratedDraft.current !== `${form.data.draft.formVersionId}:${form.data.draft.rowVersion}`) {
      setDesignerDefinition(normalizeDefinition(form.data.draft.definition, form.data.name))
      setGovernance(governanceFrom(form.data.draft))
      setDesignSurface(form.data.draft.definition.pdfLayout ? 'pdf' : 'web')
      setDirty(false)
      hydratedDraft.current = `${form.data.draft.formVersionId}:${form.data.draft.rowVersion}`
    }
  }, [form.data])
  useEffect(() => setCreateOpen(location.pathname === '/forms/new'), [location.pathname])
  useEffect(() => setWarningsAcknowledged(false), [form.data?.draft?.rowVersion])
  useEffect(() => {
    const timer = window.setTimeout(() => setValidationDefinition(designerDefinition), 350)
    return () => window.clearTimeout(timer)
  }, [designerDefinition])

  const refresh = async (id?: string) => {
    await queryClient.invalidateQueries({ queryKey: ['forms'] })
    if (id) await queryClient.invalidateQueries({ queryKey: ['form', id] })
  }
  const save = useMutation({
    mutationFn: async () => {
      const current = form.data
      if (!current?.draft) throw new Error('This form does not have an editable draft.')
      return workspace.api.request<FormDefinition>(`/api/forms/${current.formId}/draft`, {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          name, description: description || null, schemaVersion: current.draft.schemaVersion,
          definition: designerDefinition || current.draft.definition, mapping: governance.mapping,
          accessPolicy: governance.access, roomId: governance.roomId || null,
          baseFolderId: governance.baseFolderId || null, documentTypeId: governance.documentTypeId || null,
          documentTypeRowVersion: governance.documentTypeRowVersion || null,
          workflowId: governance.workflowId || null, workflowVersion: governance.workflowVersion || null,
          destinationPattern: governance.destinationPattern || null, formRowVersion: current.rowVersion,
          draftRowVersion: current.draft.rowVersion,
        }),
      })
    },
    onSuccess: saved => {
      setDirty(false)
      if (saved.draft) {
        setDesignerDefinition(normalizeDefinition(saved.draft.definition, saved.name))
        setGovernance(governanceFrom(saved.draft))
        hydratedDraft.current = `${saved.draft.formVersionId}:${saved.draft.rowVersion}`
      }
      void refresh(saved.formId)
    },
  })
  const schemaValidation = useQuery({
    queryKey: ['form-schema-validation', formId, validationDefinition],
    queryFn: ({ signal }) => workspace.api.postJson<FormSchemaValidationResult>(`/api/forms/${formId}/validate`, { definition: validationDefinition }, signal),
    enabled: Boolean(formId && validationDefinition),
  })
  const serverPreview = useQuery({
    queryKey: ['form-server-preview', formId, designerDefinition, previewValues],
    queryFn: ({ signal }) => workspace.api.postJson<{ states: Record<string, unknown> }>(`/api/forms/${formId}/preview`, { definition: designerDefinition, values: previewValues }, signal),
    enabled: Boolean(previewOpen && formId && designerDefinition && schemaValidation.data?.isValid),
  })
  const configurationOptions = useQuery({
    queryKey: ['form-configuration-options', governance.roomId],
    queryFn: ({ signal }) => workspace.api.get<FormConfigurationOptions>(`/api/forms/configuration-options?roomId=${governance.roomId}`, signal),
    enabled: Boolean(formId && governance.roomId),
  })
  useEffect(() => {
    if (tab !== 'mapping' || !governance.roomId) return
    void queryClient.invalidateQueries({ queryKey: ['form-configuration-options', governance.roomId] })
  }, [tab, governance.roomId, queryClient])
  useEffect(() => {
    if (tab !== 'mapping' || !governance.documentTypeId) return
    const currentType = configurationOptions.data?.documentTypes.find(item => item.documentTypeId === governance.documentTypeId)
    if (!currentType || currentType.rowVersion === governance.documentTypeRowVersion) return
    setGovernance(current => current.documentTypeId === currentType.documentTypeId
      ? { ...current, documentTypeRowVersion: currentType.rowVersion }
      : current)
    setDirty(true)
    setWarningsAcknowledged(false)
  }, [tab, configurationOptions.data, governance.documentTypeId, governance.documentTypeRowVersion])
  const publishReview = useQuery({
    queryKey: ['form-publish-review', formId, form.data?.draft?.rowVersion],
    queryFn: ({ signal }) => workspace.api.postJson<PublishReview>(`/api/forms/${formId}/publish-review`, { sampleValues: previewValues }, signal),
    enabled: Boolean(formId && form.data?.draft && tab === 'review' && !dirty && !save.isPending),
  })
  const publish = useMutation({
    mutationFn: () => {
      if (!form.data?.draft) throw new Error('Save the form before publishing.')
      return workspace.api.postJson<{ form: FormDefinition; publicPath: string }>(`/api/forms/${form.data.formId}/publish`, { formRowVersion: form.data.rowVersion, draftRowVersion: form.data.draft.rowVersion, sampleValues: previewValues, warningsAcknowledged })
    },
    onSuccess: async result => { setPublishedPath(result.publicPath); setPublishOpen(false); hydratedDraft.current = undefined; await queryClient.invalidateQueries({queryKey:['form-distribution',result.form.formId]}); await refresh(result.form.formId) },
  })
  const archive = useMutation({
    mutationFn: (current: FormDefinition) => workspace.api.postJson<FormDefinition>(
      `/api/forms/${current.formId}/archive`, { rowVersion: current.rowVersion }),
    onSuccess: async () => { await refresh(); navigate('/forms') },
  })

  const filtered = useMemo(() => {
    const value = search.trim().toLocaleLowerCase()
    return (forms.data || []).filter(item => !value
      || [item.name, item.formCode, item.description, item.status].some(field => field?.toLocaleLowerCase().includes(value)))
  }, [forms.data, search])

  useEffect(() => {
    if (!dirty || !canManage || !form.data?.draft || save.isPending || save.error) return
    const timer = window.setTimeout(() => save.mutate(), 1200)
    return () => window.clearTimeout(timer)
  }, [dirty, canManage, designerDefinition, governance, name, description, form.data?.draft?.rowVersion, save.isPending, save.error])
  useEffect(() => {
    if (!dirty) return
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue = '' }
    window.addEventListener('beforeunload', warn); return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])
  useEffect(() => {
    if (!dirty) return
    const guardLinks = (event: MouseEvent) => {
      const anchor = event.target instanceof Element ? event.target.closest('a[href]') : null
      if (!(anchor instanceof HTMLAnchorElement) || anchor.target === '_blank') return
      const target = new URL(anchor.href, window.location.href)
      if (target.origin !== window.location.origin || target.href === window.location.href) return
      event.preventDefault()
      if (window.confirm('This form has unsaved changes. Leave the editor and discard them?')) navigate(`${target.pathname}${target.search}${target.hash}`)
    }
    document.addEventListener('click', guardLinks, true); return () => document.removeEventListener('click', guardLinks, true)
  }, [dirty, navigate])

  const changeDefinition = (next: CanonicalFormDefinition) => {
    setDesignerDefinition({ ...next, title: name || next.title })
    const retainedKeys = new Set(allElements(next).map(element => element.elementKey))
    setGovernance(current => ({ ...current, mapping: { ...current.mapping,
      fields: current.mapping.fields.filter(field => field.sourceKind !== 'FormField' || Boolean(field.elementKey && retainedKeys.has(field.elementKey))),
    } }))
    setDirty(true)
    save.reset()
  }
  const changeName = (value: string) => {
    setName(value); setDirty(true); save.reset()
    setDesignerDefinition(current => current ? { ...current, title: value } : current)
  }
  const changeDescription = (value: string) => { setDescription(value); setDirty(true); save.reset() }
  const changeGovernance = (value: FormGovernanceState) => { setGovernance(value); setDirty(true); save.reset() }
  const leaveEditor = () => { if (!dirty || window.confirm('This form has unsaved changes. Leave the editor and discard them?')) navigate('/forms') }
  const reloadDraft = async () => { hydratedDraft.current = undefined; setDirty(false); save.reset(); await form.refetch() }

  if (formId) {
    return <AppShell pageTitle="Forms" showDocumentTools={false}>
      <section className="access-page forms-page">
        <div className="page-heading form-editor-heading">
          <div className="form-editor-title">
            <button className="icon-button" onClick={leaveEditor} aria-label="Back to forms"><ArrowLeft size={18} /></button>
            <span><h1>{name || form.data?.name || 'Form'}</h1><p>{form.data ? `${statusLabel(form.data.status)} · ${save.isPending ? 'Saving' : save.error ? 'Save failed' : dirty ? 'Unsaved changes' : `Saved ${relativeDate(form.data.updatedAt)}`}` : 'Loading form...'}</p></span>
          </div>
          <div className="heading-actions">
            {persistentDistribution.data?.linkAvailable && persistentDistribution.data.publicPath && <>
              <button className="button" onClick={() => void navigator.clipboard.writeText(`${window.location.origin}${persistentDistribution.data!.publicPath}`)}><Link2 size={16} />Copy customer link</button>
              <button className="button" onClick={() => window.open(`${window.location.origin}${persistentDistribution.data!.publicPath}`, '_blank', 'noopener,noreferrer')}><ExternalLink size={16} />Open customer form</button>
            </>}
            <button className="button" onClick={() => setDuplicateOpen(true)} disabled={!form.data || !canManage}><Copy size={16} />Duplicate</button>
            <button className="button" onClick={() => setTemplateOpen(true)} disabled={!form.data?.draft || !canManage || dirty || save.isPending || form.data.status === 'Archived'} title={dirty ? 'Save changes before creating a template' : 'Save an immutable reusable snapshot'}><LayoutTemplate size={16} />Save as template</button>
            <button className="button" onClick={() => setPreviewOpen(true)} disabled={!designerDefinition}><Eye size={16} />Preview</button>
            <button className="button" onClick={() => save.mutate()} disabled={!canManage || !form.data?.draft || save.isPending || form.data.status === 'Archived'}><Save size={16} />{save.isPending ? 'Saving...' : 'Save'}</button>
            <button className="button button--primary" disabled={!canPublish || dirty || !publishReview.data?.canPublish || (publishReview.data.diagnostics.some(item => item.severity === 'Warning') && !warningsAcknowledged) || publish.isPending} title={dirty ? 'Save changes before publishing' : publishReview.data?.canPublish ? 'Publish this immutable version' : 'Open Review and resolve publication issues'} onClick={() => publishReview.data?.canPublish ? setPublishOpen(true) : setTab('review')}><ShieldCheck size={16} />Publish</button>
            <button className="button button--danger-link" onClick={() => setArchiveOpen(true)} disabled={!form.data || !canManage || archive.isPending || form.data.status === 'Archived'}><Archive size={15} />Archive</button>
          </div>
        </div>
        {(form.error || save.error || archive.error) && <div className="inline-error form-save-error" role="alert"><span>{(form.error || save.error || archive.error)?.message}</span>{save.error && <button className="button button--small" onClick={() => void reloadDraft()}>Reload server draft</button>}</div>}
        {publishedPath && <div className="inline-notice form-published-notice" role="status" aria-live="polite"><Check size={16} aria-hidden="true" /><span>Version published. The hosted customer link is ready.</span><button className="button button--small" onClick={() => void navigator.clipboard.writeText(`${window.location.origin}${publishedPath}`)}><Link2 size={13} aria-hidden="true" />Copy link</button></div>}
        {schemaValidation.data?.issues.some(issue => issue.severity === 'Error') && <div className="inline-notice" role="status">Design validation found {schemaValidation.data.issues.filter(issue => issue.severity === 'Error').length} issue(s). Open Preview to review the current form behavior.</div>}
        <nav className="app-tabs forms-editor-tabs" aria-label="Form editor" role="tablist">
          <Tab active={tab === 'design'} label="Design" onClick={() => setTab('design')} />
          <Tab active={tab === 'mapping'} label="Data mapping" onClick={() => setTab('mapping')} />
          <Tab active={tab === 'destination'} label="Destination" onClick={() => setTab('destination')} />
          <Tab active={tab === 'access'} label="Access" onClick={() => setTab('access')} />
          <Tab active={tab === 'review'} label="Review" onClick={() => setTab('review')} />
          {canViewSubmissions && <Tab active={tab === 'submissions'} label="Submissions" onClick={() => setTab('submissions')} />}
        </nav>
        <section id="form-editor-panel" className="admin-panel form-phase-one-surface" role="tabpanel" aria-labelledby={`form-editor-tab-${tab}`} tabIndex={0}>
          {form.isLoading ? <div className="admin-loading" role="status">Loading form...</div> : form.data ? <>
            {tab === 'submissions' ? <FormSubmissionsPanel formId={form.data.formId} canRetry={canRetrySubmissions} /> : tab === 'design' && designerDefinition ? <div className="form-designer-shell"><div className="form-editor-meta"><label className="field"><span>Form name</span><input value={name} disabled={!canManage} onChange={event => changeName(event.target.value)} maxLength={160} /></label><label className="field"><span>Description <small>Optional</small></span><input value={description} disabled={!canManage} onChange={event => changeDescription(event.target.value)} maxLength={1000} /></label><div className="form-design-surface-switch" role="group" aria-label="Form design surface"><button className={designSurface === 'web' ? 'is-active' : ''} aria-pressed={designSurface === 'web'} onClick={() => setDesignSurface('web')}>Web form</button><button className={designSurface === 'pdf' ? 'is-active' : ''} aria-pressed={designSurface === 'pdf'} onClick={() => setDesignSurface('pdf')}>PDF layout</button></div></div>{designSurface === 'web' ? <FormDesigner definition={designerDefinition} readOnly={!canManage || form.data.status === 'Archived'} onChange={changeDefinition} onPreview={() => setPreviewOpen(true)} /> : <Suspense fallback={<div className="admin-loading" role="status">Starting PDF designer...</div>}><PdfFormDesigner formId={form.data.formId} definition={designerDefinition} formRowVersion={form.data.rowVersion} draftRowVersion={form.data.draft?.rowVersion || 0} readOnly={!canManage || form.data.status === 'Archived'} onChange={changeDefinition} /></Suspense>}</div> : tab === 'design' ? <div className="admin-loading" role="status">Preparing designer...</div> : designerDefinition && tab === 'mapping' ? <MappingPanel value={governance} definition={designerDefinition} options={configurationOptions.data} rooms={workspace.bootstrap?.rooms || []} disabled={!canManage || form.data.status === 'Archived'} onChange={changeGovernance} /> : designerDefinition && tab === 'destination' ? <DestinationPanel value={governance} definition={designerDefinition} options={configurationOptions.data} rooms={workspace.bootstrap?.rooms || []} disabled={!canManage || form.data.status === 'Archived'} onChange={changeGovernance} /> : designerDefinition && tab === 'access' ? <><AccessPanel value={governance} definition={designerDefinition} options={configurationOptions.data} rooms={workspace.bootstrap?.rooms || []} disabled={!canManage || form.data.status === 'Archived'} onChange={changeGovernance} /><FormDistributionPanel formId={form.data.formId} published={form.data.status==='Published'||form.data.status==='Paused'} canPublish={canPublish}/><FormBrandingPanel disabled={!canManage || form.data.status === 'Archived'} /><FormInvitationsPanel formId={form.data.formId} definition={designerDefinition} accessMode={governance.access.accessMode} disabled={!canManage || dirty || form.data.status === 'Archived'} /></> : tab === 'review' ? <ReviewPanel review={publishReview.data} loading={publishReview.isLoading || save.isPending} error={publishReview.error} warningsAcknowledged={warningsAcknowledged} onWarningsAcknowledged={setWarningsAcknowledged} /> : <EmptyTab tab={tab} />}
          </> : <div className="admin-empty"><strong>Form not found</strong><span>It may have been archived or removed from this tenant.</span></div>}
        </section>
      </section>
      <DuplicateFormDialog open={duplicateOpen} source={form.data} onOpenChange={setDuplicateOpen} onCreated={created => { void refresh(created.formId); navigate(`/forms/${created.formId}/design`) }} />
      <SaveFormTemplateDialog open={templateOpen} source={form.data} onOpenChange={setTemplateOpen} />
      <Dialog.Root open={previewOpen} onOpenChange={setPreviewOpen}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog form-preview-dialog">
        <div className="dialog__title-row"><div><Dialog.Title>Form preview</Dialog.Title><Dialog.Description className="dialog__description">The same responsive renderer will power the published customer form.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
        <div className="form-preview-toolbar"><span>Preview size</span><div role="group" aria-label="Preview size"><button className={previewDevice === 'desktop' ? 'is-active' : ''} aria-pressed={previewDevice === 'desktop'} onClick={() => setPreviewDevice('desktop')} aria-label="Desktop preview"><Monitor size={15} aria-hidden="true" /></button><button className={previewDevice === 'tablet' ? 'is-active' : ''} aria-pressed={previewDevice === 'tablet'} onClick={() => setPreviewDevice('tablet')} aria-label="Tablet preview"><Tablet size={15} aria-hidden="true" /></button><button className={previewDevice === 'mobile' ? 'is-active' : ''} aria-pressed={previewDevice === 'mobile'} onClick={() => setPreviewDevice('mobile')} aria-label="Mobile preview"><Smartphone size={15} aria-hidden="true" /></button></div></div>
        {schemaValidation.data && !schemaValidation.data.isValid && <div className="inline-error">Resolve {schemaValidation.data.issues.filter(issue => issue.severity === 'Error').length} design validation issue(s) before publishing.</div>}
        {serverPreview.error && <div className="inline-error">Server preview validation failed: {serverPreview.error.message}</div>}
        <div className={`form-preview-frame form-preview-frame--${previewDevice}`}>{designerDefinition && <FormRenderer definition={designerDefinition} values={previewValues} onChange={(key, value) => setPreviewValues(current => ({ ...current, [key]: value }))} preview />}</div>
        <div className="dialog__actions"><Dialog.Close asChild><button className="button button--primary">Close preview</button></Dialog.Close></div>
      </Dialog.Content></Dialog.Portal></Dialog.Root>
      <Dialog.Root open={archiveOpen} onOpenChange={setArchiveOpen}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog">
        <div className="dialog__title-row"><div><Dialog.Title>Archive form?</Dialog.Title><Dialog.Description className="dialog__description">The form leaves the catalog and becomes read-only. Its version history remains available for audit.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
        {archive.error && <p className="form-error">{archive.error.message}</p>}
        <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!form.data || archive.isPending} onClick={() => form.data && archive.mutate(form.data)}>{archive.isPending ? 'Archiving...' : 'Archive'}</button></div>
      </Dialog.Content></Dialog.Portal></Dialog.Root>
      <Dialog.Root open={publishOpen} onOpenChange={setPublishOpen}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog confirm-dialog">
        <div className="dialog__title-row"><div><Dialog.Title>Publish this form?</Dialog.Title><Dialog.Description className="dialog__description">Version {form.data?.draft?.versionNumber} becomes immutable and active. Contentverse creates a new editable draft for future changes.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
        <div className="inline-notice"><ShieldCheck size={16} />The current Document Type, mappings, destination, workflow version, access policy, definition, and PDF template will be frozen together.</div>
        {publish.error && <p className="form-error">{publish.error.message}</p>}
        <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={publish.isPending} onClick={() => publish.mutate()}>{publish.isPending ? 'Publishing...' : 'Publish form'}</button></div>
      </Dialog.Content></Dialog.Portal></Dialog.Root>
    </AppShell>
  }

  return <AppShell pageTitle="Forms" showDocumentTools={false}>
    <section className="access-page forms-page">
      <div className="page-heading access-page__heading">
        <div><h1>Forms</h1><p>Create and publish secure external document-intake forms</p></div>
        <div className="heading-actions">
          <button className="button" onClick={() => void forms.refetch()} disabled={forms.isFetching}><RefreshCw size={16} className={forms.isFetching ? 'spin' : ''} />Refresh</button>
          <button className="button button--primary" onClick={() => navigate('/forms/new')} disabled={!canManage}><Plus size={16} />New form</button>
        </div>
      </div>
      <section className="room-summary-strip" aria-label="Forms overview">
        <Metric icon={FileInput} label="Forms" value={forms.data?.length} />
        <Metric icon={ShieldCheck} label="Published" value={forms.data?.filter(item => item.status === 'Published').length} />
        <Metric icon={Files} label="Drafts" value={forms.data?.filter(item => item.status === 'DraftOnly').length} />
        <Metric icon={Settings} label="Needs attention" value={forms.data?.filter(item => item.status === 'Paused').length} />
      </section>
      <section className="admin-panel forms-list-panel">
        <div className="admin-panel__header">
          <div><h2>Organization forms</h2><p>External intake forms remain versioned, tenant-owned, and audited.</p></div>
          <label className="compact-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search forms" aria-label="Search forms" /></label>
        </div>
        {forms.error && <div className="inline-error">{forms.error.message}</div>}
        <div className="forms-table">
          <div className="forms-table__head"><span>Form</span><span>Access</span><span>Submissions</span><span>Status</span><span>Updated</span><span /></div>
          {forms.isLoading ? <div className="admin-loading">Loading forms...</div> : filtered.length
            ? filtered.map(item => <button className="forms-table__row" key={item.formId} onClick={() => navigate(`/forms/${item.formId}`)}>
                <span className="document-type-name"><i><FileInput size={17} /></i><span><strong>{item.name}</strong><small>{item.description || item.formCode}</small></span></span>
                <span>{accessLabel(item.accessMode)}</span><span>{item.submissionCount}</span>
                <span><i className={`status ${statusClass(item.status)}`}>{statusLabel(item.status)}</i></span>
                <span>{relativeDate(item.updatedAt)}</span><span><ChevronRight size={16} /></span>
              </button>)
            : <div className="admin-empty form-empty"><FileInput size={25} /><strong>{search ? 'No forms match your search' : 'No forms yet'}</strong><span>{search ? 'Try another name, code, or status.' : 'Create a form to collect customer information and supporting documents.'}</span>{!search && <button className="button button--primary" onClick={() => navigate('/forms/new')}><Plus size={15} />New form</button>}</div>}
        </div>
      </section>
    </section>
    <CreateFormDialog open={createOpen} onOpenChange={open => { setCreateOpen(open); if (!open) navigate('/forms') }} onCreated={created => { void refresh(created.formId); navigate(`/forms/${created.formId}/design`) }} />
  </AppShell>
}

function DuplicateFormDialog({ open, source, onOpenChange, onCreated }: { open: boolean; source?: FormDefinition; onOpenChange: (open: boolean) => void; onCreated: (form: FormDefinition) => void }) {
  const workspace = useWorkspace()
  const [name, setName] = useState('')
  const [code, setCode] = useState('')
  useEffect(() => { if (open && source) { setName(`${source.name} copy`); setCode(`${source.formCode}-copy`) } }, [open, source])
  const duplicate = useMutation({
    mutationFn: () => workspace.api.postJson<FormDefinition>(`/api/forms/${source?.formId}/duplicate`, { name, formCode: code, description: source?.description || null }),
    onSuccess: onCreated,
  })
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Duplicate form</Dialog.Title><Dialog.Description className="dialog__description">Create an independent draft from the current definition.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <label className="field"><span>Name</span><input value={name} onChange={event => setName(event.target.value)} maxLength={160} /></label>
    <label className="field"><span>Permanent form code</span><input value={code} onChange={event => setCode(codeFrom(event.target.value))} maxLength={80} /></label>
    {duplicate.error && <p className="form-error">{duplicate.error.message}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!name.trim() || !code || duplicate.isPending} onClick={() => duplicate.mutate()}>{duplicate.isPending ? 'Duplicating...' : 'Duplicate'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function CreateFormDialog({ open, onOpenChange, onCreated }: { open: boolean; onOpenChange: (open: boolean) => void; onCreated: (form: FormDefinition) => void }) {
  const workspace = useWorkspace()
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [mode, setMode] = useState<StartMode>('BlankWeb')
  const [templateId, setTemplateId] = useState('')
  const templates = useQuery({
    queryKey: ['form-templates'],
    queryFn: ({ signal }) => workspace.api.get<FormTemplateSummary[]>('/api/forms/templates', signal),
    enabled: open,
  })
  const create = useMutation({
    mutationFn: () => mode === 'Template'
      ? workspace.api.postJson<FormDefinition>(`/api/forms/templates/${templateId}/create-form`, {
          name, description: description || null, formCode: codeFrom(name),
        })
      : workspace.api.postJson<FormDefinition>('/api/forms', {
          name, description: description || null, formCode: codeFrom(name), startMode: mode,
        }),
    onSuccess: onCreated,
  })
  useEffect(() => { if (open) { setName(''); setDescription(''); setMode('BlankWeb'); setTemplateId(''); create.reset() } }, [open])
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog create-form-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>New form</Dialog.Title><Dialog.Description className="dialog__description">Name the intake form and choose how to begin.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <label className="field"><span>Name</span><input autoFocus value={name} onChange={event => setName(event.target.value)} placeholder="Property damage claim" maxLength={160} /></label>
    <label className="field"><span>Description <small>Optional</small></span><textarea value={description} onChange={event => setDescription(event.target.value)} maxLength={1000} /></label>
    <div className="form-start-options" role="radiogroup" aria-label="Start from">
      <StartOption selected={mode === 'BlankWeb'} icon={FileInput} title="Blank web form" detail="Build a responsive customer form" onClick={() => setMode('BlankWeb')} />
      <StartOption selected={mode === 'UploadPdf'} icon={Upload} title="Upload PDF" detail="Prepare a PDF-based form draft" onClick={() => setMode('UploadPdf')} />
      <StartOption selected={mode === 'Template'} icon={LayoutTemplate} title="Use template" detail="Start from a reusable snapshot" onClick={() => setMode('Template')} />
    </div>
    {mode === 'Template' && <div className="form-template-picker" aria-label="Reusable form templates">
      {templates.isLoading ? <div className="admin-loading">Loading templates...</div> : templates.error ? <p className="form-error">{templates.error.message}</p> : templates.data?.length
        ? templates.data.map(template => <button type="button" key={template.templateId} className={templateId === template.templateId ? 'is-selected' : ''} onClick={() => setTemplateId(template.templateId)}><span><LayoutTemplate size={16} /></span><span><strong>{template.name}</strong><small>{template.description || template.templateCode}</small></span><i>{template.hasPdfTemplate ? 'PDF' : 'Web'}</i></button>)
        : <div className="admin-empty"><LayoutTemplate size={22} /><strong>No reusable templates yet</strong><span>Open a saved form and choose Save as template.</span></div>}
    </div>}
    {create.error && <p className="form-error">{create.error.message}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!name.trim() || create.isPending || (mode === 'Template' && !templateId)} onClick={() => create.mutate()}>{create.isPending ? 'Creating...' : 'Create form'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function SaveFormTemplateDialog({ open, source, onOpenChange }: { open: boolean; source?: FormDefinition; onOpenChange: (open: boolean) => void }) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [name, setName] = useState('')
  const [code, setCode] = useState('')
  const [description, setDescription] = useState('')
  const saveTemplate = useMutation({
    mutationFn: () => {
      if (!source?.draft) throw new Error('Save the form before creating a template.')
      return workspace.api.postJson<FormTemplateSummary>(`/api/forms/${source.formId}/templates`, {
        name, templateCode: code, description: description || null,
        formRowVersion: source.rowVersion, draftRowVersion: source.draft.rowVersion,
      })
    },
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['form-templates'] }); onOpenChange(false) },
  })
  useEffect(() => {
    if (!open || !source) return
    setName(`${source.name} template`)
    setCode(codeFrom(`${source.formCode}-template`))
    setDescription(source.description || '')
    saveTemplate.reset()
  }, [open, source?.formId])
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>Save as template</Dialog.Title><Dialog.Description className="dialog__description">Capture the current saved design and configuration as an immutable tenant template.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <label className="field"><span>Template name</span><input autoFocus value={name} onChange={event => setName(event.target.value)} maxLength={160} /></label>
    <label className="field"><span>Template code</span><input value={code} onChange={event => setCode(codeFrom(event.target.value))} maxLength={80} /></label>
    <label className="field"><span>Description <small>Optional</small></span><textarea value={description} onChange={event => setDescription(event.target.value)} maxLength={1000} /></label>
    <div className="inline-notice"><LayoutTemplate size={16} />Forms created later receive an independent copy. Template changes never alter existing forms.</div>
    {saveTemplate.error && <p className="form-error">{saveTemplate.error.message}</p>}
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={!name.trim() || !code || saveTemplate.isPending} onClick={() => saveTemplate.mutate()}>{saveTemplate.isPending ? 'Saving...' : 'Save template'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function StartOption({ selected, icon: Icon, title, detail, disabled, onClick }: { selected: boolean; icon: typeof FileInput; title: string; detail: string; disabled?: boolean; onClick: () => void }) {
  return <button type="button" role="radio" aria-checked={selected} tabIndex={selected ? 0 : -1} className={`form-start-option${selected ? ' is-selected' : ''}`} disabled={disabled} onKeyDown={event => rovingKey(event, '[role="radio"]')} onClick={onClick}><span><Icon size={18} aria-hidden="true" /></span><strong>{title}</strong><small>{detail}</small></button>
}

function Tab({ active, label, onClick }: { active: boolean; label: string; onClick: () => void }) {
  const tabKey = label === 'Data mapping' ? 'mapping' : label.toLowerCase().replace(/\s+/g, '-')
  return <button id={`form-editor-tab-${tabKey}`} role="tab" aria-selected={active} aria-controls="form-editor-panel" tabIndex={active ? 0 : -1} className={active ? 'is-active' : ''} onKeyDown={event => rovingKey(event, '[role="tab"]')} onClick={onClick}>{label}</button>
}

function rovingKey(event: ReactKeyboardEvent<HTMLElement>, selector: string) {
  if (!['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key)) return
  const container = event.currentTarget.closest('[role="tablist"], [role="radiogroup"]')
  const options = Array.from(container?.querySelectorAll<HTMLElement>(selector) || []).filter(item => !item.matches(':disabled'))
  if (!options.length) return
  event.preventDefault()
  const current = Math.max(0, options.indexOf(event.currentTarget))
  const next = event.key === 'Home' ? 0 : event.key === 'End' ? options.length - 1 : (current + (event.key === 'ArrowLeft' || event.key === 'ArrowUp' ? -1 : 1) + options.length) % options.length
  options[next].focus()
  options[next].click()
}
function Metric({ icon: Icon, label, value }: { icon: typeof FileInput; label: string; value?: number }) { return <div><span><Icon size={17} /></span><p><strong>{value ?? '—'}</strong>{label}</p></div> }
function EmptyTab({ tab }: { tab: Exclude<EditorTab, 'design' | 'submissions'> }) {
  const labels = { mapping: ['Data mapping', 'Map form values to Document Type index fields in Phase 4.'], destination: ['Destination', 'Choose the room, base folder, and safe path pattern in Phase 4.'], access: ['Access', 'Configure public or verified access when publishing is introduced.'], review: ['Review', 'Validation and publishing controls arrive after design and mapping.'] } as const
  return <div className="admin-empty form-tab-empty"><Settings size={24} /><strong>{labels[tab][0]}</strong><span>{labels[tab][1]}</span></div>
}
function governanceFrom(draft: FormVersion): FormGovernanceState {
  const mapping = draft.mapping && Array.isArray(draft.mapping.fields) ? draft.mapping as unknown as FormGovernanceState['mapping'] : { schemaVersion: '1.0' as const, fields: [] }
  const access = draft.accessPolicy && typeof draft.accessPolicy.accessMode === 'string' ? draft.accessPolicy as unknown as FormGovernanceState['access'] : emptyGovernance().access
  return { roomId: draft.roomId || '', baseFolderId: draft.baseFolderId || '', documentTypeId: draft.documentTypeId || '', documentTypeRowVersion: draft.documentTypeRowVersion, workflowId: draft.workflowId || '', workflowVersion: draft.workflowVersion, destinationPattern: draft.destinationPattern || '', mapping, access }
}
function codeFrom(value: string) { return value.trim().toLowerCase().replace(/[^a-z0-9_-]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 80) }
function accessLabel(value?: string) { return value === 'VerifiedEmail' ? 'Verified' : value === 'InvitationOnly' ? 'Invitation' : value || 'Not published' }
function statusLabel(value: FormStatus) { return value === 'DraftOnly' ? 'Draft' : value }
function statusClass(value: FormStatus) { return value === 'Published' ? 'status--success' : value === 'Paused' ? 'status--warning' : value === 'Archived' ? 'status--neutral' : 'status--info' }
function relativeDate(value: string) { const time = new Date(value); const days = Math.floor((Date.now() - time.getTime()) / 86_400_000); return days <= 0 ? 'Today' : days === 1 ? 'Yesterday' : time.toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) }
