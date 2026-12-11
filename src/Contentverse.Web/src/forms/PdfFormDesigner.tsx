import {
  FormDesigner as SyncfusionFormDesigner,
  FormFields,
  Inject,
  Magnification,
  Navigation,
  PdfViewerComponent,
  ThumbnailView,
  Toolbar,
} from '@syncfusion/ej2-react-pdfviewer'
import type { FormFieldAddArgs, FormFieldMoveArgs, FormFieldPropertiesChangeArgs, FormFieldRemoveArgs, FormFieldResizeArgs, FormFieldType } from '@syncfusion/ej2-pdfviewer'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, FileCheck2, FileUp, LoaderCircle, MapPin, RefreshCw, ShieldAlert } from 'lucide-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import '../syncfusion-pdfviewer.css'
import { useWorkspace } from '../workspace/workspace-context'
import { allElements, inputKinds } from './models'
import type { CanonicalFormDefinition, FormElement, FormPdfBounds, FormPdfPlacement } from './models'

interface PdfSourceField { name: string; kind: string; pageNumber: number; x: number; y: number; width: number; height: number }
interface PdfTemplate { formVersionId: string; objectId: string; originalFileName: string; mediaType: string; sizeBytes: number; sha256: string; pageCount: number; sourceFields: PdfSourceField[]; rowVersion: number; updatedAt: string }
interface PdfTemplateSaveResult { form: unknown; template: PdfTemplate }
interface FieldEventShape { field: { name?: string; customData?: Record<string, unknown>; zoomValue?: number; bounds?: BoundsShape; lineBound?: BoundsShape }; pageIndex: number }
interface BoundsShape { X?: number; Y?: number; Width?: number; Height?: number; x?: number; y?: number; width?: number; height?: number }

