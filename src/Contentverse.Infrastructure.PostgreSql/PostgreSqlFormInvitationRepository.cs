using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlFormInvitationRepository(NpgsqlDataSource dataSource) : IFormInvitationRepository
{
    private const string PublicSelect = """
        SELECT i.invitation_id,i.recipient_email,i.prefill_json::text,i.single_use,i.expires_at,
               p.publication_id,p.tenant_id,p.form_id,p.current_form_version_id,f.name,f.description,
               p.access_mode,p.status,p.available_from,p.available_until,p.submission_limit,
               (SELECT count(*) FROM form_submissions s
                WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired'),
               v.definition_json::text,v.access_policy_json::text,p.embed_origins_json::text
        FROM form_invitations i
        JOIN form_publications p ON p.tenant_id=i.tenant_id AND p.publication_id=i.publication_id
        JOIN forms f ON f.tenant_id=p.tenant_id AND f.form_id=p.form_id
        JOIN form_versions v ON v.tenant_id=p.tenant_id AND v.form_version_id=i.form_version_id
        """;

    public async ValueTask<IReadOnlyList<FormInvitationSummary>> ListAsync(string tenantId, Guid formId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.invitation_id,i.publication_id,i.form_version_id,i.recipient_email,i.prefill_json::text,
                   i.single_use,i.use_count,
                   CASE WHEN i.revoked_at IS NOT NULL THEN 'Revoked'
                        WHEN i.expires_at<=now() THEN 'Expired'
                        WHEN i.single_use AND i.consumed_at IS NOT NULL THEN 'Consumed' ELSE 'Active' END,
                   i.expires_at,i.created_at,i.created_by
            FROM form_invitations i JOIN form_publications p ON p.tenant_id=i.tenant_id AND p.publication_id=i.publication_id
            WHERE i.tenant_id=@tenant AND p.form_id=@form ORDER BY i.created_at DESC
            """);
        command.Parameters.AddWithValue("tenant",tenantId); command.Parameters.AddWithValue("form",formId);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken); var results=new List<FormInvitationSummary>();
        while(await reader.ReadAsync(cancellationToken)) results.Add(ReadSummary(reader)); return results;
    }

    public async ValueTask<FormInvitationSummary> CreateAsync(CreateFormInvitationCommand value,
        CancellationToken cancellationToken = default)
    {
        var email=value.RecipientEmail.Trim().ToLowerInvariant();
        if(email.Length is <3 or >320||!MailAddress.TryCreate(email,out _)) throw new FormValidationException("EmailInvalid","Enter a valid recipient email address.");
        if(value.Prefill.ValueKind!=JsonValueKind.Object) throw new FormValidationException("PrefillInvalid","Prefill must be a JSON object.");
        if(value.Prefill.GetRawText().Length>100_000||value.Prefill.EnumerateObject().Take(101).Count()>100)
            throw new FormValidationException("PrefillInvalid","Prefill must contain at most 100 fields and 100,000 characters.");
        var deliveryUrl=NormalizeDeliveryUrl(value.DeliveryUrl);
        if(!SafeHash(value.CapabilityHash)) throw new FormValidationException("InvitationCapabilityInvalid","A secure invitation capability is required.");
        if(value.ExpiresAt<=DateTimeOffset.UtcNow || value.ExpiresAt>DateTimeOffset.UtcNow.AddYears(1))
            throw new FormValidationException("InvitationExpiryInvalid","Invitation expiry must be within the next year.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        var publication=await FindFormPublicationAsync(connection,transaction,value.TenantId,value.FormId,cancellationToken,true)
            ?? throw new FormValidationException("InvitationPublicationUnavailable","Publish the form with Invitation only access first.");
        if(publication.AccessMode!=FormAccessMode.InvitationOnly || publication.Status!=FormPublicationStatus.Active)
            throw new FormValidationException("InvitationAccessRequired","The active publication must use Invitation only access.");
        var allowed=InputKeys(publication.Definition);
        foreach(var property in value.Prefill.EnumerateObject()) if(!allowed.Contains(property.Name))
            throw new FormValidationException("PrefillFieldInvalid",$"Prefill field '{property.Name}' is not part of the published form.");
        var id=Guid.NewGuid();
        await using var command=new NpgsqlCommand("""
            INSERT INTO form_invitations(invitation_id,tenant_id,publication_id,form_version_id,capability_hash,
                recipient_email,prefill_json,single_use,expires_at,created_by)
            VALUES(@id,@tenant,@publication,@version,@hash,@email,@prefill,@single,@expires,@user)
            RETURNING invitation_id,publication_id,form_version_id,recipient_email,prefill_json::text,single_use,
                use_count,'Active',expires_at,created_at,created_by
            """,connection,transaction);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("publication",publication.PublicationId);command.Parameters.AddWithValue("version",publication.FormVersionId);
        command.Parameters.AddWithValue("hash",value.CapabilityHash);command.Parameters.AddWithValue("email",email);
        command.Parameters.AddWithValue("prefill",NpgsqlDbType.Jsonb,value.Prefill.GetRawText());command.Parameters.AddWithValue("single",value.SingleUse);
        command.Parameters.AddWithValue("expires",value.ExpiresAt);command.Parameters.AddWithValue("user",value.ChangedBy);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);await reader.ReadAsync(cancellationToken);
        var saved=ReadSummary(reader);await reader.DisposeAsync();
        if(deliveryUrl is not null)
            await InsertInvitationEmailAsync(connection,transaction,value,saved,email,deliveryUrl,cancellationToken);
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormInvitationCreated,saved.InvitationId,
            new Dictionary<string,string>{{"formId",value.FormId.ToString()},{"recipientHash",Hash(email)},
                {"singleUse",saved.SingleUse.ToString()},{"emailQueued",(deliveryUrl is not null).ToString()}},cancellationToken);
        await transaction.CommitAsync(cancellationToken);return saved;
    }

    public async ValueTask<bool> RevokeAsync(string tenantId,Guid formId,Guid invitationId,string changedBy,CancellationToken cancellationToken=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command=new NpgsqlCommand("""
            UPDATE form_invitations i SET revoked_at=now()
            FROM form_publications p
            WHERE i.tenant_id=@tenant AND i.invitation_id=@id AND i.publication_id=p.publication_id
              AND p.tenant_id=i.tenant_id AND p.form_id=@form AND i.revoked_at IS NULL AND i.expires_at>now()
            """,connection,transaction);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("form",formId);command.Parameters.AddWithValue("id",invitationId);
        if(await command.ExecuteNonQueryAsync(cancellationToken)!=1)return false;
        await InsertAuditAsync(connection,transaction,tenantId,changedBy,AuditAction.FormInvitationRevoked,invitationId,
            new Dictionary<string,string>{{"formId",formId.ToString()}},cancellationToken);
        await transaction.CommitAsync(cancellationToken);return true;
    }

    public async ValueTask<PublicFormInvitation?> FindPublicAsync(string hash,CancellationToken cancellationToken=default)
    {
        if(!SafeHash(hash))return null;
        await using var command=dataSource.CreateCommand(PublicSelect+"\n"+"""
            WHERE i.capability_hash=@hash AND i.revoked_at IS NULL AND i.expires_at>now()
              AND (NOT i.single_use OR i.consumed_at IS NULL) AND p.access_mode='InvitationOnly'
            """);
        command.Parameters.AddWithValue("hash",hash);await using var reader=await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)?ReadPublic(reader):null;
    }

    public async ValueTask<StartInvitedSubmissionResult> StartSubmissionAsync(StartInvitedSubmissionCommand value,
        CancellationToken cancellationToken=default)
    {
        if(!SafeHash(value.InvitationCapabilityHash)||!SafeHash(value.AccessCapabilityHash)||
           !SafeHash(value.MutationKeyHash)||!SafeHash(value.VerificationCapabilityHash))
            throw new FormValidationException("InvitationCapabilityInvalid","Secure invitation and submission capabilities are required.");
        var now=DateTimeOffset.UtcNow;
        if(value.SubmissionExpiresAt<=now||value.AccessExpiresAt<=now||
           value.SubmissionExpiresAt>now.AddYears(1)||value.AccessExpiresAt>now.AddYears(1))
            throw new FormValidationException("InvitationSubmissionExpiryInvalid","Invitation submission capabilities must expire within one year.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var find=new NpgsqlCommand(PublicSelect+"\n"+"""
            WHERE i.capability_hash=@hash AND i.revoked_at IS NULL AND i.expires_at>now()
              AND (NOT i.single_use OR i.consumed_at IS NULL) AND p.access_mode='InvitationOnly'
              AND p.status='Active' AND (p.available_from IS NULL OR p.available_from<=now())
              AND (p.available_until IS NULL OR p.available_until>now())
              AND (p.submission_limit IS NULL OR (SELECT count(*) FROM form_submissions s
                   WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired')<p.submission_limit)
            FOR UPDATE OF i,p
            """,connection,transaction);
        find.Parameters.AddWithValue("hash",value.InvitationCapabilityHash);
        PublicFormInvitation invitation;
        await using(var reader=await find.ExecuteReaderAsync(cancellationToken))
        { if(!await reader.ReadAsync(cancellationToken)) throw new FormValidationException("InvitationUnavailable","This invitation is expired, revoked, or already used."); invitation=ReadPublic(reader); }
        await using(var capacity=new NpgsqlCommand("""
            SELECT p.submission_limit IS NULL OR
                   (SELECT count(*) FROM form_submissions s
                    WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired')<p.submission_limit
            FROM form_publications p WHERE p.tenant_id=@tenant AND p.publication_id=@publication
            """,connection,transaction))
        {
            capacity.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);
            capacity.Parameters.AddWithValue("publication",invitation.Publication.PublicationId);
            if((bool?)await capacity.ExecuteScalarAsync(cancellationToken)!=true)
                throw new FormValidationException("InvitationUnavailable","This form is no longer accepting submissions.");
        }
        await using(var verification=new NpgsqlCommand("""
            UPDATE form_verification_capabilities SET consumed_at=now()
            WHERE capability_hash=@hash AND tenant_id=@tenant AND publication_id=@publication
              AND lower(email)=lower(@email) AND consumed_at IS NULL AND expires_at>now()
            """,connection,transaction))
        {
            verification.Parameters.AddWithValue("hash",value.VerificationCapabilityHash);
            verification.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);
            verification.Parameters.AddWithValue("publication",invitation.Publication.PublicationId);
            verification.Parameters.AddWithValue("email",invitation.RecipientEmail);
            if(await verification.ExecuteNonQueryAsync(cancellationToken)!=1)
                throw new FormValidationException("VerificationRequired","Verify the invited email before continuing.");
        }
        var submissionId=Guid.NewGuid();
        await using(var insert=new NpgsqlCommand("""
            INSERT INTO form_submissions(submission_id,tenant_id,publication_id,form_version_id,mutation_key_hash,
                verified_email,status,answers_json,expires_at)
            VALUES(@id,@tenant,@publication,@version,@mutation,@email,'Draft',@answers,@expires)
            """,connection,transaction))
        {
            insert.Parameters.AddWithValue("id",submissionId);insert.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);
            insert.Parameters.AddWithValue("publication",invitation.Publication.PublicationId);insert.Parameters.AddWithValue("version",invitation.Publication.FormVersionId);
            insert.Parameters.AddWithValue("mutation",value.MutationKeyHash);insert.Parameters.AddWithValue("email",invitation.RecipientEmail);
            insert.Parameters.AddWithValue("answers",NpgsqlDbType.Jsonb,invitation.Prefill.GetRawText());insert.Parameters.AddWithValue("expires",value.SubmissionExpiresAt);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using(var consume=new NpgsqlCommand("""
            UPDATE form_invitations SET use_count=use_count+1,
                consumed_at=CASE WHEN single_use THEN now() ELSE consumed_at END
            WHERE tenant_id=@tenant AND invitation_id=@id
            """,connection,transaction))
        {consume.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);consume.Parameters.AddWithValue("id",invitation.InvitationId);await consume.ExecuteNonQueryAsync(cancellationToken);}
        await using(var access=new NpgsqlCommand("""
            INSERT INTO form_invitation_access_capabilities(capability_hash,tenant_id,publication_id,invitation_id,expires_at)
            VALUES(@hash,@tenant,@publication,@invitation,@expires)
            """,connection,transaction))
        {access.Parameters.AddWithValue("hash",value.AccessCapabilityHash);access.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);access.Parameters.AddWithValue("publication",invitation.Publication.PublicationId);access.Parameters.AddWithValue("invitation",invitation.InvitationId);access.Parameters.AddWithValue("expires",value.AccessExpiresAt);await access.ExecuteNonQueryAsync(cancellationToken);}
        await InsertAuditAsync(connection,transaction,invitation.Publication.TenantId,"external-capability",
            AuditAction.FormInvitationConsumed,invitation.InvitationId,
            new Dictionary<string,string>{{"formId",invitation.Publication.FormId.ToString()},
                {"submissionId",submissionId.ToString()},{"singleUse",invitation.SingleUse.ToString()}},cancellationToken);
        await InsertSubmissionAuditAsync(connection,transaction,invitation,submissionId,value.SubmissionExpiresAt,cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new(submissionId,invitation.Publication.PublicationId,invitation.Publication.FormVersionId,
            FormSubmissionStatus.Draft,invitation.Prefill,value.SubmissionExpiresAt,DateTimeOffset.UtcNow),invitation.Publication,
            invitation.RecipientEmail,invitation.Prefill);
    }

    private static async ValueTask<PublicFormPublication?> FindFormPublicationAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction,string tenantId,Guid formId,CancellationToken ct,bool lockPublication=false)
    {
        await using var command=new NpgsqlCommand("""
            SELECT p.publication_id,p.tenant_id,p.form_id,p.current_form_version_id,f.name,f.description,p.access_mode,p.status,
                p.available_from,p.available_until,p.submission_limit,
                (SELECT count(*) FROM form_submissions s
                 WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired'),
                v.definition_json::text,v.access_policy_json::text,p.embed_origins_json::text
            FROM form_publications p JOIN forms f ON f.tenant_id=p.tenant_id AND f.form_id=p.form_id
            JOIN form_versions v ON v.tenant_id=p.tenant_id AND v.form_version_id=p.current_form_version_id
            WHERE p.tenant_id=@tenant AND p.form_id=@form
            """+(lockPublication?" FOR UPDATE OF p":""),connection,transaction);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("form",formId);
        await using var reader=await command.ExecuteReaderAsync(ct);return await reader.ReadAsync(ct)?ReadPublication(reader,0):null;
    }
    private static FormInvitationSummary ReadSummary(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),Json(r.GetString(4)),r.GetBoolean(5),r.GetInt32(6),r.GetString(7),r.GetFieldValue<DateTimeOffset>(8),r.GetFieldValue<DateTimeOffset>(9),r.GetString(10));
    private static PublicFormInvitation ReadPublic(NpgsqlDataReader r)=>new(r.GetGuid(0),ReadPublication(r,5),r.GetString(1),Json(r.GetString(2)),r.GetBoolean(3),r.GetFieldValue<DateTimeOffset>(4));
    private static PublicFormPublication ReadPublication(NpgsqlDataReader r,int i)=>new(r.GetGuid(i),r.GetString(i+1),r.GetGuid(i+2),r.GetGuid(i+3),r.GetString(i+4),r.IsDBNull(i+5)?null:r.GetString(i+5),Enum.Parse<FormAccessMode>(r.GetString(i+6)),Enum.Parse<FormPublicationStatus>(r.GetString(i+7)),r.IsDBNull(i+8)?null:r.GetFieldValue<DateTimeOffset>(i+8),r.IsDBNull(i+9)?null:r.GetFieldValue<DateTimeOffset>(i+9),r.IsDBNull(i+10)?null:r.GetInt64(i+10),r.GetInt64(i+11),Json(r.GetString(i+12)),Json(r.GetString(i+13)),JsonSerializer.Deserialize<string[]>(r.GetString(i+14))??[]);
    private static JsonElement Json(string value){using var document=JsonDocument.Parse(value);return document.RootElement.Clone();}
    private static HashSet<string> InputKeys(JsonElement definition)=>definition.GetProperty("pages").EnumerateArray().SelectMany(p=>p.GetProperty("elements").EnumerateArray()).Where(e=>e.TryGetProperty("elementKey",out _)).Select(e=>e.GetProperty("elementKey").GetString()!).ToHashSet(StringComparer.Ordinal);
    private static bool SafeHash(string value)=>value.Length==64&&value.All(Uri.IsHexDigit);
    private static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string? NormalizeDeliveryUrl(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        var text=value.Trim();
        if(text.Length>2000||!Uri.TryCreate(text,UriKind.Absolute,out var uri)||
           uri.Scheme is not ("https" or "http")||(uri.Scheme=="http"&&!uri.IsLoopback)||
           !string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Fragment))
            throw new FormValidationException("InvitationDeliveryUrlInvalid","The invitation delivery URL must use HTTPS; HTTP is limited to local development.");
        return uri.AbsoluteUri;
    }
    private static async ValueTask InsertInvitationEmailAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        CreateFormInvitationCommand value,FormInvitationSummary invitation,string recipient,string deliveryUrl,
        CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO email_notification_jobs(notification_id,tenant_id,room_id,requested_by_user_id,
                idempotency_key,correlation_id,to_addresses_json,cc_addresses_json,bcc_addresses_json,
                subject,body,body_format,max_attempts,created_at)
            VALUES(@id,@tenant,NULL,'public-form-invitation',@idempotency,@correlation,@to,'[]'::jsonb,'[]'::jsonb,
                'Secure form invitation',@body,'PlainText',5,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("idempotency",$"form-invitation:{invitation.InvitationId:N}");
        command.Parameters.AddWithValue("correlation",invitation.InvitationId.ToString("N"));
        command.Parameters.AddWithValue("to",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new[]{recipient}));
        command.Parameters.AddWithValue("body",$"You have been invited to complete a secure form. Open this link before {invitation.ExpiresAt:u}: {deliveryUrl}");
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,string actor,string action,Guid invitationId,IReadOnlyDictionary<string,string> metadata,
        CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormInvitation',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",action);
        command.Parameters.AddWithValue("entity",invitationId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertSubmissionAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        PublicFormInvitation invitation,Guid submissionId,DateTimeOffset expiresAt,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'external-capability',@action,'FormSubmission',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",invitation.Publication.TenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormSubmissionStarted);command.Parameters.AddWithValue("entity",submissionId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["publicationId"]=invitation.Publication.PublicationId.ToString(),
            ["invitationId"]=invitation.InvitationId.ToString(),
            ["accessMode"]=FormAccessMode.InvitationOnly.ToString(),
            ["verifiedRecipientHash"]=Hash(invitation.RecipientEmail),
            ["expiresAt"]=expiresAt.ToString("O")
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
}
