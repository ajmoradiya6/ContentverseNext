import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AlertTriangle, Bell, BellOff, BellRing, Check, CheckCircle2, Clock3, ExternalLink, ListTodo, Monitor, RefreshCw, ShieldAlert, ShieldCheck, Trash2, X } from 'lucide-react'
import { useNavigate } from 'react-router-dom'
import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { AppShell } from '../components/AppShell'
import type { ResolvedUserPreference, UserNotification, UserNotificationPage, UserNotificationView, UserPreferenceSet } from '../types'
import { useWorkspace } from '../workspace/workspace-context'
import { notificationDesktopAlertMode, notificationDesktopAlertPreferenceKey, notificationToastMode, notificationToastPreferenceKey } from '../notification-preferences'
import type { NotificationDesktopAlertMode, NotificationToastMode } from '../notification-preferences'

export function NotificationsPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const loadMoreSentinel = useRef<HTMLDivElement>(null)
  const [view, setView] = useState<UserNotificationView>('All')
  const [desktopPermission, setDesktopPermission] = useState<NotificationPermission | 'unsupported'>(() =>
    typeof Notification === 'undefined' ? 'unsupported' : Notification.permission)
  const notifications = useInfiniteQuery({
    queryKey: ['user-notifications', workspace.selection?.tenantId, 'all', view],
    queryFn: ({ pageParam, signal }) => {
      const query = new URLSearchParams({ limit: '50', view })
      if (pageParam) query.set('cursor', pageParam)
      return workspace.api.get<UserNotificationPage>(`/api/me/notifications?${query}`, signal)
    },
    initialPageParam: undefined as string | undefined,
    getNextPageParam: page => page.nextCursor,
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
  const saveToastMode = useMutation({
    mutationFn: (mode: NotificationToastMode) => {
      const current = notificationPreferences.data?.values.find(value =>
        value.preferenceKey === notificationToastPreferenceKey)
      return workspace.api.putJson<ResolvedUserPreference>(
        `/api/me/preferences/${encodeURIComponent(notificationToastPreferenceKey)}`,
        {
          value: mode,
          expectedVersion: current?.source === 'User' ? current.version : undefined,
        },
      )
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['notification-preferences'] })
    },
  })
  const saveDesktopAlertMode = useMutation({
    mutationFn: (mode: NotificationDesktopAlertMode) => {
      const current = notificationPreferences.data?.values.find(value =>
        value.preferenceKey === notificationDesktopAlertPreferenceKey)
      return workspace.api.putJson<ResolvedUserPreference>(
        `/api/me/preferences/${encodeURIComponent(notificationDesktopAlertPreferenceKey)}`,
        {
          value: mode,
          expectedVersion: current?.source === 'User' ? current.version : undefined,
        },
      )
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['notification-preferences'] })
    },
  })
  const { fetchNextPage, hasNextPage, isFetchingNextPage } = notifications
  const open = async (value: UserNotification) => {
    if (!value.readAt) {
      try { await markRead.mutateAsync(value.notificationId) } catch { /* Keep the target accessible. */ }
    }
    navigate(value.actionUrl)
  }
  useEffect(() => {
    const target = loadMoreSentinel.current
    if (!target || !hasNextPage || typeof IntersectionObserver === 'undefined') return
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting) && !isFetchingNextPage) {
        void fetchNextPage()
      }
    }, { rootMargin: '0px 0px 180px', threshold: 0.01 })
    observer.observe(target)
    return () => observer.disconnect()
  }, [fetchNextPage, hasNextPage, isFetchingNextPage])
  useEffect(() => {
    const refreshPermission = () => setDesktopPermission(
      typeof Notification === 'undefined' ? 'unsupported' : Notification.permission)
    window.addEventListener('focus', refreshPermission)
    return () => window.removeEventListener('focus', refreshPermission)
  }, [])

  const pages = notifications.data?.pages || []
  const values = Array.from(
    new Map(pages.flatMap(page => page.items).map(value => [value.notificationId, value])).values(),
  )
  const totalCount = pages[0]?.totalCount || 0
  const unreadCount = pages[0]?.unreadCount || 0
  const actionRequiredCount = pages[0]?.actionRequiredCount || 0
  const hasRead = values.some(value => Boolean(value.readAt))
  const attention = values.filter(value => value.requiresAction && !value.resolvedAt)
  const earlier = values.filter(value => !value.requiresAction || value.resolvedAt)
  const toastMode = notificationToastMode(notificationPreferences.data)
  const desktopAlertMode = notificationDesktopAlertMode(notificationPreferences.data)
  const setDesktopAlerts = async (enabled: boolean) => {
    if (!enabled) {
      saveDesktopAlertMode.mutate('Off')
      return
    }
    if (typeof Notification === 'undefined') {
      setDesktopPermission('unsupported')
      return
    }
    let permission = Notification.permission
    if (permission === 'default') permission = await Notification.requestPermission()
    setDesktopPermission(permission)
    if (permission === 'granted') saveDesktopAlertMode.mutate('Enabled')
  }

  return <AppShell pageTitle="Notifications" showDocumentTools={false}>
    <section className="access-page notifications-page">
      <div className="page-heading access-page__heading">
        <div><h1>Notifications</h1><p>Important tasks, deadlines, and workflow outcomes that affect your work</p></div>
        <div className="notifications-page__actions">
          {unreadCount > 0 && <button className="button" disabled={markAll.isPending} onClick={() => markAll.mutate()}><Check size={14} />Mark all read</button>}
          {hasRead && <button className="button" disabled={clearRead.isPending} onClick={() => clearRead.mutate()}><Trash2 size={14} />Clear read</button>}
          <button className="button" disabled={notifications.isFetching} onClick={() => void notifications.refetch()}><RefreshCw className={notifications.isFetching ? 'spin' : ''} size={14} />Refresh</button>
        </div>
      </div>
      <div className="notifications-summary">
        <button className={view === 'All' ? 'is-active' : ''} aria-pressed={view === 'All'} onClick={() => setView('All')}><Bell size={17} /><small>All notifications</small><strong>{totalCount}</strong></button>
        <button className={view === 'Unread' ? 'is-active' : ''} aria-pressed={view === 'Unread'} onClick={() => setView('Unread')}><Clock3 size={17} /><small>Unread</small><strong>{unreadCount}</strong></button>
        <button className={`is-warning${view === 'ActionRequired' ? ' is-active' : ''}`} aria-pressed={view === 'ActionRequired'} onClick={() => setView('ActionRequired')}><AlertTriangle size={17} /><small>Needs attention</small><strong>{actionRequiredCount}</strong></button>
      </div>
      <section className="admin-panel notification-preferences">
        <div className="notification-preferences__copy">
          <BellRing size={17} />
          <span><strong>Toast alerts</strong><small>Choose which new notifications briefly appear at the top right. Everything still stays in the notification center.</small></span>
        </div>
        <div className="notification-preferences__options" role="radiogroup" aria-label="Toast alert preference">
          <ToastModeButton mode="All" current={toastMode} label="All updates" icon={<Bell size={14} />} onSelect={value => saveToastMode.mutate(value)} disabled={saveToastMode.isPending} />
          <ToastModeButton mode="ActionRequired" current={toastMode} label="Action only" icon={<ListTodo size={14} />} onSelect={value => saveToastMode.mutate(value)} disabled={saveToastMode.isPending} />
          <ToastModeButton mode="Off" current={toastMode} label="Off" icon={<BellOff size={14} />} onSelect={value => saveToastMode.mutate(value)} disabled={saveToastMode.isPending} />
        </div>
      </section>
      <section className="admin-panel notification-preferences">
        <div className="notification-preferences__copy">
          <Monitor size={17} />
          <span><strong>Desktop alerts</strong><small>{desktopPermission === 'denied' ? 'Notifications are blocked in this browser. Allow them in the browser site settings to enable this option.' : desktopPermission === 'unsupported' ? 'This browser does not support desktop notifications.' : 'Show action-required alerts through your computer when Contentverse is open in a background tab.'}</small></span>
        </div>
        <div className="notification-preferences__options" role="radiogroup" aria-label="Desktop alert preference">
          <button type="button" role="radio" aria-checked={desktopAlertMode === 'Enabled'} className={desktopAlertMode === 'Enabled' ? 'is-active' : ''} disabled={saveDesktopAlertMode.isPending || desktopPermission === 'denied' || desktopPermission === 'unsupported'} onClick={() => void setDesktopAlerts(true)}><Monitor size={14} /><span>Action only</span>{desktopAlertMode === 'Enabled' && <Check size={12} />}</button>
          <button type="button" role="radio" aria-checked={desktopAlertMode === 'Off'} className={desktopAlertMode === 'Off' ? 'is-active' : ''} disabled={saveDesktopAlertMode.isPending} onClick={() => void setDesktopAlerts(false)}><BellOff size={14} /><span>Off</span>{desktopAlertMode === 'Off' && <Check size={12} />}</button>
        </div>
      </section>
      <section className="admin-panel notifications-list">
        {notifications.isLoading && <div className="notification-page-state"><Clock3 size={19} /><strong>Loading notifications</strong></div>}
        {notifications.error && <div className="notification-page-state is-error"><AlertTriangle size={19} /><strong>Notifications could not be loaded</strong><small>{notifications.error.message}</small></div>}
        {!notifications.isLoading && !notifications.error && values.length === 0 && <div className="notification-page-state is-success"><CheckCircle2 size={20} /><strong>{view === 'Unread' ? 'No unread notifications' : view === 'ActionRequired' ? 'Nothing needs your attention' : "You're all caught up"}</strong><small>{view === 'All' ? 'Important tasks and workflow updates will appear here.' : 'Choose All notifications to view your complete history.'}</small></div>}
        {attention.length > 0 && <NotificationSection label="Needs your attention" values={attention} onOpen={open} onDismiss={id => dismiss.mutate(id)} />}
        {earlier.length > 0 && <NotificationSection label="Earlier" values={earlier} onOpen={open} onDismiss={id => dismiss.mutate(id)} />}
        <div className="notification-page-sentinel" ref={loadMoreSentinel} aria-live="polite">
          {isFetchingNextPage && <><Clock3 className="spin" size={15} /><span>Loading earlier notifications...</span></>}
          {notifications.isFetchNextPageError && <button className="button" onClick={() => void fetchNextPage()}><RefreshCw size={13} />Retry loading</button>}
          {!hasNextPage && values.length > 0 && <span>You’ve reached the end</span>}
        </div>
      </section>
    </section>
  </AppShell>
}

