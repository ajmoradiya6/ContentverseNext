import { useCallback, useEffect, useRef } from 'react'
import { createOfficePreviewLoader } from '../lib/office-preview-loader'

export function useOfficePreviewLoader(content: object, open: (content: object) => void) {
  const loader = useRef(createOfficePreviewLoader())
  const latest = useRef({ content, open })
  latest.current = { content, open }
  const synchronize = useCallback(() => {
    loader.current.load(latest.current.content, latest.current.open)
  }, [])
  useEffect(synchronize, [content, synchronize])
  return useCallback(() => {
    loader.current.created()
    synchronize()
  }, [synchronize])
}
