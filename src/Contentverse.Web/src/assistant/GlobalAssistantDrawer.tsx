import { Bot, ExternalLink, LoaderCircle, MessageSquarePlus, Send, Sparkles, X } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import type { FormEvent, KeyboardEvent, MouseEvent } from 'react'
import { useAssistant } from './assistant-context'
import { useWorkspace } from '../workspace/workspace-context'

export function GlobalAssistantDrawer() {
  const assistant = useAssistant()
  const workspace = useWorkspace()
  const [prompt, setPrompt] = useState('')
  const endRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (assistant.open) endRef.current?.scrollIntoView({ behavior: 'smooth' })
  }, [assistant.messages, assistant.isSending, assistant.open])

  if (!assistant.open) return null
  const hasCurrentFile = Boolean(assistant.context.contentItemId)
  const submit = (event?: FormEvent) => {
    event?.preventDefault()
    const value = prompt
    if (!value.trim()) return
    setPrompt('')
    void assistant.send(value)
  }
  const keyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault()
      submit()
    }
  }
  const deepLink = (href: string) => {
    const url = new URL(href, window.location.origin)
    const documentRoute = url.pathname.match(/^\/viewer\/([^/]+)$/)
    if (documentRoute) url.pathname = `/viewer/${documentRoute[1]}/standalone`
    const selection = workspace.selection
    if (selection) {
      url.searchParams.set('tenantId', selection.tenantId)
      url.searchParams.set('tenantName', selection.tenantName)
      if (!url.searchParams.has('roomId') && selection.roomId) url.searchParams.set('roomId', selection.roomId)
    }
    return `${url.pathname}${url.search}${url.hash}`
  }
  const openLink = (event: MouseEvent<HTMLAnchorElement>, href: string, openInNewTab: boolean) => {
    if (!openInNewTab) return
    event.preventDefault()
    const target = new URL(deepLink(href), window.location.origin).toString()
    // Authentication uses sessionStorage. A same-origin window opened with an
    // opener receives a synchronous copy; detach the opener immediately after
    // creation so the new tab remains isolated without losing its session.
    const opened = window.open(target, '_blank')
    if (opened) opened.opener = null
    else window.location.assign(target)
  }

  return <>
    <button className="assistant-scrim" aria-label="Close AI assistant" onClick={() => assistant.setOpen(false)} />
    <aside className="assistant-drawer" aria-label="AI assistant">
      <header className="assistant-drawer__header">
        <span className="assistant-drawer__mark"><Sparkles size={18} /></span>
        <div><strong>AI assistant</strong><small>Permission-aware Contentverse help</small></div>
        <button className="icon-button" onClick={assistant.newConversation} aria-label="Start new AI conversation" title="New conversation"><MessageSquarePlus size={18} /></button>
        <button className="icon-button" onClick={() => assistant.setOpen(false)} aria-label="Close AI assistant"><X size={18} /></button>
      </header>
      {hasCurrentFile && <section className="assistant-context assistant-context--scope-only" aria-label="Document answer scope">
        <div className="assistant-context__scope" role="group">
          <button className={assistant.context.scope === 'CurrentFile' ? 'is-active' : ''} onClick={() => assistant.selectDocumentScope('CurrentFile')}>Current file</button>
          <button className={assistant.context.scope === 'EntireDocument' ? 'is-active' : ''} onClick={() => assistant.selectDocumentScope('EntireDocument')}>Entire document</button>
        </div>
      </section>}
      <div className="assistant-messages" aria-live="polite">
        {assistant.messages.length === 0 && <div className="assistant-welcome">
          <span><Bot size={24} /></span>
          <h2>What can I help with?</h2>
          <p>Ask about any Contentverse item you are permitted to access. Your current page is only used as a helpful hint.</p>
          <div className="assistant-suggestions">
            {suggestions(assistant.context.scope).map(value => <button key={value} onClick={() => void assistant.send(value)}>{value}</button>)}
          </div>
        </div>}
        {assistant.messages.map(message => <article key={message.id} className={`assistant-message assistant-message--${message.role}`}>
          <small>{message.role === 'user' ? `You · ${message.contextLabel}` : 'AI assistant'}</small>
          <p>{message.text}</p>
          {message.kind === 'ActionNotEnabled' && <span className="assistant-message__notice">No data was changed</span>}
          {message.role === 'assistant' && message.action && <section className="assistant-action-card">
            <strong>{message.action.title}</strong>
            <span>{message.action.description}</span>
            <ul>{message.action.details.map(detail => <li key={detail}>{detail}</li>)}</ul>
            {message.action.status === 'confirmed' ? <small>Confirmed and completed</small>
              : message.action.status === 'cancelled' ? <small>Cancelled — no data was changed</small>
              : <div>
                <button type="button" className="button button--primary" disabled={message.action.status === 'confirming'}
                  onClick={() => void assistant.confirmAction(message.id)}>
                  {message.action.status === 'confirming' ? 'Confirming…' : message.action.confirmationLabel}
                </button>
                <button type="button" className="button" disabled={message.action.status === 'confirming'}
                  onClick={() => assistant.cancelAction(message.id)}>Cancel</button>
              </div>}
          </section>}
          {message.role === 'assistant' && message.choices && message.choices.length > 0 && <div className="assistant-message__choices">
            {message.choices.filter(choice => Boolean(choice?.reference?.id)).map(choice => <button key={`${choice.reference.id}-${choice.label}`} type="button"
              onClick={() => void assistant.send(choice.message, choice.reference)}>{choice.label}</button>)}
          </div>}
          {message.role === 'assistant' && message.links && message.links.length > 0 && <div className="assistant-message__links">
            {message.links.map(link => <a key={link.href} href={deepLink(link.href)}
              onClick={event => openLink(event, link.href, link.openInNewTab)}>{link.label}<ExternalLink size={13} /></a>)}
          </div>}
          {message.sources && message.sources.length > 0 && <footer>Sources: {message.sources.join(' · ')}</footer>}
          {message.role === 'assistant' && message.ai && <footer>
            {message.ai.plannerUsed
              ? `AI planned with ${message.ai.modelId} in ${(message.ai.durationMilliseconds / 1000).toFixed(1)}s · facts verified by Contentverse`
              : `AI planner ${message.ai.plannerStatus.toLowerCase()} · safe fallback used`}
          </footer>}
        </article>)}
        {assistant.isSending && <div className="assistant-thinking"><LoaderCircle className="spin" size={16} /> Reviewing live Contentverse data...</div>}
        {assistant.error && <p className="form-error assistant-error">{assistant.error}</p>}
        <div ref={endRef} />
      </div>
      <form className="assistant-composer" onSubmit={submit}>
        <textarea value={prompt} onChange={event => setPrompt(event.target.value)} onKeyDown={keyDown}
          placeholder="Ask about any folder, document, file, task, or workflow..." aria-label="Message AI assistant" rows={3} disabled={assistant.isSending} />
        <div><small>Enter to send · Shift+Enter for a new line</small><button className="button button--primary" disabled={!prompt.trim() || assistant.isSending} aria-label="Send message"><Send size={15} /></button></div>
      </form>
      <p className="assistant-disclaimer">AI can make mistakes. Answers are limited to data you are permitted to access.</p>
    </aside>
  </>
}

function suggestions(scope: string) {
  if (scope === 'MyTasks') return ['How many documents are in my to-do list?', 'Tell me more about my open tasks.']
  if (scope === 'CurrentFile') return ['What happened in this document workflow?', 'Summarize the workflow so far.']
  if (scope === 'EntireDocument') return ['Summarize the workflow so far.', 'Were there any escalations or rejections?']
  return ['How many documents are in my to-do list?', 'What can you help me with?']
}
