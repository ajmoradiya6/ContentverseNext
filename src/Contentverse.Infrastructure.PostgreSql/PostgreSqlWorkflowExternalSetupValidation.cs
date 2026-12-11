using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRepository
{
    private static async ValueTask ValidateExternalSetupBindingsAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,SaveWorkflowCommand value,CancellationToken ct)
    {
        var errors=new List<WorkflowValidationError>();
        foreach(var node in value.Graph.Nodes.Where(WorkflowExternalRequestSetupPolicy.IsConfigured))
        {
            if(!WorkflowExternalRequestSetupPolicy.TryRead(node,out var setup) || setup is null)continue;
            var path=$"graph.nodes[{node.NodeKey}].configuration.externalRequestSetupJson";
            var fields=(value.Graph.Requirements?.Lists??[]).SelectMany(list=>list.Items)
                .Where(item=>setup.RequirementIds.Contains(item.RequirementId) && item.Field is not null).Select(item=>(Field:item.Field!, Recipient:false)).ToList();
            if(setup.Recipient.Field is not null)fields.Add((setup.Recipient.Field,true));
            foreach(var (field,recipient) in fields)
            {
                await using var check=new NpgsqlCommand("""
                    SELECT EXISTS(SELECT 1 FROM document_types d JOIN document_type_fields f ON f.document_type_id=d.document_type_id
                    WHERE d.tenant_id=@tenant AND d.document_type_id=@type AND d.lifecycle_status<>'Archived' AND f.field_id=@field AND NOT f.is_retired
                      AND CASE WHEN @recipient THEN f.field_type='Email' ELSE NOT f.is_sensitive AND f.uniqueness_scope='None'
                        AND f.field_type IN ('Text','MultilineText','Email','Number','Currency','Date','Checkbox') END)
                    """,connection,transaction);
                check.Parameters.AddWithValue("tenant",value.TenantId);check.Parameters.AddWithValue("type",field.DocumentTypeId);check.Parameters.AddWithValue("field",field.FieldId);check.Parameters.AddWithValue("recipient",recipient);
                if(await check.ExecuteScalarAsync(ct) is not true)errors.Add(new("WorkflowExternalFieldUnavailable",path+(recipient?".recipient.field":".requirementIds"),
                    recipient?"Choose an available email field in this organization.":"Choose an available, non-sensitive index field without a uniqueness policy in this organization."));
            }
            await using var owner=new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM users u LEFT JOIN saas_memberships m ON m.tenant_id=u.tenant_id AND m.user_id=u.user_id
                WHERE u.tenant_id=@tenant AND u.is_active AND
                  ((@user IS NOT NULL AND u.user_id=@user) OR (@group IS NOT NULL AND EXISTS(SELECT 1 FROM repository_groups g
                    JOIN repository_group_memberships gm ON gm.tenant_id=g.tenant_id AND gm.group_id=g.group_id
                    WHERE g.tenant_id=u.tenant_id AND g.group_id=@group AND g.is_active AND gm.user_id=u.user_id)))
                  AND (NOT EXISTS(SELECT 1 FROM saas_subscriptions s WHERE s.tenant_id=u.tenant_id)
                    OR (m.status='Active' AND (m.all_rooms_access
                      OR (@selected AND NOT EXISTS(SELECT 1 FROM unnest(@rooms::uuid[]) AS scope(room_id) WHERE NOT EXISTS(
                        SELECT 1 FROM saas_membership_rooms mr WHERE mr.tenant_id=u.tenant_id AND mr.user_id=u.user_id AND mr.room_id=scope.room_id)))))))
                """,connection,transaction);
            owner.Parameters.AddWithValue("tenant",value.TenantId);
            owner.Parameters.AddWithValue("user",NpgsqlDbType.Uuid,(object?)setup.ExceptionOwner.UserId??DBNull.Value);
            owner.Parameters.AddWithValue("group",NpgsqlDbType.Uuid,(object?)setup.ExceptionOwner.GroupId??DBNull.Value);
            owner.Parameters.AddWithValue("selected",value.RoomScope==WorkflowRoomScope.SelectedRooms);
            owner.Parameters.AddWithValue("rooms",value.RoomIds.ToArray());
            if(await owner.ExecuteScalarAsync(ct) is not true)errors.Add(new("WorkflowExternalOwnerUnavailable",path+".exceptionOwner","Choose an active internal user or group with access to this Workflow's rooms to handle problems."));
        }
        if(errors.Count>0)throw new WorkflowValidationException(errors);
    }
}
