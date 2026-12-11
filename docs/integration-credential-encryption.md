# Integration credential encryption — Phase 7A

QuickBooks API lookups, connection tests, MCP lookups and the bill worker now use
one durable token-renewal implementation. It caches the access token in encrypted
storage, persists the latest refresh token before returning access, and preserves
webhook and other credential properties. No Workflow definition or instance changes.

## Deployment configuration

Provision a dedicated random 32-byte encryption key outside source code and the
database. Inject these environment variables into the API and integration worker:

- `CredentialEncryption__ActiveKeyId`: a non-secret identifier such as `production-v1`.
- `CredentialEncryption__Keys__production-v1`: base64-encoded key material from the
  deployment's protected secret store. Never paste this value in chat, logs or URLs.

The key must be identical across participating services. AES-256-GCM envelopes bind
each encrypted value to its tenant, secret reference, format and key identifier.
Provision and securely back up the key before relying on the database backup.
Changing the active key writes new envelopes with that key; retain previous keys
under their original identifiers. Bulk re-encryption and portal-driven key rotation
are not implemented. A lost key requires integration reauthorization.

Local Windows development: run `ops/local/Import-LocalCredentialEncryption.ps1 -Initialize`.
This generates a key once, stored as Windows-current-user DPAPI-protected XML under
LocalApplicationData/ContentverseNext, outside the repository. API, integration and
Workflow startup scripts import it into their child processes. This file cannot be
used by another Windows account or treated as a portable production key backup.
Production deployments must provision their own protected shared environment values.

## Portal

Contentverse Vendor Control Center → Administration → Credential Encryption
(`/vendor/security/credential-encryption`). Only active vendor Administrators can
read the endpoint. Support, viewer and customer-admin access is insufficient.
This initial screen checks API configuration and explains setup; it does not prove
worker key access, expose key material, or write secrets through a browser.

## Existing credentials and uncertain renewal

Existing Environment references still resolve normally. On the first QuickBooks
renewal, a valid environment credential is copied into encrypted storage and that
reference becomes EncryptedDatabase in the same transaction as its renewal marker.
The original environment value is bootstrap-only after that; changing it does not
overwrite the managed credential. No credentials are migrated merely by startup.
Use a dedicated reference per QuickBooks authorization; do not alias the same OAuth
authorization through multiple environment variables/references.

The database serializes bootstrap and records renewal ownership before HTTP dispatch.
Concurrent requests cannot send another refresh. A network failure, crash, invalid
response or failed save leaves an unresolved marker; automatic refresh does not resume
even after a service restart. History stores start/persist events, not token values.
Transport and save are bounded. Access tokens are returned only after confirmed commit.
Interrupted renewal can require reauthorization even if no request actually reached
Intuit: this is intentionally conservative.

Guided reauthorization/recovery controls remain pending. Do not delete a marker or
switch a managed reference back to Environment to retry an uncertain refresh. An
operator must verify the authorization and provision a new dedicated reference using
fresh authorization; changing the connection still invokes existing bill-binding
review safeguards. No automatic company rebinding or bill resubmission is added.

Provider contract: [Intuit OAuth client guidance](https://developers.intuit.com/app/developer/qbo/docs/develop/sdks-and-samples-collections/ruby/oauth-ruby-client)
requires retaining the latest returned refresh token. Sandbox verification remains
pending; local tests use fake HTTP responses, not live provider credentials.
