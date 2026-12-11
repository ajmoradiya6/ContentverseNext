import { useQueries, useQuery } from '@tanstack/react-query'
import type { DocumentTypeDefinition, DocumentTypeSummary, SaveWorkflowDraftRequest, WorkflowRequirementTypeOption, WorkflowValidationResult } from '../../types'
import { useWorkspace } from '../../workspace/workspace-context'
import { WorkflowRequirementsEditor } from './WorkflowRequirementsEditor'
import './requirements.css'

export function WorkflowRequirementsPanel({ value, readOnly, onChange }: {
  value: SaveWorkflowDraftRequest
  readOnly: boolean
  onChange: (value: SaveWorkflowDraftRequest) => void
}) {
  const workspace = useWorkspace()
  const tenantId = workspace.selection?.tenantId
  const catalog = useQuery({ queryKey: ['workflow-requirement-types', tenantId], queryFn: ({ signal }) => workspace.api.get<WorkflowRequirementTypeOption[]>('/admin/workflows/requirement-types', signal) })
  const types = useQuery({ queryKey: ['document-types', tenantId], queryFn: ({ signal }) => workspace.api.get<DocumentTypeSummary[]>('/admin/document-types', signal) })
  const selectedIds = [...new Set(value.graph.requirements?.lists.flatMap(list => list.items.flatMap(item => item.field ? [item.field.documentTypeId] : [])) || [])]
  const definitions = useQueries({ queries: selectedIds.map(id => ({
    queryKey: ['requirement-document-type', tenantId, id],
    queryFn: ({ signal }: { signal: AbortSignal }) => workspace.api.get<DocumentTypeDefinition>(`/admin/document-types/${id}`, signal),
    retry: false,
  })) })
  const validation = useQuery({
    queryKey: ['workflow-requirement-validation', tenantId, value],
    queryFn: async ({ signal }) => {
      await new Promise<void>((resolve, reject) => {
        const cancel = () => { clearTimeout(timer); reject(new DOMException('Cancelled', 'AbortError')) }
        const timer = setTimeout(() => { signal.removeEventListener('abort', cancel); resolve() }, 400)
        if (signal.aborted) cancel()
        else signal.addEventListener('abort', cancel, { once: true })
      })
      return workspace.api.postJson<WorkflowValidationResult>('/admin/workflows/validate', { ...value, rowVersion: undefined }, signal)
    },
    enabled: Boolean(value.graph.requirements?.lists.length), retry: false, gcTime: 0,
  })
  const errors = validation.data?.errors.filter(error => error.path.startsWith('graph.requirements')) || []
  const failure = catalog.error || types.error || definitions.find(query => query.error)?.error || validation.error
  const focusSetting = (path: string) => {
    const listPath = path.match(/^graph\.requirements\.lists\[\d+\]/)?.[0]
    const target = document.getElementById(path) || (listPath ? document.getElementById(`${listPath}.name`) : null) || document.getElementById('graph.requirements')
    target?.focus()
    target?.scrollIntoView({ block: 'nearest' })
  }
  return <>
    {failure && <div className="inline-error" role="alert">{failure.message}</div>}
    {(catalog.isPending || types.isPending) && <p role="status">Loading requirement choices…</p>}
    <WorkflowRequirementsEditor graph={value.graph} types={catalog.data || []} documentTypes={types.data || []} definitions={definitions.flatMap(query => query.data ? [query.data] : [])} readOnly={readOnly} onChange={graph => onChange({ ...value, graph })} />
    {errors.length > 0 && <section className="workflow-validation-list" aria-label="Requirement settings to fix" aria-live="polite"><h3>Before activation</h3><p>You can save an incomplete draft and finish these settings later.</p>{errors.map(error => <div key={`${error.path}-${error.code}`}><p>{error.message}</p><button type="button" className="button button--small" onClick={() => focusSetting(error.path)}>Go to setting</button></div>)}</section>}
  </>
}
