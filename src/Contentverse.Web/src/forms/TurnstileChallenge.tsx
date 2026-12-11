import { useEffect, useRef, useState } from 'react'

type TurnstileApi = {
  render: (element: HTMLElement, options: Record<string, unknown>) => string
  remove: (widgetId: string) => void
}

declare global {
  interface Window { turnstile?: TurnstileApi }
}

let loader: Promise<TurnstileApi> | undefined

function loadTurnstile() {
  if (window.turnstile) return Promise.resolve(window.turnstile)
  if (loader) return loader
  loader = new Promise<TurnstileApi>((resolve, reject) => {
    const existing = document.querySelector<HTMLScriptElement>('script[data-contentverse-turnstile]')
    const script = existing || document.createElement('script')
    const timeout = window.setTimeout(() => reject(new Error('TurnstileLoadTimeout')), 15000)
    script.addEventListener('load', () => {
      window.clearTimeout(timeout)
      if (window.turnstile) resolve(window.turnstile)
      else reject(new Error('TurnstileUnavailable'))
    }, { once: true })
    script.addEventListener('error', () => {
      window.clearTimeout(timeout)
      reject(new Error('TurnstileUnavailable'))
    }, { once: true })
    if (!existing) {
      script.src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit'
      script.async = true
      script.defer = true
      script.dataset.contentverseTurnstile = 'true'
      document.head.appendChild(script)
    }
  })
  return loader
}

export function TurnstileChallenge({ siteKey, resetKey, onToken }: {
  siteKey: string
  resetKey: number
  onToken: (token: string) => void
}) {
  const host = useRef<HTMLDivElement>(null)
  const [unavailable, setUnavailable] = useState(false)

  useEffect(() => {
    let disposed = false
    let widgetId: string | undefined
    onToken('')
    setUnavailable(false)
    void loadTurnstile().then(api => {
      if (disposed || !host.current) return
      widgetId = api.render(host.current, {
        sitekey: siteKey,
        action: 'contentverse_form',
        appearance: 'interaction-only',
        theme: 'light',
        callback: (token: string) => onToken(token),
        'expired-callback': () => onToken(''),
        'timeout-callback': () => onToken(''),
        'error-callback': () => { onToken(''); setUnavailable(true) }
      })
    }).catch(() => { if (!disposed) setUnavailable(true) })
    return () => {
      disposed = true
      if (widgetId && window.turnstile) window.turnstile.remove(widgetId)
    }
  }, [siteKey, resetKey, onToken])

  return <div className="turnstile-challenge">
    <div ref={host} aria-label="Security check" />
    {unavailable && <small role="alert">The security check could not load. Check your connection and try again.</small>}
  </div>
}
