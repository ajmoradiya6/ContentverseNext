import { ChevronLeft, ChevronRight, Maximize2, ZoomIn, ZoomOut } from 'lucide-react'
import { useState } from 'react'
import { createPortal } from 'react-dom'

export default function NativeImageViewer({ url, name = 'Image', page = 1, pageCount = 1, onPageChange, onReady, onError, toolbarHost }: {
  toolbarHost?: HTMLElement | null
  url?: string; name?: string; page?: number; pageCount?: number
  onPageChange?: (page: number) => void
  onReady: () => void; onError: (message: string) => void
}) {
  const [zoom, setZoom] = useState(1)
  const toolbar = <div className="browser-viewer__toolbar native-image-toolbar" aria-label="Image viewer controls">
      <div>{pageCount > 1 && <>
        <button className="icon-button" type="button" aria-label="Previous page" title="Previous page" disabled={page <= 1} onClick={() => onPageChange?.(page - 1)}><ChevronLeft size={16} /></button>
        <span className="native-image-toolbar__page" aria-live="polite">Page {page} of {pageCount}</span>
        <button className="icon-button" type="button" aria-label="Next page" title="Next page" disabled={page >= pageCount} onClick={() => onPageChange?.(page + 1)}><ChevronRight size={16} /></button>
      </>}</div>
      <div>
        <button className="icon-button" type="button" aria-label="Zoom out" title="Zoom out" disabled={zoom <= .25} onClick={() => setZoom(z => Math.max(.25, z - .25))}><ZoomOut size={16} /></button>
        <output aria-label="Zoom level" aria-live="polite">{Math.round(zoom * 100)}%</output>
        <button className="icon-button" type="button" aria-label="Zoom in" title="Zoom in" disabled={zoom >= 4} onClick={() => setZoom(z => Math.min(4, z + .25))}><ZoomIn size={16} /></button>
        <span className="native-image-toolbar__divider" aria-hidden="true" /><button className="button" type="button" title="Fit image" onClick={() => setZoom(1)}><Maximize2 size={15} /><span>Fit image</span></button>
      </div>
    </div>
  return <div className={`browser-viewer${toolbarHost ? ' browser-viewer--external-toolbar' : ''}`}>
    {toolbarHost ? createPortal(toolbar, toolbarHost) : toolbar}
    <div style={{ overflow: 'auto', minHeight: 0, minWidth: 0 }}>
      {url ? <img src={url} alt={name} style={{ display: 'block', width: `${zoom * 100}%`, maxWidth: 'none', objectFit: 'contain' }}
        onLoad={onReady} onError={() => onError('The image could not be displayed.')} /> : <p role="status">Loading page...</p>}
    </div>
  </div>
}
