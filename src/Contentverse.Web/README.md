# Contentverse Web

React and TypeScript client for Contentverse Next. The first implemented workflow is the tenant-aware document workspace.

## Run locally

```powershell
npm install
npm run dev
```

Vite serves the client at `http://localhost:5173` and proxies `/backend` to the local API at `http://localhost:5038`.

## Runtime configuration

Browser connection and OIDC values live in `public/app-config.json`. Replace this file during packaging or deployment instead of rebuilding the client.

- `apiBaseUrl`: API URL or same-origin reverse-proxy path.
- `oidc.enabled`: enables Keycloak/OIDC authentication.
- `oidc.authority`: Keycloak realm issuer URL.
- `oidc.clientId`: public browser client ID.
- `oidc.scope`: requested OIDC scopes.
- `oidc.redirectUri`: browser callback URL.
- `oidc.postLogoutRedirectUri`: browser URL after logout.
- `oidc.tenantIdClaim`: optional token claim used to preselect tenant context.

The committed development configuration targets the local Keycloak realm. Production packages must provide deployment-specific OIDC values.

Deployment mode is deliberately absent from browser configuration. The API reads the required `Deployment:Mode` server setting and exposes only its validated administration experience and capabilities through workspace bootstrap.

## API integration

The client sends these workspace headers on API requests:

- `X-Contentverse-Tenant-Id`
- `X-Contentverse-Tenant-Name`

Room membership, application roles, and all document data are loaded from the API. Upload controls are available only to `TenantAdmin` and `DocumentManager`; the API remains the authorization authority.

## Verification

```powershell
npm run build
npm run lint
```
