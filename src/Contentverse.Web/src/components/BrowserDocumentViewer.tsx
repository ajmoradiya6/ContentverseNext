import { ChevronLeft, ChevronRight, File, Folder, WrapText } from 'lucide-react'
import { useEffect, useState } from 'react'
import NativeImageViewer from './NativeImageViewer'
import type { ArchiveEntryPage } from '../types'

interface BrowserDocumentViewerProps {
  toolbarHost?: HTMLElement | null
  handler: string
  name: string
  mediaType: string
  objectUrl?: string
  textContent?: string
  archiveEntries?: ArchiveEntryPage
  onArchivePageChange?: (skip: number) => Promise<void>
  onReady: () => void
  onError: (message: string) => void
}

export function BrowserDocumentViewer({
  toolbarHost,
  handler,
  name,
  mediaType,
  objectUrl,
  textContent,
  archiveEntries,
  onArchivePageChange,
  onReady,
  onError,
}: BrowserDocumentViewerProps) {
  const [wrapText, setWrapText] = useState(true)

  useEffect(() => {
    setWrapText(true)
    if (handler === 'BrowserText' || handler === 'BrowserArchive') onReady()
  }, [handler, objectUrl, onReady])

  if (handler === 'BrowserImage') {
    return <>
      <NativeImageViewer toolbarHost={toolbarHost} key={objectUrl} url={objectUrl} name={name} onReady={onReady} onError={onError} />
    </>
  }
  if (handler === 'BrowserVideo') {
    return (
      <div className="browser-viewer browser-viewer--media">
        <video
          src={objectUrl}
          controls
          preload="metadata"
          aria-label={name}
          onLoadedMetadata={onReady}
          onError={() => onError('The video codec is not supported by this browser.')}
        />
      </div>
    )
  }

  if (handler === 'BrowserArchive') {
    return (
      <div className="browser-viewer browser-viewer--archive">
        <div className="browser-viewer__toolbar" aria-label="ZIP archive summary">
          <span>ZIP archive contents</span>
          <output>{archiveEntries?.total ?? 0} items</output>
        </div>
        <div className="archive-browser" role="region" aria-label={`Contents of ${name}`}>
          <table>
            <thead><tr><th>Name</th><th>Path</th><th>Size</th><th>Compressed</th></tr></thead>
            <tbody>
              {(archiveEntries?.items ?? []).map(entry => (
                <tr key={`${entry.index}-${entry.path}`}>
                  <td>
                    <span className="archive-browser__name">
                      {entry.isDirectory ? <Folder size={15} /> : <File size={15} />}
                      {entry.name || 'Folder'}
                    </span>
                  </td>
                  <td title={entry.path}>{entry.hasSafePath ? entry.path : 'Unsafe path hidden'}</td>
                  <td>{entry.isDirectory ? '—' : formatBytes(entry.sizeBytes)}</td>
                  <td>{entry.isDirectory ? '—' : formatBytes(entry.compressedSizeBytes)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {!archiveEntries?.items.length && <p className="archive-browser__empty">This archive is empty.</p>}
          {(archiveEntries?.total ?? 0) > (archiveEntries?.take ?? 0) && (
            <nav className="archive-browser__pagination" aria-label="ZIP archive pages">
              <button
                className="button"
                type="button"
                disabled={!archiveEntries?.skip}
                onClick={() => void onArchivePageChange?.(Math.max(0, (archiveEntries?.skip ?? 0) - (archiveEntries?.take ?? 200)))}>
                <ChevronLeft size={14} /> Previous
              </button>
              <span>
                {(archiveEntries?.skip ?? 0) + 1}–{Math.min((archiveEntries?.skip ?? 0) + (archiveEntries?.items.length ?? 0), archiveEntries?.total ?? 0)} of {archiveEntries?.total}
              </span>
              <button
                className="button"
                type="button"
                disabled={(archiveEntries?.skip ?? 0) + (archiveEntries?.items.length ?? 0) >= (archiveEntries?.total ?? 0)}
                onClick={() => void onArchivePageChange?.((archiveEntries?.skip ?? 0) + (archiveEntries?.take ?? 200))}>
                Next <ChevronRight size={14} />
              </button>
            </nav>
          )}
        </div>
      </div>
    )
  }

  return (
    <div className="browser-viewer">
      <div className="browser-viewer__toolbar" aria-label="Text viewer controls">
        <span>{mediaType === 'text/html' ? 'Safe HTML source preview' : mediaType || 'Text'}</span>
        <button
          className={`button${wrapText ? ' is-active' : ''}`}
          type="button"
          aria-pressed={wrapText}
          onClick={() => setWrapText(value => !value)}>
          <WrapText size={15} />
          Wrap text
        </button>
      </div>
      <div className="browser-viewer__canvas browser-viewer__canvas--text">
        <pre className={wrapText ? 'is-wrapped' : ''}>{textContent ?? ''}</pre>
      </div>
    </div>
  )
}

function formatBytes(value: number) {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / 1024 / 1024).toFixed(1)} MB`
}
