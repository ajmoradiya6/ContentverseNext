import { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react'
import type { ReactNode } from 'react'
import { useLocation } from 'react-router-dom'
import { useWorkspace } from '../workspace/workspace-context'

export interface AssistantContextSnapshot {
  route: string
  scope: string
  label: string
  documentId?: string
  documentVersionId?: string
  contentItemId?: string
  contentItemVersionId?: string
  contentItemName?: string
  pageNumber?: number
  entities?: AssistantPageEntity[]
}

export interface AssistantPageEntity {
  kind: 'Workflow' | 'Task' | 'Document' | 'Folder' | 'File' | 'Integration'
  id: string
  name: string
  description?: string
  selected?: boolean
}

export interface AssistantMessage {
  id: string
  role: 'user' | 'assistant'
  text: string
  contextLabel: string
  kind?: string
  sources?: string[]
  references?: AssistantReference[]
  choices?: AssistantChoice[]
  ai?: AssistantExecution
  action?: AssistantAction
  links?: AssistantLink[]
}

export interface AssistantAction {
  type: string
  title: string
  description: string
  details: string[]
  confirmationLabel: string
  token: string
  expiresAt: string
  status?: 'pending' | 'confirming' | 'confirmed' | 'cancelled'
}

export interface AssistantLink { label: string; href: string; openInNewTab: boolean }

export interface AssistantExecution {
  plannerUsed: boolean
  plannerStatus: string
  durationMilliseconds: number
  provider: string
  modelId: string
  fallbackUsed: boolean
}

export interface AssistantReference {
  kind: 'Folder' | 'Document' | 'File' | 'Workflow' | 'Task' | 'Integration'
  id: string
  name: string
  roomId?: string
  parentId?: string
  ordinal?: number
  versionNumber?: number
}

export interface AssistantChoice {
  label: string
  message: string
  reference: AssistantReference
}

interface AssistantResponse {
  conversationId: string
  message: string
  kind: string
  contextScope: string
  sources?: unknown
  references?: unknown
  choices?: unknown
  ai?: AssistantExecution
  action?: unknown
  links?: unknown
}

interface AssistantState {
  open: boolean
  setOpen: (open: boolean) => void
  newConversation: () => void
  messages: AssistantMessage[]
  context: AssistantContextSnapshot
  setPageContext: (context?: Partial<AssistantContextSnapshot>) => void
  selectDocumentScope: (scope: 'CurrentFile' | 'EntireDocument') => void
  send: (message: string, selectedReference?: AssistantReference) => Promise<void>
  confirmAction: (messageId: string) => Promise<void>
  cancelAction: (messageId: string) => void
  isSending: boolean
  error: string
}

const AssistantContext = createContext<AssistantState | undefined>(undefined)

export function AssistantProvider({ children }: { children: ReactNode }) {
  const location = useLocation()
  const workspace = useWorkspace()
  const [open, setOpen] = useState(false)
  const [messages, setMessages] = useState<AssistantMessage[]>([])
  const [pageContext, setPageContextState] = useState<Partial<AssistantContextSnapshot>>()
  const [scopeOverride, setScopeOverride] = useState<'CurrentFile' | 'EntireDocument'>()
  const [isSending, setIsSending] = useState(false)
  const [error, setError] = useState('')
  const [conversationId, setConversationId] = useState<string>(() => crypto.randomUUID())
  const conversationStorageKey = workspace.bootstrap?.user.userId
    ? `contentverse.assistant.conversationId.${workspace.bootstrap.user.userId}`
    : undefined

  useEffect(() => {
    if (!conversationStorageKey) return
    const existing = window.sessionStorage.getItem(conversationStorageKey)
    if (existing) setConversationId(existing)
    else window.sessionStorage.setItem(conversationStorageKey, conversationId)
  }, [conversationId, conversationStorageKey])

  const baseContext = useMemo(() => routeContext(location.pathname), [location.pathname])
  const context = useMemo(() => {
    const value = { ...baseContext, ...pageContext, route: location.pathname }
    if (scopeOverride === 'EntireDocument' && value.documentId) {
      return { ...value, scope: 'EntireDocument', label: `Entire document: ${value.label.split(' / ')[0]}`, contentItemId: undefined, contentItemVersionId: undefined, contentItemName: undefined, pageNumber: undefined }
    }
    return value
  }, [baseContext, location.pathname, pageContext, scopeOverride])

  useEffect(() => setScopeOverride(undefined), [location.pathname, pageContext?.documentId, pageContext?.contentItemId])

  useEffect(() => {
    const shortcut = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key === ' ') {
        event.preventDefault()
        setOpen(value => !value)
      }
    }
    window.addEventListener('keydown', shortcut)
    return () => window.removeEventListener('keydown', shortcut)
  }, [])

  const setPageContext = useCallback((value?: Partial<AssistantContextSnapshot>) => setPageContextState(value), [])
  const selectDocumentScope = useCallback((value: 'CurrentFile' | 'EntireDocument') => setScopeOverride(value === 'CurrentFile' ? undefined : value), [])
  const newConversation = useCallback(() => {
    const next = crypto.randomUUID()
    setMessages([])
    setError('')
    setConversationId(next)
    if (conversationStorageKey) window.sessionStorage.setItem(conversationStorageKey, next)
  }, [conversationStorageKey])
  const send = useCallback(async (raw: string, selectedReference?: AssistantReference) => {
    const text = raw.trim()
    if (!text || isSending) return
    const userMessage: AssistantMessage = { id: crypto.randomUUID(), role: 'user', text, contextLabel: context.label }
    setMessages(value => [...value, userMessage])
    setIsSending(true)
    setError('')
    try {
      const references = messages.slice().reverse().find(value => value.references?.length)?.references || []
      const history = messages.slice(-10).map(value => ({ role: value.role, message: value.text, kind: value.kind }))
      const result = await workspace.api.postJson<AssistantResponse>('/api/assistant/messages', {
        message: text, context, references, history, selectedReference, conversationId,
      })
      if (result.conversationId && result.conversationId !== conversationId) {
        setConversationId(result.conversationId)
        if (conversationStorageKey)
          window.sessionStorage.setItem(conversationStorageKey, result.conversationId)
      }
      const normalizedReferences = normalizeReferences(result.references)
      const normalizedChoices = normalizeChoices(result.choices)
      const normalizedAction = normalizeAction(result.action)
      const normalizedLinks = normalizeLinks(result.links)
      const normalizedSources = Array.isArray(result.sources)
        ? result.sources.filter((value): value is string => typeof value === 'string')
        : []
      setMessages(value => [...value, {
        id: crypto.randomUUID(), role: 'assistant', text: result.message, contextLabel: context.label,
        kind: result.kind, sources: normalizedSources, references: normalizedReferences, choices: normalizedChoices,
        ai: result.ai, action: normalizedAction, links: normalizedLinks,
      }])
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'The AI assistant could not answer this request.')
    } finally {
      setIsSending(false)
    }
  }, [context, conversationId, conversationStorageKey, isSending, messages, workspace.api])

  const cancelAction = useCallback((messageId: string) => {
    setMessages(value => value.map<AssistantMessage>(message => message.id === messageId && message.action
      ? { ...message, action: { ...message.action, status: 'cancelled' } }
      : message))
  }, [])

  const confirmAction = useCallback(async (messageId: string) => {
    const proposal = messages.find(message => message.id === messageId)?.action
    if (!proposal || proposal.status && proposal.status !== 'pending') return
    setMessages(value => value.map<AssistantMessage>(message => message.id === messageId && message.action
      ? { ...message, action: { ...message.action, status: 'confirming' } }
      : message))
    try {
      const result = await workspace.api.postJson<AssistantResponse>('/api/assistant/actions/confirm', { token: proposal.token })
      setMessages(value => [...value.map<AssistantMessage>(message => message.id === messageId && message.action
        ? { ...message, action: { ...message.action, status: result.kind === 'ActionCompleted' ? 'confirmed' : 'pending' } }
        : message), {
          id: crypto.randomUUID(), role: 'assistant', text: result.message, contextLabel: context.label,
          kind: result.kind, sources: Array.isArray(result.sources) ? result.sources.filter((item): item is string => typeof item === 'string') : [],
          links: normalizeLinks(result.links),
        }])
    } catch (reason) {
      setMessages(value => value.map<AssistantMessage>(message => message.id === messageId && message.action
        ? { ...message, action: { ...message.action, status: 'pending' } }
        : message))
      setError(reason instanceof Error ? reason.message : 'The action could not be confirmed.')
    }
  }, [context.label, messages, workspace.api])

  const value = useMemo<AssistantState>(() => ({ open, setOpen, newConversation, messages, context, setPageContext, selectDocumentScope, send, confirmAction, cancelAction, isSending, error }),
    [open, newConversation, messages, context, setPageContext, selectDocumentScope, send, confirmAction, cancelAction, isSending, error])
  return <AssistantContext.Provider value={value}>{children}</AssistantContext.Provider>
}

