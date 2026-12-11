import { Activity, ArrowRight, FileCog, Image, LockKeyhole, Mail, Settings, SlidersHorizontal, Tags, Workflow } from 'lucide-react'
import { Link } from 'react-router-dom'
import { AppShell } from '../components/AppShell'

export function ConfigurationPage() {
  return <AppShell pageTitle="Configuration" showDocumentTools={false}>
    <section className="access-page"><div className="page-heading"><div><h1>Configuration</h1><p>Document governance and organization defaults</p></div></div>
      <section className="configuration-capabilities">
        <Link className="configuration-capability" to="/administration/configuration/room-access">
          <span><LockKeyhole size={19} /></span>
          <div><strong>Room Access</strong><small>Choose which groups and users can enter each room and manage folder restrictions.</small></div>
          <ArrowRight size={16} />
        </Link>
        <Link className="configuration-capability" to="/administration/configuration/document-types">
          <span><FileCog size={19} /></span>
          <div><strong>Document Types</strong><small>Define governed document classes, room availability, and metadata.</small></div>
          <ArrowRight size={16} />
        </Link>
        <div className="configuration-capability is-upcoming">
          <span><Tags size={19} /></span>
          <div><strong>Metadata Fields</strong><small>Reusable field definitions and controlled vocabularies.</small></div>
          <i>Planned</i>
        </div>
        <Link className="configuration-capability" to="/administration/configuration/workflows">
          <span><Workflow size={19} /></span>
          <div><strong>Workflows</strong><small>No-code routing, approvals, assignments, timers, and conditions.</small></div>
          <ArrowRight size={16} />
        </Link>
        <Link className="configuration-capability" to="/administration/configuration/workflow-runtime">
          <span><Activity size={19} /></span>
          <div><strong>Workflow Runtime</strong><small>Monitor instances, recover failures, cancel work, and reassign tasks.</small></div>
          <ArrowRight size={16} />
        </Link>
        <Link className="configuration-capability" to="/administration/configuration/thumbnail-processing">
          <span><Image size={19} /></span>
          <div><strong>Thumbnail Processing</strong><small>Monitor preview coverage, failures, encrypted storage, and background backfill.</small></div>
          <ArrowRight size={16} />
        </Link>
        <div className="configuration-capability is-upcoming">
          <span><Mail size={19} /></span>
          <div><strong>Email</strong><small>Organization delivery settings and room-level overrides.</small></div>
          <i>Planned</i>
        </div>
      </section>
      <section className="admin-panel configuration-overview"><span><Settings size={22} /></span><div><h2>Tenant defaults</h2><p>Email, viewer, storage, and processing settings are maintained once at organization level. A room override is created only when that room needs a different value.</p><div className="inheritance-flow"><b>Organization default</b><SlidersHorizontal size={15} /><b>Optional room override</b><SlidersHorizontal size={15} /><b>Effective setting</b></div></div></section>
    </section>
  </AppShell>
}
