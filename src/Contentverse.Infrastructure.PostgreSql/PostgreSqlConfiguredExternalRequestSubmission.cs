using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlUnifiedDocumentWorkflowRepository
{
    private static async ValueTask MapConfiguredExternalFieldAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string tenant,Guid document,Guid instance,Guid node,
        WorkflowConfiguredExternalPayload payload,WorkflowExternalInformationFieldDefinition field,string value,CancellationToken ct)
    {
        var item=payload.RequestedItems.Single(item=>item.RequirementId.ToString("N")==field.Key);
        if(!payload.Permissions.UpdateSelectedFields || item.Kind!=WorkflowRequirementKind.InformationUpdate || item.Field is null)
            throw new UnifiedDocumentWorkflowValidationException("This request does not allow that field update.");
        await using var mapping=new NpgsqlCommand("""
            INSERT INTO document_metadata_values(document_id,tenant_id,room_id,document_type_id,field_id,field_key,field_label,field_type,value_json,is_searchable,is_sensitive,uniqueness_scope,normalized_value_hash)
            SELECT d.document_id,d.tenant_id,d.room_id,d.document_type_id,f.field_id,f.field_key,f.label,f.field_type,@value,f.is_searchable,false,'None',NULL
            FROM documents d JOIN document_type_fields f ON f.document_type_id=d.document_type_id
            JOIN document_types t ON t.tenant_id=d.tenant_id AND t.document_type_id=d.document_type_id AND t.lifecycle_status='Active'
            WHERE d.tenant_id=@tenant AND d.document_id=@document AND d.document_type_id=@type AND f.field_id=@field
              AND NOT f.is_retired AND NOT f.is_sensitive AND f.uniqueness_scope='None' AND (NOT f.is_required OR @value<>'null'::jsonb)
              AND CASE @kind WHEN 'Text' THEN f.field_type IN ('Text','MultilineText') WHEN 'Email' THEN f.field_type='Email'
                WHEN 'Number' THEN f.field_type IN ('Number','Currency') WHEN 'Date' THEN f.field_type='Date' WHEN 'Boolean' THEN f.field_type='Checkbox' ELSE false END
            ON CONFLICT(document_id,field_id) DO UPDATE SET field_key=EXCLUDED.field_key,field_label=EXCLUDED.field_label,field_type=EXCLUDED.field_type,
              value_json=EXCLUDED.value_json,is_searchable=EXCLUDED.is_searchable,normalized_value_hash=NULL
            WHERE document_metadata_values.tenant_id=@tenant AND NOT document_metadata_values.is_sensitive AND document_metadata_values.uniqueness_scope='None'
            """,connection,transaction);
        mapping.Parameters.AddWithValue("tenant",tenant);mapping.Parameters.AddWithValue("document",document);mapping.Parameters.AddWithValue("type",item.Field.DocumentTypeId);
        mapping.Parameters.AddWithValue("field",item.Field.FieldId);mapping.Parameters.AddWithValue("kind",field.FieldType);mapping.Parameters.AddWithValue("value",NpgsqlDbType.Jsonb,value);
        if(await mapping.ExecuteNonQueryAsync(ct)!=1)throw new UnifiedDocumentWorkflowValidationException($"The configured field for '{item.Name}' is required, unavailable or no longer permits external updates.");
        await InsertAuditAsync(connection,transaction,tenant,"external-capability",AuditAction.WorkflowExternalInformationMapped,"DocumentField",item.Field.FieldId,document,instance,node,
            new Dictionary<string,string>{{"afterValueHash",Sha256(value)}},ct);
    }
    private static async ValueTask LockConfiguredRequestContextAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string hash, CancellationToken ct)
    {
        // Match engine locking (instance, document, then request) to serialize cancellation and review.
        await using (var instance = new NpgsqlCommand("""
            SELECT i.workflow_instance_id FROM workflow_instances i
            JOIN workflow_external_requests r ON r.tenant_id=i.tenant_id AND r.workflow_instance_id=i.workflow_instance_id
            WHERE r.capability_hash=@hash AND r.request_payload_json->>'setupVersion'='1' FOR UPDATE OF i
            """,connection,transaction))
        {
            instance.Parameters.AddWithValue("hash",hash);
            if(await instance.ExecuteScalarAsync(ct) is null)return;
        }
        await using var document = new NpgsqlCommand("""
            SELECT d.document_id FROM documents d JOIN workflow_external_requests r ON r.tenant_id=d.tenant_id AND r.document_id=d.document_id
            WHERE r.capability_hash=@hash AND r.request_payload_json->>'setupVersion'='1' FOR UPDATE OF d
            """,connection,transaction);
        document.Parameters.AddWithValue("hash",hash);
        await document.ExecuteScalarAsync(ct);
    }

    private static async ValueTask ValidateConfiguredFilesAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenant,Guid document,WorkflowConfiguredExternalPayload payload,CancellationToken ct)
    {
        foreach(var item in payload.RequestedItems.Where(item=>item.Kind==WorkflowRequirementKind.Document))
        {
            if(!payload.Permissions.UploadRequestedDocuments || !payload.EvidenceRequirements.TryGetValue(item.RequirementId,out var evidence))
                throw new UnifiedDocumentWorkflowValidationException("This request does not permit that document upload.");
            await using var files = new NpgsqlCommand("""
                SELECT count(*) FROM workflow_evidence_files f
                JOIN documents d ON d.tenant_id=f.tenant_id AND d.document_id=f.document_id
                JOIN document_revision_content_items r ON r.tenant_id=d.tenant_id AND r.document_id=d.document_id AND r.document_version_id=d.current_version_id AND r.content_item_id=f.content_item_id AND r.item_version_id=f.item_version_id
                JOIN document_content_items c ON c.tenant_id=d.tenant_id AND c.document_id=d.document_id AND c.content_item_id=f.content_item_id AND c.status='Active'
                WHERE f.tenant_id=@tenant AND f.document_id=@document AND f.evidence_requirement_id=@evidence AND f.review_state<>'Superseded'
                """,connection,transaction);
            files.Parameters.AddWithValue("tenant",tenant);files.Parameters.AddWithValue("document",document);files.Parameters.AddWithValue("evidence",evidence);
            if(item.Required && Convert.ToInt64(await files.ExecuteScalarAsync(ct))==0)
                throw new UnifiedDocumentWorkflowValidationException($"Upload '{item.Name}' before completing this request.");
        }
    }

    private static async ValueTask ValidateConfiguredCorrectionsAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenant,Guid instance,WorkflowConfiguredExternalPayload payload,IReadOnlyDictionary<string,object?> values,CancellationToken ct)
    {
        foreach(var item in payload.RequestedItems.Where(item=>item.Kind is WorkflowRequirementKind.InformationUpdate or WorkflowRequirementKind.Answer))
        {
            var supplied=values.GetValueOrDefault(item.RequirementId.ToString("N"));
            if(supplied is null)continue;
            var fingerprint=Sha256(item.Kind==WorkflowRequirementKind.InformationUpdate ? JsonSerializer.Serialize(supplied,JsonOptions) : supplied.ToString()!.Trim());
            await using var prior=new NpgsqlCommand("""
                SELECT source_fingerprint FROM workflow_requirement_progress
                WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND requirement_id=@id AND status='ChangesRequested'
                """,connection,transaction);
            prior.Parameters.AddWithValue("tenant",tenant);prior.Parameters.AddWithValue("instance",instance);prior.Parameters.AddWithValue("id",item.RequirementId);
            if(await prior.ExecuteScalarAsync(ct) is string old && old==fingerprint)
                throw new UnifiedDocumentWorkflowValidationException($"Provide a corrected value for '{item.Name}' before resubmitting.");
        }
    }

    private async ValueTask<WorkflowExternalRequestPublicView> ConfigurePublicRequestAsync(WorkflowExternalRequestPublicView view,WorkflowConfiguredExternalPayload payload,string hash,CancellationToken ct)
    {
        var supplied=new HashSet<Guid>();
        await using(var files=dataSource.CreateCommand("""
            SELECT DISTINCT f.evidence_requirement_id FROM workflow_external_requests request
            JOIN workflow_evidence_files f ON f.tenant_id=request.tenant_id AND f.document_id=request.document_id AND f.review_state<>'Superseded'
            JOIN documents d ON d.tenant_id=f.tenant_id AND d.document_id=f.document_id
            JOIN document_revision_content_items r ON r.tenant_id=d.tenant_id AND r.document_id=d.document_id AND r.document_version_id=d.current_version_id AND r.content_item_id=f.content_item_id AND r.item_version_id=f.item_version_id
            JOIN document_content_items c ON c.tenant_id=d.tenant_id AND c.document_id=d.document_id AND c.content_item_id=f.content_item_id AND c.status='Active'
            WHERE request.capability_hash=@hash AND f.evidence_requirement_id=ANY(@evidence)
            """))
        {
            files.Parameters.AddWithValue("hash",hash);files.Parameters.AddWithValue("evidence",payload.EvidenceRequirements.Values.ToArray());
            await using var reader=await files.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))supplied.Add(reader.GetGuid(0));
        }
        // Never project recipient details, field mappings, request payload JSON or existing file contents.
        return view with {
            Instructions=payload.Instructions,
            RequestedItems=payload.RequestedItems.Select(item=>new WorkflowExternalRequestedItem(item.RequirementId,item.Name,item.Kind,item.Required,item.Instructions,
                payload.EvidenceRequirements.TryGetValue(item.RequirementId,out var evidence) && supplied.Contains(evidence))).ToArray(),
            InformationFields=view.InformationFields.Concat(payload.RequestedItems.Where(item=>item.Kind is WorkflowRequirementKind.Answer or WorkflowRequirementKind.Confirmation)
                .Select(item=>new WorkflowExternalInformationField(item.RequirementId.ToString("N"),item.Name,item.Kind==WorkflowRequirementKind.Confirmation?"Confirmation":"Text",item.Required,4000))).ToArray()
        };
    }
}
