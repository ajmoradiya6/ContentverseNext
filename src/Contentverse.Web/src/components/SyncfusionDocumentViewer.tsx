import {
  DocumentEditorContainerComponent,
  Toolbar,
} from '@syncfusion/ej2-react-documenteditor'
import type { ToolbarItem as DocumentToolbarItem } from '@syncfusion/ej2-documenteditor'
import { forwardRef, useCallback, useEffect, useImperativeHandle, useRef } from 'react'
import type { OfficeViewerProps } from '../office-preview'
import '../syncfusion-document.css'
import { useOfficePreviewLoader } from './useOfficePreviewLoader'

DocumentEditorContainerComponent.Inject(Toolbar)
const readOnlyToolbarItems: DocumentToolbarItem[] = ['Comments', 'Find']
const editingToolbarItems: DocumentToolbarItem[] = [
  'Undo', 'Redo', 'Separator',
  'Comments', 'TrackChanges', 'Separator',
  'Image', 'Table', 'Hyperlink', 'Bookmark', 'TableOfContents', 'Separator',
  'Header', 'Footer', 'PageNumber', 'Break', 'PageSetup', 'Separator',
  'FormFields', 'ContentControl', 'Find',
]

export interface SyncfusionDocumentViewerHandle {
  serialize: () => string
}

interface SyncfusionDocumentViewerProps extends OfficeViewerProps {
  editable?: boolean
  onChange?: () => void
}

export const SyncfusionDocumentViewer = forwardRef<SyncfusionDocumentViewerHandle, SyncfusionDocumentViewerProps>(
function SyncfusionDocumentViewer({ payload, editable = false, onChange, onReady, onError }, forwardedRef) {
  const editor = useRef<DocumentEditorContainerComponent>(null)
  const loaded = useRef(false)
  const host = useRef<HTMLDivElement>(null)

  useImperativeHandle(forwardedRef, () => ({
    serialize: () => {
      const instance = editor.current?.documentEditor
      if (!instance) throw new Error('The Word editor is not ready.')
      return instance.serialize()
    },
  }), [])

  const openDocument = useCallback((content: object) => {
    try {
      const instance = editor.current?.documentEditor
      if (!instance) return
      loaded.current = false
      instance.enableWordExport = editable
      instance.open(JSON.stringify(content))
      instance.isReadOnly = !editable
      requestAnimationFrame(() => {
        editor.current?.resize()
        loaded.current = true
        onReady()
      })
    } catch (value) {
      onError(value instanceof Error ? value.message : 'The Word document could not be rendered.')
    }
  }, [editable, onError, onReady])

  const handleCreated = useOfficePreviewLoader(payload.content, openDocument)

  useEffect(() => {
    const element = host.current
    if (!element) return
    let frame = 0
    let previousWidth = -1
    let previousHeight = -1
    const observer = new ResizeObserver(([entry]) => {
      const { width, height } = entry.contentRect
      if (width === previousWidth && height === previousHeight) return
      previousWidth = width
      previousHeight = height
      cancelAnimationFrame(frame)
      frame = requestAnimationFrame(() => editor.current?.resize())
    })
    observer.observe(element)
    return () => { observer.disconnect(); cancelAnimationFrame(frame) }
  }, [])

  return (
    <div ref={host} className="syncfusion-office-viewer syncfusion-office-viewer--document">
      <DocumentEditorContainerComponent
        ref={editor}
        height="100%"
        width="100%"
        enableToolbar
        toolbarItems={editable ? editingToolbarItems : readOnlyToolbarItems}
        showPropertiesPane={editable}
        restrictEditing={!editable}
        autoResizeOnVisibilityChange
        contentChange={() => {
          if (editable && loaded.current) onChange?.()
        }}
        created={handleCreated} />
    </div>
  )
})
