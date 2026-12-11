import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, Bell, Check, CheckCircle2, Clock3, FileCheck2, ListTodo, ShieldAlert, ShieldCheck, Trash2, X } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { useCallback, useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import type { UserNotification, UserNotificationPage, UserPreferenceSet } from '../types'
import { notificationDesktopAlertMode, notificationToastMode, shouldShowDesktopAlert, shouldShowNotificationToast } from '../notification-preferences'
import { useWorkspace } from '../workspace/workspace-context'

export function NotificationCenter() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [toasts, setToasts] = useState<UserNotification[]>([])
  const observedIds = useRef<Set<string> | null>(null)
  const observedTenant = useRef<string | undefined>(undefined)
  const liveRefreshTimer = useRef<number | undefined>(undefined)
  const key = ['user-notifications', workspace.selection?.tenantId]
  const notifications = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => workspace.api.get<UserNotificationPage>('/api/me/notifications?limit=20', signal),
    enabled: Boolean(workspace.selection),
    refetchInterval: 60_000,
    staleTime: 15_000,
  })
  const notificationPreferences = useQuery({
    queryKey: ['notification-preferences', workspace.selection?.tenantId],
    queryFn: ({ signal }) => workspace.api.get<UserPreferenceSet>('/api/me/preferences/', signal),
    enabled: Boolean(workspace.selection),
    staleTime: 30_000,
  })
  const refresh = async () => queryClient.invalidateQueries({ queryKey: ['user-notifications'] })
  const markRead = useMutation({
    mutationFn: (id: string) => workspace.api.postJson<void>(`/api/me/notifications/${id}/read`, {}),
    onSuccess: refresh,
  })
  const markAll = useMutation({
    mutationFn: () => workspace.api.postJson<{ updated: number }>('/api/me/notifications/read-all', {}),
    onSuccess: refresh,
  })
  const clearRead = useMutation({
    mutationFn: () => workspace.api.postJson<{ updated: number }>('/api/me/notifications/clear-read', {}),
    onSuccess: refresh,
  })
  const dismiss = useMutation({
    mutationFn: (id: string) => workspace.api.postJson<void>(`/api/me/notifications/${id}/dismiss`, {}),
    onSuccess: refresh,
  })

  const open = async (notification: UserNotification) => {
    if (!notification.readAt) {
      try { await markRead.mutateAsync(notification.notificationId) } catch { /* Navigation remains useful if read persistence is temporarily unavailable. */ }
    }
    navigate(notification.actionUrl)
  }
  const values = notifications.data?.items || []
  const attention = values.filter(item => item.requiresAction && !item.resolvedAt)
  const earlier = values.filter(item => !item.requiresAction || item.resolvedAt)
  const unread = notifications.data?.unreadCount || 0
  const hasRead = values.some(item => Boolean(item.readAt))

  useEffect(() => {
    const tenantId = workspace.selection?.tenantId
    if (observedTenant.current !== tenantId) {
      observedTenant.current = tenantId
      observedIds.current = null
      setToasts([])
    }
    if (!notifications.data) return
    if (!observedIds.current) {
      observedIds.current = new Set(notifications.data.items.map(item => item.notificationId))
      return
    }
    const incoming = notifications.data.items.filter(item =>
      !observedIds.current!.has(item.notificationId))
    notifications.data.items.forEach(item => observedIds.current!.add(item.notificationId))
    const toastMode = notificationToastMode(notificationPreferences.data)
    const toastAlerts = incoming.filter(item => shouldShowNotificationToast(item, toastMode))
    if (toastAlerts.length > 0) {
      setToasts(current => [...toastAlerts.reverse(), ...current]
        .filter((item, index, all) => all.findIndex(value => value.notificationId === item.notificationId) === index)
        .slice(0, 3))
    }
    const desktopMode = notificationDesktopAlertMode(notificationPreferences.data)
    if (document.visibilityState !== 'visible'
      && typeof Notification !== 'undefined'
      && Notification.permission === 'granted') {
      incoming.filter(item => shouldShowDesktopAlert(item, desktopMode)).forEach(item => {
        try {
          const alert = new Notification(item.title, {
            body: item.message,
            tag: `contentverse:${item.notificationId}`,
          })
          alert.onclick = () => {
            alert.close()
            window.focus()
            if (!item.readAt) markRead.mutate(item.notificationId)
            navigate(item.actionUrl)
          }
        } catch {
          // The in-app toast and notification center remain available if the OS rejects delivery.
        }
      })
    }
  }, [markRead, navigate, notificationPreferences.data, notifications.data, workspace.selection?.tenantId])

  const closeToast = useCallback((id: string) => {
    setToasts(current => current.filter(item => item.notificationId !== id))
  }, [])
  const openToast = async (notification: UserNotification) => {
    closeToast(notification.notificationId)
    await open(notification)
  }

  useEffect(() => {
    if (!workspace.selection) return
    const controller = new AbortController()
    let retryDelay = 1_000

    const wait = (milliseconds: number) => new Promise<void>(resolve => {
      const finish = () => {
        window.clearTimeout(timer)
        controller.signal.removeEventListener('abort', finish)
        resolve()
      }
      const timer = window.setTimeout(finish, milliseconds)
      controller.signal.addEventListener('abort', finish, { once: true })
    })
    const listen = async () => {
      while (!controller.signal.aborted) {
        try {
          await workspace.api.stream('/api/me/notifications/stream', event => {
            if (event === 'changed' && liveRefreshTimer.current === undefined) {
              liveRefreshTimer.current = window.setTimeout(() => {
                liveRefreshTimer.current = undefined
                void queryClient.invalidateQueries({ queryKey: ['user-notifications'] })
              }, 250)
            }
          }, controller.signal)
          retryDelay = 1_000
          if (!controller.signal.aborted) await wait(retryDelay)
        } catch {
          if (controller.signal.aborted) return
          await wait(retryDelay)
          retryDelay = Math.min(retryDelay * 2, 30_000)
        }
      }
    }
    void listen()
    return () => {
      controller.abort()
      if (liveRefreshTimer.current !== undefined) window.clearTimeout(liveRefreshTimer.current)
      liveRefreshTimer.current = undefined
    }
  }, [queryClient, workspace.api, workspace.selection])

  return <>
    <div className="notification-toast-region" aria-live="polite" aria-label="New notifications">
      {toasts.map(value => <NotificationToast
        key={value.notificationId}
        value={value}
        onClose={closeToast}
        onOpen={() => void openToast(value)}
      />)}
    </div>
    <DropdownMenu.Root onOpenChange={value => { if (value) void notifications.refetch() }}>
    <DropdownMenu.Trigger asChild>
      <button className="icon-button notification-button" aria-label={unread ? `Notifications, ${unread} unread` : 'Notifications'}>
        <Bell size={18} />
        {unread > 0 && <span className="notification-badge" aria-hidden="true">{unread > 9 ? '9+' : unread}</span>}
      </button>
    </DropdownMenu.Trigger>
    <DropdownMenu.Portal>
      <DropdownMenu.Content className="notification-center" aria-label="Notification center" align="end" sideOffset={8} collisionPadding={12}>
        <header className="notification-center__header">
          <span><strong>Notifications</strong>{unread > 0 && <small>{unread} unread</small>}</span>
          <div className="notification-center__actions">
            {unread > 0 && <button onClick={() => markAll.mutate()} disabled={markAll.isPending}><Check size={13} />Mark all read</button>}
            {hasRead && <button onClick={() => clearRead.mutate()} disabled={clearRead.isPending}><Trash2 size={12} />Clear read</button>}
          </div>
        </header>
        <div className="notification-center__scroll">
          {notifications.isLoading && <NotificationState icon={<Clock3 size={18} />} title="Loading notifications" message="Checking what needs your attention..." />}
          {notifications.error && <NotificationState icon={<AlertTriangle size={18} />} title="Notifications unavailable" message={notifications.error.message} error />}
          {!notifications.isLoading && !notifications.error && values.length === 0 && <NotificationState icon={<CheckCircle2 size={18} />} title="You're all caught up" message="Important tasks and workflow updates will appear here." success />}
          {attention.length > 0 && <NotificationGroup label="Needs your attention" values={attention} onOpen={open} onDismiss={id => dismiss.mutate(id)} />}
          {earlier.length > 0 && <NotificationGroup label="Earlier" values={earlier} onOpen={open} onDismiss={id => dismiss.mutate(id)} />}
        </div>
        {values.length > 0 && <DropdownMenu.Item className="notification-center__footer" onSelect={() => navigate('/notifications')}>View all notifications</DropdownMenu.Item>}
      </DropdownMenu.Content>
    </DropdownMenu.Portal>
    </DropdownMenu.Root>
  </>
}

