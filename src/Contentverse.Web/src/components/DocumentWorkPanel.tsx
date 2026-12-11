import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  BellRing, CheckCircle2, Clock3, FilePlus2, LoaderCircle, MessageSquareText, PenLine,
  Play, RefreshCw, Send, ShieldAlert, SquareCheckBig, Trash2, Upload, UserRoundCheck, Workflow, XCircle,
} from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import type { ChangeEvent, DragEvent } from 'react'
import type { DocumentManifest, DocumentWorkPanelData, UnifiedDocumentWorkflowWork, UserSignatureProfile, WorkflowInstance, WorkflowInstanceDetails, WorkflowSignatureFieldSnapshot, WorkflowStartEligibility, WorkflowTaskSignatureEvidence, WorkflowWorkItem } from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { WorkflowRequirementProgressPanel } from './workflows/WorkflowRequirementProgressPanel'
import { BackgroundResultConfirmation } from './workflows/BackgroundResultConfirmation'

export interface WorkflowSignatureSaveResult {
  documentVersionId: string
  artifactId: string
  fieldNames: string[]
  fieldSnapshot: WorkflowSignatureFieldSnapshot[]
}

type ExpandedWorkView = 'workflow' | 'participants' | 'evidence' | 'coordination'

export function DocumentWorkPanel({ documentId, onDocumentChanged, onSaveSignature, onSaveBeforeTaskCompletion, hasUnsavedDocumentChanges = false, onTaskCompleted, signatureFields = [], onNavigateSignatureField, onApplySignatureProfile, onActiveTaskChange, showTimeline = true }: {
  documentId: string
  onDocumentChanged?: () => void | Promise<void>
  onSaveSignature?: (task: WorkflowWorkItem) => Promise<WorkflowSignatureSaveResult>
  onSaveBeforeTaskCompletion?: () => Promise<boolean>
  hasUnsavedDocumentChanges?: boolean
  onTaskCompleted?: () => void | Promise<void>
  signatureFields?: WorkflowSignatureFieldSnapshot[]
  onNavigateSignatureField?: (fieldName: string) => void
  onApplySignatureProfile?: (task: WorkflowWorkItem, fieldName: string, kind: 'signature' | 'initials') => Promise<void>
  onActiveTaskChange?: (task?: WorkflowWorkItem) => void
  showTimeline?: boolean
}) {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const fileInput = useRef<HTMLInputElement>(null)
  const signatureInput = useRef<HTMLInputElement>(null)
  const initialsInput = useRef<HTMLInputElement>(null)
  const openingTask = useRef<string | undefined>(undefined)
  const [outcome, setOutcome] = useState('')
  const [comment, setComment] = useState('')
  const [activityComment, setActivityComment] = useState('')
  const [terminationReason, setTerminationReason] = useState('')
  const [isDragging, setIsDragging] = useState(false)
  const [attachmentMessage, setAttachmentMessage] = useState('')
  const [signatureIntentConfirmed, setSignatureIntentConfirmed] = useState(false)
  const [externalSignerName, setExternalSignerName] = useState('')
  const [externalSignerEmail, setExternalSignerEmail] = useState('')
  const [externalSignatureSubject, setExternalSignatureSubject] = useState('Please sign this document')
  const [externalSignatureConnectionId, setExternalSignatureConnectionId] = useState('')
  const [salesforceRecordType, setSalesforceRecordType] = useState('Account')
  const [salesforceRecordId, setSalesforceRecordId] = useState('')
  const [salesforceRecordName, setSalesforceRecordName] = useState('')
  const [hubSpotRecordQuery, setHubSpotRecordQuery] = useState('')
  const [crmConnectionId, setCrmConnectionId] = useState('')
  const [sapObjectType, setSapObjectType] = useState('SupplierInvoice')
  const [sapObjectKey, setSapObjectKey] = useState('')
  const [sapObjectLabel, setSapObjectLabel] = useState('')
  const [accountingConnectionId, setAccountingConnectionId] = useState('')
  const [teamsConnectionId, setTeamsConnectionId] = useState('')
  const [quickBooksVendorId, setQuickBooksVendorId] = useState('')
  const [quickBooksAccountId, setQuickBooksAccountId] = useState('')
  const [quickBooksInvoiceNumber, setQuickBooksInvoiceNumber] = useState('')
  const [quickBooksAmount, setQuickBooksAmount] = useState('')
  const [quickBooksTransactionDate, setQuickBooksTransactionDate] = useState(new Date().toISOString().slice(0, 10))
  const [quickBooksDueDate, setQuickBooksDueDate] = useState('')
  const [quickBooksMemo, setQuickBooksMemo] = useState('')
  const [expandedWorkView, setExpandedWorkView] = useState<ExpandedWorkView>()
  const panel = useQuery({
    queryKey: ['document-work-panel', documentId],
    queryFn: async ({ signal }) =>
      (await workspace.api.get<DocumentWorkPanelData | undefined>(`/api/documents/${documentId}/work-panel`, signal)) ?? null,
  })
  const task = panel.data?.activeTask
  const workflowStart = useQuery({
    queryKey: ['document-workflow-start', documentId],
    queryFn: async ({ signal }) =>
      (await workspace.api.get<WorkflowStartEligibility | undefined>(`/api/documents/${documentId}/workflow-start`, signal)) ?? null,
  })
  const unifiedWork = useQuery({
    queryKey: ['unified-document-work', documentId],
    queryFn: ({ signal }) => workspace.api.get<UnifiedDocumentWorkflowWork | undefined>(`/api/documents/${documentId}/workflow-work`, signal),
    enabled: Boolean(panel.data),
  })
  const signatureProfile = useQuery({
    queryKey: ['user-signature-profile'],
    queryFn: ({ signal }) => workspace.api.get<UserSignatureProfile | null>('/api/me/signature-profile/', signal),
    enabled: Boolean(task?.signatureRequired),
  })
  const externalProviders = useQuery({
    queryKey: ['external-signature-providers'],
    queryFn: ({ signal }) => workspace.api.get<Array<{ connectionId: string; providerCode: string; displayName: string }>>('/api/external-signatures/providers', signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const externalEnvelopes = useQuery({
    queryKey: ['external-signatures', documentId],
    queryFn: ({ signal }) => workspace.api.get<Array<{ envelopeRequestId: string; status: string; subject: string; createdAt: string; signedVersionId?: string }>>(`/api/documents/${documentId}/external-signatures`, signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const selectedExternalProvider = externalProviders.data?.find(value => value.connectionId === externalSignatureConnectionId)
    ?? externalProviders.data?.[0]
  useEffect(() => {
    if (!externalSignatureConnectionId && externalProviders.data?.[0])
      setExternalSignatureConnectionId(externalProviders.data[0].connectionId)
  }, [externalProviders.data, externalSignatureConnectionId])
  const crmProviders = useQuery({
    queryKey: ['crm-providers'],
    queryFn: ({ signal }) => workspace.api.get<Array<{ connectionId: string; providerCode: string; displayName: string }>>('/api/crm/providers', signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const crmLinks = useQuery({
    queryKey: ['crm-links', documentId],
    queryFn: ({ signal }) => workspace.api.get<Array<{ linkRequestId: string; recordType: string; recordId: string; recordName?: string; status: string; createdAt: string }>>(`/api/documents/${documentId}/crm-links`, signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const selectedCrmProvider = crmProviders.data?.find(value => value.connectionId === crmConnectionId)
    ?? crmProviders.data?.[0]
  const hubSpotRecords = useQuery({
    queryKey: ['hubspot-records', selectedCrmProvider?.connectionId, salesforceRecordType, hubSpotRecordQuery],
    enabled: selectedCrmProvider?.providerCode === 'hubspot' && hubSpotRecordQuery.trim().length >= 2,
    queryFn: ({ signal }) => workspace.api.get<Array<{ recordId: string; recordType: string; displayName: string; detail?: string }>>(
      `/api/integrations/hubspot/records?connectionId=${encodeURIComponent(selectedCrmProvider!.connectionId)}&recordType=${encodeURIComponent(salesforceRecordType)}&query=${encodeURIComponent(hubSpotRecordQuery.trim())}&limit=20`, signal),
  })
  const crmRecordIdValid = selectedCrmProvider?.providerCode === 'hubspot'
    ? /^\d{1,30}$/.test(salesforceRecordId.trim())
    : [15, 18].includes(salesforceRecordId.trim().length)
  useEffect(() => {
    if (!crmConnectionId && crmProviders.data?.[0]) setCrmConnectionId(crmProviders.data[0].connectionId)
  }, [crmProviders.data, crmConnectionId])
  useEffect(() => {
    setSalesforceRecordType(selectedCrmProvider?.providerCode === 'hubspot' ? 'Company' : 'Account')
    setSalesforceRecordId('')
    setSalesforceRecordName('')
    setHubSpotRecordQuery('')
  }, [selectedCrmProvider?.connectionId, selectedCrmProvider?.providerCode])
  const erpProviders = useQuery({
    queryKey: ['erp-providers'],
    queryFn: ({ signal }) => workspace.api.get<Array<{ connectionId: string; providerCode: string; displayName: string }>>('/api/erp/providers', signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const erpLinks = useQuery({
    queryKey: ['erp-links', documentId],
    queryFn: ({ signal }) => workspace.api.get<Array<{ linkRequestId: string; logicalObjectType: string; objectKey: string; objectLabel?: string; status: string; createdAt: string }>>(`/api/documents/${documentId}/erp-links`, signal),
    enabled: panel.data?.canUseConnectedApps === true,
  })
  const accountingProviders = useQuery({ queryKey: ['accounting-providers'], enabled: panel.data?.canUseConnectedApps === true, queryFn: ({ signal }) => workspace.api.get<Array<{ connectionId: string; providerCode: string; displayName: string }>>('/api/accounting/providers', signal) })
  const selectedAccountingProvider = accountingProviders.data?.find(value => value.connectionId === accountingConnectionId) ?? accountingProviders.data?.[0]
  useEffect(() => { if (!accountingConnectionId && accountingProviders.data?.[0]) setAccountingConnectionId(accountingProviders.data[0].connectionId) }, [accountingProviders.data, accountingConnectionId])
  const quickBooksVendors = useQuery({ queryKey: ['accounting-vendors', selectedAccountingProvider?.connectionId], enabled: Boolean(selectedAccountingProvider), queryFn: ({ signal }) => workspace.api.get<Array<{ id: string; name: string }>>(`/api/integrations/${selectedAccountingProvider!.providerCode}/references?connectionId=${selectedAccountingProvider!.connectionId}&kind=vendors`, signal) })
  const quickBooksAccounts = useQuery({ queryKey: ['accounting-accounts', selectedAccountingProvider?.connectionId], enabled: Boolean(selectedAccountingProvider), queryFn: ({ signal }) => workspace.api.get<Array<{ id: string; name: string; number?: string; detail?: string }>>(`/api/integrations/${selectedAccountingProvider!.providerCode}/references?connectionId=${selectedAccountingProvider!.connectionId}&kind=accounts`, signal) })
  const accountingLinks = useQuery({ queryKey: ['accounting-links', documentId], enabled: panel.data?.canUseConnectedApps === true, queryFn: ({ signal }) => workspace.api.get<Array<{ linkRequestId: string; providerCode: string; invoiceNumber?: string; amount: number; status: string; paymentStatus: string; createdAt: string }>>(`/api/documents/${documentId}/accounting-links`, signal) })
  const teamsProviders = useQuery({ queryKey: ['teams-providers', documentId], enabled: panel.data?.canShareConnectedApps === true, queryFn: ({ signal }) => workspace.api.get<Array<{ connectionId: string; providerCode: string; displayName: string }>>(`/api/teams/providers?documentId=${encodeURIComponent(documentId)}`, signal) })
  const selectedTeamsProvider = teamsProviders.data?.find(value => value.connectionId === teamsConnectionId) ?? teamsProviders.data?.[0]
  useEffect(() => { if (!teamsConnectionId && teamsProviders.data?.[0]) setTeamsConnectionId(teamsProviders.data[0].connectionId) }, [teamsProviders.data, teamsConnectionId])
  const allowedActions = task?.allowedActions?.length
    ? task.allowedActions
    : task?.nodeType === 'Approval' ? ['Approved', 'Rejected', ...(task.requestChangesEnabled ? ['ChangesRequested'] : []), 'Comment'] : ['Completed', 'Comment']
  const completionOutcome = task?.workItemPurpose === 'Resubmission' ? 'Resubmitted' : task?.nodeType === 'Approval' ? outcome : outcome.trim() || 'Completed'
  const requiredSignatureOutcomes = task?.signatureRequiredOutcomes?.length
    ? task.signatureRequiredOutcomes
    : task?.nodeType === 'Approval' ? ['Approved'] : ['Completed']
  const signatureRequiredForOutcome = Boolean(task?.signatureRequired
    && completionOutcome
    && requiredSignatureOutcomes.some(value => value.toLowerCase() === completionOutcome.toLowerCase()))
  const rejectionReasonRequired = Boolean(task?.nodeType === 'Approval'
    && outcome === 'Rejected' && task.rejectionReasonRequired)
  const changeInstructionsRequired = Boolean(task?.nodeType === 'Approval' && outcome === 'ChangesRequested')
  const signatureIntent = `I intend this electronic signature to ${completionOutcome.toLowerCase()} and authenticate this governed document version.`
  const requiredFieldStatus = task?.requiredSignatureFields.map(name => ({
    name,
    field: signatureFields.find(field => field.name.localeCompare(name, undefined, { sensitivity: 'accent' }) === 0),
  })) ?? []
  const requiredFieldsComplete = requiredFieldStatus.every(item => item.field?.completed)
  const nextRequiredField = requiredFieldStatus.find(item => !item.field?.completed && item.field)

  useEffect(() => {
    onActiveTaskChange?.(task)
    return () => onActiveTaskChange?.(undefined)
  }, [onActiveTaskChange, task])

  const changeQueue = useMutation({
    mutationFn: ({ task: value, queueState }: { task: WorkflowWorkItem; queueState: 'Opened' | 'Review' }) =>
      workspace.api.postJson<WorkflowWorkItem>(`/api/tasks/${value.workItemId}/queue-state`, { queueState, rowVersion: value.rowVersion }),
    onSuccess: value => {
      queryClient.setQueryData<DocumentWorkPanelData | undefined>(['document-work-panel', documentId], current => current ? { ...current, activeTask: value } : current)
      void queryClient.invalidateQueries({ queryKey: ['my-tasks'] })
    },
  })
  const startWorkflow = useMutation({
    mutationFn: () => workspace.api.postJson<WorkflowInstance>(`/api/documents/${documentId}/workflow-start`, {}),
    onSuccess: async instance => {
      queryClient.setQueryData<WorkflowStartEligibility | null>(
        ['document-workflow-start', documentId],
        current => current ? {
          ...current,
          hasStarted: true,
          workflowInstanceId: instance.workflowInstanceId,
          canStartManually: false,
        } : current,
      )
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['document-work-panel', documentId] }),
        queryClient.invalidateQueries({ queryKey: ['document-workflow-start', documentId] }),
      ])
      await panel.refetch()
    },
  })

  useEffect(() => {
    if (!task || task.queueState !== 'New' || openingTask.current === task.workItemId || changeQueue.isPending) return
    openingTask.current = task.workItemId
    changeQueue.mutate({ task, queueState: 'Opened' })
  }, [changeQueue, task])

  useEffect(() => { setOutcome(''); setComment(''); setAttachmentMessage(''); setSignatureIntentConfirmed(false) }, [task?.workItemId])
  useEffect(() => { setSignatureIntentConfirmed(false) }, [outcome])

  const complete = useMutation({
    mutationFn: async () => {
      if (hasUnsavedDocumentChanges) {
        if (!onSaveBeforeTaskCompletion)
          throw new Error('Save the document changes before completing this workflow task.')
        if (!await onSaveBeforeTaskCompletion())
          throw new Error('The document changes could not be saved. The workflow task was not completed.')
      }
      return workspace.api.postJson<WorkflowWorkItem>(`/api/tasks/${task!.workItemId}/complete`, {
        outcome: task?.workItemPurpose === 'Resubmission' ? 'Resubmitted' : task?.nodeType === 'Approval' ? outcome : outcome.trim() || 'Completed',
        comment: comment.trim() || undefined,
        rowVersion: task!.rowVersion,
      })
    },
    onSuccess: async () => {
      setOutcome('')
      setComment('')
      await onTaskCompleted?.()
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['document-work-panel', documentId] }),
        queryClient.invalidateQueries({ queryKey: ['my-tasks'] }),
      ])
      await panel.refetch()
    },
  })
  const addComment = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/tasks/${task!.workItemId}/comments`, {
      comment: activityComment.trim(), rowVersion: task!.rowVersion,
    }),
    onSuccess: async () => {
      setActivityComment('')
      await queryClient.invalidateQueries({ queryKey: ['document-work-panel', documentId] })
      await panel.refetch()
    },
  })
  const terminate = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/workflow/terminate`, {
      rowVersion: panel.data!.workflow.instance.rowVersion, reason: terminationReason.trim() || undefined,
    }),
    onSuccess: async () => {
      setTerminationReason('')
      await queryClient.invalidateQueries({ queryKey: ['document-work-panel', documentId] })
      await panel.refetch()
    },
  })
  const requestExternalSignature = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/external-signatures/${selectedExternalProvider!.providerCode}`, {
      connectionId: selectedExternalProvider!.connectionId,
      subject: externalSignatureSubject.trim(),
      recipients: [{ name: externalSignerName.trim(), email: externalSignerEmail.trim(), routingOrder: 1, anchorText: '/sn1/' }],
      workflowInstanceId: task?.workflowInstanceId,
      workItemId: task?.workItemId,
    }),
    onSuccess: async () => {
      setExternalSignerName('')
      setExternalSignerEmail('')
      await queryClient.invalidateQueries({ queryKey: ['external-signatures', documentId] })
    },
  })
  const linkCrm = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/crm-links/${selectedCrmProvider!.providerCode}`, {
      connectionId: selectedCrmProvider!.connectionId,
      recordType: salesforceRecordType,
      recordId: salesforceRecordId.trim(),
      recordName: salesforceRecordName.trim() || undefined,
    }),
    onSuccess: async () => {
      setSalesforceRecordId('')
      setSalesforceRecordName('')
      await queryClient.invalidateQueries({ queryKey: ['crm-links', documentId] })
    },
  })
  const linkSap = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/erp-links/sap`, {
      connectionId: erpProviders.data![0].connectionId,
      objectType: sapObjectType,
      objectKey: sapObjectKey.trim(),
      objectLabel: sapObjectLabel.trim() || undefined,
    }),
    onSuccess: async () => {
      setSapObjectKey('')
      setSapObjectLabel('')
      await queryClient.invalidateQueries({ queryKey: ['erp-links', documentId] })
    },
  })
  const submitQuickBooksBill = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/accounting-links/${selectedAccountingProvider!.providerCode}`, {
      connectionId: selectedAccountingProvider!.connectionId,
      vendorId: quickBooksVendorId,
      vendorName: quickBooksVendors.data?.find(value => value.id === quickBooksVendorId)?.name,
      expenseAccountId: quickBooksAccountId,
      expenseAccountCode: quickBooksAccounts.data?.find(value => value.id === quickBooksAccountId)?.number,
      expenseAccountName: quickBooksAccounts.data?.find(value => value.id === quickBooksAccountId)?.name,
      invoiceNumber: quickBooksInvoiceNumber.trim() || undefined,
      amount: Number(quickBooksAmount), transactionDate: quickBooksTransactionDate, invoiceDate: quickBooksTransactionDate,
      dueDate: quickBooksDueDate || undefined, memo: quickBooksMemo.trim() || undefined,
    }),
    onSuccess: async () => { setQuickBooksInvoiceNumber(''); setQuickBooksAmount(''); setQuickBooksMemo(''); await queryClient.invalidateQueries({ queryKey: ['accounting-links', documentId] }) },
  })
  const shareToTeams = useMutation({
    mutationFn: () => workspace.api.postJson(`/api/documents/${documentId}/teams-shares`, {
      connectionId: selectedTeamsProvider!.connectionId,
    }),
  })
  const attach = useMutation({
    mutationFn: async (files: File[]) => {
      const form = new FormData()
      files.forEach(file => form.append('files', file))
      return workspace.api.post<DocumentManifest>(`/api/tasks/${task!.workItemId}/attachments`, form)
    },
    onSuccess: async (_value, files) => {
      setAttachmentMessage(`${files.length} supporting ${files.length === 1 ? 'file' : 'files'} added to the document.`)
      await onDocumentChanged?.()
    },
  })
  const sign = useMutation({
    mutationFn: async () => {
      if (!task || !onSaveSignature)
        throw new Error('Open the PDF viewer to complete the required signature.')
      const saved = await onSaveSignature(task)
      return workspace.api.postJson<WorkflowTaskSignatureEvidence>(
        `/api/tasks/${task.workItemId}/signature-evidence`,
        {
          ...saved,
          intent: signatureIntent,
          outcome: completionOutcome,
          rowVersion: task.rowVersion,
        },
      )
    },
    onSuccess: async () => {
      setSignatureIntentConfirmed(false)
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['document-work-panel', documentId] }),
        queryClient.invalidateQueries({ queryKey: ['my-tasks'] }),
      ])
      await panel.refetch()
    },
  })
  const saveProfile = useMutation({
    mutationFn: async ({ kind, file }: { kind: 'signature' | 'initials'; file: File }) => {
      const form = new FormData()
      form.append('file', file)
      if (signatureProfile.data?.rowVersion) form.append('rowVersion', String(signatureProfile.data.rowVersion))
      return workspace.api.put<UserSignatureProfile>(`/api/me/signature-profile/${kind}`, form)
    },
    onSuccess: profile => queryClient.setQueryData(['user-signature-profile'], profile),
  })
  const deleteProfile = useMutation({
    mutationFn: (kind: 'signature' | 'initials') => workspace.api.delete<UserSignatureProfile>(
      `/api/me/signature-profile/${kind}?rowVersion=${signatureProfile.data?.rowVersion ?? 0}`),
    onSuccess: profile => queryClient.setQueryData(['user-signature-profile'], profile),
  })
  const applyProfile = useMutation({
    mutationFn: async ({ fieldName, kind }: { fieldName: string; kind: 'signature' | 'initials' }) => {
      if (!task || !onApplySignatureProfile) throw new Error('Open the PDF viewer to apply your profile.')
      await onApplySignatureProfile(task, fieldName, kind)
    },
  })

  const selectProfileFile = (kind: 'signature' | 'initials', event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0]
    if (file) saveProfile.mutate({ kind, file })
    event.target.value = ''
  }

  const uploadFiles = (files: File[]) => {
    if (!task || !panel.data?.supportingFilesAllowed || files.length === 0 || attach.isPending) return
    setAttachmentMessage('')
    attach.mutate(files)
  }
  const selectFiles = (event: ChangeEvent<HTMLInputElement>) => {
    uploadFiles(Array.from(event.target.files || []))
    event.target.value = ''
  }
  const dropFiles = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault()
    setIsDragging(false)
    uploadFiles(Array.from(event.dataTransfer.files))
  }

  if (panel.isLoading || (!panel.data && workflowStart.isLoading)) return <div className="document-work-panel__loading"><LoaderCircle className="spin" size={20} /><span>Loading document work</span></div>
  if (panel.error) return <div className="document-work-panel__state"><XCircle size={21} /><strong>Work panel could not be loaded</strong><span>{panel.error.message}</span><button className="button button--small" onClick={() => void panel.refetch()}><RefreshCw size={13} />Try again</button></div>
  if (!panel.data && workflowStart.error) return <div className="document-work-panel__state"><XCircle size={21} /><strong>Workflow availability could not be loaded</strong><span>{workflowStart.error.message}</span><button className="button button--small" onClick={() => void workflowStart.refetch()}><RefreshCw size={13} />Try again</button></div>
  if (!panel.data && !workflowStart.data) return <div className="document-work-panel__state"><Workflow size={21} /><strong>No workflow assigned</strong><span>This Document Type has no workflow assignment.</span></div>
  if (!panel.data) {
    const start = workflowStart.data!
    return <div className="document-work-panel">
      <section className="document-work-panel__workflow">
        <span><Workflow size={17} /></span>
        <div><strong>{start.workflowName}</strong><small>{start.triggerSummary}</small></div>
        <i className="status status--info">{start.triggerMode}</i>
      </section>
      <div className="document-work-panel__state document-work-panel__state--compact">
        {start.triggerMode === 'Manual' && <>
          <Play size={21} />
          <strong>{start.hasStarted ? 'Workflow is starting' : 'Ready to start'}</strong>
          <span>{start.hasStarted
            ? 'The workflow has started. Refresh to load its current step.'
            : start.canStartManually
              ? 'This workflow starts when an authorized user requests it.'
              : 'You do not have permission to start this workflow.'}</span>
          <button className="button button--primary button--small" disabled={!start.canStartManually || startWorkflow.isPending} onClick={() => startWorkflow.mutate()}>{startWorkflow.isPending ? <LoaderCircle className="spin" size={14} /> : <Play size={14} />}{startWorkflow.isPending ? 'Starting workflow' : 'Start workflow'}</button>
        </>}
        {start.triggerMode === 'Conditional' && <><Workflow size={21} /><strong>Start condition not met</strong><span>The configured condition was evaluated when this document was created.</span></>}
        {start.triggerMode === 'Automatic' && <><LoaderCircle className="spin" size={21} /><strong>Workflow queued</strong><span>This workflow is queued to start automatically.</span></>}
        {startWorkflow.error && <p className="form-error">{startWorkflow.error.message}</p>}
      </div>
    </div>
  }

  const { workflow, taskSchedule, waitingState, pendingTasks = [] } = panel.data
  const tasksAssignedElsewhere = pendingTasks.filter(value => value.workItemId !== task?.workItemId)
  const waitingTitle = waitingState?.actionType === 'RepeatDelay'
    ? 'Waiting before the next attempt'
    : waitingState?.actionType === 'ExternalRequestGate'
      ? 'Waiting for an external response'
      : waitingState?.actionType === 'EvidenceGate'
        ? 'Waiting for required information'
        : 'Waiting for an automatic workflow step'
  const waitingMessage = waitingState?.actionType === 'RepeatDelay' || waitingState?.actionType === 'Timer'
    ? `${waitingState?.nodeName} will continue automatically on ${waitingState ? formatDate(waitingState.resumeAt) : ''}. No participant action is required during this delay.`
    : `Contentverse will check ${waitingState?.nodeName} again on ${waitingState ? formatDate(waitingState.resumeAt) : ''}.`
  const connectedAppCount = [
    externalProviders.data?.length,
    crmProviders.data?.length,
    erpProviders.data?.length,
    teamsProviders.data?.length,
    accountingProviders.data?.length,
  ].filter(Boolean).length
  const activeParticipants = unifiedWork.data?.participants.filter(value => value.isActive).length ?? 0
  const evidenceTotal = unifiedWork.data?.evidenceRequirements.length ?? 0
  const evidenceSatisfied = unifiedWork.data?.evidenceRequirements.filter(value => ['Accepted', 'Waived'].includes(value.state)).length ?? 0
  const coordinationTotal = (unifiedWork.data?.externalRequests.length ?? 0) + (unifiedWork.data?.communications.length ?? 0)
  return <div className="document-work-panel">
    <section className="document-work-panel__workflow">
      <span><Workflow size={17} /></span>
      <div><strong>{workflow.instance.workflowName}</strong><small>{workflow.instance.currentNodeName || 'Workflow complete'} · Iteration {workflow.instance.currentIteration}</small></div>
      <i className={`status ${workflow.instance.finalOutcome === 'Rejected' ? 'status--danger' : workflow.instance.status === 'Completed' ? 'status--success' : 'status--warning'}`}>{workflow.instance.status === 'Completed' && workflow.instance.finalOutcome ? formatOutcome(workflow.instance.finalOutcome) : workflow.instance.status}</i>
    </section>

    {unifiedWork.error && <p className="form-error">{unifiedWork.error.message}</p>}
    {Boolean(panel.data.requirements?.length) && <WorkflowRequirementProgressPanel documentId={documentId} items={panel.data.requirements || []} task={task} />}
    {(activeParticipants > 0 || evidenceTotal > 0 || coordinationTotal > 0) && <section className="document-work-panel__adaptive-summary" aria-label="Document work summary">
      <div><strong>Document work</strong><button type="button" onClick={() => setExpandedWorkView('workflow')}>View workflow</button></div>
      <div>
        {evidenceTotal > 0 && <button type="button" onClick={() => setExpandedWorkView('evidence')}><FilePlus2 size={15} /><span><small>Evidence</small><strong>{evidenceSatisfied} of {evidenceTotal} satisfied</strong></span></button>}
        {activeParticipants > 0 && <button type="button" onClick={() => setExpandedWorkView('participants')}><UserRoundCheck size={15} /><span><small>Participants</small><strong>{activeParticipants} active</strong></span></button>}
        {coordinationTotal > 0 && <button type="button" onClick={() => setExpandedWorkView('coordination')}><Send size={15} /><span><small>External responses</small><strong>{unifiedWork.data?.projection?.externalResponseStatus || `${coordinationTotal} records`}</strong></span></button>}
      </div>
    </section>}

    {!task && waitingState && <div className="document-work-panel__state document-work-panel__state--compact"><Clock3 size={21} /><strong>{waitingTitle}</strong><span>{waitingMessage}</span></div>}

    {!task && !waitingState && tasksAssignedElsewhere.length > 0 && <section className="document-work-panel__pending">
      <div><strong>Waiting for another participant</strong><small>The workflow will continue when the following open work is completed.</small></div>
      {tasksAssignedElsewhere.map(value => <article key={value.workItemId}>
        <UserRoundCheck size={15} />
        <span><strong>{value.nodeName}</strong><small>{value.assigneeName || value.assignedRole || value.assignedUserId || 'Assigned participant'}{value.dueAt ? ` · Due ${formatDate(value.dueAt)}` : ''}</small></span>
      </article>)}
    </section>}

    {panel.data.backgroundStopNotice && <section className="document-work-panel__state" role="status"><strong>Check stopped automation</strong><span>{panel.data.backgroundStopNotice}</span></section>}
    <BackgroundResultConfirmation results={panel.data.backgroundResults || []} task={panel.data.canConfirmBackgroundResults ? task : undefined} />
    {!task && !waitingState && tasksAssignedElsewhere.length === 0 && <div className="document-work-panel__state document-work-panel__state--compact"><CheckCircle2 size={21} /><strong>No action required from you</strong><span>{workflow.instance.status === 'Running' ? `Contentverse is processing ${workflow.instance.currentNodeName || 'the current workflow step'}. Refresh shortly for the next action.` : 'This workflow has no open action.'}</span></div>}

    {task && <>
      {task.instructions && <p className="form-message" style={{ whiteSpace: 'pre-wrap' }}>{task.instructions}</p>}
      <section className="document-work-panel__task-heading">
        <span>{task.nodeType === 'Approval' ? <UserRoundCheck size={18} /> : <CheckCircle2 size={18} />}</span>
        <div><small>Your current task</small><strong>{task.nodeName}</strong><em>{task.assignedRole || 'Direct assignment'}</em></div>
      </section>
      <div className="document-work-panel__queue-state">
        <span><small>Queue</small><i className={`status ${task.queueState === 'Review' ? 'status--info' : 'status--warning'}`}>{task.queueState}</i></span>
        {task.queueState !== 'Review' && <button className="button button--small" disabled={changeQueue.isPending} onClick={() => changeQueue.mutate({ task, queueState: 'Review' })}><SquareCheckBig size={13} />Mark for review</button>}
      </div>
      {changeQueue.error && <p className="form-error">{changeQueue.error.message}</p>}

      <section className="document-work-panel__sla">
        <div className={task.dueAt && new Date(task.dueAt).getTime() < Date.now() ? 'is-overdue' : ''}><Clock3 size={14} /><span><small>Due</small><strong>{task.dueAt ? formatDate(task.dueAt) : 'No due date'}</strong></span></div>
        {taskSchedule.map(item => <div key={`${item.actionType}-${item.dueAt}`}><span className="document-work-panel__schedule-icon">{item.actionType === 'Reminder' ? <BellRing size={14} /> : <ShieldAlert size={14} />}</span><span><small>{item.actionType}</small><strong>{formatDate(item.dueAt)}</strong></span><i className={`status ${item.status === 'Failed' ? 'status--danger' : 'status--neutral'}`}>{item.status}</i></div>)}
      </section>

      {signatureRequiredForOutcome && <section className={`document-work-panel__signature${task.signatureSatisfied ? ' is-complete' : ''}`}>
        <div className="document-work-panel__signature-heading"><span><PenLine size={16} /></span><div><strong>{task.signatureSatisfied ? 'Governed signature recorded' : 'Signature required'}</strong><small>{task.signatureSatisfied ? `Evidence recorded ${task.signedAt ? formatDate(task.signedAt) : ''}` : 'Add your signature in the PDF, then save its evidence here.'}</small></div>{task.signatureSatisfied && <CheckCircle2 size={17} />}</div>
        {!task.signatureSatisfied && <>
          <div className="document-work-panel__signature-profile"><small>Your encrypted signing profiles</small><div>{(['signature', 'initials'] as const).map(kind => { const asset = kind === 'signature' ? signatureProfile.data?.signature : signatureProfile.data?.initials; return <article key={kind}><span><PenLine size={13} /></span><div><strong>{kind === 'signature' ? 'Signature' : 'Initials'}</strong><small>{asset ? `Ready · ${formatDate(asset.updatedAt)}` : 'Not configured'}</small></div><button type="button" className="icon-button" disabled={saveProfile.isPending} onClick={() => (kind === 'signature' ? signatureInput : initialsInput).current?.click()} aria-label={asset ? `Replace ${kind}` : `Upload ${kind}`} title={asset ? `Replace ${kind}` : `Upload ${kind}`}><Upload size={12} /></button>{asset && <button type="button" className="icon-button icon-button--danger" disabled={deleteProfile.isPending} onClick={() => deleteProfile.mutate(kind)} aria-label={`Delete ${kind}`} title={`Delete ${kind}`}><Trash2 size={12} /></button>}</article> })}</div><input ref={signatureInput} aria-label="Upload signature profile image" className="visually-hidden" type="file" accept="image/png,image/jpeg,image/webp" onChange={event => selectProfileFile('signature', event)} /><input ref={initialsInput} aria-label="Upload initials profile image" className="visually-hidden" type="file" accept="image/png,image/jpeg,image/webp" onChange={event => selectProfileFile('initials', event)} />{(signatureProfile.error || saveProfile.error || deleteProfile.error) && <p className="form-error">{(signatureProfile.error || saveProfile.error || deleteProfile.error)?.message}</p>}</div>
          {task.requiredSignatureFields.length > 0 && <div className="document-work-panel__signature-fields"><div className="document-work-panel__signature-fields-heading"><small>Required PDF fields</small>{nextRequiredField && <button type="button" onClick={() => onNavigateSignatureField?.(nextRequiredField.name)}>Next required field</button>}</div><div>{requiredFieldStatus.map(item => { const kind = item.field?.fieldType === 'InitialField' ? 'initials' : 'signature'; const hasProfile = kind === 'initials' ? signatureProfile.data?.initials : signatureProfile.data?.signature; return <article key={item.name} className={item.field?.completed ? 'is-complete' : item.field ? '' : 'is-missing'}><button type="button" className="document-work-panel__field-target" disabled={!item.field} onClick={() => onNavigateSignatureField?.(item.name)} title={item.field ? `Go to page ${item.field.pageNumber}` : 'This field is not present in the PDF'}>{item.field?.completed ? <CheckCircle2 size={11} /> : <PenLine size={11} />}<span>{item.name}</span>{item.field && <em>Page {item.field.pageNumber}</em>}{!item.field && <em>Missing</em>}</button>{item.field && !item.field.completed && <button type="button" className="document-work-panel__field-apply" disabled={!hasProfile || applyProfile.isPending} onClick={() => applyProfile.mutate({ fieldName: item.name, kind })}>{hasProfile ? `Apply ${kind === 'initials' ? 'initials' : 'signature'}` : `Add ${kind} profile`}</button>}</article>})}</div><small>{requiredFieldsComplete ? 'All required fields are completed.' : 'Complete every required field before saving evidence.'}</small>{applyProfile.error && <p className="form-error">{applyProfile.error.message}</p>}</div>}
          <label className="document-work-panel__signature-intent"><input type="checkbox" checked={signatureIntentConfirmed} onChange={event => setSignatureIntentConfirmed(event.target.checked)} /><span>{signatureIntent}</span></label>
          <button className="button button--primary button--small" disabled={!signatureIntentConfirmed || !requiredFieldsComplete || sign.isPending} onClick={() => sign.mutate()}>{sign.isPending ? <LoaderCircle className="spin" size={14} /> : <PenLine size={14} />}{sign.isPending ? 'Saving signature' : 'Save signature evidence'}</button>
          {sign.error && <p className="form-error">{sign.error.message}</p>}
        </>}
      </section>}

      {task.nodeType === 'Approval'
        ? <fieldset className="task-outcomes document-work-panel__outcomes"><legend>Decision</legend>
            {allowedActions.includes('Approved') && <label className={outcome === 'Approved' ? 'is-selected' : ''}><input type="radio" name={`outcome-${task.workItemId}`} value="Approved" disabled={Boolean(task.signedOutcome && task.signedOutcome !== 'Approved')} checked={outcome === 'Approved'} onChange={event => setOutcome(event.target.value)} /><CheckCircle2 size={17} /><span><strong>{task.actionLabels?.Approved || 'Approve'}</strong><small>Continue through the approved path</small></span></label>}
            {allowedActions.includes('Rejected') && <label className={outcome === 'Rejected' ? 'is-selected' : ''}><input type="radio" name={`outcome-${task.workItemId}`} value="Rejected" disabled={Boolean(task.signedOutcome && task.signedOutcome !== 'Rejected')} checked={outcome === 'Rejected'} onChange={event => setOutcome(event.target.value)} /><XCircle size={17} /><span><strong>{task.actionLabels?.Rejected || 'Reject'}</strong><small>Continue through the rejected path</small></span></label>}
            {task.requestChangesEnabled && allowedActions.includes('ChangesRequested') && <label className={outcome === 'ChangesRequested' ? 'is-selected' : ''}><input type="radio" name={`outcome-${task.workItemId}`} value="ChangesRequested" disabled={Boolean(task.signedOutcome)} checked={outcome === 'ChangesRequested'} onChange={event => setOutcome(event.target.value)} /><RefreshCw size={17} /><span><strong>{task.actionLabels?.ChangesRequested || 'Request changes'}</strong><small>Return for revision without losing history</small></span></label>}
          </fieldset>
        : task.workItemPurpose === 'Resubmission'
          ? <div className="document-work-panel__state document-work-panel__state--compact"><RefreshCw size={19} /><strong>Changes ready?</strong><span>Resubmit this document to begin the next review.</span></div>
          : allowedActions.includes('Completed') ? <div className="document-work-panel__state document-work-panel__state--compact"><CheckCircle2 size={19} /><strong>{task.actionLabels?.Completed || 'Complete task'}</strong><span>Complete this assigned workflow step.</span></div> : null}

      <label className="field document-work-panel__comment"><span><span><MessageSquareText size={13} />{outcome === 'Rejected' ? 'Rejection reason' : outcome === 'ChangesRequested' ? 'Change instructions' : 'Comment'}</span><small>{rejectionReasonRequired || changeInstructionsRequired ? 'Required' : 'Optional'}</small></span><textarea rows={3} required={rejectionReasonRequired || changeInstructionsRequired} value={comment} onChange={event => setComment(event.target.value)} placeholder={rejectionReasonRequired ? 'Explain why this approval is being rejected' : changeInstructionsRequired ? 'Describe exactly what must be changed before resubmission' : 'Add context to the workflow history'} /></label>

      <section className="document-work-panel__attachments">
        <div><strong>Supporting files</strong><small>{panel.data.supportingFilesAllowed ? 'Files become governed contents of this document.' : 'This Document Type allows one file only.'}</small></div>
        {panel.data.supportingFilesAllowed && <div className={`document-work-panel__drop${isDragging ? ' is-dragging' : ''}`} onDragOver={event => { event.preventDefault(); setIsDragging(true) }} onDragLeave={() => setIsDragging(false)} onDrop={dropFiles}>
          {attach.isPending ? <LoaderCircle className="spin" size={17} /> : <FilePlus2 size={17} />}
          <span>{attach.isPending ? 'Adding files' : 'Drop files here or'}</span>
          {!attach.isPending && <button type="button" onClick={() => fileInput.current?.click()}>browse</button>}
          <input ref={fileInput} aria-label="Add supporting files" className="visually-hidden" type="file" multiple onChange={selectFiles} />
        </div>}
        {attachmentMessage && <p className="form-success">{attachmentMessage}</p>}
        {attach.error && <p className="form-error">{attach.error.message}</p>}
      </section>

      {complete.error && <p className="form-error">{complete.error.message}</p>}
      <button className="button button--primary document-work-panel__complete" disabled={complete.isPending || (task.nodeType === 'Approval' && !outcome) || (signatureRequiredForOutcome && !task.signatureSatisfied) || ((rejectionReasonRequired || changeInstructionsRequired) && !comment.trim())} onClick={() => complete.mutate()}>{complete.isPending ? <LoaderCircle className="spin" size={15} /> : <CheckCircle2 size={15} />}{complete.isPending ? (hasUnsavedDocumentChanges ? 'Saving and completing' : 'Completing task') : signatureRequiredForOutcome && !task.signatureSatisfied ? 'Signature required first' : rejectionReasonRequired && !comment.trim() ? 'Rejection reason required' : changeInstructionsRequired && !comment.trim() ? 'Change instructions required' : task.workItemPurpose === 'Resubmission' ? 'Resubmit for review' : task.nodeType === 'Approval' ? (task.actionLabels?.[outcome] || formatOutcome(outcome) || 'Choose a decision') : (task.actionLabels?.Completed || 'Complete task')}</button>

      {allowedActions.includes('Comment') && <section className="document-work-panel__comment-activity"><strong>Add activity comment</strong><small>This records an activity without completing the task. Visibility: {formatOutcome(task.commentVisibility)}</small><textarea aria-label="Activity comment" rows={3} value={activityComment} onChange={event => setActivityComment(event.target.value)} placeholder="Add a workflow comment" /><button className="button button--small" disabled={!activityComment.trim() || addComment.isPending} onClick={() => addComment.mutate()}><MessageSquareText size={13} />{addComment.isPending ? 'Adding comment' : 'Add comment'}</button>{addComment.error && <p className="form-error">{addComment.error.message}</p>}</section>}
    </>}

    {workflow.instance.status === 'Running' && panel.data.canTerminate && <section className="document-work-panel__termination"><strong>Terminate workflow</strong><small>This permission is granted by the workflow termination policy.</small><textarea aria-label={panel.data.terminationReasonRequired ? 'Termination reason, required' : 'Termination reason, optional'} rows={2} value={terminationReason} onChange={event => setTerminationReason(event.target.value)} placeholder={panel.data.terminationReasonRequired ? 'Reason for termination (required)' : 'Reason for termination (optional)'} /><button className="button button--small button--danger" disabled={terminate.isPending || (panel.data.terminationReasonRequired && !terminationReason.trim())} onClick={() => terminate.mutate()}><XCircle size={13} />{terminate.isPending ? 'Terminating' : 'Terminate workflow'}</button>{terminate.error && <p className="form-error">{terminate.error.message}</p>}</section>}
    {connectedAppCount > 0 && <details className="document-work-panel__connected-apps"><summary><span><strong>Connected apps</strong><small>Optional filing, signature, sharing, and accounting actions</small></span><i>{connectedAppCount}</i></summary><div>
    {externalProviders.data?.length ? <section className="document-work-panel__comment-activity"><strong>External signature</strong><small>Send the current governed PDF through {selectedExternalProvider?.displayName}. The completed PDF and provider evidence return as a new version.</small>{externalProviders.data.length > 1 && <select aria-label="External signature provider" value={selectedExternalProvider?.connectionId || ''} onChange={event => setExternalSignatureConnectionId(event.target.value)}>{externalProviders.data.map(value => <option key={value.connectionId} value={value.connectionId}>{value.displayName}</option>)}</select>}<input aria-label="External signature email subject" value={externalSignatureSubject} maxLength={200} onChange={event => setExternalSignatureSubject(event.target.value)} placeholder="Email subject" /><input aria-label="External signer name" value={externalSignerName} maxLength={160} onChange={event => setExternalSignerName(event.target.value)} placeholder="Signer name" /><input aria-label="External signer email" type="email" value={externalSignerEmail} maxLength={320} onChange={event => setExternalSignerEmail(event.target.value)} placeholder="Signer email" /><button className="button button--small" disabled={requestExternalSignature.isPending || !selectedExternalProvider || !externalSignatureSubject.trim() || !externalSignerName.trim() || !externalSignerEmail.includes('@')} onClick={() => requestExternalSignature.mutate()}><PenLine size={13} />{requestExternalSignature.isPending ? 'Sending request' : 'Send for external signature'}</button>{requestExternalSignature.error && <p className="form-error">{requestExternalSignature.error.message}</p>}{externalEnvelopes.data?.[0] && <small>Latest: {externalEnvelopes.data[0].subject} · {formatOutcome(externalEnvelopes.data[0].status)} · {formatDate(externalEnvelopes.data[0].createdAt)}</small>}</section> : null}
    {crmProviders.data?.length ? <section className="document-work-panel__comment-activity">
      <strong>{selectedCrmProvider?.displayName} record</strong>
      <small>{selectedCrmProvider?.providerCode === 'hubspot' ? 'Find a HubSpot record and expose the governed version, workflow status, and secure Contentverse action there.' : 'File the current governed version to a Salesforce Account, Contact, Opportunity, or Case.'}</small>
      {crmProviders.data.length > 1 && <select aria-label="CRM connection" value={selectedCrmProvider?.connectionId || ''} onChange={event => setCrmConnectionId(event.target.value)}>{crmProviders.data.map(value => <option key={value.connectionId} value={value.connectionId}>{value.displayName}</option>)}</select>}
      <select aria-label="CRM record type" value={salesforceRecordType} onChange={event => { setSalesforceRecordType(event.target.value); setSalesforceRecordId(''); setSalesforceRecordName(''); setHubSpotRecordQuery('') }}>{selectedCrmProvider?.providerCode === 'hubspot' ? <><option>Company</option><option>Contact</option><option>Deal</option><option>Ticket</option></> : <><option>Account</option><option>Contact</option><option>Opportunity</option><option>Case</option></>}</select>
      {selectedCrmProvider?.providerCode === 'hubspot' ? <>
        <input aria-label="Search HubSpot records" value={hubSpotRecordQuery} maxLength={200} onChange={event => { setHubSpotRecordQuery(event.target.value); setSalesforceRecordId(''); setSalesforceRecordName('') }} placeholder={`Search HubSpot ${salesforceRecordType.toLowerCase()}s`} />
        {hubSpotRecordQuery.trim().length >= 2 && <select aria-label="HubSpot record" value={salesforceRecordId} onChange={event => { const record = hubSpotRecords.data?.find(value => value.recordId === event.target.value); setSalesforceRecordId(record?.recordId || ''); setSalesforceRecordName(record?.displayName || '') }}><option value="">{hubSpotRecords.isFetching ? 'Searching HubSpot...' : hubSpotRecords.data?.length ? 'Select a record' : 'No matching records'}</option>{hubSpotRecords.data?.map(value => <option key={value.recordId} value={value.recordId}>{value.displayName}{value.detail ? ` · ${value.detail}` : ''}</option>)}</select>}
        {hubSpotRecords.error && <p className="form-error">{hubSpotRecords.error.message}</p>}
      </> : <><input aria-label="Salesforce record ID" value={salesforceRecordId} maxLength={18} onChange={event => setSalesforceRecordId(event.target.value)} placeholder="15- or 18-character record ID" /><input aria-label="Salesforce record name, optional" value={salesforceRecordName} maxLength={255} onChange={event => setSalesforceRecordName(event.target.value)} placeholder="Record name (optional)" /></>}
      <button className="button button--small" disabled={linkCrm.isPending || !selectedCrmProvider || !crmRecordIdValid} onClick={() => linkCrm.mutate()}><FilePlus2 size={13} />{linkCrm.isPending ? 'Publishing link' : selectedCrmProvider?.providerCode === 'hubspot' ? 'Add governed document' : 'File in Salesforce'}</button>
      {linkCrm.error && <p className="form-error">{linkCrm.error.message}</p>}{crmLinks.data?.[0] && <small>Latest: {crmLinks.data[0].recordType} · {crmLinks.data[0].recordName || crmLinks.data[0].recordId} · {formatOutcome(crmLinks.data[0].status)} · {formatDate(crmLinks.data[0].createdAt)}</small>}
    </section> : null}
    {erpProviders.data?.length ? <section className="document-work-panel__comment-activity"><strong>SAP business object</strong><small>Attach the current governed version through {erpProviders.data[0].displayName}. Object codes are resolved from the tenant’s SAP mappings.</small><select aria-label="SAP object type" value={sapObjectType} onChange={event => setSapObjectType(event.target.value)}><option value="SupplierInvoice">Supplier invoice</option><option value="PurchaseOrder">Purchase order</option><option value="BusinessPartner">Business partner</option><option value="MaterialDocument">Material document</option></select><input aria-label="SAP object key" value={sapObjectKey} maxLength={100} onChange={event => setSapObjectKey(event.target.value)} placeholder="SAP object key" /><input aria-label="SAP object label, optional" value={sapObjectLabel} maxLength={255} onChange={event => setSapObjectLabel(event.target.value)} placeholder="Object label (optional)" /><button className="button button--small" disabled={linkSap.isPending || !sapObjectKey.trim()} onClick={() => linkSap.mutate()}><FilePlus2 size={13} />{linkSap.isPending ? 'Attaching document' : 'Attach in SAP'}</button>{linkSap.error && <p className="form-error">{linkSap.error.message}</p>}{erpLinks.data?.[0] && <small>Latest: {formatOutcome(erpLinks.data[0].logicalObjectType)} · {erpLinks.data[0].objectLabel || erpLinks.data[0].objectKey} · {formatOutcome(erpLinks.data[0].status)} · {formatDate(erpLinks.data[0].createdAt)}</small>}</section> : null}

    {teamsProviders.data?.length ? <section className="document-work-panel__comment-activity">
      <strong>Share governed link to Microsoft Teams</strong>
      <small>The configured Teams channel receives only a secure Contentverse link. Document access remains controlled by Contentverse.</small>
      {teamsProviders.data.length > 1 && <select aria-label="Microsoft Teams connection" value={selectedTeamsProvider?.connectionId || ''} onChange={event => setTeamsConnectionId(event.target.value)}>{teamsProviders.data.map(value => <option key={value.connectionId} value={value.connectionId}>{value.displayName}</option>)}</select>}
      <button className="button button--small" disabled={shareToTeams.isPending || !selectedTeamsProvider} onClick={() => shareToTeams.mutate()}><Send size={13} />{shareToTeams.isPending ? 'Queuing share' : 'Share to Teams'}</button>
      {shareToTeams.isSuccess && <p className="form-success">Teams delivery queued.</p>}{shareToTeams.error && <p className="form-error">{shareToTeams.error.message}</p>}
    </section> : null}

    {accountingProviders.data?.length ? <section className="document-work-panel__comment-activity">
      <strong>Send approved invoice to {selectedAccountingProvider?.displayName}</strong>
      <small>Creates an accounts-payable invoice after the Contentverse workflow is approved. Payment is completed in the accounting system, then its status synchronizes here.</small>
      {accountingProviders.data.length > 1 && <select aria-label="Accounting connection" value={selectedAccountingProvider?.connectionId || ''} onChange={event => { setAccountingConnectionId(event.target.value); setQuickBooksVendorId(''); setQuickBooksAccountId('') }}>{accountingProviders.data.map(value => <option key={value.connectionId} value={value.connectionId}>{value.displayName}</option>)}</select>}
      <select aria-label="Vendor" value={quickBooksVendorId} onChange={event => setQuickBooksVendorId(event.target.value)}><option value="">{quickBooksVendors.isFetching ? 'Loading vendors...' : 'Select vendor'}</option>{quickBooksVendors.data?.map(value => <option key={value.id} value={value.id}>{value.name}</option>)}</select>
      <select aria-label="Expense account" value={quickBooksAccountId} onChange={event => setQuickBooksAccountId(event.target.value)}><option value="">{quickBooksAccounts.isFetching ? 'Loading expense accounts...' : 'Select expense account'}</option>{quickBooksAccounts.data?.map(value => <option key={value.id} value={value.id}>{value.name}{value.detail ? ` · ${value.detail}` : ''}</option>)}</select>
      <div className="form-grid"><input aria-label="Invoice number" value={quickBooksInvoiceNumber} maxLength={100} onChange={event => setQuickBooksInvoiceNumber(event.target.value)} placeholder="Invoice number" /><input aria-label="Invoice amount" type="number" min="0.01" step="0.01" value={quickBooksAmount} onChange={event => setQuickBooksAmount(event.target.value)} placeholder="Amount" /></div>
      <div className="form-grid"><label className="field"><span>Invoice date</span><input type="date" value={quickBooksTransactionDate} onChange={event => setQuickBooksTransactionDate(event.target.value)} /></label><label className="field"><span>Due date <small>Optional</small></span><input type="date" min={quickBooksTransactionDate} value={quickBooksDueDate} onChange={event => setQuickBooksDueDate(event.target.value)} /></label></div>
      <textarea aria-label="Invoice memo, optional" rows={2} value={quickBooksMemo} maxLength={1000} onChange={event => setQuickBooksMemo(event.target.value)} placeholder="Memo (optional)" />
      <button className="button button--small" disabled={submitQuickBooksBill.isPending || !quickBooksVendorId || !quickBooksAccountId || !(Number(quickBooksAmount) > 0) || !quickBooksTransactionDate} onClick={() => submitQuickBooksBill.mutate()}><FilePlus2 size={13} />{submitQuickBooksBill.isPending ? 'Submitting invoice' : 'Send approved invoice'}</button>
      {submitQuickBooksBill.error && <p className="form-error">{submitQuickBooksBill.error.message}</p>}{accountingLinks.data?.[0] && <small>Latest: {accountingLinks.data[0].invoiceNumber || 'Invoice'} · {accountingLinks.data[0].amount.toLocaleString(undefined, { minimumFractionDigits: 2 })} · {formatOutcome(accountingLinks.data[0].status)} · payment {formatOutcome(accountingLinks.data[0].paymentStatus)} · {formatDate(accountingLinks.data[0].createdAt)}</small>}
    </section> : null}
    </div></details>}

    {showTimeline && (workflow.transitions.length > 0 || workflow.slaActions.length > 0 || workflow.comments?.length > 0) && <section className="document-work-panel__timeline">
      <strong>Workflow activity</strong>
      {(workflow.comments || []).slice().reverse().map(activity => <div key={activity.commentId}><span /><p><strong>{activity.nodeName}: comment</strong><small>Iteration {activity.iterationNumber} · {activity.createdBy} · {formatDate(activity.createdAt)}</small><small>{activity.commentText}</small></p></div>)}
      {workflow.slaActions.slice().reverse().map(action => <div key={action.historyId}><span /><p><strong>{action.nodeName}: {formatOutcome(action.actionType)}</strong><small>Iteration {action.iterationNumber} · {action.outcome ? `${formatOutcome(action.outcome)} · ` : ''}{formatDate(action.occurredAt)}</small>{action.reason && <small>{action.reason}</small>}</p></div>)}
      {workflow.transitions.slice().reverse().map(transition => <div key={transition.transitionId}><span /><p><strong>{transition.targetNodeName}</strong><small>Iteration {transition.iterationNumber} · {formatOutcome(transition.outcome || transition.transitionKind)} · {formatDate(transition.occurredAt)}</small></p></div>)}
    </section>}
    <WorkCollectionDialog mode={expandedWorkView} work={unifiedWork.data} workflow={workflow} onClose={() => setExpandedWorkView(undefined)} />
  </div>
}

