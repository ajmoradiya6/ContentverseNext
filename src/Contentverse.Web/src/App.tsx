import { LoaderCircle } from 'lucide-react'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { BrowserRouter, Navigate, Route, Routes, useNavigate, useSearchParams } from 'react-router-dom'
import { useAuth } from './auth/auth-context'
import { getPendingInvitation } from './auth/pending-invitation'
import { canViewAdministration, canViewForms, isTenantAdministrator } from './authorization'
import { Brand } from './components/Brand'
import { ContextSetupDialog } from './components/ContextSetupDialog'
import { ConfigurationPage } from './pages/ConfigurationPage'
import { DocumentTypesPage } from './pages/DocumentTypesPage'
import { useWorkspace } from './workspace/workspace-context'
import { AssistantProvider } from './assistant/assistant-context'

const DocumentsPage = lazy(async () => {
  const module = await import('./pages/DocumentsPage')
  return { default: module.DocumentsPage }
})

const DocumentViewerPage = lazy(async () => {
  const module = await import('./pages/DocumentViewerPage')
  return { default: module.DocumentViewerPage }
})

const AccessAdministrationPage = lazy(async () => {
  const module = await import('./pages/AccessAdministrationPage')
  return { default: module.AccessAdministrationPage }
})

const RepositoryPermissionsPage = lazy(async () => ({ default: (await import('./pages/RepositoryPermissionsPage')).RepositoryPermissionsPage }))
const AccessApprovalsPage = lazy(async () => ({ default: (await import('./pages/AccessApprovalsPage')).AccessApprovalsPage }))

const SaasOnboardingPage = lazy(async () => {
  const module = await import('./pages/SaasOnboardingPage')
  return { default: module.SaasOnboardingPage }
})

const SaasBillingPage = lazy(async () => {
  const module = await import('./pages/SaasBillingPage')
  return { default: module.SaasBillingPage }
})

const OrganizationSettingsPage = lazy(async () => {
  const module = await import('./pages/OrganizationSettingsPage')
  return { default: module.OrganizationSettingsPage }
})

const InvitationPage = lazy(async () => {
  const module = await import('./pages/InvitationPage')
  return { default: module.InvitationPage }
})
const RoomsPage = lazy(async () => ({ default: (await import('./pages/RoomsPage')).RoomsPage }))
const AuditTrailPage = lazy(async () => ({ default: (await import('./pages/AuditTrailPage')).AuditTrailPage }))
const WorkflowsPage = lazy(async () => ({ default: (await import('./pages/WorkflowsPage')).WorkflowsPage }))
const MyTasksPage = lazy(async () => ({ default: (await import('./pages/MyTasksPage')).MyTasksPage }))
const NotificationsPage = lazy(async () => ({ default: (await import('./pages/NotificationsPage')).NotificationsPage }))
const AdvancedSearchPage = lazy(async () => ({ default: (await import('./pages/AdvancedSearchPage')).AdvancedSearchPage }))
const WorkflowRuntimePage = lazy(async () => ({ default: (await import('./pages/WorkflowRuntimePage')).WorkflowRuntimePage }))
const ThumbnailOperationsPage = lazy(async () => ({ default: (await import('./pages/ThumbnailOperationsPage')).ThumbnailOperationsPage }))
const CapturePage = lazy(async () => ({ default: (await import('./pages/CapturePage')).CapturePage }))
const ProcessingJobsPage = lazy(async () => ({ default: (await import('./pages/ProcessingJobsPage')).ProcessingJobsPage }))
const CloudImportPage = lazy(async () => ({ default: (await import('./pages/CloudImportPage')).CloudImportPage }))
const IntegrationsPage = lazy(async () => ({ default: (await import('./pages/IntegrationsPage')).IntegrationsPage }))
const MarketplacePage = lazy(async () => ({ default: (await import('./pages/MarketplacePage')).MarketplacePage }))
const FormsPage = lazy(async () => ({ default: (await import('./pages/FormsPage')).FormsPage }))
const PublicFormPage = lazy(async () => ({ default: (await import('./pages/PublicFormPage')).PublicFormPage }))
const ExternalWorkflowRequestPage = lazy(async () => ({ default: (await import('./pages/ExternalWorkflowRequestPage')).ExternalWorkflowRequestPage }))
const VendorDashboardPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorDashboardPage }))
const VendorCredentialEncryptionPage = lazy(async () => ({ default: (await import('./vendor/VendorCredentialEncryptionPage')).VendorCredentialEncryptionPage }))
const VendorCustomersPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorCustomersPage }))
const VendorCustomerPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorCustomerPage }))
const VendorHealthPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorHealthPage }))
const VendorUsersPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorUsersPage }))
const VendorAiProviderPage = lazy(() => import('./vendor/VendorAiProviderPage'))
const VendorServicesPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorServicesPage }))
const VendorIncidentsPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorIncidentsPage }))
const VendorIncidentPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorIncidentPage }))
const VendorFeatureUsagePage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorFeatureUsagePage }))
const VendorFeatureUsageDetailPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorFeatureUsageDetailPage }))
const VendorCustomerRiskPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorCustomerRiskPage }))
const VendorRevenuePage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorRevenuePage }))
const VendorCapacityPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorCapacityPage }))
const VendorAlertsPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorAlertsPage }))
const VendorDiagnosticsPage = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorDiagnosticsPage }))
const VendorAccessRoute = lazy(async () => ({ default: (await import('./vendor/VendorPages')).VendorAccessRoute }))