function ToastModeButton({ mode, current, label, icon, disabled, onSelect }: {
  mode: NotificationToastMode
  current: NotificationToastMode
  label: string
  icon: ReactNode
  disabled: boolean
  onSelect: (mode: NotificationToastMode) => void
}) {
  return <button
    type="button"
    role="radio"
    aria-checked={current === mode}
    className={current === mode ? 'is-active' : ''}
    disabled={disabled}
    onClick={() => onSelect(mode)}
  >{icon}<span>{label}</span>{current === mode && <Check size={12} />}</button>
}

function NotificationSection({ label, values, onOpen, onDismiss }: { label: string; values: UserNotification[]; onOpen: (value: UserNotification) => void; onDismiss: (id: string) => void }) {
  return <section className="notification-page-group"><h2>{label}</h2>{values.map(value => <div className={`notification-page-row${value.readAt ? '' : ' is-unread'}`} key={value.notificationId}>
    <button className="notification-page-row__open" onClick={() => void onOpen(value)}>
      <i className={`is-${value.severity.toLowerCase()}`}>{notificationPageIcon(value)}</i>
      <span><strong>{value.title}</strong><small>{value.message}</small></span>
      <time dateTime={value.createdAt}>{new Date(value.createdAt).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}</time>
      <ExternalLink size={13} />
    </button>
    <button className="notification-page-row__dismiss" aria-label={`Dismiss ${value.title} notification`} onClick={() => onDismiss(value.notificationId)}><X size={13} /></button>
  </div>)}</section>
}

function notificationPageIcon(value: UserNotification) {
  if (value.eventType.includes('access-restricted')) return <ShieldAlert size={16} />
  if (value.eventType.includes('access-updated')) return value.severity === 'Attention' ? <ShieldAlert size={16} /> : <ShieldCheck size={16} />
  if (value.eventType.includes('access-granted')) return <ShieldCheck size={16} />
  if (value.severity === 'Urgent') return <AlertTriangle size={16} />
  if (value.requiresAction) return <Clock3 size={16} />
  return <CheckCircle2 size={16} />
}