function normalizeReferences(value: unknown): AssistantReference[] | undefined {
  if (!Array.isArray(value)) return undefined
  const references = value.map(normalizeReference).filter((item): item is AssistantReference => Boolean(item))
  return references.length ? references : undefined
}

function normalizeChoices(value: unknown): AssistantChoice[] | undefined {
  if (!Array.isArray(value)) return undefined
  const choices: AssistantChoice[] = []
  for (const candidate of value) {
    if (!isRecord(candidate) || typeof candidate.label !== 'string' || typeof candidate.message !== 'string') continue
    const reference = normalizeReference(candidate.reference)
    if (!reference) continue
    choices.push({ label: candidate.label, message: candidate.message, reference })
  }
  return choices.length ? choices : undefined
}

function normalizeAction(value: unknown): AssistantAction | undefined {
  if (!isRecord(value)) return undefined
  const type = property(value, 'type')
  const title = property(value, 'title')
  const description = property(value, 'description')
  const confirmationLabel = property(value, 'confirmationLabel')
  const token = property(value, 'token')
  const expiresAt = property(value, 'expiresAt')
  const details = property(value, 'details')
  if (typeof type !== 'string' || typeof title !== 'string' || typeof description !== 'string' ||
    typeof confirmationLabel !== 'string' || typeof token !== 'string' || typeof expiresAt !== 'string') return undefined
  return {
    type, title, description,
    details: Array.isArray(details) ? details.filter((item): item is string => typeof item === 'string') : [],
    confirmationLabel, token, expiresAt, status: 'pending',
  }
}

