import { SpreadsheetComponent } from '@syncfusion/ej2-react-spreadsheet'
import { forwardRef, useCallback, useEffect, useImperativeHandle, useRef } from 'react'
import type { OfficeViewerProps } from '../office-preview'
import '../syncfusion-spreadsheet.css'
import { useOfficePreviewLoader } from './useOfficePreviewLoader'

export interface SyncfusionSpreadsheetViewerHandle {
  serialize: () => Promise<object>
}
interface SpreadsheetViewerProps extends OfficeViewerProps {
  editable?: boolean
  onChange?: () => void
}
export const SyncfusionSpreadsheetViewer = forwardRef<SyncfusionSpreadsheetViewerHandle, SpreadsheetViewerProps>(
function SyncfusionSpreadsheetViewer({ payload, editable = false, onChange, onReady, onError }, forwardedRef) {
  const spreadsheet = useRef<SpreadsheetComponent>(null)
  const loaded = useRef(false)
  const serializing = useRef(false)
  useImperativeHandle(forwardedRef, () => ({
    serialize: async () => {
      if (!spreadsheet.current) throw new Error('The spreadsheet editor is not ready.')
      serializing.current = true
      try { return await spreadsheet.current.saveAsJson() }
      finally { serializing.current = false }
    },
  }), [])
  const loadTimeout = useRef<number | undefined>(undefined)

  const finishLoading = useCallback(() => {
    if (loadTimeout.current) window.clearTimeout(loadTimeout.current)
    loadTimeout.current = undefined
    requestAnimationFrame(() => {
      spreadsheet.current?.hideSpinner()
      loaded.current = true
      onReady()
    })
  }, [onReady])

  const failLoading = useCallback((message: string) => {
    if (loadTimeout.current) window.clearTimeout(loadTimeout.current)
    loadTimeout.current = undefined
    spreadsheet.current?.hideSpinner()
    onError(message)
  }, [onError])

  const openSpreadsheet = useCallback((content: object) => {
    try {
      const instance = spreadsheet.current
      if (!instance) return

      // Syncfusion uses allowOpen for both programmatic imports and its File
      // menu. JSON loading must remain enabled; UI file operations are blocked
      // by the menu and beforeOpen guards below.
      instance.hideFileMenuItems(['New', 'Open', 'Save As'], true)
      loaded.current = false
      if (loadTimeout.current) window.clearTimeout(loadTimeout.current)
      loadTimeout.current = window.setTimeout(() => {
        failLoading('The spreadsheet preview took too long to render. Download remains available.')
      }, 45_000)
      instance.openFromJson({ file: content, triggerEvent: true })
    } catch (value) {
      failLoading(value instanceof Error ? value.message : 'The spreadsheet could not be rendered.')
    }
  }, [failLoading])

  const handleCreated = useOfficePreviewLoader(payload.content, openSpreadsheet)

  useEffect(() => () => {
    if (loadTimeout.current) window.clearTimeout(loadTimeout.current)
  }, [])

  return (
    <div className="syncfusion-office-viewer syncfusion-office-viewer--spreadsheet"
      onKeyDownCapture={event => {
        const key = event.key.toLowerCase()
        // Syncfusion's Ctrl+Alt+N creates a workbook directly, outside menu events.
        if ((event.ctrlKey || event.metaKey) && (key === 'o' || (event.altKey && key === 'n'))) {
          event.preventDefault()
          event.stopPropagation()
        }
      }}>
      <SpreadsheetComponent
        ref={spreadsheet}
        height="100%"
        width="100%"
        allowEditing={editable}
        allowInsert={editable}
        allowDelete={editable}
        allowCellFormatting={editable}
        allowNumberFormatting={editable}
        allowSorting={editable}
        allowMerge={editable}
        actionBegin={args => {
          if (!editable && !serializing.current && !['beforeOpen', 'gotoSheet'].includes(args.action)) {
            args.cancel = true
            if (args.args?.eventArgs) args.args.eventArgs.cancel = true
          }
        }}
        actionComplete={args => {
          if (editable && loaded.current && !serializing.current &&
              !['gotoSheet', 'beforeSave', 'save', 'open'].includes(args.action)) onChange?.()
        }}
        fileMenuBeforeOpen={args => { args.cancel = true }}
        fileMenuItemSelect={args => { args.cancel = true }}
        beforeOpen={args => { args.cancel = true }}
        allowOpen
        allowSave
        beforeSave={args => { args.cancel = !serializing.current }}
        showRibbon
        showFormulaBar
        created={handleCreated}
        openComplete={finishLoading}
        openFailure={() => failLoading('The spreadsheet could not be rendered.')} />
    </div>
  )
})
