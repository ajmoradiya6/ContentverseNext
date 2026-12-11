# Contentverse Next Microsoft Teams app

The Teams app exposes the existing Contentverse Documents and My Tasks pages as personal tabs. It does not duplicate or restyle the product UI.

Before packaging, replace the three placeholders in `manifest.template.json`:

- `{{TEAMS_APP_ID}}`: a dedicated Teams app GUID
- `{{CONTENTVERSE_HOST}}`: the public Contentverse host without a scheme or path
- `{{ENTRA_CLIENT_ID}}`: the Microsoft Entra application/client ID used for Teams SSO

Provide `color.png` (192 x 192) and `outline.png` (32 x 32) from the approved Contentverse brand artwork, then zip the manifest as `manifest.json` with those two icons at the archive root. Configure the Entra application ID URI shown in `webApplicationInfo`, add the Teams client applications as authorized clients, and deploy through the Microsoft Teams admin center.

The integration connection separately uses a Teams Workflow webhook for limited outbound Adaptive Cards. Its managed secret JSON contains `tenantId`, `clientId`, `clientSecret`, and `workflowWebhookUrl`. Grant the Entra application only the Graph read permissions needed to list the approved Team and channel.