function NotificationToast({ value, onClose, onOpen }: {
  value: UserNotification
  onClose: (id: string) => void
  onOpen: () => void
}) {
  const paused = useRef(false)
  const expired = useRef(false)

  useEffect(() => {
    const timer = window.setTimeout(() => {
      if (paused.current) expired.current = true
      else onClose(value.notificationId)
    }, 6_000)
    return () => window.clearTimeout(timer)
  }, [onClose, value.notificationId])

  const leave = () => {
    paused.current = false
    if (expired.current) onClose(value.notificationId)
  }

  return <div
    className={`notification-toast is-${value.severity.toLowerCase()}`}
    role={value.severity === 'Urgent' ? 'alert' : 'status'}
    aria-atomic="true"
    onMouseEnter={() => { paused.current = true }}
    onMouseLeave={leave}
    onFocusCapture={() => { paused.current = true }}
    onBlurCapture={event => {
      if (!event.currentTarget.contains(event.relatedTarget as Node | null)) leave()
    }}
  >
    <button className="notification-toast__open" onClick={onOpen}>
      <i>{notificationIcon(value)}</i>
      <span><strong>{value.title}</strong><small>{value.message}</small></span>
    </button>
    <button className="notification-toast__close" aria-label={`Close ${value.title} notification`} onClick={() => onClose(value.notificationId)}><X size={14} /></button>
  </div>
}

