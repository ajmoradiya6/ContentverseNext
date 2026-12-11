# Keycloak Setup

Contentverse uses Keycloak as the identity broker.

Target flow:

```text
Active Directory / LDAP / Entra ID / SAML / local Keycloak users
  -> Keycloak
  -> Contentverse validates Keycloak JWT
  -> Contentverse maps token groups/roles to Contentverse roles
```

## Local Development

### Native Windows (no Docker)

Install the pinned, checksum-verified Keycloak distribution:

```powershell
cd ContentverseNext
.\ops\keycloak\Install-LocalKeycloak.ps1
```

Start Keycloak:

```powershell
.\ops\keycloak\Start-LocalKeycloak.ps1
```

The first run generates the Keycloak administrator password in the ignored `.local/keycloak-dev-secrets.json` file and prints it. Create employee users and groups through the Keycloak Admin Console. Keycloak stores employee credentials in its identity database. Contentverse PostgreSQL stores only canonical user links, access profiles, and group mappings.

The startup script installs the version-controlled `contentverse` login theme from `ops/keycloak/themes/contentverse`. The realm import activates this theme, self-registration, verified email, password recovery, and email-as-username for new realms.

Run the API with both PostgreSQL and Keycloak enabled:

```powershell
$env:ASPNETCORE_ENVIRONMENT='KeycloakLocal'
dotnet run --project .\src\Contentverse.Api --urls http://localhost:5038
```

Start the web client with `npm run dev` from `src/Contentverse.Web`, then open `http://localhost:5173`. For the workspace context use tenant `contentverse-internal` and deployment mode `OnPremises`.

The web client starts OIDC sign-in automatically. Users see the Contentverse-branded sign-in, registration, password recovery, verification, MFA, and error screens; they do not see a separate sign-in launcher in React.

### Local signup email

Public signup intentionally requires verified email. Use Mailpit locally instead of disabling verification:

```powershell
.\ops\mail\Install-LocalMailpit.ps1
.\ops\mail\Start-LocalMailpit.ps1
.\ops\mail\Configure-LocalKeycloakSmtp.ps1
```

Open `http://localhost:8025` to read the verification and password-reset messages. Mailpit binds only to the local machine and must never be used as the production SMTP service.

After registration:

1. Open the latest Contentverse message in Mailpit.
2. Open its verification link.
3. Complete any remaining account fields and sign in.
4. Stop the local mail service with `.\ops\mail\Stop-LocalMailpit.ps1` when it is no longer needed.

### Docker

Start Keycloak:

```powershell
cd ContentverseNext\ops\keycloak
docker compose up -d
```

Open:

```text
http://localhost:8180
```

Admin credentials:

```text
username: admin
password: change_me
```

These are development credentials only.

The Docker configuration mounts the same realm import and Contentverse theme used by native Windows development. Existing realms are not overwritten by import. If a realm already existed before the theme was added, select `contentverse` under **Realm settings > Themes > Login theme** once, or update the realm through deployment automation.

## Create Realm

In Keycloak Admin Console:

1. Create realm: `contentverse`
2. Create client: `contentverse-api`
3. Client type: OpenID Connect
4. Access type/capability: use bearer-only/API style where available, or confidential/public depending on the UI version.
5. Valid issuer should become:

```text
http://localhost:8180/realms/contentverse
```

Contentverse config:

```json
{
  "Identity": {
    "Mode": "Keycloak",
    "Keycloak": {
      "Authority": "http://localhost:8180/realms/contentverse",
      "Audience": "contentverse-api",
      "RequireHttpsMetadata": false
    }
  }
}
```

Use HTTPS and `RequireHttpsMetadata: true` outside local development.

## Create Groups

Create Keycloak groups:

```text
/Contentverse/Admins
/Contentverse/DocumentManagers
```

Map them in Contentverse:

```json
"RoleMappings": {
  "/Contentverse/Admins": [
    "TenantAdmin"
  ],
  "/Contentverse/DocumentManagers": [
    "DocumentManager"
  ]
}
```

## Create Test User

In Keycloak:

1. Create user.
2. Set email.
3. Set password.
4. Join user to `/Contentverse/Admins` or `/Contentverse/DocumentManagers`.

Then call Contentverse API with a Bearer token from Keycloak.

## Local Active Directory

For a customer with local/on-prem AD:

1. In Keycloak realm, go to User federation.
2. Add LDAP provider.
3. Set vendor/provider to Active Directory where available.
4. Configure connection URL, for example:

```text
ldap://dc01.company.local:389
```

or secure LDAP:

```text
ldaps://dc01.company.local:636
```

5. Configure bind DN and bind credential.
6. Configure user DN, username LDAP attribute, RDN LDAP attribute, UUID LDAP attribute, and group mapper.
7. Sync users and groups.
8. Map AD groups to Keycloak groups or roles.

Contentverse still only talks to Keycloak.

## Production Notes

- Do not use `start-dev` in production.
- Use PostgreSQL or another supported production DB for Keycloak.
- Use HTTPS.
- Publish the identity service behind a Contentverse hostname such as `identity.example.com`; the browser URL then contains no Keycloak product name.
- Package the version-controlled `contentverse` theme into the Keycloak production image and activate it through managed realm configuration.
- Configure SMTP before enabling public signup so email verification and password recovery can complete.
- Use strong admin credentials.
- Back up Keycloak DB.
- Configure realm export/import for repeatable environments.

## Official References

- Keycloak container guide: https://www.keycloak.org/server/containers
- Keycloak server administration guide: https://www.keycloak.org/docs/latest/server_admin/
