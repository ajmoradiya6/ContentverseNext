# Contentverse MCP server

Contentverse exposes an authenticated Streamable HTTP MCP endpoint at `POST /mcp`. It implements JSON-RPC 2.0 and protocol revision `2025-06-18` for `initialize`, `ping`, `tools/list`, and `tools/call`.

The endpoint uses the normal Contentverse authentication session. Tenant ID, user ID, roles, room membership, and access-profile IDs are resolved by the server and are never accepted from model-generated tool arguments.

## Governed tools

- `repository.search_entities`: accessible folder, document, and file name search.
- `repository.query_documents`: bounded document filtering and aggregation.
- `repository.list_folder_contents`: permission-filtered child folders and documents.
- `repository.get_document`: document metadata, safe index fields, and current file manifest.
- `repository.list_document_files`: ordered compound-document file manifest.
- `repository.list_document_versions`: document version and revision history.
- `repository.get_document_audit`: document lifecycle and audit events.
- `workflows.get_document_runtime`: current document workflow, tasks, and decisions.
- `tasks.list_mine`: the authenticated user's task queue.
- `workflows.list_definitions`: tenant-administrator workflow catalog.
- `integrations.list_connections`: tenant-administrator integration health without secrets.
- `integrations.quickbooks_invoice_summary`: verified paid/pending invoice counts and totals for a date range.
- `actions.preview`: a non-executing action preview that always requires confirmation.

Tool availability is filtered before `tools/list`. Every tool validates inputs, bounds result sizes, applies Contentverse permissions, and records `mcp.tool_called` in the audit trail. Tool results contain both MCP text content and `structuredContent`.

## Example

```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "initialize",
  "params": {
    "protocolVersion": "2025-06-18",
    "capabilities": {},
    "clientInfo": { "name": "contentverse-agent", "version": "1.0" }
  }
}
```

After initialization, call `tools/list`, then invoke a tool:

```json
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "tools/call",
  "params": {
    "name": "repository.get_document",
    "arguments": { "documentId": "00000000-0000-0000-0000-000000000000" }
  }
}
```

Write operations are deliberately not generic. The agent may preview a requested change, but a dedicated governed action implementation and explicit user confirmation are required before state can change.