function NotificationGroup({ label, values, onOpen, onDismiss }: {
  label: string
  values: UserNotification[]
  onOpen: (value: UserNotification) => void
  onDismiss: (id: string) => void
}) {
  return <section className="notification-group">
    <h2>{label}</h2>
    {values.map(value => <div className={`notification-item${value.readAt ? '' : ' is-unread'}`} key={value.notificationId}>
      <button className="notification-item__open" onClick={() => void onOpen(value)}>
        <i className={`notification-item__icon is-${value.severity.toLowerCase()}`}>{notificationIcon(value)}</i>
        <span className="notification-item__body"><strong>{value.title}</strong><small>{value.message}</small><time dateTime={value.createdAt}>{relativeTime(value.createdAt)}</time></span>
        {!value.readAt && <i className="notification-item__unread" aria-label="Unread" />}
      </button>
      <button className="notification-item__dismiss" aria-label="Dismiss notification" onClick={() => onDismiss(value.notificationId)}><X size={12} /></button>
    </div>)}
  </section>
}

function NotificationState({ icon, title, message, success = false, error = false }: { icon: ReactNode; title: string; message: string; success?: boolean; error?: boolean }) {
  return <div className={`notification-state${success ? ' is-success' : ''}`} role={error ? 'alert' : 'status'}><i>{icon}</i><span><strong>{title}</strong><small>{message}</small></span></div>
}

function notificationIcon(value: UserNotification) {
  if (value.eventType.includes('access-restricted')) return <ShieldAlert size={16} />
  if (value.eventType.includes('access-updated')) return value.severity === 'Attention' ? <ShieldAlert size={16} /> : <ShieldCheck size={16} />
  if (value.eventType.includes('access-granted')) return <ShieldCheck size={16} />
  if (value.eventType.includes('Overdue')) return <AlertTriangle size={16} />
  if (value.eventType.includes('DueSoon')) return <Clock3 size={16} />
  if (value.eventType.includes('Completed')) return <FileCheck2 size={16} />
  return <ListTodo size={16} />
}

function relativeTime(value: string) {
  const elapsed = Date.now() - new Date(value).getTime()
  if (elapsed < 60_000) return 'Just now'
  if (elapsed < 3_600_000) return `${Math.floor(elapsed / 60_000)}m ago`
  if (elapsed < 86_400_000) return `${Math.floor(elapsed / 3_600_000)}h ago`
  if (elapsed < 604_800_000) return `${Math.floor(elapsed / 86_400_000)}d ago`
  return new Date(value).toLocaleDateString([], { month: 'short', day: 'numeric' })
}
