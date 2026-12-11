import * as DropdownMenu from '@radix-ui/react-dropdown-menu'
import {
  Activity, AlertTriangle, Bell, Building2, ChevronDown, CircleUserRound, Gauge, HardDrive, HeartPulse, ShieldAlert,
  CircleDollarSign, Menu, Search, ServerCog, ShieldCheck, TerminalSquare, UsersRound, X,
} from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { useState } from 'react'
import type { ReactNode } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { useAuth } from '../auth/auth-context'
import { Brand } from '../components/Brand'
import { useWorkspace } from '../workspace/workspace-context'
import type { VendorAccess, VendorIncidentPage } from './models'

interface VendorNavigationItem { label: string; icon: LucideIcon; path?: string; permission?: string }

const navigation: { label: string; items: VendorNavigationItem[] }[] = [
  { label: 'Control Center', items: [
    { label: 'Dashboard', path: '/vendor', icon: Gauge },
    { label: 'Customers', path: '/vendor/customers', icon: Building2 },
    { label: 'Customer Risk', path: '/vendor/customer-risk', icon: ShieldAlert, permission: 'vendor.dashboard.view' },
    { label: 'Revenue', path: '/vendor/revenue', icon: CircleDollarSign, permission: 'vendor.dashboard.view' },
    { label: 'Capacity', path: '/vendor/capacity', icon: HardDrive, permission: 'vendor.dashboard.view' },
  ] },
  { label: 'Monitoring', items: [
    { label: 'Platform Health', path: '/vendor/health', icon: HeartPulse },
    { label: 'Service Health', path: '/vendor/services', icon: ServerCog, permission: 'vendor.operations.view' },
    { label: 'Incidents', path: '/vendor/incidents', icon: AlertTriangle, permission: 'vendor.operations.view' },
    { label: 'Alerts', path: '/vendor/alerts', icon: Bell, permission: 'vendor.dashboard.view' },
    { label: 'Diagnostics', path: '/vendor/diagnostics', icon: TerminalSquare, permission: 'vendor.operations.view' },
    { label: 'Feature Usage', path: '/vendor/feature-usage', icon: Activity, permission: 'vendor.dashboard.view' },
  ] },
  { label: 'Administration', items: [
    { label: 'Credential Encryption', path: '/vendor/security/credential-encryption', icon: ShieldCheck, permission: 'vendor.users.manage' },
    { label: 'AI Providers', path: '/vendor/ai-provider', icon: ServerCog, permission: 'vendor.ai.manage' },
    { label: 'Vendor Users', path: '/vendor/users', icon: UsersRound, permission: 'vendor.users.manage' },
    { label: 'Vendor Audit', icon: ShieldCheck },
  ] },
]

export function VendorShell({ pageTitle, children }: { pageTitle: string; children: ReactNode }) {
  const auth = useAuth()
  const workspace = useWorkspace()
  const location = useLocation()
  const access = useQuery({ queryKey: ['vendor-access'], queryFn: ({ signal }) => workspace.api.get<VendorAccess>('/vendor/me', signal), retry: false })
  const incidentSummary = useQuery({
    queryKey: ['vendor-incidents-navigation'],
    queryFn: ({ signal }) => workspace.api.get<VendorIncidentPage>('/vendor/incidents?status=Open&page=1&pageSize=1', signal),
    enabled: Boolean(access.data?.permissions.includes('vendor.operations.view')),
    refetchInterval: 30_000,
  })
  const [menuOpen, setMenuOpen] = useState(false)
  const displayName = profileText(auth.user?.profile.name)
    || profileText(auth.user?.profile.preferred_username)
    || 'Vendor user'

  return <div className="app-shell vendor-shell">
    <aside className={`sidebar${menuOpen ? ' sidebar--open' : ''}`}>
      <div className="sidebar__brand-row"><Brand /><button className="icon-button sidebar__close" onClick={() => setMenuOpen(false)} aria-label="Close navigation"><X size={18} /></button></div>
      <label className="sidebar-search"><Search size={15} /><input aria-label="Search navigation" placeholder="Search menu..." /></label>
      <nav className="navigation" aria-label="Vendor navigation">
        {navigation.map(group => <section key={group.label} className="navigation__group">
          <h2>{group.label}</h2>
          {group.items.map(item => item.path && (!item.permission || access.data?.permissions.includes(item.permission))
            ? <Link key={item.label} className={`navigation__item${active(location.pathname, item.path) ? ' is-active' : ''}`} to={item.path} onClick={() => setMenuOpen(false)}><item.icon size={17} /><span>{item.label}</span>{item.path === '/vendor/incidents' && Boolean(incidentSummary.data?.openCount) && <strong className="vendor-navigation-badge">{incidentSummary.data!.openCount > 99 ? '99+' : incidentSummary.data!.openCount}</strong>}</Link>
            : <button key={item.label} className="navigation__item" disabled><item.icon size={17} /><span>{item.label}</span></button>)}
        </section>)}
      </nav>
      <DropdownMenu.Root>
        <DropdownMenu.Trigger asChild><button className="profile-button"><span className="avatar">{initials(displayName)}</span><span><strong>{displayName}</strong><small>Vendor Control Center</small></span><ChevronDown size={15} /></button></DropdownMenu.Trigger>
        <DropdownMenu.Portal><DropdownMenu.Content className="menu" side="top" align="start"><DropdownMenu.Label>{profileText(auth.user?.profile.email) || 'Vendor identity'}</DropdownMenu.Label><DropdownMenu.Separator /><DropdownMenu.Item onSelect={() => void auth.signOut()}>Sign out</DropdownMenu.Item></DropdownMenu.Content></DropdownMenu.Portal>
      </DropdownMenu.Root>
    </aside>
    {menuOpen && <button className="sidebar-scrim" aria-label="Close navigation" onClick={() => setMenuOpen(false)} />}
    <div className="app-main">
      <header className="topbar">
        <button className="icon-button topbar__menu" onClick={() => setMenuOpen(true)} aria-label="Open navigation"><Menu size={19} /></button>
        <div className="breadcrumbs"><span>Contentverse Next</span><b>/</b><strong>{pageTitle}</strong></div>
        <span className="topbar__spacer" />
        <button className="icon-button notification-button" aria-label="Notifications"><Bell size={18} /></button>
        <span className="context-button vendor-context"><CircleUserRound size={16} /><span>Vendor Control Center</span></span>
      </header>
      <main className="content">{children}</main>
    </div>
  </div>
}

function active(pathname: string, path: string) {
  return path === '/vendor' ? pathname === path : pathname === path || pathname.startsWith(`${path}/`)
}

function profileText(value: unknown) { return typeof value === 'string' ? value : undefined }
function initials(name: string) { return name.split(/\s+/).filter(Boolean).slice(0, 2).map(value => value[0].toUpperCase()).join('') || 'CV' }