export function PdfFormDesigner({ formId, definition, formRowVersion, draftRowVersion, readOnly, onChange }: {
  formId: string
  definition: CanonicalFormDefinition
  formRowVersion: number
  draftRowVersion: number
  readOnly: boolean
  onChange: (definition: CanonicalFormDefinition) => void
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const viewer = useRef<PdfViewerComponent>(null)
  const fileInput = useRef<HTMLInputElement>(null)
  const loadingPlacements = useRef(false)
  const [sourceUrl, setSourceUrl] = useState<string>()
  const [resourcesReady, setResourcesReady] = useState(false)
  const [viewerReady, setViewerReady] = useState(false)
  const fields = useMemo(() => allElements(definition).filter(element => inputKinds.has(element.kind)), [definition])
  const selectedElementKey = fields[0]?.elementKey || ''
  const [sourceMappings, setSourceMappings] = useState<Record<string, string>>({})
  const template = useQuery({
    queryKey: ['form-pdf-template', formId],
    queryFn: ({ signal }) => workspace.api.get<PdfTemplate>(`/api/forms/${formId}/pdf-template`, signal),
    retry: false,
  })
  useEffect(() => {
    if (!template.data) { setSourceUrl(undefined); return }
    let disposed = false
    let url: string | undefined
    void workspace.api.download(`/api/forms/${formId}/pdf-template/content`).then(blob => {
      if (disposed) return
      url = URL.createObjectURL(blob); setSourceUrl(url)
    })
    return () => { disposed = true; if (url) URL.revokeObjectURL(url) }
  }, [formId, template.data?.objectId, workspace.api])
  useEffect(() => {
    if (resourcesReady && sourceUrl && viewer.current) viewer.current.load(sourceUrl, '')
  }, [resourcesReady, sourceUrl])

  const upload = useMutation({
    mutationFn: async (file: File) => {
      const body = new FormData(); body.append('file', file); body.append('formRowVersion', String(formRowVersion)); body.append('draftRowVersion', String(draftRowVersion))
      return workspace.api.put<PdfTemplateSaveResult>(`/api/forms/${formId}/pdf-template`, body)
    },
    onSuccess: async result => {
      queryClient.setQueryData(['form-pdf-template', formId], result.template)
      await queryClient.invalidateQueries({ queryKey: ['form', formId] })
      setViewerReady(false)
    },
  })
  const renderPreview = useMutation({
    mutationFn: () => workspace.api.postDownload(`/api/forms/${formId}/pdf-preview`, { definition, values: sampleValues(fields), reference: 'PREVIEW', supportingFileNames: ['supporting-document.pdf'] }),
    onSuccess: blob => { const url = URL.createObjectURL(blob); const anchor = document.createElement('a'); anchor.href = url; anchor.download = `${definition.title || 'form'}-preview.pdf`; anchor.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000) },
  })

  const placements = definition.pdfLayout?.placements || []
  const commitPlacements = (next: FormPdfPlacement[], status: 'Ready' | 'NeedsReview' = 'Ready') => {
    if (!definition.pdfLayout) return
    onChange({ ...definition, pdfLayout: { ...definition.pdfLayout, status, placements: next } })
  }
  const syncEvent = (event: FieldEventShape, suppliedBounds?: BoundsShape) => {
    if (loadingPlacements.current) return
    const custom = event.field.customData || {}
    const elementKey = String(custom.contentverseElementKey || fieldKeyFromName(event.field.name) || '')
    const placementKey = String(custom.contentversePlacementKey || `pdf_${elementKey}`)
    if (!elementKey || !fields.some(field => field.elementKey === elementKey)) return
    const normalized = normalizeBounds(suppliedBounds || event.field.bounds || event.field.lineBound, event.pageIndex, event.field.zoomValue || 1, viewer.current)
    if (!normalized) return
    const placement: FormPdfPlacement = { placementKey, elementKey, pageNumber: event.pageIndex + 1, bounds: normalized }
    commitPlacements([...placements.filter(item => item.placementKey !== placementKey), placement])
  }
  const removeEvent = (event: FieldEventShape) => {
    const placementKey = String(event.field.customData?.contentversePlacementKey || '')
    if (placementKey) commitPlacements(placements.filter(item => item.placementKey !== placementKey))
  }
  const placeField = (element: FormElement) => {
    const placementKey = uniquePlacementKey(element.elementKey, placements)
    const settings = { name: `cv_${element.elementKey}_${placementKey}`, tooltip: element.label, isRequired: Boolean(element.required), customData: { contentverseElementKey: element.elementKey, contentversePlacementKey: placementKey } }
    viewer.current?.formDesignerModule?.setFormFieldMode(syncfusionKind(element), settings as never)
  }
  const mapSource = (source: PdfSourceField) => {
    const elementKey = sourceMappings[source.name] || selectedElementKey
    if (!elementKey) return
    const placementKey = uniquePlacementKey(`acro_${safeKey(source.name)}`, placements)
    commitPlacements([...placements, { placementKey, elementKey, pageNumber: source.pageNumber, bounds: { x: source.x, y: source.y, width: source.width, height: source.height }, sourceFieldName: source.name }])
  }
  const loadCanonicalPlacements = () => {
    if (!viewer.current || !template.data) return
    loadingPlacements.current = true
    try {
      placements.filter(item => !item.sourceFieldName && item.pageNumber <= template.data.pageCount).forEach(item => {
        const element = fields.find(field => field.elementKey === item.elementKey); const page = viewer.current?.viewerBase.pageSize[item.pageNumber - 1]
        if (!element || !page) return
        viewer.current?.formDesignerModule?.addFormField(syncfusionKind(element), {
          name: `cv_${element.elementKey}_${item.placementKey}`, pageNumber: item.pageNumber,
          bounds: { X: item.bounds.x * page.width, Y: item.bounds.y * page.height, Width: item.bounds.width * page.width, Height: item.bounds.height * page.height },
          tooltip: element.label, isRequired: Boolean(element.required), customData: { contentverseElementKey: element.elementKey, contentversePlacementKey: item.placementKey },
        } as never, false, item.placementKey)
      })
    } finally { window.setTimeout(() => { loadingPlacements.current = false }, 0) }
  }

  const missingPlacements = placements.filter(item => template.data && item.pageNumber > template.data.pageCount)
  const licenseConfigured = Boolean(import.meta.env.VITE_SYNCFUSION_LICENSE_KEY?.trim())
  if (!licenseConfigured) return <div className="inline-error"><ShieldAlert size={16} /><span>Configure the Syncfusion browser and API license keys before designing a PDF layout.</span></div>
  return <div className="pdf-form-designer">
    <header className="pdf-designer-toolbar">
      <div><strong>PDF layout</strong><span>{template.data ? `${template.data.originalFileName} · ${template.data.pageCount} page${template.data.pageCount === 1 ? '' : 's'}` : 'Upload the customer-facing PDF template.'}</span></div>
      <div><input ref={fileInput} type="file" accept="application/pdf,.pdf" hidden onChange={event => { const file = event.target.files?.[0]; if (file) upload.mutate(file); event.target.value = '' }} /><button className="button" disabled={readOnly || upload.isPending} onClick={() => fileInput.current?.click()}>{upload.isPending ? <LoaderCircle className="spin" size={14} /> : template.data ? <RefreshCw size={14} /> : <FileUp size={14} />}{template.data ? 'Replace PDF' : 'Upload PDF'}</button><button className="button button--primary" disabled={!template.data || renderPreview.isPending || missingPlacements.length > 0} onClick={() => renderPreview.mutate()}><Download size={14} />Completed PDF preview</button></div>
    </header>
    {upload.error && <div className="inline-error">{upload.error.message}</div>}
    {missingPlacements.length > 0 && <div className="inline-notice"><ShieldAlert size={15} />{missingPlacements.length} placement{missingPlacements.length === 1 ? '' : 's'} reference a page missing from this replacement PDF. Move or remove them before publishing.</div>}
    {!template.data && !template.isLoading ? <button className="pdf-template-empty" disabled={readOnly} onClick={() => fileInput.current?.click()}><FileUp size={28} /><strong>Upload a PDF template</strong><span>Contentverse encrypts the original and discovers any existing fillable fields for mapping.</span></button> : template.data && sourceUrl ? <div className="pdf-designer-workspace">
      <aside className="pdf-field-panel"><div className="pdf-field-panel-heading"><strong>Form fields</strong><span>Select Place, then draw on the PDF.</span></div>{fields.map(field => <div className="pdf-place-field" key={field.elementKey}><div><strong>{field.label}</strong><span>{field.kind}</span></div><button className="button button--small" disabled={readOnly || !viewerReady} onClick={() => placeField(field)}><MapPin size={12} />Place</button></div>)}</aside>
      <main className="pdf-viewer-designer-host"><PdfViewerComponent
        id={`contentverse-form-pdf-designer-${formId}`} ref={viewer} resourceUrl="/ej2-pdfviewer-lib" height="100%" width="100%"
        enableToolbar toolbarSettings={{ toolbarItems: ['PageNavigationTool', 'MagnificationTool', 'PanTool', 'SelectionTool', 'UndoRedoTool'] }}
        enableFormFields enableFormDesignerToolbar={false} enableAnnotation={false} enableDownload={false} enablePrint={false}
        resourcesLoaded={() => setResourcesReady(true)} documentLoad={() => { setViewerReady(true); loadCanonicalPlacements() }}
        formFieldAdd={event => syncEvent(event as FormFieldAddArgs as FieldEventShape)}
        formFieldMove={event => syncEvent(event as FormFieldMoveArgs as FieldEventShape, (event as FormFieldMoveArgs).currentPosition)}
        formFieldResize={event => syncEvent(event as FormFieldResizeArgs as FieldEventShape, (event as FormFieldResizeArgs).currentPosition)}
        formFieldPropertiesChange={event => syncEvent(event as FormFieldPropertiesChangeArgs as FieldEventShape)}
        formFieldRemove={event => removeEvent(event as FormFieldRemoveArgs as FieldEventShape)}>
        <Inject services={[Toolbar, Magnification, Navigation, ThumbnailView, FormFields, SyncfusionFormDesigner]} />
      </PdfViewerComponent></main>
      <aside className="pdf-source-panel"><div className="pdf-field-panel-heading"><strong>Existing PDF fields</strong><span>{template.data.sourceFields.length ? 'Map discovered fields to Contentverse fields.' : 'No AcroForm fields were detected.'}</span></div>{template.data.sourceFields.map(source => <div className="pdf-source-field" key={`${source.pageNumber}-${source.name}`}><div><FileCheck2 size={13} /><span><strong>{source.name}</strong><small>{source.kind} · Page {source.pageNumber}</small></span></div><select aria-label={`Map ${source.name}`} value={sourceMappings[source.name] || selectedElementKey} disabled={readOnly} onChange={event => setSourceMappings(current => ({ ...current, [source.name]: event.target.value }))}>{fields.map(field => <option key={field.elementKey} value={field.elementKey}>{field.label}</option>)}</select><button className="button button--small" disabled={readOnly || placements.some(item => item.sourceFieldName === source.name)} onClick={() => mapSource(source)}>Map field</button></div>)}</aside>
    </div> : template.isLoading ? <div className="admin-loading">Loading PDF template...</div> : null}
  </div>
}

