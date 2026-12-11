import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import * as Tooltip from '@radix-ui/react-tooltip'
import {
  BookOpenCheck, Boxes, Building2, ChevronDown, ChevronLeft, ChevronRight, CircleUserRound, CreditCard, FileClock, FileSearch,
  CloudDownload, FileInput, FileText, FolderHeart, Gauge, HardDriveUpload, History, Menu, ScanLine, Search,
  Plug, Settings, ShieldCheck, ShoppingBag, SlidersHorizontal, Sparkles, UsersRound, Workflow, X,
} from 'lucide-react'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { CSSProperties, FormEvent, PointerEvent as ReactPointerEvent, ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import type { ApplicationUser } from '../types'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from '../auth/auth-context'
import { canViewAdministration, canViewForms, isTenantAdministrator } from '../authorization'
import { useWorkspace } from '../workspace/workspace-context'
import { Brand } from './Brand'
import { GlobalAssistantDrawer } from '../assistant/GlobalAssistantDrawer'
import { useAssistant } from '../assistant/assistant-context'
import type { AssistantContextSnapshot } from '../assistant/assistant-context'
import { NotificationCenter } from './NotificationCenter'

interface NavigationItem {
  label: string
  icon: LucideIcon
  path?: string
  permission?: 'platform.tenant-admin' | 'licensing.manage' | 'documents.manage' | 'forms.view'
  experience?: 'Saas' | 'OnPremises'
}

const navigation: { label: string; items: NavigationItem[] }[] = [
  { label: 'Workspace', items: [
    { label: 'Overview', icon: Gauge },
    { label: 'Documents', icon: FileText, path: '/documents' },
    { label: 'My Tasks', icon: BookOpenCheck, path: '/tasks' },
    { label: 'Access Approvals', icon: ShieldCheck, path: '/access-approvals' },
    { label: 'Favorites', icon: FolderHeart },
  ] },
  { label: 'Operations', items: [
    { label: 'Capture & Scan', icon: ScanLine, path: '/capture', permission: 'documents.manage' },
    { label: 'Cloud Import', icon: CloudDownload, path: '/cloud-import', permission: 'documents.manage' },
    { label: 'Forms', icon: FileInput, path: '/forms', permission: 'forms.view' },
    { label: 'Processing Jobs', icon: Workflow, path: '/processing-jobs', permission: 'documents.manage' },
    { label: 'Advanced Search', icon: FileSearch, path: '/advanced-search' },
    { label: 'Reports', icon: FileClock },
  ] },
  { label: 'Administration', items: [
    { label: 'Access & Permissions', icon: ShieldCheck, path: '/administration/permissions' },
    { label: 'Organization', icon: Building2, path: '/administration/organization', experience: 'Saas' },
    { label: 'Members & Access', icon: UsersRound, path: '/administration/members', permission: 'licensing.manage', experience: 'Saas' },
    { label: 'Subscription & Billing', icon: CreditCard, path: '/administration/billing', permission: 'licensing.manage', experience: 'Saas' },
    { label: 'Rooms', icon: Boxes, path: '/administration/rooms', experience: 'Saas' },
    { label: 'Users & Identity', icon: UsersRound, experience: 'OnPremises' },
    { label: 'Licensing & Access', icon: ShieldCheck, path: '/administration/access', permission: 'licensing.manage', experience: 'OnPremises' },
    { label: 'Integrations', icon: Plug, path: '/administration/integrations', permission: 'platform.tenant-admin' },
    { label: 'Marketplace', icon: ShoppingBag, path: '/administration/marketplace', permission: 'platform.tenant-admin' },
    { label: 'Configuration', icon: Settings, path: '/administration/configuration', permission: 'platform.tenant-admin' },
    { label: 'Audit Trail', icon: History, path: '/administration/audit', experience: 'Saas' },
  ] },
]

const defaultSidebarWidth = 252
const minimumSidebarWidth = 220
const maximumSidebarWidth = 400
const sidebarOpenStorageKey = 'contentverse.sidebar.open'
const sidebarWidthStorageKey = 'contentverse.sidebar.width'
const sidebarNavigationScrollStorageKey = 'contentverse.sidebar.navigationScroll'

interface AppShellProps {
  children: ReactNode
  pageTitle?: string
  showDocumentTools?: boolean
  onUpload?: () => void
  assistantContext?: Partial<AssistantContextSnapshot>
}

export function AppShell({ children, pageTitle = 'Documents', showDocumentTools = true, onUpload, assistantContext }: AppShellProps) {
  const workspace = useWorkspace()
  const auth = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const [menuOpen, setMenuOpen] = useState(false)
  const [desktopSidebarOpen, setDesktopSidebarOpen] = useState(() =>
    window.localStorage.getItem(sidebarOpenStorageKey) !== 'false')
  const [sidebarWidth, setSidebarWidth] = useState(storedSidebarWidth)
  const [globalSearch, setGlobalSearch] = useState('')
  const navigationRef = useRef<HTMLElement>(null)
  const assistant = useAssistant()
  const assistantContextKey = JSON.stringify(assistantContext)
  const user = workspace.bootstrap?.user
  const canUpload = Boolean(
    user?.permissions?.some(permission => permission === 'documents.manage')
    || user?.roles.some(role => role === 'DocumentManager'),
  )
  const canManageAccess = workspace.bootstrap?.administrationExperience === 'Saas'
    ? isTenantAdministrator(user)
    : canViewAdministration(user)
  const canAccessForms = canViewForms(user)

  useEffect(() => {
    assistant.setPageContext(assistantContext)
    return () => assistant.setPageContext(undefined)
  // The key keeps equivalent route context objects from retriggering the provider on every shell render.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [assistant.setPageContext, assistantContextKey])

  useLayoutEffect(() => {
    if (navigationRef.current) {
      navigationRef.current.scrollTop = storedSidebarNavigationScroll()
    }
  }, [])

  const search = (event: FormEvent) => {
    event.preventDefault()
    navigate(`/documents?search=${encodeURIComponent(globalSearch.trim())}`)
  }

  const setDesktopSidebar = (open: boolean) => {
    setDesktopSidebarOpen(open)
    window.localStorage.setItem(sidebarOpenStorageKey, String(open))
  }

  const updateSidebarWidth = (width: number) => {
    const nextWidth = Math.max(minimumSidebarWidth, Math.min(maximumSidebarWidth, width))
    setSidebarWidth(nextWidth)
    window.localStorage.setItem(sidebarWidthStorageKey, String(nextWidth))
  }

  const beginSidebarResize = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (event.button !== 0 || window.matchMedia('(max-width: 960px)').matches) return
    event.preventDefault()
    const startX = event.clientX
    const startWidth = sidebarWidth
    const previousCursor = window.document.body.style.cursor
    const previousUserSelect = window.document.body.style.userSelect
    let latestWidth = startWidth
    window.document.body.style.cursor = 'col-resize'
    window.document.body.style.userSelect = 'none'

    const resize = (pointerEvent: globalThis.PointerEvent) => {
      latestWidth = Math.max(
        minimumSidebarWidth,
        Math.min(maximumSidebarWidth, startWidth + pointerEvent.clientX - startX),
      )
      setSidebarWidth(latestWidth)
    }
    const stop = () => {
      window.document.body.style.cursor = previousCursor
      window.document.body.style.userSelect = previousUserSelect
      window.removeEventListener('pointermove', resize)
      window.removeEventListener('pointerup', stop)
      window.removeEventListener('pointercancel', stop)
      window.localStorage.setItem(sidebarWidthStorageKey, String(latestWidth))
    }

    window.addEventListener('pointermove', resize)
    window.addEventListener('pointerup', stop)
    window.addEventListener('pointercancel', stop)
  }

  return (
    <Tooltip.Provider delayDuration={350}>
      <div
        className={`app-shell${desktopSidebarOpen ? '' : ' app-shell--sidebar-collapsed'}`}
        style={{ '--sidebar-width': `${sidebarWidth}px` } as CSSProperties}
      >
        <aside className={`sidebar${menuOpen ? ' sidebar--open' : ''}`}>
          <div className="sidebar__brand-row">
            <Brand />
            <button className="icon-button sidebar__close" onClick={() => setMenuOpen(false)} aria-label="Close navigation"><X size={18} /></button>
          </div>
          <label className="sidebar-search"><Search size={15} /><input aria-label="Search navigation" placeholder="Search menu..." /></label>
          <nav
            ref={navigationRef}
            className="navigation"
            aria-label="Primary navigation"
            onScroll={event => window.sessionStorage.setItem(
              sidebarNavigationScrollStorageKey,
              String(event.currentTarget.scrollTop),
            )}
          >
            {navigation.filter(group => group.label !== 'Administration' || canManageAccess).map(group => (
              <section key={group.label} className="navigation__group">
                <h2>{group.label}</h2>
                {group.items.filter(item => !item.experience || item.experience === workspace.bootstrap?.administrationExperience).map(item => {
                  const unavailable = !item.path
                    || (item.permission === 'platform.tenant-admin' && !isTenantAdministrator(user))
                    || (item.permission === 'licensing.manage' && !canManageAccess)
                    || (item.permission === 'documents.manage' && !canUpload)
                    || (item.permission === 'forms.view' && !canAccessForms)
                  const label = item.label
                  return <Tooltip.Root key={item.label}>
                    <Tooltip.Trigger asChild>
                      {unavailable ? <button className="navigation__item" disabled>
                        <item.icon size={17} /><span>{label}</span>
                      </button> : <Link
                        className={`navigation__item${location.pathname === item.path || location.pathname.startsWith(`${item.path}/`) ? ' is-active' : ''}`}
                        to={item.path!}
                        onClick={() => setMenuOpen(false)}
                      >
                        <item.icon size={17} /><span>{label}</span>
                      </Link>}
                    </Tooltip.Trigger>
                    {unavailable && <Tooltip.Portal><Tooltip.Content className="tooltip" side="right">{item.permission === 'platform.tenant-admin' ? 'Tenant administration permission required' : item.permission === 'documents.manage' ? 'Document management permission required' : item.permission === 'forms.view' ? 'Forms permission required' : item.path ? 'Licensing administration permission required' : 'Not enabled in this milestone'}</Tooltip.Content></Tooltip.Portal>}
                  </Tooltip.Root>
                })}
              </section>
            ))}
          </nav>
          <DropdownMenu.Root>
            <DropdownMenu.Trigger asChild>
              <button className="profile-button">
                <span className="avatar">{initials(user?.displayName)}</span>
                <span><strong>{user?.displayName || 'Connecting...'}</strong><small>{primaryRole(user)}</small></span>
                <ChevronDown size={15} />
              </button>
            </DropdownMenu.Trigger>
            <DropdownMenu.Portal>
              <DropdownMenu.Content className="menu" side="top" align="start">
                <DropdownMenu.Label>{user?.email || 'Identity unavailable'}</DropdownMenu.Label>
                <DropdownMenu.Separator />
                <DropdownMenu.Item onSelect={workspace.clearSelection}>Switch workspace</DropdownMenu.Item>
                {auth.enabled && <DropdownMenu.Item onSelect={() => void auth.signOut()}>Sign out</DropdownMenu.Item>}
              </DropdownMenu.Content>
            </DropdownMenu.Portal>
          </DropdownMenu.Root>
          <div
            className="sidebar__resize-handle"
            role="separator"
            tabIndex={0}
            aria-label="Resize navigation sidebar"
            aria-orientation="vertical"
            aria-valuemin={minimumSidebarWidth}
            aria-valuemax={maximumSidebarWidth}
            aria-valuenow={Math.round(sidebarWidth)}
            onPointerDown={beginSidebarResize}
            onDoubleClick={() => updateSidebarWidth(defaultSidebarWidth)}
            onKeyDown={event => {
              if (event.key === 'ArrowLeft') {
                event.preventDefault()
                updateSidebarWidth(sidebarWidth - 16)
              } else if (event.key === 'ArrowRight') {
                event.preventDefault()
                updateSidebarWidth(sidebarWidth + 16)
              }
            }}
          />
        </aside>
        <button
          className="sidebar-edge-toggle"
          type="button"
          onClick={() => setDesktopSidebar(!desktopSidebarOpen)}
          aria-label={desktopSidebarOpen ? 'Close navigation sidebar' : 'Open navigation sidebar'}
          title={desktopSidebarOpen ? 'Close navigation' : 'Open navigation'}
        >
          {desktopSidebarOpen ? <ChevronLeft size={15} /> : <ChevronRight size={15} />}
        </button>
        {menuOpen && <button className="sidebar-scrim" aria-label="Close navigation" onClick={() => setMenuOpen(false)} />}

        <div className="app-main">
          <header className="topbar">
            <button className="icon-button topbar__menu" onClick={() => setMenuOpen(true)} aria-label="Open navigation"><Menu size={19} /></button>
            <div className="breadcrumbs"><span>Contentverse Next</span><b>/</b><strong>{pageTitle}</strong></div>
            {showDocumentTools ? <form className="global-search" onSubmit={search}><Search size={16} /><input value={globalSearch} onChange={event => setGlobalSearch(event.target.value)} placeholder="Search documents..." aria-label="Search documents" /></form> : <span className="topbar__spacer" />}
            <Tooltip.Root><Tooltip.Trigger asChild><button className={`icon-button assistant-launcher${assistant.open ? ' is-active' : ''}`} onClick={() => assistant.setOpen(!assistant.open)} aria-label="Open AI assistant"><Sparkles size={18} /></button></Tooltip.Trigger><Tooltip.Portal><Tooltip.Content className="tooltip" side="bottom">AI assistant (Ctrl+Space)</Tooltip.Content></Tooltip.Portal></Tooltip.Root>
            <NotificationCenter />
            <DropdownMenu.Root>
              <DropdownMenu.Trigger asChild><button className="context-button"><CircleUserRound size={16} /><span>{workspace.bootstrap?.tenant.displayName || workspace.selection?.tenantName || 'Tenant'}</span><ChevronDown size={15} /></button></DropdownMenu.Trigger>
              <DropdownMenu.Portal><DropdownMenu.Content className="menu" align="end"><DropdownMenu.Label>Tenant context</DropdownMenu.Label><DropdownMenu.Separator /><DropdownMenu.Item onSelect={workspace.clearSelection}>Switch workspace</DropdownMenu.Item></DropdownMenu.Content></DropdownMenu.Portal>
            </DropdownMenu.Root>
            {showDocumentTools && (workspace.bootstrap?.rooms.length || 0) > 1 && <label className="room-select"><SlidersHorizontal size={16} /><select aria-label="Current room" value={workspace.selection?.roomId || ''} onChange={event => workspace.selectRoom(event.target.value)}>
              <option value="all">All rooms</option>
              {workspace.bootstrap?.rooms.map(room => <option key={room.roomId} value={room.roomId}>{room.displayName}</option>)}
            </select></label>}
            {showDocumentTools && workspace.bootstrap?.rooms.length === 1 && <span className="room-single"><Boxes size={16} />{workspace.bootstrap.rooms[0].displayName}</span>}
            {showDocumentTools && <button className="button button--primary upload-button" onClick={onUpload} disabled={!canUpload || !workspace.selection?.roomId || workspace.selection.roomId === 'all'}><HardDriveUpload size={17} /><span>Upload document</span></button>}
          </header>
          {workspace.error && <div className="connection-banner"><strong>Workspace connection failed.</strong><span>{workspace.error.message}</span><button onClick={() => void workspace.refresh()}>Retry</button><button onClick={workspace.clearSelection}>Change tenant</button></div>}
          <main className="content">{children}</main>
        </div>
        <GlobalAssistantDrawer />
      </div>
    </Tooltip.Provider>
  )
}

function initials(name?: string) {
  if (!name) return 'CV'
  return name.split(/[\\\s]+/).filter(Boolean).slice(-2).map(value => value[0].toUpperCase()).join('')
}

function primaryRole(user?: ApplicationUser) {
  if (user?.accessProfiles?.length) return user.accessProfiles[0].displayName
  if (!user?.roles?.length) return 'Contentverse user'
  return user.roles.includes('TenantAdmin') ? 'Tenant Administrator' : user.roles.includes('DocumentManager') ? 'Document Manager' : user.roles[0]
}

function storedSidebarWidth() {
  const stored = Number(window.localStorage.getItem(sidebarWidthStorageKey))
  return Number.isFinite(stored)
    ? Math.max(minimumSidebarWidth, Math.min(maximumSidebarWidth, stored))
    : defaultSidebarWidth
}

function storedSidebarNavigationScroll() {
  const stored = Number(window.sessionStorage.getItem(sidebarNavigationScrollStorageKey))
  return Number.isFinite(stored) && stored > 0 ? stored : 0
}
