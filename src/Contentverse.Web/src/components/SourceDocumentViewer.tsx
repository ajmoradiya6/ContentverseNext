import { useEffect, useRef, useState } from 'react'
import NativeImageViewer from './NativeImageViewer'

export interface SourcePreview { pageCount: number; text?: string; notice?: string; html?: string; attachmentCount?: number }

export function SourceDocumentViewer({ preview, pageUrl, api, onReady, onError, toolbarHost }: {
  toolbarHost?: HTMLElement | null
  preview: SourcePreview
  pageUrl: string
  api: { download: (path: string, signal?: AbortSignal) => Promise<Blob> }
  onReady: () => void
  onError: (message: string) => void
}) {
  const [page, setPage] = useState(1)
  const [url, setUrl] = useState<string>()
  const callbacks = useRef({ onReady, onError })
  callbacks.current = { onReady, onError }
  useEffect(() => {
    if (preview.text != null) return
    let objectUrl: string | undefined
    let disposed = false
    const abort = new AbortController()
    setUrl(undefined)
    void api.download(`${pageUrl}/${page}`, abort.signal).then(blob => {
      if (disposed) return
      objectUrl = URL.createObjectURL(blob)
      setUrl(objectUrl)
    }).catch(error => { if (!disposed) callbacks.current.onError(error instanceof Error ? error.message : 'The image page could not be loaded.') })
    return () => { disposed = true; abort.abort(); if (objectUrl) URL.revokeObjectURL(objectUrl) }
  }, [api, pageUrl, page, preview.text])
  useEffect(() => { if (preview.text != null) callbacks.current.onReady() }, [preview.text])
  if (preview.html) return <div className="browser-viewer browser-viewer--email">
    <div className="browser-viewer__toolbar">
      <span>Email preview</span>
      {preview.notice && <details className="email-preview-info">
        <summary>About this preview</summary>
        <p role="note">{preview.notice}</p>
      </details>}
    </div>
    <iframe className="email-preview-frame" title="Email message" sandbox="" referrerPolicy="no-referrer"
      srcDoc={preview.html} onLoad={onReady} />
  </div>
  if (preview.text != null) return <div className="browser-viewer" style={{ overflow: 'auto' }}>
    <pre style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere', padding: 24 }}>{preview.text}</pre>
  </div>
  return <>
    <NativeImageViewer toolbarHost={toolbarHost} key={`${pageUrl}/${page}`} url={url} page={page} pageCount={preview.pageCount}
      onPageChange={next => { setUrl(undefined); setPage(next) }} onReady={onReady} onError={onError} />
  </>
}