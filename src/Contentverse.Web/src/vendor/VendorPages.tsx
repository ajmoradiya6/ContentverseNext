import * as Dialog from '@radix-ui/react-dialog'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Activity, AlertTriangle, Archive, ArrowLeft, Bell, Building2, CalendarClock, CheckCircle2, CircleDollarSign,
  Boxes, Clock3, Database, FileText, Gauge, HardDrive, HeartPulse, Plus, RefreshCw,
  CreditCard, Pause, Play, Search, ServerCog, ShieldAlert, ShieldCheck, TerminalSquare, TrendingDown, TrendingUp, UserCheck, UsersRound, UserX, Workflow, X, XCircle,
} from 'lucide-react'
import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link, Navigate, useNavigate, useParams } from 'react-router-dom'
import { ApiError } from '../lib/api-client'
import { useWorkspace } from '../workspace/workspace-context'
import type {
  VendorAccess, VendorCustomerDetail, VendorCustomerHealth, VendorCustomerPage,
  VendorCustomerSummary, VendorDashboard, VendorIncidentDetail, VendorIncidentPage as VendorIncidentPageModel,
  VendorIncidentSeverity, VendorIncidentSourceType, VendorMaintenanceWindow, VendorPlatformHealth,
  VendorCustomerRiskCategory, VendorCustomerRiskLevel, VendorCustomerRiskPage as VendorCustomerRiskPageModel,
  VendorRevenueCustomerState, VendorRevenuePage as VendorRevenuePageModel,
  VendorCapacityForecastPage as VendorCapacityForecastPageModel, VendorCapacityUrgency,
  VendorExpansionOpportunityType, VendorForecastConfidence,
  VendorFeatureCustomerPage, VendorFeatureCustomerUsageStatus, VendorFeatureUsageDashboard,
  VendorAlertChannel, VendorAlertConditionType, VendorAlertDashboard, VendorAlertFrequency, VendorAlertRule, VendorAlertScopeType,
  VendorDiagnosticLevel, VendorDiagnosticsSnapshot, VendorIncidentDiagnosticsContext,
  VendorServiceHealthSnapshot, VendorServiceStatus, VendorUser, VendorUserRole, VendorUserStatus,
} from './models'
import { VendorShell } from './VendorShell'

export function VendorAccessRoute({ children }: { children: ReactNode }) {
  const workspace = useWorkspace()
  const access = useQuery({ queryKey: ['vendor-access'], queryFn: ({ signal }) => workspace.api.get<VendorAccess>('/vendor/me', signal), retry: false })
  if (access.isLoading) return <div className="startup"><RefreshCw className="spin" size={22} /><span>Checking vendor access</span></div>
  if (access.error instanceof ApiError && access.error.status === 403) return <Navigate to="/documents" replace />
  if (access.isError) return <div className="startup"><XCircle size={22} /><span>{access.error.message}</span></div>
  return children
}

export function VendorDashboardPage() {
  const workspace = useWorkspace()
  const dashboard = useQuery({ queryKey: ['vendor-dashboard'], queryFn: ({ signal }) => workspace.api.get<VendorDashboard>('/vendor/dashboard', signal) })
  return <VendorShell pageTitle="Vendor Dashboard"><VendorPage heading="Vendor Dashboard" description="Customer, subscription, usage, and operational signals across Contentverse SaaS" loading={dashboard.isLoading} error={dashboard.error?.message} onRefresh={() => void dashboard.refetch()} refreshing={dashboard.isFetching}>
    {dashboard.data && <>
      <div className="vendor-metrics">
        <Metric icon={Building2} label="Total customers" value={formatNumber(dashboard.data.totals.totalCustomers)} />
        <Metric icon={CheckCircle2} label="Active subscriptions" value={formatNumber(dashboard.data.totals.activeCustomers)} tone="success" />
        <Metric icon={CircleDollarSign} label="Trialing" value={formatNumber(dashboard.data.totals.trialingCustomers)} tone="info" />
        <Metric icon={AlertTriangle} label="Past due" value={formatNumber(dashboard.data.totals.pastDueCustomers)} tone={dashboard.data.totals.pastDueCustomers ? 'warning' : 'success'} />
        <Metric icon={UsersRound} label="Purchased seats" value={formatNumber(dashboard.data.totals.purchasedSeats)} detail={`${formatNumber(dashboard.data.totals.assignedSeats)} assigned`} />
        <Metric icon={Activity} label="Active users · 30 days" value={formatNumber(dashboard.data.totals.activeUsers30Days)} />
        <Metric icon={FileText} label="Documents" value={formatNumber(dashboard.data.totals.documentCount)} />
        <Metric icon={HardDrive} label="Storage" value={formatBytes(dashboard.data.totals.storageBytes)} />
      </div>
      <div className="vendor-dashboard-grid">
        <CustomerPanel title="Customers requiring attention" description="Commercial or operational signals that need review" customers={dashboard.data.requiringAttention} empty="No customers currently require attention." />
        <CustomerPanel title="Recently active customers" description="Organizations with the newest meaningful activity" customers={dashboard.data.recentlyActive} empty="Customer activity will appear here." />
      </div>
    </>}
  </VendorPage></VendorShell>
}

export function VendorCustomersPage() {
  const workspace = useWorkspace()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [status, setStatus] = useState('')
  const [health, setHealth] = useState('')
  const [page, setPage] = useState(1)
  useEffect(() => { setPage(1) }, [query, status, health])
  const customers = useQuery({
    queryKey: ['vendor-customers', query, status, health, page],
    queryFn: ({ signal }) => workspace.api.get<VendorCustomerPage>(`/vendor/customers?query=${encodeURIComponent(query)}&status=${encodeURIComponent(status)}&health=${encodeURIComponent(health)}&page=${page}&pageSize=25`, signal),
  })
  const pages = customers.data ? Math.max(1, Math.ceil(customers.data.totalCount / customers.data.pageSize)) : 1
  return <VendorShell pageTitle="Customers"><VendorPage heading="Customers" description="Search and compare every Contentverse SaaS organization" loading={customers.isLoading} error={customers.error?.message} onRefresh={() => void customers.refetch()} refreshing={customers.isFetching}>
    <section className="vendor-filters" aria-label="Customer filters">
      <form onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search organization or tenant ID" aria-label="Search customers" /></form>
      <label><span>Subscription</span><select value={status} onChange={event => setStatus(event.target.value)}><option value="">All statuses</option><option>Setup</option><option>Trialing</option><option>Active</option><option>PastDue</option><option>Suspended</option><option>Cancelled</option></select></label>
      <label><span>Health</span><select value={health} onChange={event => setHealth(event.target.value)}><option value="">All health</option><option>Healthy</option><option>Attention</option><option>Critical</option></select></label>
    </section>
    {customers.data && <section className="admin-panel vendor-customer-directory">
      <div className="admin-panel__header"><div><h2>Customer organizations</h2><p>{formatNumber(customers.data.totalCount)} organizations match the current filters</p></div></div>
      <CustomerTable customers={customers.data.items} />
      <div className="vendor-pagination"><span>Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Next</button></div></div>
    </section>}
  </VendorPage></VendorShell>
}

