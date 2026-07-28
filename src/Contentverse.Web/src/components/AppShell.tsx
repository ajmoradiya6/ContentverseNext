import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import * as Tooltip from '@radix-ui/react-tooltip'
import {
  Bell, BookOpenCheck, Boxes, Building2, ChevronDown, CircleUserRound, CreditCard, FileClock, FileSearch,
  FileText, FolderHeart, Gauge, HardDriveUpload, History, Menu, ScanLine, Search,
  Settings, ShieldCheck, SlidersHorizontal, UsersRound, Workflow, X,
} from 'lucide-react'
import { useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import type { ApplicationUser } from '../types'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from '../auth/auth-context'
import { canViewAdministration, isTenantAdministrator } from '../authorization'
import { useWorkspace } from '../workspace/workspace-context'
import { Brand } from './Brand'

interface NavigationItem {
  label: string
  icon: LucideIcon
  path?: string
  permission?: 'licensing.manage'
  experience?: 'Saas' | 'OnPremises'
}

const navigation: { label: string; items: NavigationItem[] }[] = [
  { label: 'Workspace', items: [
    { label: 'Overview', icon: Gauge },
    { label: 'Documents', icon: FileText, path: '/documents' },
    { label: 'My Tasks', icon: BookOpenCheck },
    { label: 'Favorites', icon: FolderHeart },
  ] },
  { label: 'Operations', items: [
    { label: 'Capture & Scan', icon: ScanLine },
    { label: 'Processing Jobs', icon: Workflow },
    { label: 'Advanced Search', icon: FileSearch },
    { label: 'Reports', icon: FileClock },
  ] },
  { label: 'Administration', items: [
    { label: 'Organization', icon: Building2, path: '/administration/organization', experience: 'Saas' },
    { label: 'Members & Access', icon: UsersRound, path: '/administration/members', permission: 'licensing.manage', experience: 'Saas' },
    { label: 'Subscription & Billing', icon: CreditCard, path: '/administration/billing', permission: 'licensing.manage', experience: 'Saas' },
    { label: 'Rooms', icon: Boxes, path: '/administration/rooms', experience: 'Saas' },
    { label: 'Users & Identity', icon: UsersRound, experience: 'OnPremises' },
    { label: 'Licensing & Access', icon: ShieldCheck, path: '/administration/access', permission: 'licensing.manage', experience: 'OnPremises' },
    { label: 'Configuration', icon: Settings, path: '/administration/configuration', experience: 'Saas' },
    { label: 'Audit Trail', icon: History, path: '/administration/audit', experience: 'Saas' },
  ] },
]

interface AppShellProps {
  children: ReactNode
  pageTitle?: string
  showDocumentTools?: boolean
  onUpload?: () => void
}

export function AppShell({ children, pageTitle = 'Documents', showDocumentTools = true, onUpload }: AppShellProps) {
  const workspace = useWorkspace()
  const auth = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const [menuOpen, setMenuOpen] = useState(false)
  const [globalSearch, setGlobalSearch] = useState('')
  const user = workspace.bootstrap?.user
  const canUpload = Boolean(
    user?.permissions?.some(permission => permission === 'documents.manage')
    || user?.roles.some(role => role === 'DocumentManager'),
  )
  const canManageAccess = workspace.bootstrap?.administrationExperience === 'Saas'
    ? isTenantAdministrator(user)
    : canViewAdministration(user)

  const search = (event: FormEvent) => {
    event.preventDefault()
    navigate(`/documents?search=${encodeURIComponent(globalSearch.trim())}`)
  }

  return (
    <Tooltip.Provider delayDuration={350}>
      <div className="app-shell">
        <aside className={`sidebar${menuOpen ? ' sidebar--open' : ''}`}>
          <div className="sidebar__brand-row">
            <Brand />
            <button className="icon-button sidebar__close" onClick={() => setMenuOpen(false)} aria-label="Close navigation"><X size={18} /></button>
          </div>
          <label className="sidebar-search"><Search size={15} /><input aria-label="Search navigation" placeholder="Search menu..." /></label>
          <nav className="navigation" aria-label="Primary navigation">
            {navigation.filter(group => group.label !== 'Administration' || canManageAccess).map(group => (
              <section key={group.label} className="navigation__group">
                <h2>{group.label}</h2>
                {group.items.filter(item => !item.experience || item.experience === workspace.bootstrap?.administrationExperience).map(item => {
                  const unavailable = !item.path || (item.permission === 'licensing.manage' && !canManageAccess)
                  const label = item.label
                  return <Tooltip.Root key={item.label}>
                    <Tooltip.Trigger asChild>
                      {unavailable ? <button className="navigation__item" disabled>
                        <item.icon size={17} /><span>{label}</span>
                      </button> : <Link
                        className={`navigation__item${location.pathname.startsWith(item.path!) ? ' is-active' : ''}`}
                        to={item.path!}
                        onClick={() => setMenuOpen(false)}
                      >
                        <item.icon size={17} /><span>{label}</span>
                      </Link>}
                    </Tooltip.Trigger>
                    {unavailable && <Tooltip.Portal><Tooltip.Content className="tooltip" side="right">{item.path ? 'Licensing administration permission required' : 'Not enabled in this milestone'}</Tooltip.Content></Tooltip.Portal>}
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
        </aside>
        {menuOpen && <button className="sidebar-scrim" aria-label="Close navigation" onClick={() => setMenuOpen(false)} />}

        <div className="app-main">
          <header className="topbar">
            <button className="icon-button topbar__menu" onClick={() => setMenuOpen(true)} aria-label="Open navigation"><Menu size={19} /></button>
            <div className="breadcrumbs"><span>Contentverse Next</span><b>/</b><strong>{pageTitle}</strong></div>
            {showDocumentTools ? <form className="global-search" onSubmit={search}><Search size={16} /><input value={globalSearch} onChange={event => setGlobalSearch(event.target.value)} placeholder="Search documents..." aria-label="Search documents" /></form> : <span className="topbar__spacer" />}
            <button className="icon-button notification-button" aria-label="Notifications"><Bell size={18} /><span /></button>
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
