using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlUnifiedDocumentWorkflowRepository
{
    public async ValueTask<WorkflowExternalRequestPublicView?> VerifyExternalRequestRecipientAsync(string capabilityToken,CancellationToken cancellationToken=default)
    {
        var hash=WorkflowExternalCapability.Hash(capabilityToken);
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await LockConfiguredRequestContextAsync(connection,transaction,hash,cancellationToken);
        // GET and mail scanners cannot verify. This explicit POST consumes no task
        // outcome, grants no tenant login, and never extends a reminder/deadline.
        await using var verify=new NpgsqlCommand("""
            UPDATE workflow_external_requests request SET recipient_verified_at=now(),row_version=row_version+1,updated_at=now()
            WHERE request.capability_hash=@hash AND request.request_payload_json->'invitation'->>'version'='1'
              AND request.recipient_verified_at IS NULL AND workflow_external_invitation_matches(request)
              AND request.state IN ('Pending','Queued','Delivered','Viewed','PartiallyCompleted')
            RETURNING request.tenant_id,request.document_id,request.workflow_instance_id,request.node_id,request.external_request_id
            """,connection,transaction);
        verify.Parameters.AddWithValue("hash",hash);
        await using(var reader=await verify.ExecuteReaderAsync(cancellationToken))
        {
            if(await reader.ReadAsync(cancellationToken))
            {
                var tenant=reader.GetString(0);var document=reader.GetGuid(1);var instance=reader.GetGuid(2);var node=reader.GetGuid(3);var request=reader.GetGuid(4);
                await reader.DisposeAsync();
                await InsertAuditAsync(connection,transaction,tenant,"external-capability",AuditAction.WorkflowExternalRequestRecipientVerified,"WorkflowExternalRequest",request,document,instance,node,
                    new Dictionary<string,string>{{"method","InvitationLink"},{"scope","RequestOnly"}},cancellationToken);
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return await FindExternalRequestPublicAsync(hash,cancellationToken);
    }
}