function normalizeBounds(bounds: BoundsShape | undefined, pageIndex: number, zoom: number, viewer: PdfViewerComponent | null): FormPdfBounds | null {
  const page = viewer?.viewerBase.pageSize[pageIndex]; if (!bounds || !page?.width || !page?.height) return null
  const upper = bounds.X !== undefined; const scale = upper ? Math.max(zoom, .01) : 1
  const x = Number(upper ? bounds.X : bounds.x) / scale / page.width; const y = Number(upper ? bounds.Y : bounds.y) / scale / page.height
  const width = Number(upper ? bounds.Width : bounds.width) / scale / page.width; const height = Number(upper ? bounds.Height : bounds.height) / scale / page.height
  if (![x, y, width, height].every(Number.isFinite)) return null
  const normalizedX = clamp(x); const normalizedY = clamp(y)
  return {
    x: normalizedX,
    y: normalizedY,
    width: clamp(Math.min(width, 1 - normalizedX)),
    height: clamp(Math.min(height, 1 - normalizedY))
  }
}
function syncfusionKind(element: FormElement): FormFieldType { if (element.kind === 'signature') return 'SignatureField'; if (element.kind === 'initials') return 'InitialField'; if (element.kind === 'consent' || element.kind === 'yesNo' || element.kind === 'checkboxGroup') return 'CheckBox'; if (element.kind === 'radioGroup') return 'RadioButton'; if (element.kind === 'dropdown') return 'DropDown'; return 'Textbox' }
function uniquePlacementKey(base: string, placements: FormPdfPlacement[]) { const root = `pdf_${safeKey(base)}`; const used = new Set(placements.map(item => item.placementKey)); let key = root; let index = 2; while (used.has(key)) key = `${root}_${index++}`; return key }
function fieldKeyFromName(name?: string) { const match = name?.match(/^cv_([^_]+)/); return match?.[1] }
function safeKey(value: string) { return value.replace(/[^A-Za-z0-9]+/g, '_').replace(/^_+|_+$/g, '') || 'field' }
function clamp(value: number) { return Math.round(Math.max(0, Math.min(1, value)) * 1_000_000) / 1_000_000 }
function sampleValues(fields: FormElement[]) { return Object.fromEntries(fields.map(field => [field.elementKey, field.kind === 'yesNo' || field.kind === 'consent' ? true : field.kind === 'checkboxGroup' ? [field.options?.[0]?.value || 'Selected'] : field.kind === 'number' || field.kind === 'currency' ? 1250 : `Sample ${field.label}`])) }
