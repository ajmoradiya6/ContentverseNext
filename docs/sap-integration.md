# SAP governed attachments

The SAP integration attaches a pinned Contentverse document version to an SAP S/4HANA business object through an administrator-approved OData attachment service. Contentverse remains the governed system of record.

## Connection

The service URL must use HTTPS, target an SAP Gateway path containing `/sap/opu/odata/`, contain no embedded credentials, and use the standard HTTPS port or 8443. The default entity is `AttachmentContentSet` from `API_CV_ATTACHMENT_SRV`; administrators can change the relative entity path for a compatible deployment.

Store service-account credentials only in the central secret provider:

```json
{
  "username": "CONTENTVERSE_SVC",
  "password": "MANAGED-PASSWORD"
}
```

Each connection maps Contentverse logical object types to that SAP environment’s business-object codes. Defaults offered by the UI are:

- Supplier invoice: `BUS2081`
- Purchase order: `BUS2012`
- Business partner: `BUS1006`
- Material document: `BUS2017`

Confirm these mappings with the customer’s SAP team before activation.

## Delivery lifecycle

1. `POST /api/documents/{documentId}/erp-links/sap` validates room access, document-management permission, active connection, object mapping, and object key.
2. The current version and original artifact are pinned in `sap_document_links`.
3. The integration worker authenticates with the managed service account and fetches an SAP CSRF token and session cookie.
4. It checks the attachment entity for the stable Contentverse filename marker, then publishes the encrypted artifact bytes using `Slug`, `BusinessObjectTypeName`, and `LinkedSAPObjectKey` headers.
5. Contentverse records the SAP attachment identifier or trusted response location and writes an audit event.

The worker uses a durable lease, exponential retry, and a five-attempt `NeedsAttention` terminal state. The connection test fetches a CSRF token but does not create or change SAP data.

`GET /api/documents/{documentId}/erp-links` returns the document’s SAP link history. Migration `0069_sap_document_links_postgresql.sql` owns the tenant-scoped source-version pin, SAP object context, retry state, and returned attachment identity.

Continuous bidirectional workflow-status updates are deployment-specific and are intentionally outside this attachment MVP; the current workflow snapshot is sent as integration context during publication.