function WorkCollectionDialog({ mode, work, workflow, onClose }: {
  mode?: ExpandedWorkView
  work?: UnifiedDocumentWorkflowWork
  workflow: WorkflowInstanceDetails
  onClose: () => void
}) {
  const title = mode === 'participants' ? 'Workflow participants'
    : mode === 'evidence' ? 'Evidence requirements'
      : mode === 'coordination' ? 'External coordination'
        : 'Workflow progress'
  return <Dialog.Root open={Boolean(mode)} onOpenChange={open => { if (!open) onClose() }}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog repository-dialog document-work-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{title}</Dialog.Title><Dialog.Description className="dialog__description">Expanded information for this same governed Document.</Dialog.Description></div><Dialog.Close asChild><button type="button" className="icon-button" aria-label="Close expanded work"><XCircle size={17} /></button></Dialog.Close></div>
    <div className="document-work-dialog__list">
      {mode === 'workflow' && workflow.transitions.slice().reverse().map(transition => <article key={transition.transitionId}><span><strong>{transition.targetNodeName}</strong><small>Iteration {transition.iterationNumber} · {formatDate(transition.occurredAt)}</small></span><i className="status status--neutral">{formatOutcome(transition.outcome || transition.transitionKind)}</i></article>)}
      {mode === 'participants' && work?.participants.filter(value => value.isActive).map(participant => <article key={participant.participantId}><span><strong>{participant.displayName}</strong><small>{participant.roleName} · {formatOutcome(participant.preferredChannel)}</small></span><i className={`status ${participant.verificationStatus === 'Verified' ? 'status--success' : 'status--neutral'}`}>{formatOutcome(participant.verificationStatus)}</i></article>)}
      {mode === 'evidence' && work?.evidenceRequirements.map(evidence => <article key={evidence.evidenceRequirementId}><span><strong>{evidence.label}</strong><small>{evidence.files.length} file{evidence.files.length === 1 ? '' : 's'}{evidence.dueAt ? ` · Due ${formatDate(evidence.dueAt)}` : ''}</small></span><i className={`status ${['Accepted', 'Waived'].includes(evidence.state) ? 'status--success' : evidence.state === 'Rejected' ? 'status--danger' : 'status--warning'}`}>{formatOutcome(evidence.state)}</i></article>)}
      {mode === 'coordination' && work?.externalRequests.map(request => <article key={request.externalRequestId}><span><strong>{formatOutcome(request.requestKind)}</strong><small>Due {request.dueAt ? formatDate(request.dueAt) : 'not set'} · {request.reminderCount} of {request.maximumReminders} reminders</small></span><i className="status status--info">{formatOutcome(request.state)}</i></article>)}
      {mode === 'coordination' && work?.communications.map(delivery => <article key={delivery.communicationDeliveryId}><span><strong>{formatOutcome(delivery.channel)} delivery</strong><small>{delivery.attemptCount} attempt{delivery.attemptCount === 1 ? '' : 's'} · {formatDate(delivery.createdAt)}</small></span><i className={`status ${delivery.state === 'Delivered' ? 'status--success' : ['Failed', 'DeadLettered'].includes(delivery.state) ? 'status--danger' : 'status--neutral'}`}>{formatOutcome(delivery.state)}</i></article>)}
      {mode === 'workflow' && workflow.transitions.length === 0 && <p className="field-empty">No workflow transitions have been recorded.</p>}
      {mode === 'participants' && !work?.participants.some(value => value.isActive) && <p className="field-empty">No active participants.</p>}
      {mode === 'evidence' && !work?.evidenceRequirements.length && <p className="field-empty">No evidence requirements.</p>}
      {mode === 'coordination' && !(work?.externalRequests.length || work?.communications.length) && <p className="field-empty">No external coordination records.</p>}
    </div>
    <div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Close</button></Dialog.Close></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function formatDate(value: string) {
  return new Date(value).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })
}

function formatOutcome(value: string) {
  return value === 'ChangesRequested' ? 'Changes requested'
    : value === 'PartiallyPaid' ? 'Partially paid'
      : value === 'NeedsAttention' ? 'Needs attention' : value
}