export function VendorCustomerPage() {
  const { tenantId } = useParams()
  const workspace = useWorkspace()
  const customer = useQuery({ queryKey: ['vendor-customer', tenantId], queryFn: ({ signal }) => workspace.api.get<VendorCustomerDetail>(`/vendor/customers/${encodeURIComponent(tenantId || '')}`, signal), enabled: Boolean(tenantId) })
  const value = customer.data
  return <VendorShell pageTitle={value?.customer.displayName || 'Customer'}><VendorPage heading={value?.customer.displayName || 'Customer details'} description={value ? `${value.customer.tenantId} / ${value.customer.planName || 'Setup plan'}` : 'Customer subscription, usage, features, and operations'} loading={customer.isLoading} error={customer.error?.message} onRefresh={() => void customer.refetch()} refreshing={customer.isFetching}>
    {value && <>
      <div className="vendor-customer-hero admin-panel">
        <div><span className="vendor-organization-icon"><Building2 size={20} /></span><span><small>Organization</small><strong>{value.customer.displayName}</strong><em>Created {formatDate(value.customer.createdAt)}</em></span></div>
        <HealthStatus value={value.customer.health} />
        <div><small>Subscription</small><strong>{splitWords(value.customer.subscriptionStatus)}</strong><em>{value.customer.planName || 'No paid plan'}</em></div>
        <div><small>Last activity</small><strong>{relativeDate(value.customer.lastActivityAt)}</strong><em>{formatDateTime(value.customer.lastActivityAt)}</em></div>
      </div>
      <div className="vendor-metrics vendor-customer-adoption">
        <Metric icon={Gauge} label="Feature adoption" value={`${value.adoption.adoptionPercent}%`} tone={value.adoption.adoptionPercent >= 70 ? 'success' : value.adoption.adoptionPercent > 0 ? 'warning' : 'danger'} />
        <Metric icon={CheckCircle2} label="Active features · 30 days" value={`${formatNumber(value.adoption.activeFeatures30Days)} / ${formatNumber(value.adoption.entitledFeatures)}`} />
        <Metric icon={AlertTriangle} label="Purchased but unused" value={formatNumber(value.adoption.unusedFeatures30Days)} tone={value.adoption.unusedFeatures30Days ? 'warning' : 'success'} />
        <Metric icon={Activity} label="Feature activity · 30 days" value={formatNumber(value.adoption.activityCount30Days)} detail={trendLabel(value.adoption.trendPercent)} tone={value.adoption.trendPercent < -25 ? 'warning' : undefined} />
      </div>
      <div className="vendor-detail-grid">
        <section className="admin-panel vendor-detail-panel"><PanelHeading icon={UsersRound} title="Seats and users" description="Purchased capacity and recent participation" /><DefinitionRows rows={[
          ['Purchased seats', formatNumber(value.customer.purchasedSeats)], ['Assigned seats', formatNumber(value.customer.assignedSeats)], ['Pending invitations', formatNumber(value.customer.pendingSeats)], ['Active users · 30 days', formatNumber(value.customer.activeUsers30Days)], ['Seat utilization', percentage(value.customer.assignedSeats, value.customer.purchasedSeats)],
        ]} /></section>
        <section className="admin-panel vendor-detail-panel"><PanelHeading icon={Database} title="Content usage" description="Tenant-wide content aggregates" /><DefinitionRows rows={[
          ['Rooms', formatNumber(value.customer.roomCount)], ['Documents', formatNumber(value.customer.documentCount)], ['Encrypted storage', formatBytes(value.customer.storageBytes)], ['Last activity', formatDateTime(value.customer.lastActivityAt)],
        ]} /></section>
        <section className="admin-panel vendor-detail-panel"><PanelHeading icon={CircleDollarSign} title="Subscription" description="Read-only commercial projection" /><DefinitionRows rows={[
          ['Plan', value.customer.planName || 'Not selected'], ['Status', splitWords(value.customer.subscriptionStatus)], ['Current period', period(value.currentPeriodStartsAt, value.currentPeriodEndsAt)], ['Stripe customer', value.externalCustomerId || 'Not connected'], ['Stripe subscription', value.externalSubscriptionId || 'Not connected'], ['Cancellation', value.cancelAtPeriodEnd ? 'Ends after current period' : 'Not scheduled'],
        ]} /></section>
        <section className="admin-panel vendor-detail-panel"><PanelHeading icon={Workflow} title="Operations" description="Outstanding processing exceptions" /><DefinitionRows rows={[
          ['Document jobs', formatNumber(value.operations.failedDocumentJobs)], ['Workflow failures', formatNumber(value.operations.failedWorkflows)], ['Capture exceptions', formatNumber(value.operations.captureExceptions)], ['Integration exceptions', formatNumber(value.operations.integrationExceptions)], ['Oldest outstanding', value.operations.oldestOutstandingAt ? formatDateTime(value.operations.oldestOutstandingAt) : 'None'],
        ]} /></section>
      </div>
      <section className="admin-panel vendor-feature-panel"><PanelHeading icon={Activity} title="Feature adoption" description="Purchased features and actual activity compared with the previous 30 days" />
        <div className="vendor-feature-table"><div className="vendor-feature-table__head"><span>Feature</span><span>Usage status</span><span>30-day activity</span><span>Last recorded use</span></div>{value.features.length ? value.features.map(feature => <div key={feature.featureCode}><span><Link to={`/vendor/feature-usage/${encodeURIComponent(feature.featureCode)}`}><strong>{feature.displayName}</strong></Link><small>{feature.featureCode}</small></span><span><i className={`status ${feature.activityCount30Days ? 'status--success' : 'status--warning'}`}>{feature.activityCount30Days ? 'Active' : 'Unused'}</i></span><span><strong>{formatNumber(feature.activityCount30Days)}</strong><small>{trendLabel(feature.trendPercent)}</small></span><span>{feature.lastUsedAt ? formatDateTime(feature.lastUsedAt) : 'No recorded activity'}</span></div>) : <div className="admin-empty admin-empty--small"><strong>No active feature entitlements</strong><span>Features will appear after a plan or feature pack is activated.</span></div>}</div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorFeatureUsagePage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const usage = useQuery({ queryKey: ['vendor-feature-usage'], queryFn: ({ signal }) => workspace.api.get<VendorFeatureUsageDashboard>('/vendor/feature-usage', signal) })
  const value = usage.data
  const features = value?.features.filter(feature => {
    const term = search.trim().toLocaleLowerCase()
    return !term || feature.displayName.toLocaleLowerCase().includes(term) || feature.featureCode.toLocaleLowerCase().includes(term)
  }) || []
  return <VendorShell pageTitle="Feature Usage"><VendorPage heading="Feature Usage" description="Adoption and activity trends across every customer and entitled product feature" loading={usage.isLoading} error={usage.error?.message} onRefresh={() => void usage.refetch()} refreshing={usage.isFetching}>
    {value && <>
      <div className="vendor-metrics vendor-feature-usage-metrics">
        <Metric icon={Gauge} label="Overall adoption · 30 days" value={`${value.totals.overallAdoptionPercent}%`} tone={value.totals.overallAdoptionPercent >= 70 ? 'success' : value.totals.overallAdoptionPercent > 0 ? 'warning' : 'danger'} />
        <Metric icon={Boxes} label="Entitled feature assignments" value={formatNumber(value.totals.entitledFeatureAssignments)} detail={`${formatNumber(value.totals.totalFeatures)} available features`} />
        <Metric icon={CheckCircle2} label="Active assignments · 30 days" value={formatNumber(value.totals.activeFeatureAssignments30Days)} tone="success" />
        <Metric icon={AlertTriangle} label="Purchased but unused" value={formatNumber(value.totals.unusedFeatureAssignments30Days)} tone={value.totals.unusedFeatureAssignments30Days ? 'warning' : 'success'} />
      </div>
      <section className="admin-panel vendor-feature-trend-panel">
        <PanelHeading icon={Activity} title="30-day feature activity" description="Daily aggregate activity across customers; no document names or customer content are collected" />
        <div className="vendor-feature-trend" aria-label="Feature activity during the last 30 days">{featureTrendSeries(value.trend).map((point, index, points) => {
          const maximum = Math.max(1, ...points.map(item => item.activityCount))
          const height = point.activityCount ? Math.max(5, Math.round(point.activityCount / maximum * 100)) : 0
          return <div key={point.day} title={`${formatDay(point.day)}: ${formatNumber(point.activityCount)} activities from ${formatNumber(point.activeCustomers)} customers`}><span><i style={{ height: `${height}%` }} /></span><small>{index % 5 === 0 || index === points.length - 1 ? formatDay(point.day) : ''}</small></div>
        })}</div>
      </section>
      <section className="vendor-filters vendor-incident-filters" aria-label="Feature filters">
        <form className="vendor-incident-search" onSubmit={event => event.preventDefault()}>
          <span className="vendor-incident-search__field"><Search size={15} /><input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search feature name or code" aria-label="Search features" />{search && <button type="button" className="vendor-search-clear" aria-label="Clear feature search" onClick={() => setSearch('')}><X size={14} /></button>}</span>
        </form>
      </section>
      <section className="admin-panel vendor-feature-usage-panel">
        <div className="admin-panel__header"><div><h2>Feature adoption</h2><p>{formatNumber(features.length)} of {formatNumber(value.features.length)} features match the current search</p></div></div>
        <div className="vendor-feature-usage-table"><div className="vendor-feature-usage-table__head"><span>Feature</span><span>Entitled customers</span><span>Active customers</span><span>Adoption</span><span>Activity trend</span><span>Last recorded use</span></div>{features.length ? features.map(feature => <button key={feature.featureCode} onClick={() => navigate(`/vendor/feature-usage/${encodeURIComponent(feature.featureCode)}`)}>
          <span><strong>{feature.displayName}</strong><small>{feature.featureCode}</small></span><span><strong>{formatNumber(feature.entitledCustomers)}</strong><small>customer assignments</small></span><span><strong>{formatNumber(feature.activeCustomers30Days)}</strong><small>{formatNumber(feature.activeCustomersPrevious30Days)} previous period</small></span><span><i className={`status status--${feature.adoptionPercent >= 70 ? 'success' : feature.adoptionPercent > 0 ? 'warning' : 'neutral'}`}>{feature.adoptionPercent}%</i></span><span><strong>{formatNumber(feature.activityCount30Days)}</strong><small>{trendLabel(feature.trendPercent)}</small></span><span>{feature.lastUsedAt ? <><strong>{relativeDate(feature.lastUsedAt)}</strong><small>{formatDateTime(feature.lastUsedAt)}</small></> : 'No recorded activity'}</span>
        </button>) : <div className="admin-empty"><strong>No matching features</strong><span>Try a different feature name or code.</span></div>}</div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorFeatureUsageDetailPage() {
  const { featureCode } = useParams()
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [status, setStatus] = useState<VendorFeatureCustomerUsageStatus | ''>('')
  const [page, setPage] = useState(1)
  useEffect(() => { setPage(1) }, [query, status])
  const usage = useQuery({
    queryKey: ['vendor-feature-usage-detail', featureCode, query, status, page],
    queryFn: ({ signal }) => workspace.api.get<VendorFeatureCustomerPage>(`/vendor/feature-usage/${encodeURIComponent(featureCode || '')}?query=${encodeURIComponent(query)}&status=${encodeURIComponent(status)}&page=${page}&pageSize=25`, signal),
    enabled: Boolean(featureCode),
  })
  const value = usage.data
  const pages = value ? Math.max(1, Math.ceil(value.total / value.pageSize)) : 1
  return <VendorShell pageTitle={value?.feature.displayName || 'Feature Usage'}><VendorPage heading={value?.feature.displayName || 'Feature Usage'} description={value ? `${value.feature.featureCode} / Customer adoption` : 'Customer adoption for this product feature'} loading={usage.isLoading} error={usage.error?.message} onRefresh={() => void usage.refetch()} refreshing={usage.isFetching}>
    {value && <>
      <Link className="vendor-back-link" to="/vendor/feature-usage"><ArrowLeft size={14} />All feature usage</Link>
      <div className="vendor-metrics vendor-feature-detail-metrics">
        <Metric icon={Building2} label="Entitled customers" value={formatNumber(value.feature.entitledCustomers)} />
        <Metric icon={CheckCircle2} label="Active customers · 30 days" value={formatNumber(value.feature.activeCustomers30Days)} tone="success" />
        <Metric icon={Gauge} label="Customer adoption" value={`${value.feature.adoptionPercent}%`} tone={value.feature.adoptionPercent >= 70 ? 'success' : value.feature.adoptionPercent > 0 ? 'warning' : 'danger'} />
        <Metric icon={Activity} label="Feature activity · 30 days" value={formatNumber(value.feature.activityCount30Days)} detail={trendLabel(value.feature.trendPercent)} tone={value.feature.trendPercent < -25 ? 'warning' : undefined} />
      </div>
      <section className="vendor-filters vendor-incident-filters" aria-label="Customer usage filters">
        <form className="vendor-incident-search" onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}>
          <span className="vendor-incident-search__field"><Search size={15} /><input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search organization or tenant ID" aria-label="Search customers using this feature" />{search && <button type="button" className="vendor-search-clear" aria-label="Clear customer search" onClick={() => { setSearch(''); setQuery('') }}><X size={14} /></button>}</span><button className="button" type="submit">Search</button>
        </form>
        <label><span>Usage</span><select value={status} onChange={event => setStatus(event.target.value as VendorFeatureCustomerUsageStatus | '')}><option value="">All usage</option><option value="Active">Active</option><option value="Unused">Unused</option><option value="Declining">Declining</option></select></label>
      </section>
      <section className="admin-panel vendor-feature-customers-panel">
        <div className="admin-panel__header"><div><h2>Customer adoption</h2><p>{formatNumber(value.total)} entitled customers match the current filters</p></div></div>
        <div className="vendor-feature-customers-table"><div className="vendor-feature-customers-table__head"><span>Customer</span><span>Plan</span><span>Seats</span><span>Active users</span><span>30-day activity</span><span>Last recorded use</span><span>Status</span></div>{value.customers.length ? value.customers.map(customer => <button key={customer.tenantId} onClick={() => navigate(`/vendor/customers/${encodeURIComponent(customer.tenantId)}`)}>
          <span><strong>{customer.displayName}</strong><small>{customer.tenantId}</small></span><span><strong>{customer.planName || 'Setup'}</strong><small>{customer.planCode || 'No plan code'}</small></span><span><strong>{customer.assignedSeats} / {customer.purchasedSeats}</strong><small>{percentage(customer.assignedSeats, customer.purchasedSeats)} utilized</small></span><span>{formatNumber(customer.activeUsers30Days)}</span><span><strong>{formatNumber(customer.activityCount30Days)}</strong><small>{trendLabel(customer.trendPercent)}</small></span><span>{customer.lastUsedAt ? <><strong>{relativeDate(customer.lastUsedAt)}</strong><small>{formatDateTime(customer.lastUsedAt)}</small></> : 'No recorded activity'}</span><span><FeatureUsageStatus value={customer.usageStatus} /></span>
        </button>) : <div className="admin-empty"><strong>No matching customers</strong><span>Try a different search or usage filter.</span></div>}</div>
        <div className="vendor-pagination"><span>Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Next</button></div></div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorCustomerRiskPage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [level, setLevel] = useState<VendorCustomerRiskLevel | ''>('')
  const [status, setStatus] = useState('')
  const [plan, setPlan] = useState('')
  const [category, setCategory] = useState<VendorCustomerRiskCategory | ''>('')
  const [page, setPage] = useState(1)
  useEffect(() => { setPage(1) }, [query, level, status, plan, category])
  const risks = useQuery({
    queryKey: ['vendor-customer-risk', query, level, status, plan, category, page],
    queryFn: ({ signal }) => workspace.api.get<VendorCustomerRiskPageModel>(`/vendor/customer-risk?query=${encodeURIComponent(query)}&level=${encodeURIComponent(level)}&status=${encodeURIComponent(status)}&plan=${encodeURIComponent(plan)}&category=${encodeURIComponent(category)}&page=${page}&pageSize=25`, signal),
  })
  const value = risks.data
  const pages = value ? Math.max(1, Math.ceil(value.total / value.pageSize)) : 1
  return <VendorShell pageTitle="Customer Risk"><VendorPage heading="Customer Success & Risk" description="Prioritized, explainable retention and adoption signals across the SaaS customer base" loading={risks.isLoading} error={risks.error?.message} onRefresh={() => void risks.refetch()} refreshing={risks.isFetching}>
    {value && <>
      <div className="vendor-metrics vendor-risk-metrics">
        <Metric icon={ShieldAlert} label="Critical customers" value={formatNumber(value.totals.criticalCustomers)} tone={value.totals.criticalCustomers ? 'danger' : 'success'} />
        <Metric icon={AlertTriangle} label="Need attention" value={formatNumber(value.totals.attentionCustomers)} tone={value.totals.attentionCustomers ? 'warning' : 'success'} />
        <Metric icon={Clock3} label="Inactive · 14+ days" value={formatNumber(value.totals.inactiveCustomers)} tone={value.totals.inactiveCustomers ? 'warning' : 'success'} />
        <Metric icon={Gauge} label="Average risk score" value={`${value.totals.averageRiskScore} / 100`} detail="Higher scores require earlier intervention" />
        <Metric icon={Activity} label="Low feature adoption" value={formatNumber(value.totals.lowAdoptionCustomers)} tone={value.totals.lowAdoptionCustomers ? 'warning' : 'success'} />
        <Metric icon={UsersRound} label="Seat capacity pressure" value={formatNumber(value.totals.capacityPressureCustomers)} tone={value.totals.capacityPressureCustomers ? 'info' : 'success'} />
        <Metric icon={CalendarClock} label="Trials ending · 7 days" value={formatNumber(value.totals.trialsExpiringCustomers)} tone={value.totals.trialsExpiringCustomers ? 'warning' : 'success'} />
        <Metric icon={CheckCircle2} label="Healthy customers" value={formatNumber(value.totals.healthyCustomers)} tone="success" />
      </div>
      <section className="admin-panel vendor-risk-trend-panel">
        <PanelHeading icon={TrendingDown} title="30-day customer risk trend" description="Daily customer distribution by calculated risk level; history accumulates from the first evaluation" />
        <div className="vendor-risk-trend" aria-label="Customer risk trend over 30 days">{riskTrendSeries(value.trend).map((point, index) => {
          const total = Math.max(1, point.healthyCustomers + point.attentionCustomers + point.criticalCustomers)
          return <div key={point.day} title={`${formatDay(point.day)}: ${point.criticalCustomers} critical, ${point.attentionCustomers} attention, ${point.healthyCustomers} healthy; average score ${point.averageRiskScore}`}><span><i className="is-critical" style={{ height: `${100 * point.criticalCustomers / total}%` }} /><i className="is-attention" style={{ height: `${100 * point.attentionCustomers / total}%` }} /><i className="is-healthy" style={{ height: `${100 * point.healthyCustomers / total}%` }} /></span><small>{index % 5 === 0 || index === 29 ? formatDay(point.day) : ''}</small></div>
        })}</div>
        <div className="vendor-risk-legend"><span><i className="is-critical" />Critical</span><span><i className="is-attention" />Needs attention</span><span><i className="is-healthy" />Healthy</span></div>
      </section>
      <section className="vendor-filters vendor-risk-filters" aria-label="Customer risk filters">
        <form className="vendor-incident-search" onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}><span className="vendor-incident-search__field"><Search size={15} /><input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search organization or tenant ID" aria-label="Search customer risk" />{search && <button type="button" className="vendor-search-clear" aria-label="Clear risk search" onClick={() => { setSearch(''); setQuery('') }}><X size={14} /></button>}</span><button className="button" type="submit">Search</button></form>
        <label><span>Risk level</span><select value={level} onChange={event => setLevel(event.target.value as VendorCustomerRiskLevel | '')}><option value="">All levels</option><option value="Critical">Critical</option><option value="Attention">Needs attention</option><option value="Healthy">Healthy</option></select></label>
        <label><span>Risk category</span><select value={category} onChange={event => setCategory(event.target.value as VendorCustomerRiskCategory | '')}><option value="">All categories</option><option>Subscription</option><option>Engagement</option><option>Adoption</option><option>Capacity</option><option>Operations</option></select></label>
        <label><span>Subscription</span><select value={status} onChange={event => setStatus(event.target.value)}><option value="">All statuses</option><option>Setup</option><option>Trialing</option><option>Active</option><option>PastDue</option><option>Suspended</option><option>Cancelled</option></select></label>
        <label><span>Plan</span><select value={plan} onChange={event => setPlan(event.target.value)}><option value="">All plans</option>{value.plans.map(item => <option key={item.planCode} value={item.planCode}>{item.displayName}</option>)}</select></label>
      </section>
      <section className="admin-panel vendor-risk-panel">
        <div className="admin-panel__header"><div><h2>Prioritized customers</h2><p>{formatNumber(value.total)} customers match the current risk filters</p></div></div>
        <div className="vendor-risk-table"><div className="vendor-risk-table__head"><span>Customer</span><span>Risk</span><span>Why attention is needed</span><span>Adoption</span><span>Seats and users</span><span>Last activity</span></div>{value.items.length ? value.items.map(customer => <button key={customer.tenantId} onClick={() => navigate(`/vendor/customers/${encodeURIComponent(customer.tenantId)}`)}>
          <span><strong>{customer.displayName}</strong><small>{customer.planName || 'Setup'} · {splitWords(customer.subscriptionStatus)}</small></span><span><RiskStatus level={customer.riskLevel} score={customer.riskScore} /></span><span className="vendor-risk-reasons">{customer.reasons.length ? customer.reasons.slice(0, 3).map(reason => <small key={reason.code}><i>+{reason.points}</i>{reason.message}</small>) : <small>No current risk signals</small>}{customer.reasons.length > 3 && <em>+{customer.reasons.length - 3} more signal{customer.reasons.length - 3 === 1 ? '' : 's'} in Customer 360</em>}</span><span><strong>{customer.adoptionPercent}%</strong><small>{customer.activeFeatures30Days} / {customer.entitledFeatures} features · {trendLabel(customer.activityTrendPercent)}</small></span><span><strong>{customer.assignedSeats} / {customer.purchasedSeats} seats</strong><small>{customer.activeUsers30Days} active users</small></span><span><strong>{relativeDate(customer.lastActivityAt)}</strong><small>{formatDateTime(customer.lastActivityAt)}</small></span>
        </button>) : <div className="admin-empty"><strong>No matching customer risks</strong><span>Try a different search or filter combination.</span></div>}</div>
        <div className="vendor-pagination"><span>Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Next</button></div></div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorRevenuePage() {
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const [currency, setCurrency] = useState('')
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [state, setState] = useState<VendorRevenueCustomerState | ''>('')
  const [plan, setPlan] = useState('')
  const [page, setPage] = useState(1)
  useEffect(() => { setPage(1) }, [currency, query, state, plan])
  const revenue = useQuery({
    queryKey: ['vendor-revenue', currency, query, state, plan, page],
    queryFn: ({ signal }) => workspace.api.get<VendorRevenuePageModel>(`/vendor/revenue?currency=${encodeURIComponent(currency)}&query=${encodeURIComponent(query)}&state=${encodeURIComponent(state)}&plan=${encodeURIComponent(plan)}&page=${page}&pageSize=25`, signal),
  })
  const value = revenue.data
  const selectedCurrency = value?.totals.currency || currency || 'USD'
  const pages = value ? Math.max(1, Math.ceil(value.total / value.pageSize)) : 1
  return <VendorShell pageTitle="Revenue"><VendorPage heading="Subscription & Revenue" description="Projected recurring revenue, plan mix, trials, and commercial risk across Contentverse SaaS" loading={revenue.isLoading} error={revenue.error?.message} onRefresh={() => void revenue.refetch()} refreshing={revenue.isFetching}>
    {value && <>
      <div className="vendor-revenue-disclaimer"><CircleDollarSign size={17} /><span><strong>Recurring revenue projection</strong><small>Calculated from mapped plan prices and purchased seats. It excludes discounts, taxes, refunds, and collection status; currencies are never combined.</small></span><label><span>Currency</span><select value={selectedCurrency} onChange={event => { setCurrency(event.target.value); setPlan('') }}>{value.currencies.length ? value.currencies.map(item => <option key={item.currency}>{item.currency}</option>) : <option>USD</option>}</select></label></div>
      <div className="vendor-metrics vendor-revenue-metrics">
        <Metric icon={TrendingUp} label="Projected MRR" value={formatMoney(value.totals.projectedMrrMinor, selectedCurrency)} />
        <Metric icon={CircleDollarSign} label="Projected ARR" value={formatMoney(value.totals.projectedArrMinor, selectedCurrency)} tone="success" />
        <Metric icon={AlertTriangle} label="MRR at risk" value={formatMoney(value.totals.revenueAtRiskMrrMinor, selectedCurrency)} detail="Past due or cancelling" tone={value.totals.revenueAtRiskMrrMinor ? 'warning' : 'success'} />
        <Metric icon={CreditCard} label="Active subscriptions" value={formatNumber(value.totals.activeSubscriptions)} tone="success" />
        <Metric icon={CalendarClock} label="Trials" value={formatNumber(value.totals.trialingSubscriptions)} tone={value.totals.trialingSubscriptions ? 'info' : undefined} />
        <Metric icon={XCircle} label="Past due" value={formatNumber(value.totals.pastDueSubscriptions)} tone={value.totals.pastDueSubscriptions ? 'danger' : 'success'} />
        <Metric icon={TrendingDown} label="Cancelling" value={formatNumber(value.totals.cancellingSubscriptions)} tone={value.totals.cancellingSubscriptions ? 'warning' : 'success'} />
        <Metric icon={UsersRound} label="Revenue-linked seats" value={formatNumber(value.totals.purchasedSeats)} detail={`${value.totals.unpricedSubscriptions} unpriced subscriptions`} />
      </div>
      <div className="vendor-revenue-grid">
        <section className="admin-panel vendor-revenue-trend-panel"><PanelHeading icon={TrendingUp} title="30-day projected MRR" description="Daily snapshots accumulate from the first revenue evaluation" />
          <div className="vendor-revenue-trend" aria-label="Projected MRR trend">{revenueTrendSeries(value.trend).map((point, index, points) => { const maximum = Math.max(1, ...points.map(item => item.projectedMrrMinor)); const totalHeight = point.projectedMrrMinor ? Math.max(4, 100 * point.projectedMrrMinor / maximum) : 0; const riskHeight = point.projectedMrrMinor ? totalHeight * point.revenueAtRiskMrrMinor / point.projectedMrrMinor : 0; return <div key={point.day} title={`${formatDay(point.day)}: ${formatMoney(point.projectedMrrMinor, selectedCurrency)} MRR; ${formatMoney(point.revenueAtRiskMrrMinor, selectedCurrency)} at risk`}><span><i className="is-mrr" style={{ height: `${totalHeight}%` }} /><i className="is-risk" style={{ height: `${riskHeight}%` }} /></span><small>{index % 5 === 0 || index === 29 ? formatDay(point.day) : ''}</small></div> })}</div>
          <div className="vendor-risk-legend"><span><i className="is-mrr" />Projected MRR</span><span><i className="is-risk" />At risk</span></div>
        </section>
        <section className="admin-panel vendor-plan-mix-panel"><PanelHeading icon={Boxes} title="Plan mix" description={`Projected MRR distribution in ${selectedCurrency}`} />
          <div className="vendor-plan-mix">{value.plans.length ? value.plans.map(item => <button key={item.planCode} onClick={() => setPlan(item.planCode)}><span><strong>{item.displayName}</strong><small>{item.customerCount} customers · {item.purchasedSeats} seats</small></span><span><strong>{formatMoney(item.projectedMrrMinor, selectedCurrency)}</strong><small>{item.revenueSharePercent}% of MRR</small></span><i><b style={{ width: `${item.revenueSharePercent}%` }} /></i></button>) : <div className="admin-empty admin-empty--small"><strong>No priced plans</strong><span>Map active billing prices to plans to calculate revenue.</span></div>}</div>
        </section>
      </div>
      <section className="vendor-filters vendor-revenue-filters" aria-label="Revenue customer filters">
        <form className="vendor-incident-search" onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}><span className="vendor-incident-search__field"><Search size={15} /><input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search organization or tenant ID" aria-label="Search revenue customers" />{search && <button type="button" className="vendor-search-clear" aria-label="Clear revenue search" onClick={() => { setSearch(''); setQuery('') }}><X size={14} /></button>}</span><button className="button" type="submit">Search</button></form>
        <label><span>Commercial state</span><select value={state} onChange={event => setState(event.target.value as VendorRevenueCustomerState | '')}><option value="">All states</option><option>Active</option><option>Trialing</option><option>PastDue</option><option>Cancelling</option><option>Suspended</option><option>Cancelled</option><option>Unpriced</option></select></label>
        <label><span>Plan</span><select value={plan} onChange={event => setPlan(event.target.value)}><option value="">All plans</option>{value.plans.map(item => <option key={item.planCode} value={item.planCode}>{item.displayName}</option>)}</select></label>
      </section>
      <section className="admin-panel vendor-revenue-customers-panel">
        <div className="admin-panel__header"><div><h2>Customer subscriptions</h2><p>{formatNumber(value.total)} subscriptions match the current filters</p></div></div>
        <div className="vendor-revenue-table"><div className="vendor-revenue-table__head"><span>Customer</span><span>Commercial state</span><span>Plan</span><span>Seats</span><span>Unit price</span><span>Projected MRR</span><span>Current period</span></div>{value.customers.length ? value.customers.map(customer => <button key={customer.tenantId} onClick={() => navigate(`/vendor/customers/${encodeURIComponent(customer.tenantId)}`)}><span><strong>{customer.displayName}</strong><small>{customer.tenantId}</small></span><span><RevenueState value={customer.state} /></span><span><strong>{customer.planName}</strong><small>{customer.planCode}</small></span><span><strong>{customer.assignedSeats} / {customer.purchasedSeats}</strong><small>assigned / purchased</small></span><span>{customer.unitAmountMinor !== undefined && customer.currency ? <><strong>{formatMoney(customer.unitAmountMinor, customer.currency)}</strong><small>per seat / {customer.billingInterval}</small></> : 'Price not mapped'}</span><span>{customer.projectedMrrMinor !== undefined && customer.currency ? <strong>{formatMoney(customer.projectedMrrMinor, customer.currency)}</strong> : 'Not projected'}</span><span><strong>{customer.currentPeriodEndsAt ? `Renews ${formatDate(customer.currentPeriodEndsAt)}` : 'No renewal date'}</strong><small>{customer.cancelAtPeriodEnd ? 'Cancellation scheduled' : customer.externalSubscriptionId ? 'Provider connected' : 'Provider not connected'}</small></span></button>) : <div className="admin-empty"><strong>No matching subscriptions</strong><span>Try a different search or commercial filter.</span></div>}</div>
        <div className="vendor-pagination"><span>Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Next</button></div></div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorCapacityPage() {
  const workspace = useWorkspace(), navigate = useNavigate()
  const [search, setSearch] = useState(''), [query, setQuery] = useState('')
  const [opportunity, setOpportunity] = useState<VendorExpansionOpportunityType | ''>('')
  const [urgency, setUrgency] = useState<VendorCapacityUrgency | ''>('')
  const [confidence, setConfidence] = useState<VendorForecastConfidence | ''>('')
  const [plan, setPlan] = useState(''), [page, setPage] = useState(1)
  useEffect(() => setPage(1), [query, opportunity, urgency, confidence, plan])
  const capacity = useQuery({ queryKey: ['vendor-capacity', query, opportunity, urgency, confidence, plan, page], queryFn: ({ signal }) => workspace.api.get<VendorCapacityForecastPageModel>(`/vendor/capacity?query=${encodeURIComponent(query)}&opportunity=${encodeURIComponent(opportunity)}&urgency=${encodeURIComponent(urgency)}&confidence=${encodeURIComponent(confidence)}&plan=${encodeURIComponent(plan)}&page=${page}&pageSize=25`, signal) })
  const value = capacity.data, pages = value ? Math.max(1, Math.ceil(value.total / value.pageSize)) : 1
  return <VendorShell pageTitle="Capacity"><VendorPage heading="Capacity & Expansion" description="Explainable seat, document, and storage forecasts with prioritized commercial opportunities" loading={capacity.isLoading} error={capacity.error?.message} onRefresh={() => void capacity.refetch()} refreshing={capacity.isFetching}>
    {value && <>
      <div className="vendor-metrics vendor-capacity-metrics"><Metric icon={AlertTriangle} label="Immediate opportunities" value={formatNumber(value.totals.immediateOpportunities)} tone={value.totals.immediateOpportunities ? 'danger' : 'success'} /><Metric icon={CalendarClock} label="Capacity within 90 days" value={formatNumber(value.totals.opportunitiesWithin90Days)} tone={value.totals.opportunitiesWithin90Days ? 'warning' : 'success'} /><Metric icon={UsersRound} label="Current seats" value={`${value.totals.assignedSeats} / ${value.totals.purchasedSeats}`} /><Metric icon={Gauge} label="Underutilized customers" value={formatNumber(value.totals.underutilizedCustomers)} tone="info" /></div>
      <section className="admin-panel vendor-capacity-projection"><PanelHeading icon={TrendingUp} title="SaaS estate projection" description="Directional 30, 60, and 90-day forecast using the latest 30-day net growth" /><div><CapacityHorizon label="Current" seats={value.totals.assignedSeats} documents={value.totals.documentCount} storage={value.totals.storageBytes} /><CapacityHorizon label="30 days" seats={value.totals.projectedAssignedSeats30Days} documents={value.totals.projectedDocuments30Days} storage={value.totals.projectedStorageBytes30Days} /><CapacityHorizon label="60 days" seats={value.totals.projectedAssignedSeats60Days} documents={value.totals.projectedDocuments60Days} storage={value.totals.projectedStorageBytes60Days} /><CapacityHorizon label="90 days" seats={value.totals.projectedAssignedSeats90Days} documents={value.totals.projectedDocuments90Days} storage={value.totals.projectedStorageBytes90Days} /></div></section>
      <section className="vendor-filters vendor-capacity-filters"><form className="vendor-incident-search" onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}><span className="vendor-incident-search__field"><Search size={15} /><input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search organization or tenant ID" />{search && <button type="button" className="vendor-search-clear" onClick={() => { setSearch(''); setQuery('') }}><X size={14} /></button>}</span><button className="button">Search</button></form><label><span>Opportunity</span><select value={opportunity} onChange={e => setOpportunity(e.target.value as VendorExpansionOpportunityType | '')}><option value="">All types</option><option>SeatExpansion</option><option>GrowthReview</option><option>StorageGrowth</option><option>Underutilized</option><option>Monitor</option></select></label><label><span>Urgency</span><select value={urgency} onChange={e => setUrgency(e.target.value as VendorCapacityUrgency | '')}><option value="">All urgency</option><option>Immediate</option><option>Within30Days</option><option>Within60Days</option><option>Within90Days</option><option>Monitor</option></select></label><label><span>Confidence</span><select value={confidence} onChange={e => setConfidence(e.target.value as VendorForecastConfidence | '')}><option value="">All confidence</option><option>High</option><option>Medium</option><option>Low</option></select></label><label><span>Plan</span><select value={plan} onChange={e => setPlan(e.target.value)}><option value="">All plans</option>{value.plans.map(item => <option key={item.planCode} value={item.planCode}>{item.displayName}</option>)}</select></label></section>
      <section className="admin-panel vendor-capacity-panel"><div className="admin-panel__header"><div><h2>Expansion opportunities</h2><p>{formatNumber(value.total)} customers match the current forecast filters</p></div></div><div className="vendor-capacity-table"><div className="vendor-capacity-table__head"><span>Customer</span><span>Opportunity</span><span>Why</span><span>Seats</span><span>90-day projection</span><span>Confidence</span></div>{value.customers.length ? value.customers.map(customer => <button key={customer.tenantId} onClick={() => navigate(`/vendor/customers/${encodeURIComponent(customer.tenantId)}`)}><span><strong>{customer.displayName}</strong><small>{customer.planName || 'Setup'} · score {customer.opportunityScore}/100</small></span><span><CapacityUrgency value={customer.urgency} /><small>{splitWords(customer.opportunityType)}</small></span><span className="vendor-capacity-reasons">{customer.reasons.slice(0, 2).map(reason => <small key={reason.code}>{reason.message}</small>)}</span><span><strong>{customer.assignedSeats} / {customer.purchasedSeats}</strong><small>{customer.seatUtilizationPercent}% · net {customer.netSeatGrowth30Days >= 0 ? '+' : ''}{customer.netSeatGrowth30Days}/30d</small></span><span><strong>{customer.projectedAssignedSeats90Days} seats</strong><small>{formatNumber(customer.projectedDocuments90Days)} docs · {formatBytes(customer.projectedStorageBytes90Days)}</small></span><span><i className={`status status--${customer.confidence === 'High' ? 'success' : customer.confidence === 'Medium' ? 'warning' : 'neutral'}`}>{customer.confidence}</i><small>{customer.estimatedSeatCapacityDays === undefined ? 'No exhaustion projected' : customer.estimatedSeatCapacityDays === 0 ? 'At capacity' : `~${customer.estimatedSeatCapacityDays} days to capacity`}</small></span></button>) : <div className="admin-empty"><strong>No matching forecasts</strong><span>Try a different opportunity or confidence filter.</span></div>}</div><div className="vendor-pagination"><span>Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(v => v - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(v => v + 1)}>Next</button></div></div></section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorServicesPage() {
  const workspace = useWorkspace()
  const health = useQuery({
    queryKey: ['vendor-service-health'],
    queryFn: ({ signal }) => workspace.api.get<VendorServiceHealthSnapshot>('/vendor/services', signal),
    refetchInterval: 15_000,
  })
  const value = health.data
  return <VendorShell pageTitle="Service Health"><VendorPage heading="Service Health" description="Live service instances, platform dependencies, and operational queue pressure" loading={health.isLoading} error={health.error?.message} onRefresh={() => void health.refetch()} refreshing={health.isFetching}>
    {value && <>
      <div className="vendor-service-overview admin-panel">
        <span className={`vendor-service-overview__state is-${serviceTone(value.overallStatus)}`}><ServerCog size={21} /><span><small>Overall platform</small><strong>{value.overallStatus}</strong></span></span>
        <span><small>Healthy services</small><strong>{value.healthyServices}</strong></span>
        <span><small>Degraded services</small><strong>{value.degradedServices}</strong></span>
        <span><small>Down services</small><strong>{value.downServices}</strong></span>
        <span><small>Unknown / stopped services</small><strong>{value.unknownServices}</strong></span>
        <span><small>Last evaluated</small><strong>{formatDateTime(value.generatedAt)}</strong></span>
      </div>
      <section className="admin-panel vendor-dependencies-panel"><PanelHeading icon={Database} title="Platform dependencies" description="Direct availability checks from the Contentverse API" />
        <div className="vendor-dependency-grid">{value.dependencies.map(dependency => <div key={dependency.dependencyKey}>
          <span><strong>{dependency.displayName}</strong><ServiceStatus value={dependency.status} /></span>
          <p>{dependency.detail}</p><small>{dependency.responseMilliseconds !== undefined ? `${dependency.responseMilliseconds} ms response` : 'Local availability check'}</small>
        </div>)}</div>
      </section>
      <section className="admin-panel vendor-services-panel"><PanelHeading icon={ServerCog} title="Contentverse services" description="A service becomes down when no instance heartbeat arrives for 45 seconds" />
        <div className="vendor-services-table"><div className="vendor-services-table__head"><span>Service</span><span>Category</span><span>Instances</span><span>Version</span><span>Last heartbeat</span><span>Status</span></div>{value.services.map(service => <div key={service.serviceKey}>
          <span><strong>{service.displayName}</strong><small>{service.serviceKey}</small></span><span>{service.category}</span><span><strong>{service.activeInstances}</strong><small>{service.knownInstances} seen in 7 days</small></span><span>{service.versions.join(', ') || 'Not reported'}</span><span>{service.lastHeartbeatAt ? <><strong>{relativeDateTime(service.lastHeartbeatAt)}</strong><small>{formatDateTime(service.lastHeartbeatAt)}</small></> : 'Never'}</span><span><ServiceStatus value={service.status} /></span>
        </div>)}</div>
      </section>
      <section className="admin-panel vendor-queues-panel"><PanelHeading icon={Boxes} title="Operational queues" description="Backlog age, in-progress work, and unresolved failures across the SaaS estate" />
        <div className="vendor-queues-grid">{value.queues.map(queue => <div key={queue.queueKey}>
          <span><strong>{queue.displayName}</strong><ServiceStatus value={queue.status} /></span><dl><div><dt>Pending</dt><dd>{formatNumber(queue.pendingCount)}</dd></div><div><dt>Processing</dt><dd>{formatNumber(queue.processingCount)}</dd></div><div><dt>Failed</dt><dd>{formatNumber(queue.failedCount)}</dd></div></dl><small><Clock3 size={12} />{queue.oldestPendingAt ? `Oldest pending ${relativeDateTime(queue.oldestPendingAt)}` : 'No pending work'}</small>
        </div>)}</div>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorIncidentsPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [status, setStatus] = useState('Open')
  const [severity, setSeverity] = useState('')
  const [page, setPage] = useState(1)
  const [maintenanceOpen, setMaintenanceOpen] = useState(false)
  const access = useQuery({ queryKey: ['vendor-access'], queryFn: ({ signal }) => workspace.api.get<VendorAccess>('/vendor/me', signal) })
  const incidents = useQuery({
    queryKey: ['vendor-incidents', query, status, severity, page],
    queryFn: ({ signal }) => workspace.api.get<VendorIncidentPageModel>(`/vendor/incidents?query=${encodeURIComponent(query)}&status=${encodeURIComponent(status)}&severity=${encodeURIComponent(severity)}&page=${page}&pageSize=25`, signal),
    refetchInterval: 30_000,
  })
  const maintenance = useQuery({ queryKey: ['vendor-maintenance'], queryFn: ({ signal }) => workspace.api.get<VendorMaintenanceWindow[]>('/vendor/maintenance-windows', signal), refetchInterval: 60_000 })
  const cancelMaintenance = useMutation({
    mutationFn: (id: string) => workspace.api.postJson<void>(`/vendor/maintenance-windows/${id}/cancel`, {}),
    onSuccess: async () => queryClient.invalidateQueries({ queryKey: ['vendor-maintenance'] }),
  })
  const value = incidents.data
  const pages = Math.max(1, Math.ceil((value?.total || 0) / 25))
  const administrator = access.data?.role === 'Administrator'
  return <VendorShell pageTitle="Incidents"><VendorPage heading="Incidents" description="Automatically detected service, dependency, and queue interruptions" loading={incidents.isLoading} error={incidents.error?.message} onRefresh={() => void Promise.all([incidents.refetch(), maintenance.refetch()])} refreshing={incidents.isFetching || maintenance.isFetching}>
    {value && <>
      <div className="vendor-metrics vendor-incident-metrics">
        <Metric icon={AlertTriangle} label="Open incidents" value={formatNumber(value.openCount)} tone={value.openCount ? 'warning' : 'success'} />
        <Metric icon={XCircle} label="Critical" value={formatNumber(value.criticalCount)} tone={value.criticalCount ? 'danger' : 'success'} />
        <Metric icon={HeartPulse} label="High severity" value={formatNumber(value.highCount)} tone={value.highCount ? 'warning' : 'success'} />
        <Metric icon={CheckCircle2} label="Auto-resolved · 30 days" value={formatNumber(value.resolvedLast30Days)} />
      </div>
      <section className="admin-panel vendor-uptime-panel"><PanelHeading icon={Activity} title="30-day sampled availability" description="Healthy operational samples across services, dependencies, and queues" />
        <div className="vendor-uptime-chart">{value.uptime.length ? uptimeSeries(value.uptime).map((point, index) => <div key={point.day} className={point.observed ? availabilityTone(point.availabilityPercent) : 'is-empty'} title={point.observed ? `${formatDay(point.day)}: ${point.availabilityPercent}% availability / ${point.incidentCount} incidents` : `${formatDay(point.day)}: no samples`}><span><i style={{ height: point.observed ? `${Math.max(4, Number(point.availabilityPercent))}%` : '0%' }} /></span><small>{index % 5 === 0 || index === 29 ? new Date(`${point.day}T00:00:00Z`).getUTCDate() : ''}</small></div>) : <div className="admin-empty admin-empty--small"><strong>Availability history is being collected</strong><span>The first sample appears after the incident monitor evaluates platform health.</span></div>}</div>
      </section>
      <section className="vendor-filters vendor-incident-filters" aria-label="Incident filters">
        <form className="vendor-incident-search" role="search" onSubmit={event => { event.preventDefault(); setPage(1); setQuery(search.trim()) }}><label className="vendor-incident-search__field"><Search size={15} /><input type="search" aria-label="Search incidents" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search by incident, service, dependency, or queue" />{search && <button type="button" className="vendor-search-clear" aria-label="Clear incident search" onClick={() => { setSearch(''); setQuery(''); setPage(1) }}><X size={14} /></button>}</label><button className="button" type="submit" disabled={search.trim() === query}>Search</button></form>
        <select aria-label="Incident status" value={status} onChange={event => { setPage(1); setStatus(event.target.value) }}><option value="">All statuses</option><option value="Open">Open</option><option value="Resolved">Resolved</option></select>
        <select aria-label="Incident severity" value={severity} onChange={event => { setPage(1); setSeverity(event.target.value) }}><option value="">All severities</option><option value="Critical">Critical</option><option value="High">High</option><option value="Warning">Warning</option><option value="Information">Information</option></select>
      </section>
      <section className="admin-panel vendor-incidents-panel">
        <div className="vendor-incidents-table"><div className="vendor-incidents-table__head"><span>Incident</span><span>Source</span><span>Severity</span><span>Affected customers</span><span>Detected</span><span>Status</span></div>
          {value.items.length ? value.items.map(incident => <button key={incident.incidentId} onClick={() => navigate(`/vendor/incidents/${incident.incidentId}`)}><span><strong>{incident.title}</strong><small>{incident.detail}</small></span><span><strong>{incident.displayName}</strong><small>{incident.sourceType} / {incident.sourceKey}</small></span><span><IncidentSeverity value={incident.severity} /></span><span>{formatNumber(incident.affectedCustomerCount)}</span><span><strong>{relativeDateTime(incident.openedAt)}</strong><small>{formatDateTime(incident.openedAt)}</small></span><span><i className={`status ${incident.status === 'Resolved' ? 'status--success' : 'status--warning'}`}>{incident.status}</i></span></button>) : <div className="admin-empty admin-empty--small"><strong>No matching incidents</strong><span>The monitor opens incidents automatically when an operational signal crosses its health threshold.</span></div>}
        </div>
        <div className="vendor-pagination"><span>{value.total} incidents · Page {page} of {pages}</span><div><button className="button" disabled={page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button className="button" disabled={page >= pages} onClick={() => setPage(value => value + 1)}>Next</button></div></div>
      </section>
      <section className="admin-panel vendor-maintenance-panel"><div className="admin-panel__header"><div className="vendor-panel-title"><span><CalendarClock size={16} /></span><div><h2>Maintenance windows</h2><p>Suppress new matching incidents during planned operational work</p></div></div>{administrator && <button className="button button--primary" onClick={() => setMaintenanceOpen(true)}><Plus size={15} />Schedule maintenance</button>}</div>
        <div className="vendor-maintenance-list">{maintenance.data?.length ? maintenance.data.map(window => <div key={window.maintenanceWindowId} className={window.cancelledAt ? 'is-cancelled' : ''}><span><strong>{window.name}</strong><small>{window.reason}</small></span><span><strong>{window.sourceType ? `${window.sourceType}${window.sourceKey ? ` / ${window.sourceKey}` : ''}` : 'Entire platform'}</strong><small>{formatDateTime(window.startsAt)} - {formatDateTime(window.endsAt)}</small></span><span>{window.cancelledAt ? <i className="status">Cancelled</i> : new Date(window.endsAt) < new Date() ? <i className="status status--success">Completed</i> : <i className="status status--warning">Scheduled</i>}</span>{administrator && !window.cancelledAt && new Date(window.endsAt) > new Date() && <button className="button" disabled={cancelMaintenance.isPending} onClick={() => cancelMaintenance.mutate(window.maintenanceWindowId)}>Cancel</button>}</div>) : <div className="admin-empty admin-empty--small"><strong>No maintenance scheduled</strong><span>Administrators can suppress expected alerts for a bounded platform or source-specific window.</span></div>}</div>
      </section>
    </>}
    <MaintenanceWindowDialog open={maintenanceOpen} saving={false} onOpenChange={setMaintenanceOpen} onSaved={async () => { setMaintenanceOpen(false); await queryClient.invalidateQueries({ queryKey: ['vendor-maintenance'] }) }} />
  </VendorPage></VendorShell>
}

export function VendorIncidentPage() {
  const workspace = useWorkspace()
  const { incidentId } = useParams()
  const incident = useQuery({ queryKey: ['vendor-incident', incidentId], queryFn: ({ signal }) => workspace.api.get<VendorIncidentDetail>(`/vendor/incidents/${incidentId}`, signal), enabled: Boolean(incidentId), refetchInterval: 30_000 })
  const context = useQuery({ queryKey: ['vendor-incident-diagnostics', incidentId], queryFn: ({ signal }) => workspace.api.get<VendorIncidentDiagnosticsContext>(`/vendor/incidents/${incidentId}/diagnostics`, signal), enabled: Boolean(incidentId), refetchInterval: 30_000 })
  const value = incident.data
  return <VendorShell pageTitle="Incident details"><VendorPage heading={value?.incident.title || 'Incident details'} description="Read-only automated detection and recovery history" loading={incident.isLoading} error={incident.error?.message} onRefresh={() => void incident.refetch()} refreshing={incident.isFetching}>
    {value && <>
      <Link className="vendor-back-link" to="/vendor/incidents"><ArrowLeft size={15} />Back to incidents</Link>
      <div className="vendor-incident-hero admin-panel"><span><small>Severity</small><IncidentSeverity value={value.incident.severity} /></span><span><small>Status</small><strong>{value.incident.status}</strong></span><span><small>Source</small><strong>{value.incident.sourceType} · {value.incident.displayName}</strong></span><span><small>Affected customers</small><strong>{formatNumber(value.incident.affectedCustomerCount)}</strong></span><span><small>Detected</small><strong>{formatDateTime(value.incident.openedAt)}</strong></span><span><small>{value.incident.resolvedAt ? 'Auto-resolved' : 'Last observed'}</small><strong>{formatDateTime(value.incident.resolvedAt || value.incident.lastObservedAt)}</strong></span></div>
      <section className="admin-panel vendor-incident-detail"><PanelHeading icon={AlertTriangle} title="Operational signal" description={`${value.incident.sourceKey} · Customer content is excluded`} /><p>{value.incident.detail}</p></section>
      <section className="admin-panel vendor-incident-context"><div className="admin-panel__header"><div className="vendor-panel-title"><span><TerminalSquare size={16} /></span><div><h2>Incident diagnostics</h2><p>Sanitized logs and request traces captured around this incident</p></div></div><Link className="button" to={incidentDiagnosticsLink(value)}>Open filtered diagnostics</Link></div>
        {context.isLoading ? <div className="admin-loading">Loading incident diagnostics...</div> : context.error ? <div className="admin-empty admin-empty--small"><strong>Incident diagnostics could not be loaded</strong><span>{context.error.message}</span></div> : context.data && <div className="vendor-incident-context__summary"><span><strong>{formatNumber(context.data.diagnostics.groups.length)}</strong><small>Related error groups</small></span><span><strong>{formatNumber(context.data.diagnostics.entries.length)}</strong><small>Related log events</small></span><span><strong>{formatNumber(context.data.diagnostics.traces.length)}</strong><small>Request traces</small></span><span><strong>{formatDateTime(context.data.from)}</strong><small>Context starts</small></span><span><strong>{formatDateTime(context.data.to)}</strong><small>Context ends</small></span></div>}
        {context.data && Boolean(context.data.diagnostics.groups.length) && <div className="vendor-incident-context__groups">{context.data.diagnostics.groups.slice(0, 5).map(group => <div key={group.fingerprint}><i className={`status status--${diagnosticTone(group.highestLevel)}`}>{group.highestLevel}</i><span><strong>{group.title}</strong><small>{group.service} · {group.occurrences} occurrence{group.occurrences === 1 ? '' : 's'} · Last seen {relativeDateTime(group.lastSeenAt)}</small></span></div>)}</div>}
      </section>
      <div className="vendor-incident-detail-grid">
        <section className="admin-panel"><PanelHeading icon={Building2} title="Affected customers" description={`${value.incident.affectedCustomerCount} customer organizations at detection time`} /><div className="vendor-affected-customers">{value.affectedCustomers.length ? value.affectedCustomers.map(customer => <Link key={customer.tenantId} to={`/vendor/customers/${encodeURIComponent(customer.tenantId)}`}><Building2 size={15} /><span><strong>{customer.displayName}</strong><small>{customer.tenantId}</small></span></Link>) : <div className="admin-empty"><strong>No customer-specific impact identified</strong><span>This can occur for a platform source before customer traffic is affected.</span></div>}</div></section>
        <section className="admin-panel"><PanelHeading icon={Clock3} title="Automated timeline" description="System-generated state transitions only" /><div className="vendor-incident-timeline">{value.timeline.map(event => <div key={event.eventId}><i /><span><strong>{splitWords(event.kind)}</strong><small>{formatDateTime(event.occurredAt)}</small><p>{event.detail}</p></span><IncidentSeverity value={event.severity} /></div>)}</div></section>
      </div>
    </>}
  </VendorPage></VendorShell>
}

function MaintenanceWindowDialog({ open, saving, onOpenChange, onSaved }: { open: boolean; saving: boolean; onOpenChange: (open: boolean) => void; onSaved: () => void | Promise<void> }) {
  const workspace = useWorkspace()
  const [name, setName] = useState('')
  const [reason, setReason] = useState('')
  const [sourceType, setSourceType] = useState<VendorIncidentSourceType | ''>('')
  const [sourceKey, setSourceKey] = useState('')
  const [startsAt, setStartsAt] = useState('')
  const [endsAt, setEndsAt] = useState('')
  const create = useMutation({ mutationFn: () => workspace.api.postJson<VendorMaintenanceWindow>('/vendor/maintenance-windows', { name, reason, sourceType: sourceType || null, sourceKey: sourceKey.trim() || null, startsAt: new Date(startsAt).toISOString(), endsAt: new Date(endsAt).toISOString() }), onSuccess: onSaved })
  useEffect(() => { if (!open) return; const start = new Date(Date.now() + 15 * 60_000); const end = new Date(start.getTime() + 60 * 60_000); setStartsAt(localDateTime(start)); setEndsAt(localDateTime(end)); setName(''); setReason(''); setSourceType(''); setSourceKey(''); create.reset() }, [open])
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog vendor-user-dialog"><div className="dialog__title-row"><div><Dialog.Title>Schedule maintenance</Dialog.Title><Dialog.Description className="dialog__description">New matching incidents are suppressed during this window. Existing incidents continue automatic recovery.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div><div className="vendor-user-form"><label className="field"><span>Name</span><input value={name} onChange={event => setName(event.target.value)} placeholder="Database maintenance" /></label><label className="field"><span>Reason</span><textarea value={reason} onChange={event => setReason(event.target.value)} rows={3} placeholder="Operational reason for suppressing new incidents" /></label><div className="vendor-maintenance-form-row"><label className="field"><span>Scope</span><select value={sourceType} onChange={event => setSourceType(event.target.value as VendorIncidentSourceType | '')}><option value="">Entire platform</option><option value="Service">Service</option><option value="Dependency">Dependency</option><option value="Queue">Queue</option></select></label><label className="field"><span>Source key (optional)</span><input value={sourceKey} disabled={!sourceType} onChange={event => setSourceKey(event.target.value)} placeholder="e.g. worker-document" /></label></div><div className="vendor-maintenance-form-row"><label className="field"><span>Starts</span><input type="datetime-local" value={startsAt} onChange={event => setStartsAt(event.target.value)} /></label><label className="field"><span>Ends</span><input type="datetime-local" value={endsAt} onChange={event => setEndsAt(event.target.value)} /></label></div>{create.error && <div className="admin-blocked admin-blocked--error vendor-user-form__error"><XCircle size={18} /><div><strong>Maintenance could not be scheduled</strong><p>{create.error.message}</p></div></div>}</div><div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || create.isPending || !name.trim() || !reason.trim() || !startsAt || !endsAt} onClick={() => create.mutate()}>{create.isPending ? 'Scheduling...' : 'Schedule maintenance'}</button></div></Dialog.Content></Dialog.Portal></Dialog.Root>
}

type AlertTab = 'rules' | 'active' | 'delivery'
type AlertRuleDraft = {
  name: string; conditionType: VendorAlertConditionType; threshold: string; scopeType: VendorAlertScopeType; scopeValue: string
  channel: VendorAlertChannel; frequency: VendorAlertFrequency; cooldownMinutes: string; enabled: boolean
}

const alertConditions: { value: VendorAlertConditionType; label: string; unit?: string }[] = [
  { value: 'CustomerRiskScore', label: 'Customer risk score at or above', unit: 'score' },
  { value: 'InactivityDays', label: 'Customer inactive for', unit: 'days' },
  { value: 'AdoptionBelowPercent', label: 'Feature adoption below', unit: '%' },
  { value: 'UsageDeclinePercent', label: 'Feature usage decline at or above', unit: '%' },
  { value: 'SubscriptionPastDue', label: 'Subscription becomes past due' },
  { value: 'CancellationScheduled', label: 'Cancellation is scheduled' },
  { value: 'TrialExpiringDays', label: 'Trial expires within', unit: 'days' },
  { value: 'SeatUtilizationPercent', label: 'Seat utilization at or above', unit: '%' },
  { value: 'SeatCapacityDays', label: 'Seat capacity expected within', unit: 'days' },
  { value: 'StorageGrowthBytes', label: '30-day storage growth at or above', unit: 'bytes' },
  { value: 'OpenIncident', label: 'Operational incident opens' },
]

export function VendorAlertsPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [tab, setTab] = useState<AlertTab>('active')
  const [editing, setEditing] = useState<VendorAlertRule>()
  const [dialogOpen, setDialogOpen] = useState(false)
  const dashboard = useQuery({ queryKey: ['vendor-alerts'], queryFn: ({ signal }) => workspace.api.get<VendorAlertDashboard>('/vendor/alerts', signal), refetchInterval: 60_000 })
  const access = useQuery({ queryKey: ['vendor-access'], queryFn: ({ signal }) => workspace.api.get<VendorAccess>('/vendor/me', signal), retry: false })
  const canManage = Boolean(access.data?.permissions.includes('vendor.users.manage'))
  const save = useMutation({
    mutationFn: ({ rule, draft }: { rule?: VendorAlertRule; draft: AlertRuleDraft }) => {
      const condition = alertConditions.find(value => value.value === draft.conditionType)
      const payload = {
        name: draft.name.trim(), conditionType: draft.conditionType,
        threshold: condition?.unit ? Number(draft.threshold) : null,
        scopeType: draft.scopeType, scopeValue: draft.scopeType === 'Estate' ? null : draft.scopeValue.trim(),
        channel: draft.channel, frequency: draft.frequency, cooldownMinutes: Number(draft.cooldownMinutes), enabled: draft.enabled,
        version: rule?.version,
      }
      return rule ? workspace.api.putJson<VendorAlertRule>(`/vendor/alert-rules/${rule.ruleId}`, payload) : workspace.api.postJson<VendorAlertRule>('/vendor/alert-rules', payload)
    },
    onSuccess: async () => { setDialogOpen(false); setEditing(undefined); await queryClient.invalidateQueries({ queryKey: ['vendor-alerts'] }) },
  })
  const toggle = useMutation({
    mutationFn: (rule: VendorAlertRule) => workspace.api.putJson<VendorAlertRule>(`/vendor/alert-rules/${rule.ruleId}`, { name: rule.name, conditionType: rule.conditionType, threshold: rule.threshold ?? null, scopeType: rule.scopeType, scopeValue: rule.scopeValue ?? null, channel: rule.channel, frequency: rule.frequency, cooldownMinutes: rule.cooldownMinutes, enabled: !rule.enabled, version: rule.version }),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['vendor-alerts'] }) },
  })
  const active = dashboard.data?.alerts.filter(alert => alert.status === 'Active') || []
  return <VendorShell pageTitle="Alerts"><VendorPage heading="Alerts" description="Configure automatic monitoring rules and review their notification lifecycle" loading={dashboard.isLoading} error={dashboard.error?.message} onRefresh={() => void dashboard.refetch()} refreshing={dashboard.isFetching}>
    {dashboard.data && <>
      <div className="vendor-metrics vendor-alert-metrics">
        <Metric icon={AlertTriangle} label="Active alerts" value={formatNumber(dashboard.data.activeCount)} tone={dashboard.data.activeCount ? 'warning' : 'success'} />
        <Metric icon={Bell} label="Enabled rules" value={formatNumber(dashboard.data.rules.filter(rule => rule.enabled).length)} />
        <Metric icon={CheckCircle2} label="Recovered" value={formatNumber(dashboard.data.alerts.filter(alert => alert.status === 'Recovered').length)} tone="success" />
        <Metric icon={XCircle} label="Failed deliveries" value={formatNumber(dashboard.data.failedDeliveryCount)} tone={dashboard.data.failedDeliveryCount ? 'danger' : 'success'} />
      </div>
      <section className="admin-panel vendor-alert-center">
        <div className="admin-panel__header vendor-alert-center__header"><div><h2>Alert center</h2><p>Conditions recover automatically when the monitored signal returns to normal.</p></div>{canManage && <button className="button button--primary" onClick={() => { setEditing(undefined); setDialogOpen(true) }}><Plus size={15} />New rule</button>}</div>
        <div className="vendor-alert-tabs" role="tablist" aria-label="Alert center views">
          <button className={tab === 'active' ? 'is-active' : ''} onClick={() => setTab('active')}>Active alerts <span>{active.length}</span></button>
          <button className={tab === 'rules' ? 'is-active' : ''} onClick={() => setTab('rules')}>Rules <span>{dashboard.data.rules.length}</span></button>
          <button className={tab === 'delivery' ? 'is-active' : ''} onClick={() => setTab('delivery')}>Delivery history <span>{dashboard.data.deliveries.length}</span></button>
        </div>
        {tab === 'active' && <div className="vendor-alert-table vendor-alert-table--active"><div className="vendor-alert-table__head"><span>Alert</span><span>Customer</span><span>Severity</span><span>Triggered</span><span>Last observed</span></div>{active.length ? active.map(alert => <div key={alert.alertId}><span><strong>{alert.title}</strong><small>{alert.detail}</small></span><span>{alert.tenantId ? <Link to={`/vendor/customers/${encodeURIComponent(alert.tenantId)}`}>{alert.tenantId}</Link> : 'SaaS estate'}</span><span><i className={`status status--${alert.severity === 'Critical' ? 'danger' : 'warning'}`}>{alert.severity}</i></span><span>{formatDateTime(alert.triggeredAt)}</span><span>{relativeDateTime(alert.lastObservedAt)}</span></div>) : <div className="admin-empty"><strong>No active alerts</strong><span>Enabled rules are evaluated automatically every minute.</span></div>}</div>}
        {tab === 'rules' && <div className="vendor-alert-table vendor-alert-table--rules"><div className="vendor-alert-table__head"><span>Rule</span><span>Scope</span><span>Delivery</span><span>Frequency</span><span>Status</span><span /></div>{dashboard.data.rules.length ? dashboard.data.rules.map(rule => <div key={rule.ruleId}><span><strong>{rule.name}</strong><small>{alertConditionText(rule)}</small></span><span><strong>{splitWords(rule.scopeType)}</strong><small>{rule.scopeValue || 'All customers'}</small></span><span>{splitWords(rule.channel)}</span><span>{splitWords(rule.frequency)}{rule.frequency === 'Immediate' && <small>{rule.cooldownMinutes} min cooldown</small>}</span><span><i className={`status status--${rule.enabled ? 'success' : 'neutral'}`}>{rule.enabled ? 'Enabled' : 'Disabled'}</i></span><span>{canManage && <><button className="button" onClick={() => { setEditing(rule); setDialogOpen(true) }}>Edit</button><button className="button" disabled={toggle.isPending} onClick={() => toggle.mutate(rule)}>{rule.enabled ? 'Disable' : 'Enable'}</button></>}</span></div>) : <div className="admin-empty"><strong>No alert rules configured</strong><span>Create a rule to monitor customer, subscription, capacity, or incident signals.</span></div>}</div>}
        {tab === 'delivery' && <div className="vendor-alert-table vendor-alert-table--delivery"><div className="vendor-alert-table__head"><span>Rule</span><span>Channel</span><span>Status</span><span>Created</span><span>Completed</span><span>Details</span></div>{dashboard.data.deliveries.length ? dashboard.data.deliveries.map(delivery => <div key={delivery.deliveryId}><span><strong>{delivery.ruleName}</strong><small>{delivery.notificationId || delivery.alertId}</small></span><span>{splitWords(delivery.channel)}</span><span><i className={`status status--${delivery.status === 'Failed' ? 'danger' : delivery.status === 'Skipped' ? 'warning' : delivery.status === 'Succeeded' || delivery.status === 'Delivered' ? 'success' : 'info'}`}>{splitWords(delivery.status)}</i></span><span>{formatDateTime(delivery.createdAt)}</span><span>{delivery.completedAt ? formatDateTime(delivery.completedAt) : 'Pending'}</span><span>{delivery.errorCode || '—'}</span></div>) : <div className="admin-empty"><strong>No deliveries yet</strong><span>In-app and email attempts appear when a rule changes state.</span></div>}</div>}
      </section>
      <VendorAlertRuleDialog open={dialogOpen} rule={editing} saving={save.isPending} error={save.error?.message} onOpenChange={open => { setDialogOpen(open); if (!open) { setEditing(undefined); save.reset() } }} onSave={draft => save.mutate({ rule: editing, draft })} />
    </>}
  </VendorPage></VendorShell>
}

function VendorAlertRuleDialog({ open, rule, saving, error, onOpenChange, onSave }: { open: boolean; rule?: VendorAlertRule; saving: boolean; error?: string; onOpenChange: (open: boolean) => void; onSave: (draft: AlertRuleDraft) => void }) {
  const [draft, setDraft] = useState<AlertRuleDraft>({ name: '', conditionType: 'CustomerRiskScore', threshold: '50', scopeType: 'Estate', scopeValue: '', channel: 'InApp', frequency: 'Immediate', cooldownMinutes: '60', enabled: true })
  useEffect(() => { if (open) setDraft(rule ? { name: rule.name, conditionType: rule.conditionType, threshold: String(rule.threshold ?? defaultAlertThreshold(rule.conditionType)), scopeType: rule.scopeType, scopeValue: rule.scopeValue || '', channel: rule.channel, frequency: rule.frequency, cooldownMinutes: String(rule.cooldownMinutes), enabled: rule.enabled } : { name: '', conditionType: 'CustomerRiskScore', threshold: '50', scopeType: 'Estate', scopeValue: '', channel: 'InApp', frequency: 'Immediate', cooldownMinutes: '60', enabled: true }) }, [open, rule])
  const condition = alertConditions.find(value => value.value === draft.conditionType)!
  const valid = draft.name.trim() && (!condition.unit || Number(draft.threshold) >= 0) && (draft.scopeType === 'Estate' || draft.scopeValue.trim()) && Number(draft.cooldownMinutes) >= 1
  const update = <K extends keyof AlertRuleDraft,>(key: K, value: AlertRuleDraft[K]) => setDraft(current => ({ ...current, [key]: value }))
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog vendor-alert-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{rule ? 'Edit alert rule' : 'Create alert rule'}</Dialog.Title><Dialog.Description className="dialog__description">Monitor aggregate SaaS signals without exposing customer document content.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <div className="vendor-alert-form">
      <label className="field vendor-alert-form__wide"><span>Rule name</span><input value={draft.name} maxLength={120} onChange={event => update('name', event.target.value)} placeholder="Example: High-risk customer" /></label>
      <label className="field"><span>Condition</span><select value={draft.conditionType} onChange={event => { const value = event.target.value as VendorAlertConditionType; update('conditionType', value); update('threshold', String(defaultAlertThreshold(value))) }}>{alertConditions.map(value => <option key={value.value} value={value.value}>{value.label}</option>)}</select></label>
      {condition.unit && <label className="field"><span>Threshold ({condition.unit})</span><input type="number" min="0" value={draft.threshold} onChange={event => update('threshold', event.target.value)} /></label>}
      <label className="field"><span>Scope</span><select value={draft.scopeType} onChange={event => update('scopeType', event.target.value as VendorAlertScopeType)}><option value="Estate">All customers</option><option value="Plan">One plan</option><option value="Customer">One customer</option></select></label>
      {draft.scopeType !== 'Estate' && <label className="field"><span>{draft.scopeType === 'Plan' ? 'Plan code' : 'Tenant ID'}</span><input value={draft.scopeValue} onChange={event => update('scopeValue', event.target.value)} placeholder={draft.scopeType === 'Plan' ? 'professional' : 'tenant-id'} /></label>}
      <label className="field"><span>Delivery channel</span><select value={draft.channel} onChange={event => update('channel', event.target.value as VendorAlertChannel)}><option value="InApp">In-app</option><option value="Email">Email</option><option value="InAppAndEmail">In-app and email</option></select></label>
      <label className="field"><span>Notification frequency</span><select value={draft.frequency} onChange={event => update('frequency', event.target.value as VendorAlertFrequency)}><option value="Immediate">Immediate</option><option value="Daily">At most daily</option><option value="Weekly">At most weekly</option></select></label>
      <label className="field"><span>Immediate cooldown (minutes)</span><input type="number" min="1" max="10080" value={draft.cooldownMinutes} disabled={draft.frequency !== 'Immediate'} onChange={event => update('cooldownMinutes', event.target.value)} /></label>
      <label className="vendor-alert-enabled"><input type="checkbox" checked={draft.enabled} onChange={event => update('enabled', event.target.checked)} /><span><strong>Enable this rule</strong><small>Evaluation begins automatically after the rule is saved.</small></span></label>
      {error && <div className="admin-blocked admin-blocked--error vendor-alert-form__wide"><XCircle size={18} /><div><strong>Alert rule could not be saved</strong><p>{error}</p></div></div>}
    </div>
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || !valid} onClick={() => onSave(draft)}>{saving ? 'Saving...' : 'Save rule'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

function defaultAlertThreshold(condition: VendorAlertConditionType) { return condition === 'CustomerRiskScore' ? 50 : condition === 'InactivityDays' || condition === 'SeatCapacityDays' ? 30 : condition === 'TrialExpiringDays' ? 7 : condition === 'SeatUtilizationPercent' ? 90 : condition === 'StorageGrowthBytes' ? 1073741824 : 25 }
function alertConditionText(rule: VendorAlertRule) { const condition = alertConditions.find(value => value.value === rule.conditionType); return condition ? `${condition.label}${condition.unit ? ` ${rule.threshold} ${condition.unit}` : ''}` : splitWords(rule.conditionType) }

type DiagnosticsTab = 'issues' | 'traces' | 'logs'

export function VendorDiagnosticsPage() {
  const workspace = useWorkspace()
  const [urlParameters] = useState(() => new URLSearchParams(window.location.search))
  const [fixedFrom, setFixedFrom] = useState(() => urlParameters.get('from') || '')
  const [fixedTo, setFixedTo] = useState(() => urlParameters.get('to') || '')
  const [tab, setTab] = useState<DiagnosticsTab>(() => urlParameters.get('tab') === 'traces' ? 'traces' : urlParameters.get('tab') === 'logs' ? 'logs' : 'issues')
  const [live, setLive] = useState(() => !urlParameters.get('from'))
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [service, setService] = useState(() => urlParameters.get('service') || '')
  const [level, setLevel] = useState<VendorDiagnosticLevel>('Warning')
  const [tenantId, setTenantId] = useState(() => urlParameters.get('tenantId') || '')
  const [traceId, setTraceId] = useState(() => urlParameters.get('traceId') || '')
  const [rangeMinutes, setRangeMinutes] = useState(() => Number(urlParameters.get('rangeMinutes')) || 15)
  const diagnostics = useQuery({
    queryKey: ['vendor-diagnostics', query, service, level, tenantId, traceId, rangeMinutes, fixedFrom, fixedTo],
    queryFn: ({ signal }) => {
      const to = fixedTo ? new Date(fixedTo) : new Date()
      const from = fixedFrom ? new Date(fixedFrom) : new Date(to.getTime() - rangeMinutes * 60_000)
      const parameters = new URLSearchParams({ from: from.toISOString(), to: to.toISOString(), level, limit: '500' })
      if (query) parameters.set('query', query)
      if (service) parameters.set('service', service)
      if (tenantId) parameters.set('tenantId', tenantId)
      if (traceId) parameters.set('traceId', traceId)
      return workspace.api.get<VendorDiagnosticsSnapshot>(`/vendor/diagnostics?${parameters}`, signal)
    },
    refetchInterval: live ? 5_000 : false,
  })
  const inspectTrace = (value?: string) => { if (!value) return; setTraceId(value); setTab('logs'); setLive(false) }
  return <VendorShell pageTitle="Operational Diagnostics"><VendorPage heading="Operational Diagnostics" description="Prioritized error groups and sanitized live logs across Contentverse services" loading={diagnostics.isLoading} error={diagnostics.error?.message} onRefresh={() => void diagnostics.refetch()} refreshing={diagnostics.isFetching}>
    {diagnostics.data && <>
      {!diagnostics.data.configured && <div className="admin-blocked vendor-diagnostics-unavailable"><TerminalSquare size={20} /><div><strong>Diagnostics backend is not configured</strong><p>{diagnostics.data.unavailableReason}</p></div></div>}
      {diagnostics.data.configured && diagnostics.data.unavailableReason && <div className="admin-blocked admin-blocked--error"><XCircle size={20} /><div><strong>Diagnostics backend unavailable</strong><p>{diagnostics.data.unavailableReason}</p></div></div>}
      <div className="vendor-metrics vendor-diagnostics-metrics">
        <Metric icon={ShieldAlert} label="Error groups" value={formatNumber(diagnostics.data.groups.length)} tone={diagnostics.data.groups.length ? 'warning' : 'success'} />
        <Metric icon={XCircle} label="Error events" value={formatNumber(diagnostics.data.errorCount)} tone={diagnostics.data.errorCount ? 'danger' : 'success'} />
        <Metric icon={AlertTriangle} label="Warnings" value={formatNumber(diagnostics.data.warningCount)} tone={diagnostics.data.warningCount ? 'warning' : 'success'} />
        <Metric icon={ServerCog} label="Services reporting" value={formatNumber(diagnostics.data.services.length)} />
      </div>
      <section className="admin-panel vendor-diagnostics">
        <div className="admin-panel__header"><div><h2>Diagnostics explorer</h2><p>Results are bounded to {rangeMinutes < 60 ? `${rangeMinutes} minutes` : `${rangeMinutes / 60} hours`} and contain sanitized operational data.</p></div><button className={`button${live ? ' button--primary' : ''}`} onClick={() => setLive(value => !value)}>{live ? <Pause size={14} /> : <Play size={14} />}{live ? 'Pause live updates' : 'Resume live updates'}</button></div>
        <form className="vendor-diagnostics-filters" onSubmit={event => { event.preventDefault(); setQuery(search.trim()) }}>
          <label className="vendor-diagnostics-search"><Search size={15} /><input value={search} onChange={event => setSearch(event.target.value)} placeholder="Search sanitized messages" aria-label="Search diagnostics" /><button className="button" type="submit">Search</button></label>
          <label><span>Service</span><select value={service} onChange={event => setService(event.target.value)}><option value="">All services</option>{diagnostics.data.services.map(value => <option key={value}>{value}</option>)}</select></label>
          <label><span>Severity</span><select value={level} onChange={event => setLevel(event.target.value as VendorDiagnosticLevel)}><option value="Information">Information and above</option><option value="Warning">Warning and above</option><option value="Error">Error and critical</option><option value="Critical">Critical only</option></select></label>
          <label><span>Time range</span><select value={rangeMinutes} onChange={event => { setRangeMinutes(Number(event.target.value)); setFixedFrom(''); setFixedTo(''); setLive(true) }}><option value={15}>Last 15 minutes</option><option value={60}>Last hour</option><option value={360}>Last 6 hours</option><option value={1440}>Last 24 hours</option></select></label>
          <label><span>Customer tenant</span><input value={tenantId} onChange={event => setTenantId(event.target.value.trim())} placeholder="All customers" /></label>
          <label><span>Trace ID</span><input value={traceId} onChange={event => setTraceId(event.target.value.trim())} placeholder="All traces" /></label>
        </form>
        <div className="vendor-alert-tabs" role="tablist" aria-label="Diagnostics views"><button className={tab === 'issues' ? 'is-active' : ''} onClick={() => setTab('issues')}>Error groups <span>{diagnostics.data.groups.length}</span></button><button className={tab === 'traces' ? 'is-active' : ''} onClick={() => setTab('traces')}>Request traces <span>{diagnostics.data.traces.length}</span></button><button className={tab === 'logs' ? 'is-active' : ''} onClick={() => setTab('logs')}>Live logs <span>{diagnostics.data.entries.length}</span></button></div>
        {tab === 'issues' && <div className="vendor-diagnostic-groups">{diagnostics.data.groups.length ? diagnostics.data.groups.map(group => <article key={group.fingerprint}>
          <div className="vendor-diagnostic-group__icon"><AlertTriangle size={17} /></div><div className="vendor-diagnostic-group__body"><div><strong>{group.title}</strong>{group.stillOccurring && <i className="status status--danger">Still occurring</i>}</div><p>{group.suggestedInvestigation}</p><span>{group.service} · {group.category} · First seen {formatDateTime(group.firstSeenAt)}</span></div>
          <div className="vendor-diagnostic-group__facts"><span><strong>{formatNumber(group.occurrences)}</strong><small>Occurrences</small></span><span><strong>{formatNumber(group.affectedCustomerCount)}</strong><small>Customers</small></span><span><strong>{relativeDateTime(group.lastSeenAt)}</strong><small>Last seen</small></span></div>
          <div className="vendor-diagnostic-group__actions">{group.latestTraceId && <button className="button" onClick={() => inspectTrace(group.latestTraceId)}>Inspect trace</button>}<Link className="button" to="/vendor/incidents">View incidents</Link></div>
        </article>) : <div className="admin-empty"><strong>No matching operational issues</strong><span>Adjust filters or resume live updates to watch for new warning and error events.</span></div>}</div>}
        {tab === 'traces' && <div className="vendor-trace-list">{diagnostics.data.traces.length ? diagnostics.data.traces.map(trace => <article key={trace.traceId}>
          <div className="vendor-trace-list__heading"><i className={`status status--${diagnosticTone(trace.highestLevel)}`}>{trace.failed ? 'Failed' : trace.highestLevel}</i><span><strong>{shortIdentifier(trace.traceId)}</strong><small>{trace.services.join(' → ')}</small></span><span><strong>{trace.durationMilliseconds} ms</strong><small>{trace.eventCount} event{trace.eventCount === 1 ? '' : 's'}</small></span><span><strong>{formatDateTime(trace.startedAt)}</strong><small>{trace.correlationId ? `Correlation ${shortIdentifier(trace.correlationId)}` : 'No correlation ID'}</small></span><button className="button" onClick={() => inspectTrace(trace.traceId)}>Show logs</button></div>
          <div className="vendor-trace-timeline">{trace.timeline.map((event, index) => <div key={`${event.timestamp}-${index}`}><i className={`is-${diagnosticTone(event.level)}`} /><span><strong>{event.service}</strong><small>{formatDateTime(event.timestamp)} · +{Math.max(0, new Date(event.timestamp).getTime() - new Date(trace.startedAt).getTime())} ms</small><p>{event.message}</p></span></div>)}</div>
        </article>) : <div className="admin-empty"><strong>No request traces found</strong><span>Trace timelines appear when services include a trace ID in their structured logs.</span></div>}</div>}
        {tab === 'logs' && <div className="vendor-log-table"><div className="vendor-log-table__head"><span>Time</span><span>Level</span><span>Service</span><span>Message</span><span>Context</span></div>{diagnostics.data.entries.length ? diagnostics.data.entries.map((entry, index) => <div key={`${entry.timestamp}-${index}`}><span>{formatDateTime(entry.timestamp)}</span><span><i className={`status status--${diagnosticTone(entry.level)}`}>{entry.level}</i></span><span><strong>{entry.service}</strong><small>{entry.instance || entry.environment || 'Default instance'}</small></span><span><strong>{entry.message}</strong><small>{entry.category}</small></span><span>{entry.tenantId && <small>Tenant: {entry.tenantId}</small>}{entry.traceId && <button onClick={() => inspectTrace(entry.traceId)}>Trace: {shortIdentifier(entry.traceId)}</button>}{entry.correlationId && <small>Correlation: {shortIdentifier(entry.correlationId)}</small>}</span></div>) : <div className="admin-empty"><strong>No matching log events</strong><span>The view refreshes every five seconds while live updates are enabled.</span></div>}</div>}
        <footer className="vendor-diagnostics-footer"><span>{live ? 'Live updates every 5 seconds' : 'Live updates paused'} · {diagnostics.data.backend}</span><span>Passwords, tokens, connection strings, and oversized messages are masked by the Contentverse API.</span></footer>
      </section>
    </>}
  </VendorPage></VendorShell>
}

export function VendorUsersPage() {
  const workspace = useWorkspace()
  const queryClient = useQueryClient()
  const [dialogOpen, setDialogOpen] = useState(false)
  const [selected, setSelected] = useState<VendorUser>()
  const users = useQuery({ queryKey: ['vendor-users'], queryFn: ({ signal }) => workspace.api.get<VendorUser[]>('/vendor/users', signal) })
  const save = useMutation({
    mutationFn: (value: { user?: VendorUser; email: string; displayName: string; role: VendorUserRole; status: VendorUserStatus }) => value.user
      ? workspace.api.putJson<VendorUser>(`/vendor/users/${value.user.vendorUserId}`, { role: value.role, status: value.status, version: value.user.version })
      : workspace.api.postJson<VendorUser>('/vendor/users', { email: value.email, displayName: value.displayName, role: value.role }),
    onSuccess: async () => {
      setDialogOpen(false)
      setSelected(undefined)
      await Promise.all([queryClient.invalidateQueries({ queryKey: ['vendor-users'] }), queryClient.invalidateQueries({ queryKey: ['vendor-access'] })])
    },
  })
  const active = users.data?.filter(user => user.status === 'Active').length || 0
  const administrators = users.data?.filter(user => user.status === 'Active' && user.role === 'Administrator').length || 0
  const pending = users.data?.filter(user => !user.providerSubject).length || 0
  return <VendorShell pageTitle="Vendor Users"><VendorPage heading="Vendor Users" description="Manage who can access the vendor control center and apply least-privilege roles" loading={users.isLoading} error={users.error?.message} onRefresh={() => void users.refetch()} refreshing={users.isFetching}>
    <div className="vendor-metrics vendor-user-summary">
      <Metric icon={UserCheck} label="Active users" value={formatNumber(active)} tone="success" />
      <Metric icon={ShieldCheck} label="Administrators" value={formatNumber(administrators)} />
      <Metric icon={UsersRound} label="Awaiting first sign-in" value={formatNumber(pending)} tone={pending ? 'info' : undefined} />
      <button className="button button--primary" onClick={() => { setSelected(undefined); setDialogOpen(true) }}><Plus size={15} />Add vendor user</button>
    </div>
    <section className="admin-panel vendor-users-panel">
      <div className="admin-panel__header"><div><h2>Vendor access directory</h2><p>Access activates when the user signs in with the verified email below.</p></div></div>
      <div className="vendor-users-table">
        <div className="vendor-users-table__head"><span>User</span><span>Role</span><span>Identity</span><span>Last sign-in</span><span>Status</span><span /></div>
        {users.data?.length ? users.data.map(user => <div key={user.vendorUserId}>
          <span><i className="avatar">{initials(user.displayName)}</i><span><strong>{user.displayName}</strong><small>{user.email}</small></span></span>
          <span><strong>{user.role}</strong><small>{roleDescription(user.role)}</small></span>
          <span><strong>{user.providerSubject ? 'Connected' : 'Pending'}</strong><small>{user.providerSubject ? 'Verified identity linked' : 'Links at first sign-in'}</small></span>
          <span>{user.lastSignedInAt ? formatDateTime(user.lastSignedInAt) : 'Not yet'}</span>
          <span><i className={`status status--${user.status === 'Active' ? 'success' : 'warning'}`}>{user.status}</i></span>
          <span><button className="button" onClick={() => { setSelected(user); setDialogOpen(true) }}>Manage</button></span>
        </div>) : <div className="admin-empty"><strong>No vendor users</strong><span>Add the first internal user to begin delegated administration.</span></div>}
      </div>
    </section>
    <VendorUserDialog open={dialogOpen} user={selected} saving={save.isPending} error={save.error?.message} onOpenChange={open => { setDialogOpen(open); if (!open) { setSelected(undefined); save.reset() } }} onSave={value => save.mutate(value)} />
  </VendorPage></VendorShell>
}

function VendorUserDialog({ open, user, saving, error, onOpenChange, onSave }: { open: boolean; user?: VendorUser; saving: boolean; error?: string; onOpenChange: (open: boolean) => void; onSave: (value: { user?: VendorUser; email: string; displayName: string; role: VendorUserRole; status: VendorUserStatus }) => void }) {
  const [email, setEmail] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [role, setRole] = useState<VendorUserRole>('Viewer')
  const [status, setStatus] = useState<VendorUserStatus>('Active')
  useEffect(() => {
    if (!open) return
    setEmail(user?.email || '')
    setDisplayName(user?.displayName || '')
    setRole(user?.role || 'Viewer')
    setStatus(user?.status || 'Active')
  }, [open, user])
  return <Dialog.Root open={open} onOpenChange={onOpenChange}><Dialog.Portal><Dialog.Overlay className="dialog-overlay" /><Dialog.Content className="dialog saas-dialog vendor-user-dialog">
    <div className="dialog__title-row"><div><Dialog.Title>{user ? 'Manage vendor user' : 'Add vendor user'}</Dialog.Title><Dialog.Description className="dialog__description">{user ? 'Change this person’s control-center role or suspend their access.' : 'The email must match a verified Keycloak email at first sign-in.'}</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
    <div className="vendor-user-form">
      <label className="field"><span>Email address</span><input type="email" value={email} disabled={Boolean(user)} onChange={event => setEmail(event.target.value)} placeholder="name@company.com" /></label>
      <label className="field"><span>Display name</span><input value={displayName} disabled={Boolean(user)} onChange={event => setDisplayName(event.target.value)} placeholder="Full name" /></label>
      <label className="field"><span>Vendor role</span><select value={role} onChange={event => setRole(event.target.value as VendorUserRole)}><option value="Viewer">Viewer — dashboards and customers</option><option value="Support">Support — includes operational monitoring</option><option value="Administrator">Administrator — includes vendor-user management</option></select></label>
      {user && <label className="field"><span>Access status</span><select value={status} onChange={event => setStatus(event.target.value as VendorUserStatus)}><option value="Active">Active</option><option value="Suspended">Suspended</option></select></label>}
      {error && <div className="admin-blocked admin-blocked--error vendor-user-form__error"><UserX size={18} /><div><strong>Vendor user could not be saved</strong><p>{error}</p></div></div>}
    </div>
    <div className="dialog__actions"><Dialog.Close asChild><button className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving || !email.includes('@') || !displayName.trim()} onClick={() => onSave({ user, email: email.trim(), displayName: displayName.trim(), role, status })}>{saving ? 'Saving...' : user ? 'Save changes' : 'Add vendor user'}</button></div>
  </Dialog.Content></Dialog.Portal></Dialog.Root>
}

export function VendorHealthPage() {
  const workspace = useWorkspace()
  const health = useQuery({ queryKey: ['vendor-health'], queryFn: ({ signal }) => workspace.api.get<VendorPlatformHealth>('/vendor/platform-health', signal) })
  return <VendorShell pageTitle="Platform Health"><VendorPage heading="Platform Health" description="Cross-tenant workload exceptions and customers requiring operational attention" loading={health.isLoading} error={health.error?.message} onRefresh={() => void health.refetch()} refreshing={health.isFetching}>
    {health.data && <>
      <div className="vendor-metrics vendor-health-metrics">
        <Metric icon={CheckCircle2} label="Healthy customers" value={formatNumber(health.data.healthyCustomers)} tone="success" />
        <Metric icon={AlertTriangle} label="Need attention" value={formatNumber(health.data.attentionCustomers)} tone="warning" />
        <Metric icon={XCircle} label="Critical customers" value={formatNumber(health.data.criticalCustomers)} tone={health.data.criticalCustomers ? 'danger' : 'success'} />
        <Metric icon={Archive} label="Failed document jobs" value={formatNumber(health.data.failedDocumentJobs)} tone={health.data.failedDocumentJobs ? 'warning' : 'success'} />
        <Metric icon={Workflow} label="Workflow failures" value={formatNumber(health.data.failedWorkflows)} tone={health.data.failedWorkflows ? 'warning' : 'success'} />
        <Metric icon={Gauge} label="Capture exceptions" value={formatNumber(health.data.captureExceptions)} tone={health.data.captureExceptions ? 'warning' : 'success'} />
        <Metric icon={Activity} label="Integration exceptions" value={formatNumber(health.data.integrationExceptions)} tone={health.data.integrationExceptions ? 'warning' : 'success'} />
        <Metric icon={HeartPulse} label="Oldest outstanding" value={health.data.oldestOutstandingAt ? relativeDate(health.data.oldestOutstandingAt) : 'None'} />
      </div>
      <CustomerPanel title="Affected customers" description="Organizations with commercial, activity, capacity, or processing warnings" customers={health.data.affectedCustomers} empty="All customer workloads are healthy." />
    </>}
  </VendorPage></VendorShell>
}

function VendorPage({ heading, description, loading, error, onRefresh, refreshing, children }: { heading: string; description: string; loading: boolean; error?: string; onRefresh: () => void; refreshing: boolean; children: ReactNode }) {
  return <section className="access-page vendor-page"><div className="page-heading access-page__heading"><div><h1>{heading}</h1><p>{description}</p></div><button className="button" onClick={onRefresh} disabled={refreshing}><RefreshCw size={16} className={refreshing ? 'spin' : ''} />Refresh</button></div>{loading ? <div className="admin-loading admin-loading--page">Loading vendor information...</div> : error ? <div className="admin-blocked admin-blocked--error"><span><XCircle size={22} /></span><div><strong>Vendor information could not be loaded</strong><p>{error}</p></div></div> : children}</section>
}

function Metric({ icon: Icon, label, value, detail, tone }: { icon: typeof Building2; label: string; value: string; detail?: string; tone?: 'success' | 'warning' | 'danger' | 'info' }) { return <div className={tone ? `is-${tone}` : ''}><i><Icon size={17} /></i><small>{label}</small><strong>{value}</strong>{detail && <em>{detail}</em>}</div> }
function CustomerPanel({ title, description, customers, empty }: { title: string; description: string; customers: VendorCustomerSummary[]; empty: string }) { return <section className="admin-panel vendor-customer-panel"><div className="admin-panel__header"><div><h2>{title}</h2><p>{description}</p></div><Link className="button" to="/vendor/customers">View all</Link></div>{customers.length ? <CustomerTable customers={customers} compact /> : <div className="admin-empty"><strong>{empty}</strong><span>Monitoring refreshes automatically as customer activity is recorded.</span></div>}</section> }
function CustomerTable({ customers, compact = false }: { customers: VendorCustomerSummary[]; compact?: boolean }) { const navigate = useNavigate(); return <div className={`vendor-customer-table${compact ? ' vendor-customer-table--compact' : ''}`}><div className="vendor-customer-table__head"><span>Customer</span><span>Subscription</span><span>Seats</span><span>Usage</span><span>Last activity</span><span>Health</span></div>{customers.length ? customers.map(customer => <button key={customer.tenantId} onClick={() => navigate(`/vendor/customers/${encodeURIComponent(customer.tenantId)}`)}><span><strong>{customer.displayName}</strong><small>{customer.tenantId}</small></span><span><strong>{customer.planName || 'Setup'}</strong><small>{splitWords(customer.subscriptionStatus)}</small></span><span><strong>{customer.assignedSeats} / {customer.purchasedSeats}</strong><small>{percentage(customer.assignedSeats, customer.purchasedSeats)} utilized</small></span><span><strong>{formatNumber(customer.documentCount)} documents</strong><small>{formatBytes(customer.storageBytes)}</small></span><span><strong>{relativeDate(customer.lastActivityAt)}</strong><small>{customer.activeUsers30Days} active users</small></span><span><HealthStatus value={customer.health} /></span></button>) : <div className="admin-empty"><strong>No matching customers</strong><span>Try a different search or filter.</span></div>}</div> }
function HealthStatus({ value }: { value: VendorCustomerHealth }) { const css = value === 'Healthy' ? 'success' : value === 'Attention' ? 'warning' : 'danger'; return <i className={`status status--${css}`}>{value}</i> }
function ServiceStatus({ value }: { value: VendorServiceStatus }) { return <i className={`status status--${serviceTone(value)}`}>{value}</i> }
function IncidentSeverity({ value }: { value: VendorIncidentSeverity }) { const css = value === 'Critical' ? 'danger' : value === 'High' || value === 'Warning' ? 'warning' : 'neutral'; return <i className={`status status--${css}`}>{value}</i> }
function FeatureUsageStatus({ value }: { value: VendorFeatureCustomerUsageStatus }) { const css = value === 'Active' ? 'success' : value === 'Declining' ? 'warning' : 'neutral'; return <i className={`status status--${css}`}>{value}</i> }
function RiskStatus({ level, score }: { level: VendorCustomerRiskLevel; score: number }) { const css = level === 'Critical' ? 'danger' : level === 'Attention' ? 'warning' : 'success'; return <span className="vendor-risk-status"><i className={`status status--${css}`}>{level === 'Attention' ? 'Needs attention' : level}</i><small>{score} / 100</small></span> }
function RevenueState({ value }: { value: VendorRevenueCustomerState }) { const css = value === 'Active' ? 'success' : value === 'PastDue' ? 'danger' : value === 'Trialing' ? 'info' : value === 'Cancelling' || value === 'Unpriced' ? 'warning' : 'neutral'; return <i className={`status status--${css}`}>{splitWords(value)}</i> }
function CapacityUrgency({ value }: { value: VendorCapacityUrgency }) { const css = value === 'Immediate' ? 'danger' : value !== 'Monitor' ? 'warning' : 'success'; return <i className={`status status--${css}`}>{splitWords(value).replace('Within', 'Within ')}</i> }
function CapacityHorizon({ label, seats, documents, storage }: { label: string; seats: number; documents: number; storage: number }) { return <div><small>{label}</small><strong>{formatNumber(seats)} seats</strong><span>{formatNumber(documents)} documents</span><span>{formatBytes(storage)} storage</span></div> }
function PanelHeading({ icon: Icon, title, description }: { icon: typeof Building2; title: string; description: string }) { return <div className="admin-panel__header"><div className="vendor-panel-title"><span><Icon size={16} /></span><div><h2>{title}</h2><p>{description}</p></div></div></div> }
function DefinitionRows({ rows }: { rows: [string, string][] }) { return <dl className="vendor-definition-rows">{rows.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl> }
function formatNumber(value: number) { return new Intl.NumberFormat().format(value) }
function formatBytes(value: number) { if (!value) return '0 B'; const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB']; const index = Math.min(Math.floor(Math.log(value) / Math.log(1024)), units.length - 1); return `${(value / 1024 ** index).toFixed(index > 1 ? 1 : 0)} ${units[index]}` }
function formatDate(value: string) { return new Date(value).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) }
function formatDateTime(value: string) { return new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) }
function relativeDate(value: string) { const days = Math.floor((Date.now() - new Date(value).getTime()) / 86_400_000); return days <= 0 ? 'Today' : days === 1 ? 'Yesterday' : days < 30 ? `${days} days ago` : formatDate(value) }
function relativeDateTime(value: string) { const seconds = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 1000)); return seconds < 60 ? `${seconds}s ago` : seconds < 3600 ? `${Math.floor(seconds / 60)}m ago` : seconds < 86400 ? `${Math.floor(seconds / 3600)}h ago` : relativeDate(value) }
function percentage(value: number, total: number) { return total ? `${Math.round(value / total * 100)}%` : '0%' }
function splitWords(value: string) { return value.replace(/([a-z])([A-Z])/g, '$1 $2') }
function period(start?: string, end?: string) { return start ? `${formatDate(start)} – ${end ? formatDate(end) : 'Ongoing'}` : 'Not available' }
function initials(name: string) { return name.split(/\s+/).filter(Boolean).slice(0, 2).map(value => value[0].toUpperCase()).join('') || 'CV' }
function roleDescription(role: VendorUserRole) { return role === 'Administrator' ? 'Users and all monitoring' : role === 'Support' ? 'Customers and operations' : 'Read-only customer views' }
function serviceTone(status: VendorServiceStatus) { return status === 'Healthy' ? 'success' : status === 'Degraded' ? 'warning' : status === 'Down' ? 'danger' : 'neutral' }
function diagnosticTone(level: VendorDiagnosticLevel) { return level === 'Critical' || level === 'Error' ? 'danger' : level === 'Warning' ? 'warning' : 'info' }
function shortIdentifier(value: string) { return value.length <= 16 ? value : `${value.slice(0, 8)}…${value.slice(-6)}` }
function incidentDiagnosticsLink(value: VendorIncidentDetail) { const from = new Date(new Date(value.incident.openedAt).getTime() - 5 * 60_000); const end = new Date(value.incident.resolvedAt || value.incident.lastObservedAt); const to = new Date(Math.min(Date.now(), end.getTime() + 5 * 60_000)); return `/vendor/diagnostics?service=${encodeURIComponent(value.incident.sourceType === 'Service' ? value.incident.sourceKey : '')}&from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}` }
function localDateTime(value: Date) { const offset = value.getTimezoneOffset() * 60_000; return new Date(value.getTime() - offset).toISOString().slice(0, 16) }
function uptimeSeries(points: VendorIncidentPageModel['uptime']) { const byDay = new Map(points.map(point => [point.day, point])); const now = new Date(); const today = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate())); return Array.from({ length: 30 }, (_, index) => { const day = new Date(today); day.setUTCDate(today.getUTCDate() - (29 - index)); const key = day.toISOString().slice(0, 10); const point = byDay.get(key); return point ? { ...point, observed: true } : { day: key, availabilityPercent: 0, healthySamples: 0, totalSamples: 0, incidentCount: 0, observed: false } }) }
function availabilityTone(value: number) { return value >= 99 ? 'is-healthy' : value >= 95 ? 'is-warning' : 'is-danger' }
function formatDay(value: string) { return new Date(`${value}T00:00:00Z`).toLocaleDateString(undefined, { month: 'short', day: 'numeric', timeZone: 'UTC' }) }
function trendLabel(value: number) { if (!value) return 'No change vs previous 30 days'; return `${value > 0 ? '+' : ''}${value}% vs previous 30 days` }
function featureTrendSeries(points: VendorFeatureUsageDashboard['trend']) { const byDay = new Map(points.map(point => [point.day, point])); const now = new Date(); const today = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate())); return Array.from({ length: 30 }, (_, index) => { const day = new Date(today); day.setUTCDate(today.getUTCDate() - (29 - index)); const key = day.toISOString().slice(0, 10); return byDay.get(key) || { day: key, activityCount: 0, activeCustomers: 0 } }) }
function riskTrendSeries(points: VendorCustomerRiskPageModel['trend']) { const byDay = new Map(points.map(point => [point.day, point])); const now = new Date(); const today = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate())); return Array.from({ length: 30 }, (_, index) => { const day = new Date(today); day.setUTCDate(today.getUTCDate() - (29 - index)); const key = day.toISOString().slice(0, 10); return byDay.get(key) || { day: key, healthyCustomers: 0, attentionCustomers: 0, criticalCustomers: 0, averageRiskScore: 0 } }) }
function revenueTrendSeries(points: VendorRevenuePageModel['trend']) { const byDay = new Map(points.map(point => [point.day, point])); const now = new Date(); const today = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate())); return Array.from({ length: 30 }, (_, index) => { const day = new Date(today); day.setUTCDate(today.getUTCDate() - (29 - index)); const key = day.toISOString().slice(0, 10); return byDay.get(key) || { day: key, projectedMrrMinor: 0, revenueAtRiskMrrMinor: 0, activeSubscriptions: 0, trialingSubscriptions: 0 } }) }
function formatMoney(minor: number, currency: string) { return new Intl.NumberFormat(undefined, { style: 'currency', currency, maximumFractionDigits: 0 }).format(minor / 100) }
