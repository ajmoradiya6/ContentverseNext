# Microsoft 365 SharePoint and OneDrive integration

The Microsoft 365 workplace connector imports supported files from a configured SharePoint document library or OneDrive folder through Microsoft Graph delta synchronization. Every accepted file uses the normal encrypted Capture pipeline and therefore retains Contentverse Document Type, workflow, review, duplicate, audit, and retention behavior.

## Configuration

- `driveId`: Microsoft Graph drive ID for the SharePoint library or OneDrive.
- `folderItemId`: folder item ID or `root`.
- `captureProfileId`: enabled Capture Profile for imported files.
- `intervalMinutes`: 5 to 10,080 minutes.
- `maximumItemsPerRun`: 1 to 200 delta items.

The connection uses the same environment-backed managed Graph credential as email ingestion. The secret value contains `tenantId`, `clientId`, and `clientSecret`; the worker exchanges it for a short-lived access token and never stores the token. The Entra application requires administrator-approved application permissions limited to the intended sites or drives wherever possible.

## Runtime and security

Graph next/delta links are treated as opaque and accepted only from `graph.microsoft.com`. File download links must use HTTPS on a Microsoft SharePoint host, redirects are disabled, supported content is limited to PDF/JPEG/PNG/TIFF, and the maximum file size is 64 MB. Durable leases, execution history, retry, needs-attention handling, and item fingerprints are shared with the other providers.

Outlook mailbox attachment ingestion is already provided by the email connector. Teams tabs/bots and Office add-ins are external Microsoft application packages; they can consume Contentverse APIs in a later client-packaging delivery but are not represented as complete by this server connector.
