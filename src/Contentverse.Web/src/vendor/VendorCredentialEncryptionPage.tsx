import { useQuery } from '@tanstack/react-query'
import { useWorkspace } from '../workspace/workspace-context'
import { VendorShell } from './VendorShell'

type EncryptionStatus = { configured: boolean; activeKeyId: string | null; storage: string; keyLocation: string; verifiedService: string; rotation: string }

export function VendorCredentialEncryptionPage() {
  const workspace = useWorkspace()
  const status = useQuery({ queryKey: ['vendor-credential-encryption'], queryFn: ({ signal }) => workspace.api.get<EncryptionStatus>('/vendor/security/credential-encryption', signal), retry: false })
  return <VendorShell pageTitle="Integration credential encryption">
    <section className="panel">
      <h1>Integration credential encryption</h1>
      <p>Contentverse administrators manage deployment protection here. Customers manage only their own integration connections.</p>
      <button className="button" onClick={() => void status.refetch()} disabled={status.isFetching}>Check configuration</button>
      {status.isLoading && <p role="status">Checking API encryption configuration…</p>}
      {status.error && <p role="alert">{status.error.message}</p>}
      {status.data && <>
        <h2>{status.data.configured ? 'API encryption configured' : 'Deployment configuration required'}</h2>
        <dl>
          <dt>Credential storage</dt><dd>{status.data.storage}</dd>
          <dt>Encryption key</dt><dd>{status.data.activeKeyId ?? 'Not configured'} — identifier only; the secret key is never displayed.</dd>
          <dt>Where the key is held</dt><dd>{status.data.keyLocation}</dd>
          <dt>Verified access</dt><dd>{status.data.verifiedService}</dd>
        </dl>
        <h2>Setup directions for your deployment operator</h2>
        <ol>
          <li>Provision a dedicated encryption key in protected deployment configuration, outside the database and source code.</li>
          <li>Give the API and integration worker access to the same key identifier and key. Retain a secure backup.</li>
          <li>Restart affected services, then check this status. No key needs to be pasted into this page.</li>
        </ol>
        <h2>Changing the encryption key</h2><p>{status.data.rotation}</p>
        <p>An interrupted QuickBooks token renewal stays blocked for administrator investigation. Do not clear it or reuse an old token blindly. Guided reauthorization is pending.</p>
      </>}
    </section>
  </VendorShell>
}
