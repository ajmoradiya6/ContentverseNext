import { Settings, SlidersHorizontal } from 'lucide-react'
import { AppShell } from '../components/AppShell'

export function ConfigurationPage() {
  return <AppShell pageTitle="Configuration" showDocumentTools={false}>
    <section className="access-page"><div className="page-heading"><div><h1>Configuration</h1><p>Organization defaults inherited by every room</p></div></div>
      <section className="admin-panel configuration-overview"><span><Settings size={22} /></span><div><h2>Tenant defaults</h2><p>Email, viewer, storage, and processing settings are maintained once at organization level. A room override is created only when that room needs a different value.</p><div className="inheritance-flow"><b>Organization default</b><SlidersHorizontal size={15} /><b>Optional room override</b><SlidersHorizontal size={15} /><b>Effective setting</b></div></div></section>
    </section>
  </AppShell>
}
