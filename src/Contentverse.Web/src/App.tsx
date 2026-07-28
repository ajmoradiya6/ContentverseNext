import { LoaderCircle } from 'lucide-react'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { BrowserRouter, Navigate, Route, Routes, useNavigate } from 'react-router-dom'
import { useAuth } from './auth/auth-context'
import { getPendingInvitation } from './auth/pending-invitation'
import { canViewAdministration, isTenantAdministrator } from './authorization'
import { Brand } from './components/Brand'
import { ContextSetupDialog } from './components/ContextSetupDialog'
import { useWorkspace } from './workspace/workspace-context'

const DocumentsPage = lazy(async () => {
  const module = await import('./pages/DocumentsPage')
  return { default: module.DocumentsPage }
})

const AccessAdministrationPage = lazy(async () => {
  const module = await import('./pages/AccessAdministrationPage')
  return { default: module.AccessAdministrationPage }
})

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
const ConfigurationPage = lazy(async () => ({ default: (await import('./pages/ConfigurationPage')).ConfigurationPage }))

function App() {
  return <BrowserRouter><AppRoutes /></BrowserRouter>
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
        {auth.enabled && !auth.user
          ? <Route path="*" element={<SignIn />} />
          : <>
              <Route path="/organizations" element={isSaas ? <SaasOnboardingPage /> : <Navigate to="/documents" replace />} />
              <Route path="/documents" element={workspace.selection || !isSaas ? <DocumentsPage /> : <Navigate to="/organizations" replace />} />
              <Route path="/administration/access" element={<AdministrationRoute><AccessAdministrationPage /></AdministrationRoute>} />
              <Route path="/administration/organization" element={<AdministrationRoute><OrganizationSettingsPage /></AdministrationRoute>} />
              <Route path="/administration/members" element={<AdministrationRoute><AccessAdministrationPage /></AdministrationRoute>} />
              <Route path="/administration/billing" element={<AdministrationRoute><SaasBillingPage /></AdministrationRoute>} />
              <Route path="/administration/rooms" element={<AdministrationRoute><RoomsPage /></AdministrationRoute>} />
              <Route path="/administration/configuration" element={<AdministrationRoute><ConfigurationPage /></AdministrationRoute>} />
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

function AdministrationRoute({ children }: { children: ReactNode }) {
  const workspace = useWorkspace()
  if (workspace.loading) {
    return <div className="startup"><LoaderCircle className="spin" size={24} /><span>Checking administration access</span></div>
  }
  if (!workspace.selection) {
    return <Navigate to={workspace.deploymentMode === 'Saas' ? '/organizations' : '/documents'} replace />
  }
  const canAdminister = workspace.bootstrap?.administrationExperience === 'Saas'
    ? isTenantAdministrator(workspace.bootstrap.user)
    : canViewAdministration(workspace.bootstrap?.user)
  if (!canAdminister) {
    return <Navigate to="/documents" replace />
  }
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
