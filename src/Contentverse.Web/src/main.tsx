import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import './index.css'
import App from './App.tsx'
import { AuthProvider } from './auth/AuthProvider.tsx'
import { loadRuntimeConfig } from './lib/runtime-config.ts'
import { WorkspaceProvider } from './workspace/WorkspaceProvider.tsx'

const runtimeConfig = await loadRuntimeConfig()
const queryClient = new QueryClient({
  defaultOptions: {
    queries: { staleTime: 20_000, refetchOnWindowFocus: false },
  },
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AuthProvider config={runtimeConfig}>
        <WorkspaceProvider config={runtimeConfig}>
          <App />
        </WorkspaceProvider>
      </AuthProvider>
    </QueryClientProvider>
  </StrictMode>,
)