function normalizeLinks(value: unknown): AssistantLink[] | undefined {
  if (!Array.isArray(value)) return undefined
  const links = value.filter(isRecord).flatMap(item => {
    const label = property(item, 'label')
    const href = property(item, 'href')
    const openInNewTab = property(item, 'openInNewTab')
    return typeof label === 'string' && typeof href === 'string' && href.startsWith('/')
      ? [{ label, href, openInNewTab: openInNewTab !== false }]
      : []
  })
  return links.length ? links : undefined
}

function normalizeReference(value: unknown): AssistantReference | undefined {
  if (!isRecord(value) || typeof value.id !== 'string' || typeof value.name !== 'string' ||
    !['Folder', 'Document', 'File', 'Workflow', 'Task', 'Integration'].includes(String(value.kind))) return undefined
  return {
    kind: value.kind as AssistantReference['kind'], id: value.id, name: value.name,
    roomId: optionalString(value.roomId), parentId: optionalString(value.parentId),
    ordinal: optionalNumber(value.ordinal), versionNumber: optionalNumber(value.versionNumber),
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null
}

function property(value: Record<string, unknown>, name: string): unknown {
  return value[name] ?? value[`${name.charAt(0).toUpperCase()}${name.slice(1)}`]
}

function optionalString(value: unknown) { return typeof value === 'string' ? value : undefined }
function optionalNumber(value: unknown) { return typeof value === 'number' ? value : undefined }

export function useAssistant() {
  const value = useContext(AssistantContext)
  if (!value) throw new Error('useAssistant must be used inside AssistantProvider')
  return value
}

function routeContext(path: string): AssistantContextSnapshot {
  if (path.startsWith('/tasks')) return { route: path, scope: 'MyTasks', label: 'My task queue' }
  if (path.startsWith('/capture')) return { route: path, scope: 'Capture', label: 'Capture and scan' }
  if (path.startsWith('/processing-jobs')) return { route: path, scope: 'ProcessingJobs', label: 'Processing jobs' }
  if (path.startsWith('/administration/configuration/workflows')) return { route: path, scope: 'WorkflowDesigner', label: 'Workflow designer' }
  if (path.startsWith('/administration/integrations')) return { route: path, scope: 'Integrations', label: 'Integrations' }
  if (path.startsWith('/documents')) return { route: path, scope: 'Documents', label: 'Documents workspace' }
  return { route: path, scope: 'Workspace', label: 'Contentverse workspace' }
}
