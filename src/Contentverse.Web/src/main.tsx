import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { registerLicense } from '@syncfusion/ej2-base'
import './index.css'
import App from './App.tsx'
import { AuthProvider } from './auth/AuthProvider.tsx'
import { loadRuntimeConfig } from './lib/runtime-config.ts'
import { WorkspaceProvider } from './workspace/WorkspaceProvider.tsx'
import { AppErrorBoundary, markApplicationStable } from './components/AppErrorBoundary.tsx'

declare global {
  interface Window {
    syncfusionLicenseKey?: string
  }
}

const runtimeConfig = await loadRuntimeConfig()
const syncfusionLicenseKey = import.meta.env.VITE_SYNCFUSION_LICENSE_KEY?.trim()
if (syncfusionLicenseKey) {
  // Syncfusion can be split into separately optimized viewer/editor chunks.
  // Its validators explicitly consult this global so every chunk uses the
  // same registered key, even if a second ej2-base module instance is loaded.
  window.syncfusionLicenseKey = syncfusionLicenseKey
  registerLicense(syncfusionLicenseKey)
}

const queryClient = new QueryClient({
  defaultOptions: {
    queries: { staleTime: 20_000, refetchOnWindowFocus: false },
  },
})

createRoot(document.getElementById('root')!).render(
  <AppErrorBoundary>
    <StrictMode>
      <QueryClientProvider client={queryClient}>
        <AuthProvider config={runtimeConfig}>
          <WorkspaceProvider config={runtimeConfig}>
            <App />
          </WorkspaceProvider>
        </AuthProvider>
      </QueryClientProvider>
    </StrictMode>
  </AppErrorBoundary>,
)

markApplicationStable()