function App() {
  return <BrowserRouter><AssistantProvider><AppRoutes /></AssistantProvider></BrowserRouter>
}

function AppRoutes() {
  const auth = useAuth()
  const workspace = useWorkspace()
  const navigate = useNavigate()
  const isSaas = workspace.deploymentMode === 'Saas'

  useEffect(() => {
    if (!auth.user || window.location.pathname.startsWith('/invite/')) return
    const pendingInvitation = getPendingInvitation()
    if (pendingInvitation) navigate(pendingInvitation, { replace: true })
  }, [auth.user, navigate])

  if (auth.loading) return <div className="startup"><LoaderCircle className="spin" size={24} /><span>Starting Contentverse Next</span></div>

  return (
    <Suspense fallback={<div className="startup"><LoaderCircle className="spin" size={24} /><span>Loading workspace</span></div>}>
      <Routes>
        <Route path="/invite/:token" element={<InvitationPage />} />
        <Route path="/f/:key" element={<PublicFormPage />} />
        <Route path="/fi/:invitationToken" element={<PublicFormPage />} />
        <Route path="/external-request/:capability" element={<ExternalWorkflowRequestPage />} />
        {auth.enabled && !auth.user
          ? <Route path="*" element={<SignIn />} />
          : <>
              <Route path="/vendor" element={<VendorAccessRoute><VendorDashboardPage /></VendorAccessRoute>} />
              <Route path="/vendor/security/credential-encryption" element={<VendorAccessRoute><VendorCredentialEncryptionPage /></VendorAccessRoute>} />
              <Route path="/vendor/customers" element={<VendorAccessRoute><VendorCustomersPage /></VendorAccessRoute>} />
              <Route path="/vendor/customers/:tenantId" element={<VendorAccessRoute><VendorCustomerPage /></VendorAccessRoute>} />
              <Route path="/vendor/health" element={<VendorAccessRoute><VendorHealthPage /></VendorAccessRoute>} />
              <Route path="/vendor/users" element={<VendorAccessRoute><VendorUsersPage /></VendorAccessRoute>} />
               <Route path="/vendor/ai-provider" element={<VendorAccessRoute><VendorAiProviderPage /></VendorAccessRoute>} />
               <Route path="/vendor/services" element={<VendorAccessRoute><VendorServicesPage /></VendorAccessRoute>} />
               <Route path="/vendor/incidents" element={<VendorAccessRoute><VendorIncidentsPage /></VendorAccessRoute>} />
               <Route path="/vendor/incidents/:incidentId" element={<VendorAccessRoute><VendorIncidentPage /></VendorAccessRoute>} />
               <Route path="/vendor/feature-usage" element={<VendorAccessRoute><VendorFeatureUsagePage /></VendorAccessRoute>} />
               <Route path="/vendor/feature-usage/:featureCode" element={<VendorAccessRoute><VendorFeatureUsageDetailPage /></VendorAccessRoute>} />
               <Route path="/vendor/customer-risk" element={<VendorAccessRoute><VendorCustomerRiskPage /></VendorAccessRoute>} />
               <Route path="/vendor/revenue" element={<VendorAccessRoute><VendorRevenuePage /></VendorAccessRoute>} />
               <Route path="/vendor/capacity" element={<VendorAccessRoute><VendorCapacityPage /></VendorAccessRoute>} />
               <Route path="/vendor/alerts" element={<VendorAccessRoute><VendorAlertsPage /></VendorAccessRoute>} />
               <Route path="/vendor/diagnostics" element={<VendorAccessRoute><VendorDiagnosticsPage /></VendorAccessRoute>} />
              <Route path="/organizations" element={isSaas ? <SaasOnboardingPage /> : <Navigate to="/documents" replace />} />
              <Route path="/documents" element={workspace.selection || !isSaas ? <DocumentsPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/tasks" element={workspace.selection || !isSaas ? <MyTasksPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/notifications" element={workspace.selection || !isSaas ? <NotificationsPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/access-approvals" element={workspace.selection || !isSaas ? <AccessApprovalsPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/advanced-search" element={workspace.selection || !isSaas ? <AdvancedSearchPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/capture" element={workspace.selection || !isSaas ? <CapturePage /> : <Navigate to="/organizations" replace />} />
              <Route path="/processing-jobs" element={workspace.selection || !isSaas ? <ProcessingJobsPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/cloud-import" element={workspace.selection || !isSaas ? <CloudImportPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/forms" element={<FormsRoute><FormsPage /></FormsRoute>} />
              <Route path="/forms/new" element={<FormsRoute manage><FormsPage /></FormsRoute>} />
              <Route path="/forms/:formId" element={<FormsRoute><FormsPage /></FormsRoute>} />
              <Route path="/forms/:formId/design" element={<FormsRoute manage><FormsPage /></FormsRoute>} />
              <Route path="/capture-inbox" element={workspace.selection || !isSaas ? <Navigate to="/capture?filter=Staged" replace /> : <Navigate to="/organizations" replace />} />
              <Route path="/viewer/:documentId" element={workspace.selection || !isSaas ? <DocumentViewerPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/viewer/:documentId/standalone" element={<StandaloneViewerRoute />} />
              <Route path="/administration/access" element={<AdministrationRoute><AccessAdministrationPage /></AdministrationRoute>} />
              <Route path="/administration/permissions" element={<AdministrationRoute><RepositoryPermissionsPage /></AdministrationRoute>} />
              <Route path="/administration/organization" element={<AdministrationRoute><OrganizationSettingsPage /></AdministrationRoute>} />
              <Route path="/administration/members" element={<AdministrationRoute><AccessAdministrationPage /></AdministrationRoute>} />
              <Route path="/administration/billing" element={<AdministrationRoute><SaasBillingPage /></AdministrationRoute>} />
              <Route path="/administration/rooms" element={<AdministrationRoute><RoomsPage /></AdministrationRoute>} />
              <Route path="/administration/configuration" element={<AdministrationRoute tenantAdminOnly><ConfigurationPage /></AdministrationRoute>} />
              <Route path="/administration/configuration/room-access" element={<AdministrationRoute tenantAdminOnly><RepositoryPermissionsPage initialView="rooms" /></AdministrationRoute>} />
              <Route path="/administration/integrations" element={<AdministrationRoute tenantAdminOnly><IntegrationsPage /></AdministrationRoute>} />
              <Route path="/administration/marketplace" element={<AdministrationRoute tenantAdminOnly><MarketplacePage /></AdministrationRoute>} />
              <Route path="/administration/configuration/document-types" element={<AdministrationRoute tenantAdminOnly><DocumentTypesPage /></AdministrationRoute>} />
              <Route path="/administration/configuration/workflows" element={<AdministrationRoute tenantAdminOnly><WorkflowsPage /></AdministrationRoute>} />
              <Route path="/administration/configuration/workflow-runtime" element={<AdministrationRoute tenantAdminOnly><WorkflowRuntimePage /></AdministrationRoute>} />
              <Route path="/administration/configuration/thumbnail-processing" element={<AdministrationRoute tenantAdminOnly><ThumbnailOperationsPage /></AdministrationRoute>} />
              <Route path="/administration/document-types" element={<Navigate to="/administration/configuration/document-types" replace />} />
              <Route path="/administration/audit" element={<AdministrationRoute><AuditTrailPage /></AdministrationRoute>} />
              <Route path="*" element={<Navigate to={workspace.selection || !isSaas ? '/documents' : '/organizations'} replace />} />
            </>}
      </Routes>
      {auth.user && !isSaas && !workspace.selection && window.location.pathname !== '/organizations'
        && !window.location.pathname.startsWith('/invite/')
        && <ContextSetupDialog />}
    </Suspense>
  )
}

function StandaloneViewerRoute() {
  const workspace = useWorkspace()
  const [searchParams] = useSearchParams()
  const tenantId = searchParams.get('tenantId') || undefined
  const tenantName = searchParams.get('tenantName') || tenantId
  const roomId = searchParams.get('roomId') || undefined
  const requestedSelection = tenantId && tenantName
    ? { tenantId, tenantName, roomId }
    : undefined
  const selectionMatches = !requestedSelection
    || (
      workspace.selection?.tenantId === requestedSelection.tenantId
      && workspace.selection?.roomId === requestedSelection.roomId
    )

  useEffect(() => {
    if (requestedSelection && !selectionMatches) {
      workspace.setSelection(requestedSelection)
    }
  }, [requestedSelection, selectionMatches, workspace])

  if (!selectionMatches) {
    return (
      <div className="startup">
        <LoaderCircle className="spin" size={24} />
        <span>Opening secure document viewer</span>
      </div>
    )
  }

  if (!workspace.selection && workspace.deploymentMode === 'Saas') {
    return <Navigate to="/organizations" replace />
  }

  return <DocumentViewerPage standalone />
}

function AdministrationRoute({ children, tenantAdminOnly = false }: { children: ReactNode; tenantAdminOnly?: boolean }) {
  const workspace = useWorkspace()
  if (workspace.loading) {
    return <div className="startup"><LoaderCircle className="spin" size={24} /><span>Checking administration access</span></div>
  }
  if (!workspace.selection) {
    return <Navigate to={workspace.deploymentMode === 'Saas' ? '/organizations' : '/documents'} replace />
  }
  const canAdminister = tenantAdminOnly
    ? isTenantAdministrator(workspace.bootstrap?.user)
    : workspace.bootstrap?.administrationExperience === 'Saas'
      ? isTenantAdministrator(workspace.bootstrap.user)
      : canViewAdministration(workspace.bootstrap?.user)
  if (!canAdminister) {
    return <Navigate to="/documents" replace />
  }
  return children
}

function FormsRoute({ children, manage = false }: { children: ReactNode; manage?: boolean }) {
  const workspace = useWorkspace()
  if (workspace.loading) return <div className="startup"><LoaderCircle className="spin" size={24} /><span>Checking Forms access</span></div>
  if (!workspace.selection) return <Navigate to={workspace.deploymentMode === 'Saas' ? '/organizations' : '/documents'} replace />
  const user = workspace.bootstrap?.user
  if (!canViewForms(user) || (manage && !isTenantAdministrator(user) && !user?.permissions.includes('forms.manage'))) return <Navigate to="/documents" replace />
  return children
}

function SignIn() {
  const auth = useAuth()
  const started = useRef(false)
  const [failed, setFailed] = useState(false)
  const returnUrl = `${window.location.pathname}${window.location.search}${window.location.hash}`
  const failure = auth.error || (failed ? 'Contentverse could not reach the identity service.' : undefined)

  useEffect(() => {
    if (started.current || auth.error || auth.signedOut) return
    started.current = true
    void auth.signIn(returnUrl).catch(() => setFailed(true))
  }, [auth, returnUrl])

  const retry = () => {
    setFailed(false)
    started.current = true
    void auth.signIn(returnUrl).catch(() => {
      started.current = false
      setFailed(true)
    })
  }

  return (
    <main className="sign-in">
      <section>
        <Brand />
        <div>
          <h1>{auth.signedOut ? 'You are signed out' : failure ? 'Sign-in service unavailable' : 'Opening secure sign in'}</h1>
          <p>{auth.signedOut ? 'Sign in again when you are ready.' : failure || 'Preparing your Contentverse workspace.'}</p>
        </div>
        {failure || auth.signedOut
          ? <button className="button button--primary button--full" onClick={retry}>{auth.signedOut ? 'Sign in' : 'Try again'}</button>
          : <LoaderCircle className="spin sign-in__loader" size={22} aria-label="Loading" />}
      </section>
    </main>
  )
}

export default App
