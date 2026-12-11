# Salesforce document integration

Salesforce is an available CRM integration. It files a pinned Contentverse document version against an Account, Contact, Opportunity, or Case while Contentverse remains the governed system of record.

## Connected app

Enable the OAuth 2.0 client-credentials flow on a Salesforce connected app and grant its run-as user access to the REST API, target business records, Files, `ContentVersion`, and `ContentDocumentLink`.

Store the connected-app credential in the central secret provider:

```json
{
  "clientId": "SALESFORCE-CONSUMER-KEY",
  "clientSecret": "SALESFORCE-CONSUMER-SECRET"
}
```

The integration connection stores only the non-sensitive login environment and REST API version. Production uses `https://login.salesforce.com`; sandboxes use `https://test.salesforce.com`. OAuth-returned instance URLs are accepted only on Salesforce-owned HTTPS domains.

## Lifecycle

1. `POST /api/documents/{documentId}/crm-links/salesforce` validates room access, document-management permission, the active connection, supported record type, and Salesforce record ID.
2. The current version and its original artifact are pinned in `salesforce_document_links`.
3. The integration worker obtains a connected-app access token and checks Salesforce for the stable Contentverse request marker.
4. The worker publishes a `ContentVersion` with `FirstPublishLocationId`, which files it on the selected record and creates the Salesforce file relationship.
5. Contentverse stores the returned `ContentVersionId` and `ContentDocumentId` and records an audit event.

The Salesforce file description includes the Contentverse document ID, source version ID, and workflow status snapshot. Retry uses the shared exponential policy and transitions to `NeedsAttention` after five failed attempts.

Users can see link history through `GET /api/documents/{documentId}/crm-links`. Administrators can test the connected app from the existing integration connection dialog; the test authenticates and calls the Salesforce REST limits endpoint without changing Salesforce data.

Migration `0068_salesforce_document_links_postgresql.sql` owns the tenant-scoped link ledger, source-version pin, lease, retry state, record context, and returned Salesforce identifiers.
