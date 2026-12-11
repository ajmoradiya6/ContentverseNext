using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    private async ValueTask<string?> CreateConfiguredExternalRequestAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid instanceId, WorkflowNodeDefinition node, string actor, CancellationToken ct)
    {
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, ct);
        var errors = WorkflowExternalRequestSetupPolicy.Validate(runtime.Graph, node);
        if (errors.Count > 0) throw new WorkflowValidationException(errors);
        WorkflowExternalRequestSetupPolicy.TryRead(node, out var setup);
        var iteration = runtime.Instance.CurrentIteration;
        await using (var replay = new NpgsqlCommand("SELECT state FROM workflow_external_requests WHERE tenant_id=@tenant AND idempotency_key=@key", connection, transaction))
        {
            replay.Parameters.AddWithValue("tenant", tenantId);
            replay.Parameters.AddWithValue("key", $"runtime:{instanceId:N}:{node.NodeId:N}:iteration:{iteration}");
            if (await replay.ExecuteScalarAsync(ct) is string state)
                return state is "Completed" or "NoResponse" or "Expired" or "Revoked" or "NeedsResolution" or "DeliveryFailed" ? WorkflowConfiguredExternalRequest.NormalizeOutcome(state) : null;
        }
        var states = await ReadRequirementStatesAsync(connection, transaction, tenantId, instanceId, ct);
        var requested = runtime.Graph.Requirements!.Lists.SelectMany(list => list.Items)
            .Where(item => setup!.RequirementIds.Contains(item.RequirementId)
                && !WorkflowRequirementPolicy.IsSatisfied(states.GetValueOrDefault(item.RequirementId)?.Status ?? WorkflowRequirementStatus.Missing)
                && states.GetValueOrDefault(item.RequirementId)?.Status != WorkflowRequirementStatus.AwaitingReview).ToArray();
        if (requested.Length == 0) return "Completed";
        var email = setup!.Recipient.Email?.Trim();
        if (setup.Recipient.Source == "DocumentField")
        {
            await using var field = new NpgsqlCommand("""
                SELECT m.value_json #>> '{}' FROM documents d
                JOIN document_type_fields f ON f.document_type_id=d.document_type_id AND f.field_id=@field AND NOT f.is_retired AND f.field_type='Email'
                JOIN document_metadata_values m ON m.tenant_id=d.tenant_id AND m.document_id=d.document_id AND m.field_id=f.field_id
                WHERE d.tenant_id=@tenant AND d.document_id=@document AND d.document_type_id=@type
                """, connection, transaction);
            field.Parameters.AddWithValue("tenant", tenantId); field.Parameters.AddWithValue("document", runtime.Instance.DocumentId);
            field.Parameters.AddWithValue("type", setup.Recipient.Field!.DocumentTypeId); field.Parameters.AddWithValue("field", setup.Recipient.Field.FieldId);
            email = await field.ExecuteScalarAsync(ct) as string;
        }
        if (!WorkflowExternalRequestSetupPolicy.IsEmail(email)) return "DeliveryFailed";

        // The configured node may send a neutral first invitation. Access remains gated
        // by request-specific verification; entering an address never verifies a contact.
        Guid participantId;
        Guid contactId;
        string contactHash;
        await using (var participant = new NpgsqlCommand("""
            SELECT p.participant_id,c.contact_point_id,c.value_hash,p.is_active,p.consent_status,p.preferred_channel,c.is_active,c.is_primary FROM workflow_document_participants p
            JOIN workflow_participant_contact_points c ON c.tenant_id=p.tenant_id AND c.participant_id=p.participant_id
            WHERE p.tenant_id=@tenant AND p.document_id=@document
              AND (p.workflow_instance_id IS NULL OR p.workflow_instance_id=@instance)
              AND c.channel='Email'
              AND lower(c.normalized_value)=lower(@email)
            ORDER BY p.updated_at DESC,p.participant_id LIMIT 1 FOR SHARE OF p,c
            """, connection, transaction))
        {
            participant.Parameters.AddWithValue("tenant", tenantId); participant.Parameters.AddWithValue("document", runtime.Instance.DocumentId);
            participant.Parameters.AddWithValue("instance", instanceId); participant.Parameters.AddWithValue("email", email!);
            await using var reader=await participant.ExecuteReaderAsync(ct);
            if(await reader.ReadAsync(ct))
            {
                if(!reader.GetBoolean(3) || reader.GetString(4) is "Denied" or "Withdrawn" || reader.GetString(5)!="Email" || !reader.GetBoolean(6) || !reader.GetBoolean(7)) return "DeliveryFailed";
                participantId=reader.GetGuid(0);contactId=reader.GetGuid(1);contactHash=reader.GetString(2);
            }
            else { participantId=Guid.Empty;contactId=Guid.Empty;contactHash=""; }
        }
        if(participantId==Guid.Empty)
        {
            participantId=Guid.NewGuid();contactId=Guid.NewGuid();
            var normalized=email!.Trim().ToLowerInvariant();
            contactHash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)));
            await using var create=new NpgsqlCommand("""
                INSERT INTO workflow_document_participants(participant_id,tenant_id,document_id,workflow_instance_id,role_code,role_name,participant_type,display_name,
                    preferred_channel,verification_status,consent_status,source_type,source_reference,created_by,updated_by)
                VALUES(@participant,@tenant,@document,@instance,@role,'External request recipient','Person','External recipient','Email','Unverified','Unknown',@source,@reference,@actor,@actor);
                INSERT INTO workflow_participant_contact_points(contact_point_id,tenant_id,participant_id,channel,normalized_value,value_hash,is_primary,verification_status)
                VALUES(@contact,@tenant,@participant,'Email',@email,@hash,true,'Unverified');
                """,connection,transaction);
            create.Parameters.AddWithValue("participant",participantId);create.Parameters.AddWithValue("tenant",tenantId);create.Parameters.AddWithValue("document",runtime.Instance.DocumentId);
            create.Parameters.AddWithValue("instance",instanceId);create.Parameters.AddWithValue("role",$"external-{node.NodeId:N}");create.Parameters.AddWithValue("source",setup.Recipient.Source=="DocumentField"?"DocumentField":"Employee");
            create.Parameters.AddWithValue("reference",node.NodeId.ToString());create.Parameters.AddWithValue("actor",actor);create.Parameters.AddWithValue("contact",contactId);create.Parameters.AddWithValue("email",normalized);create.Parameters.AddWithValue("hash",contactHash);
            await create.ExecuteNonQueryAsync(ct);
            await InsertRuntimeAuditAsync(connection,transaction,tenantId,actor,AuditAction.WorkflowParticipantSaved,"WorkflowParticipant",participantId,runtime.Instance.DocumentId,instanceId,node.NodeId,
                new Dictionary<string,string>{{"source","ConfiguredInvitation"},{"verification","Unverified"}},ct);
        }
        var evidence = new Dictionary<Guid, Guid>();
        foreach (var item in requested.Where(item => item.Kind == WorkflowRequirementKind.Document))
        {
            // Close prior iteration envelopes, retaining their files and review audit.
            await using (var supersede = new NpgsqlCommand("""
                UPDATE workflow_evidence_requirements e SET state='Superseded',row_version=e.row_version+1,updated_at=now()
                FROM workflow_external_requests r
                WHERE e.tenant_id=@tenant AND e.document_id=@document AND e.workflow_instance_id=@instance
                  AND r.tenant_id=e.tenant_id AND r.workflow_instance_id=e.workflow_instance_id AND r.node_id=@node
                  AND r.request_payload_json->>'setupVersion'='1' AND r.request_payload_json->>'iteration'<>@iteration
                  AND r.request_payload_json->'evidenceRequirements'->>@item=e.evidence_requirement_id::text
                  AND e.state NOT IN ('Accepted','Waived','Superseded')
                """,connection,transaction))
            {
                supersede.Parameters.AddWithValue("tenant",tenantId);supersede.Parameters.AddWithValue("document",runtime.Instance.DocumentId);
                supersede.Parameters.AddWithValue("instance",instanceId);supersede.Parameters.AddWithValue("node",node.NodeId);
                supersede.Parameters.AddWithValue("iteration",iteration.ToString());supersede.Parameters.AddWithValue("item",item.RequirementId.ToString());
                await supersede.ExecuteNonQueryAsync(ct);
            }
            await using var create = new NpgsqlCommand("""
                INSERT INTO workflow_evidence_requirements(evidence_requirement_id,tenant_id,document_id,workflow_instance_id,definition_node_id,requirement_code,label,responsible_participant_id,minimum_file_count,maximum_file_count,maximum_file_size_bytes,state)
                VALUES (@id,@tenant,@document,@instance,@node,@code,@label,@participant,@minimum,1,52428800,'Requested')
                ON CONFLICT(workflow_instance_id,requirement_code) DO UPDATE SET requirement_code=EXCLUDED.requirement_code RETURNING evidence_requirement_id
                """, connection, transaction);
            create.Parameters.AddWithValue("id", Guid.NewGuid()); create.Parameters.AddWithValue("tenant", tenantId); create.Parameters.AddWithValue("document", runtime.Instance.DocumentId);
            create.Parameters.AddWithValue("instance", instanceId); create.Parameters.AddWithValue("node", node.NodeId);
            create.Parameters.AddWithValue("code", $"request-{item.RequirementId:N}-{iteration}"); create.Parameters.AddWithValue("label", item.Name);
            create.Parameters.AddWithValue("participant", participantId); create.Parameters.AddWithValue("minimum", item.Required ? 1 : 0);
            evidence[item.RequirementId] = (Guid)(await create.ExecuteScalarAsync(ct))!;
        }
        var fields = new List<WorkflowExternalInformationFieldDefinition>();
        foreach (var item in requested.Where(item => item.Kind == WorkflowRequirementKind.InformationUpdate))
        {
            await using var field = new NpgsqlCommand("""
                SELECT f.field_key,f.field_type,f.is_required FROM documents d JOIN document_type_fields f ON f.document_type_id=d.document_type_id
                WHERE d.tenant_id=@tenant AND d.document_id=@document AND d.document_type_id=@type AND f.field_id=@field AND NOT f.is_retired
                  AND NOT f.is_sensitive AND f.uniqueness_scope='None' AND f.field_type IN ('Text','MultilineText','Email','Number','Currency','Date','Checkbox')
                """, connection, transaction);
            field.Parameters.AddWithValue("tenant", tenantId); field.Parameters.AddWithValue("document", runtime.Instance.DocumentId);
            field.Parameters.AddWithValue("type", item.Field!.DocumentTypeId); field.Parameters.AddWithValue("field", item.Field.FieldId);
            await using var reader = await field.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return "DeliveryFailed";
            var kind = reader.GetString(1) switch { "MultilineText" => "Text", "Currency" => "Number", "Checkbox" => "Boolean", var value => value };
            fields.Add(new(item.RequirementId.ToString("N"), item.Name, kind, item.Required || reader.GetBoolean(2), 4000, reader.GetString(0)));
        }
        var payload = new WorkflowConfiguredExternalPayload(1, iteration, node.NodeKey, setup.Instructions,
            requested.Select(item => states.GetValueOrDefault(item.RequirementId) is { Status: WorkflowRequirementStatus.ChangesRequested, Reason: not null } progress
                ? item with { Instructions = string.Join("\n",new[]{item.Instructions,progress.Reason}.Where(text=>!string.IsNullOrWhiteSpace(text))) } : item).ToArray(), setup.Permissions, evidence, fields)
            { Invitation=new(1,contactId,contactHash,setup.Recipient.Field) };
        var configuration = new Dictionary<string, string> {
            ["requestKind"]="Information", ["requestTemplateKey"]=node.NodeKey, ["channel"]="Email",
            ["capabilityLifetime"]=$"PT{setup.DeadlineHours}H", ["dueDuration"]=$"PT{setup.DeadlineHours}H",
            ["maximumReminders"]=setup.MaximumReminders.ToString(), ["reminderInterval"]=$"PT{setup.ReminderIntervalHours}H"
        };
        return await CreateRuntimeExternalRequestAsync(connection, transaction, tenantId, instanceId, node with { Configuration = configuration }, actor, ct, payload, participantId);
    }

    private async ValueTask RecordConfiguredExternalOutcomeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid instanceId, WorkflowNodeDefinition node, string outcome, string actor, CancellationToken ct)
    {
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, ct);
        WorkflowExternalRequestSetupPolicy.TryRead(node, out var setup);
        if (outcome != "Completed")
        {
            var owner = setup!.ExceptionOwner;
            var config = new Dictionary<string, string> { ["participantUserIds"] = owner.UserId?.ToString() ?? "", ["participantGroupId"] = owner.GroupId?.ToString() ?? "" };
            var recipients = await ResolveParticipantsAsync(connection, transaction, tenantId, instanceId, owner.AssignmentMode, null, config, actor, ct);
            foreach (var recipient in recipients.Where(recipient => recipient.UserId is not null))
                await InsertUserNotificationAsync(connection, transaction, tenantId, recipient.UserId!, runtime.Instance.RoomId,
                    "WorkflowExternalRequestNeedsAttention", "WorkflowInstance", instanceId.ToString(), "Attention", "External request needs attention",
                    $"'{node.Name}' could not continue ({outcome}). Check the recipient email, invitation delivery and response deadline.",
                    $"/documents/{runtime.Instance.DocumentId}", true, actor, $"external-attention:{instanceId:N}:{node.NodeId:N}:{runtime.Instance.CurrentIteration}", ct);
            await InsertRuntimeAuditAsync(connection, transaction, tenantId, actor, AuditAction.WorkflowExternalRequestNeedsResolution, "WorkflowInstance", instanceId,
                runtime.Instance.DocumentId, instanceId, node.NodeId, new Dictionary<string,string> { ["outcome"]=outcome, ["notifiedRecipients"]=recipients.Count.ToString() }, ct);
            return;
        }
        WorkflowConfiguredExternalPayload? payload = null;
        Dictionary<string, JsonElement> submitted = [];
        await using (var request = new NpgsqlCommand("""
            SELECT r.request_payload_json::text,s.submission_json::text FROM workflow_external_requests r
            JOIN workflow_external_request_submissions s ON s.tenant_id=r.tenant_id AND s.external_request_id=r.external_request_id
            WHERE r.tenant_id=@tenant AND r.workflow_instance_id=@instance AND r.node_id=@node AND r.state='Completed'
              AND r.request_payload_json->>'setupVersion'='1' AND r.request_payload_json->>'iteration'=@iteration
            ORDER BY s.submitted_at DESC LIMIT 1
            """, connection, transaction))
        {
            request.Parameters.AddWithValue("tenant", tenantId); request.Parameters.AddWithValue("instance", instanceId); request.Parameters.AddWithValue("node", node.NodeId);
            request.Parameters.AddWithValue("iteration", runtime.Instance.CurrentIteration.ToString());
            await using var reader = await request.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) { payload = WorkflowConfiguredExternalRequest.Read(reader.GetString(0)); submitted = JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(reader.GetString(1))!; }
        }
        if (payload is null) return; // All selected items had already been supplied.
        var states = await ReadRequirementStatesAsync(connection, transaction, tenantId, instanceId, ct);
        var sources = await ReadRequirementSourcesAsync(connection, transaction, tenantId, runtime.Instance.DocumentId, ct);
        foreach (var item in payload.RequestedItems)
        {
            var old = states.GetValueOrDefault(item.RequirementId) ?? new(item.RequirementId, WorkflowRequirementStatus.Missing, null, null, null, null, 0);
            if (WorkflowRequirementPolicy.IsSatisfied(old.Status)) continue;
            var next = RefreshSource(item, old, sources, runtime.Instance.DocumentTypeId);
            if (item.Kind is WorkflowRequirementKind.Answer or WorkflowRequirementKind.Confirmation
                && submitted.TryGetValue(item.RequirementId.ToString("N"), out var response) && response.ValueKind == JsonValueKind.String)
                next = next with { Response = response.GetString(), Fingerprint = FingerprintResponse(response.GetString()) };
            if (item.Kind == WorkflowRequirementKind.Document && payload.EvidenceRequirements.TryGetValue(item.RequirementId, out var evidence))
            {
                await using var file = new NpgsqlCommand("SELECT content_item_id FROM workflow_evidence_files WHERE tenant_id=@tenant AND document_id=@document AND evidence_requirement_id=@evidence AND review_state<>'Superseded' ORDER BY created_at DESC LIMIT 1", connection, transaction);
                file.Parameters.AddWithValue("tenant", tenantId); file.Parameters.AddWithValue("document", runtime.Instance.DocumentId); file.Parameters.AddWithValue("evidence", evidence);
                if (await file.ExecuteScalarAsync(ct) is Guid content && sources.Files.TryGetValue(content, out var fingerprint)) next = next with { ContentId = content, Fingerprint = fingerprint };
            }
            if (next.Fingerprint is null) continue;
            next = next with { Status = WorkflowRequirementPolicy.Submitted(item), Reason = null };
            if (next != old) await WriteRequirementStateAsync(connection, transaction, tenantId, runtime.Instance, node.NodeId, next, "ExternalSubmission", actor, ct);
        }
    }
}
