using System.Net.Mail;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlPublicFormRepository(NpgsqlDataSource dataSource) : IPublicFormRepository
{
    public async ValueTask<bool> TryAcquireRateLimitAsync(string key, int maximum, TimeSpan window, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO form_public_rate_limits(rate_key_hash,window_started_at,request_count,expires_at)
            VALUES (@key,now(),1,now()+@window)
            ON CONFLICT (rate_key_hash) DO UPDATE SET
                window_started_at=CASE WHEN form_public_rate_limits.expires_at <= now() THEN now() ELSE form_public_rate_limits.window_started_at END,
                request_count=CASE WHEN form_public_rate_limits.expires_at <= now() THEN 1 ELSE form_public_rate_limits.request_count+1 END,
                expires_at=CASE WHEN form_public_rate_limits.expires_at <= now() THEN now()+@window ELSE form_public_rate_limits.expires_at END
            RETURNING request_count <= @maximum
            """);
        command.Parameters.AddWithValue("key", key); command.Parameters.AddWithValue("window", window); command.Parameters.AddWithValue("maximum", maximum);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    public async ValueTask CreateVerificationChallengeAsync(CreateFormVerificationChallengeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var value=command.Challenge;
        if(value.ChallengeId==Guid.Empty||value.PublicationId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||
           value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.Email)||string.IsNullOrWhiteSpace(value.CodeHash)||
           !Enum.IsDefined(typeof(FormVerificationDeliveryKind),command.DeliveryKind))
            throw new FormValidationException("VerificationChallengeInvalid","The verification challenge is invalid.");
        var email=value.Email.Trim().ToLowerInvariant();
        if(email.Length is < 3 or > 320||!MailAddress.TryCreate(email,out var parsed)||
           !string.Equals(parsed.Address,email,StringComparison.OrdinalIgnoreCase))
            throw new FormValidationException("EmailInvalid","Enter a valid email address.");
        if(string.IsNullOrEmpty(command.VerificationCode)||command.VerificationCode.Length!=6||command.VerificationCode.Any(c=>c is < '0' or > '9')||
           value.CodeHash.Length!=64||value.CodeHash.Any(c=>!Uri.IsHexDigit(c))||
           !PublicFormCapability.Matches(value.CodeHash,PublicFormCapability.OtpHash(value.ChallengeId,command.VerificationCode)))
            throw new FormValidationException("VerificationChallengeInvalid","The verification challenge is invalid.");
        var now=DateTimeOffset.UtcNow;
        if(value.Attempts!=0||value.ConsumedAt is not null||value.ExpiresAt<=now||value.ExpiresAt>now.AddMinutes(30))
            throw new FormValidationException("VerificationChallengeInvalid","The verification challenge is invalid.");
        var name=SafeSubjectName(command.FormName);
        var invitation=command.DeliveryKind==FormVerificationDeliveryKind.Invitation;
        var actor=invitation?"public-form-invitation-verification":"public-form-verification";
        var idempotency=invitation?$"form-invite-otp:{value.ChallengeId:N}":$"form-otp:{value.ChallengeId:N}";
        var subject=invitation?$"Verification code for {name}":$"Your verification code for {name}";

        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using(var insertChallenge=new NpgsqlCommand("""
            INSERT INTO form_verification_challenges(challenge_id,tenant_id,publication_id,email,code_hash,attempts,expires_at)
            VALUES (@id,@tenant,@publication,@email,@hash,0,@expires)
            """,connection,transaction))
        {
            insertChallenge.Parameters.AddWithValue("id",value.ChallengeId);insertChallenge.Parameters.AddWithValue("tenant",value.TenantId);
            insertChallenge.Parameters.AddWithValue("publication",value.PublicationId);insertChallenge.Parameters.AddWithValue("email",email);
            insertChallenge.Parameters.AddWithValue("hash",value.CodeHash);insertChallenge.Parameters.AddWithValue("expires",value.ExpiresAt);
            await insertChallenge.ExecuteNonQueryAsync(cancellationToken);
        }
        await using(var insertEmail=new NpgsqlCommand("""
            INSERT INTO email_notification_jobs(notification_id,tenant_id,room_id,requested_by_user_id,
                idempotency_key,correlation_id,to_addresses_json,cc_addresses_json,bcc_addresses_json,
                subject,body,body_format,max_attempts,created_at)
            VALUES(@notification,@tenant,NULL,@actor,@idempotency,@correlation,@to,'[]'::jsonb,'[]'::jsonb,
                @subject,@body,'PlainText',5,now())
            """,connection,transaction))
        {
            insertEmail.Parameters.AddWithValue("notification",Guid.NewGuid());insertEmail.Parameters.AddWithValue("tenant",value.TenantId);
            insertEmail.Parameters.AddWithValue("actor",actor);insertEmail.Parameters.AddWithValue("idempotency",idempotency);
            insertEmail.Parameters.AddWithValue("correlation",value.ChallengeId.ToString("N"));
            insertEmail.Parameters.AddWithValue("to",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new[]{email}));
            insertEmail.Parameters.AddWithValue("subject",subject);
            insertEmail.Parameters.AddWithValue("body",$"Your Contentverse verification code is {command.VerificationCode}. It expires in 10 minutes.");
            await insertEmail.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertVerificationAuditAsync(connection,transaction,value,actor,email,command.DeliveryKind,cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<FormVerificationChallenge?> FindVerificationChallengeAsync(string tenantId,Guid publicationId,Guid id,CancellationToken cancellationToken=default)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           publicationId==Guid.Empty||id==Guid.Empty)
            return null;
        await using var command = dataSource.CreateCommand("""
            SELECT challenge_id,tenant_id,publication_id,email,code_hash,attempts,expires_at,consumed_at
            FROM form_verification_challenges WHERE tenant_id=@tenant AND challenge_id=@id AND publication_id=@publication
              AND consumed_at IS NULL AND expires_at > now() AND attempts < 5
            """);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("id",id);
        command.Parameters.AddWithValue("publication",publicationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken); if (!await reader.ReadAsync(cancellationToken)) return null;
        return new(reader.GetGuid(0),reader.GetString(1),reader.GetGuid(2),reader.GetString(3),reader.GetString(4),reader.GetInt32(5),reader.GetFieldValue<DateTimeOffset>(6),reader.IsDBNull(7)?null:reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async ValueTask RecordVerificationFailureAsync(RecordFormVerificationFailureCommand value,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if(value.ChallengeId==Guid.Empty||value.PublicationId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||
           value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           !Enum.IsDefined(typeof(FormVerificationDeliveryKind),value.DeliveryKind))
            throw new FormValidationException("VerificationChallengeInvalid","The verification challenge is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        string email;int attempts;DateTimeOffset expiresAt;
        await using(var update=new NpgsqlCommand("""
            UPDATE form_verification_challenges SET attempts=attempts+1
            WHERE challenge_id=@id AND tenant_id=@tenant AND publication_id=@publication
              AND consumed_at IS NULL AND expires_at>now() AND attempts<5
            RETURNING email,attempts,expires_at
            """,connection,transaction))
        {
            update.Parameters.AddWithValue("id",value.ChallengeId);update.Parameters.AddWithValue("tenant",value.TenantId);
            update.Parameters.AddWithValue("publication",value.PublicationId);await using var reader=await update.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))return;
            email=reader.GetString(0);attempts=reader.GetInt32(1);expiresAt=reader.GetFieldValue<DateTimeOffset>(2);
        }
        var actor=value.DeliveryKind==FormVerificationDeliveryKind.Invitation
            ?"public-form-invitation-verification":"public-form-verification";
        await InsertAuditAsync(connection,transaction,value.TenantId,actor,AuditAction.FormVerificationFailed,
            "FormVerificationChallenge",value.ChallengeId,false,"VerificationCodeMismatch",new Dictionary<string,string>
            {
                ["publicationId"]=value.PublicationId.ToString(),["deliveryKind"]=value.DeliveryKind.ToString(),
                ["recipientHash"]=PublicFormCapability.Hash(email),["attempts"]=attempts.ToString(),
                ["remainingAttempts"]=(5-attempts).ToString(),["expiresAt"]=expiresAt.ToString("O")
            },cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask CompleteVerificationAsync(CompleteFormVerificationCommand value,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var expected=string.IsNullOrWhiteSpace(value.ExpectedEmail)?null:value.ExpectedEmail.Trim().ToLowerInvariant();
        var now=DateTimeOffset.UtcNow;
        if(value.ChallengeId==Guid.Empty||value.PublicationId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||
           value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.CapabilityHash)||value.CapabilityHash.Length!=64||value.CapabilityHash.Any(c=>!Uri.IsHexDigit(c))||
           value.CapabilityExpiresAt<=now||value.CapabilityExpiresAt>now.AddHours(2)||
           !Enum.IsDefined(typeof(FormVerificationDeliveryKind),value.DeliveryKind)||
           (expected is not null&&(expected.Length is < 3 or > 320||!MailAddress.TryCreate(expected,out var parsed)||
                                  !string.Equals(parsed.Address,expected,StringComparison.OrdinalIgnoreCase))))
            throw new FormValidationException("VerificationCompletionInvalid","The verification completion is invalid.");
        var actor=value.DeliveryKind==FormVerificationDeliveryKind.Invitation
            ?"public-form-invitation-verification":"public-form-verification";
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        string email;
        await using(var consume=new NpgsqlCommand("""
            UPDATE form_verification_challenges SET consumed_at=now()
            WHERE challenge_id=@id AND tenant_id=@tenant AND publication_id=@publication
              AND consumed_at IS NULL AND expires_at>now() AND attempts<5
              AND (@expected IS NULL OR lower(email)=@expected)
            RETURNING email
            """,connection,transaction))
        {
            consume.Parameters.AddWithValue("id",value.ChallengeId);consume.Parameters.AddWithValue("tenant",value.TenantId);
            consume.Parameters.AddWithValue("publication",value.PublicationId);
            consume.Parameters.AddWithValue("expected",NpgsqlDbType.Text,(object?)expected??DBNull.Value);
            email=(string?)await consume.ExecuteScalarAsync(cancellationToken)
                ??throw new FormValidationException("VerificationExpired","Request a new verification code.");
        }
        await using(var capability=new NpgsqlCommand("""
            INSERT INTO form_verification_capabilities(capability_hash,tenant_id,publication_id,email,expires_at)
            VALUES (@hash,@tenant,@publication,@email,@expires)
            """,connection,transaction))
        {
            capability.Parameters.AddWithValue("hash",value.CapabilityHash);capability.Parameters.AddWithValue("tenant",value.TenantId);
            capability.Parameters.AddWithValue("publication",value.PublicationId);capability.Parameters.AddWithValue("email",email);
            capability.Parameters.AddWithValue("expires",value.CapabilityExpiresAt);
            await capability.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertVerificationCompletionAuditAsync(connection,transaction,value,actor,email,cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<PublicFormPublication?> FindPublicationAsync(string publicationKeyHash, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT p.publication_id, p.tenant_id, p.form_id, p.current_form_version_id,
                   f.name, f.description, p.access_mode, p.status, p.available_from,
                   p.available_until, p.submission_limit,
                   (SELECT count(*) FROM form_submissions s
                    WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status <> 'Expired'),
                   v.definition_json, v.access_policy_json, p.embed_origins_json::text
            FROM form_publications p
            JOIN forms f ON f.tenant_id=p.tenant_id AND f.form_id=p.form_id
            JOIN form_versions v ON v.tenant_id=p.tenant_id AND v.form_version_id=p.current_form_version_id
            WHERE p.publication_key_hash=@hash OR EXISTS (
                SELECT 1 FROM form_invitation_access_capabilities c
                WHERE c.tenant_id=p.tenant_id AND c.publication_id=p.publication_id
                  AND c.capability_hash=@hash AND c.expires_at>now())
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("hash", publicationKeyHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            Enum.Parse<FormAccessMode>(reader.GetString(6)), Enum.Parse<FormPublicationStatus>(reader.GetString(7)),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetInt64(10), reader.GetInt64(11),
            Json(reader.GetString(12)), Json(reader.GetString(13)),
            JsonSerializer.Deserialize<string[]>(reader.GetString(14)) ?? []);
    }

    public async ValueTask<FormSubmissionDraft> CreateSubmissionAsync(CreateFormSubmissionCommand value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var verificationHash=string.IsNullOrWhiteSpace(value.VerificationCapabilityHash)?null:value.VerificationCapabilityHash;
        var now=DateTimeOffset.UtcNow;
        if(value.PublicationId==Guid.Empty||value.FormVersionId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||
           value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.MutationKeyHash)||value.MutationKeyHash.Length!=64||value.MutationKeyHash.Any(c=>!Uri.IsHexDigit(c))||
           (verificationHash is not null&&(verificationHash.Length!=64||verificationHash.Any(c=>!Uri.IsHexDigit(c))))||
           value.ExpiresAt<=now||value.ExpiresAt>now.AddYears(1))
            throw new FormValidationException("SubmissionCapabilityInvalid","Valid submission capabilities are required.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        string accessMode;
        await using(var publication=new NpgsqlCommand("""
            SELECT p.access_mode FROM form_publications p
            WHERE p.tenant_id=@tenant AND p.publication_id=@publication AND p.current_form_version_id=@version
              AND p.status='Active' AND (p.available_from IS NULL OR p.available_from<=now())
              AND (p.available_until IS NULL OR p.available_until>now())
              AND (p.submission_limit IS NULL OR
                   (SELECT count(*) FROM form_submissions s
                    WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired')<p.submission_limit)
            FOR UPDATE OF p
            """,connection,transaction))
        {
            publication.Parameters.AddWithValue("tenant",value.TenantId);publication.Parameters.AddWithValue("publication",value.PublicationId);
            publication.Parameters.AddWithValue("version",value.FormVersionId);
            accessMode=(string?)await publication.ExecuteScalarAsync(cancellationToken)
                ??throw new FormValidationException("SubmissionUnavailable","The published form is no longer accepting submissions.");
        }
        await using(var capacity=new NpgsqlCommand("""
            SELECT p.submission_limit IS NULL OR
                   (SELECT count(*) FROM form_submissions s
                    WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id AND s.status<>'Expired')<p.submission_limit
            FROM form_publications p WHERE p.tenant_id=@tenant AND p.publication_id=@publication
            """,connection,transaction))
        {
            capacity.Parameters.AddWithValue("tenant",value.TenantId);capacity.Parameters.AddWithValue("publication",value.PublicationId);
            if((bool?)await capacity.ExecuteScalarAsync(cancellationToken)!=true)
                throw new FormValidationException("SubmissionUnavailable","The published form is no longer accepting submissions.");
        }
        string? email=null;
        if(string.Equals(accessMode,nameof(FormAccessMode.VerifiedEmail),StringComparison.Ordinal))
        {
            if(verificationHash is null)throw new FormValidationException("VerificationRequired","Verify your email before continuing.");
            await using var verification=new NpgsqlCommand("""
                UPDATE form_verification_capabilities SET consumed_at=now()
                WHERE capability_hash=@hash AND tenant_id=@tenant AND publication_id=@publication
                  AND consumed_at IS NULL AND expires_at>now()
                RETURNING email
                """,connection,transaction);
            verification.Parameters.AddWithValue("hash",verificationHash);verification.Parameters.AddWithValue("tenant",value.TenantId);
            verification.Parameters.AddWithValue("publication",value.PublicationId);
            email=(string?)await verification.ExecuteScalarAsync(cancellationToken)
                ??throw new FormValidationException("VerificationRequired","Verify your email before continuing.");
        }
        else if(!string.Equals(accessMode,nameof(FormAccessMode.Public),StringComparison.Ordinal)||verificationHash is not null)
            throw new FormValidationException("SubmissionCapabilityInvalid","Use the access method configured for this form.");
        var id = Guid.NewGuid();
        await using var command = new NpgsqlCommand("""
            INSERT INTO form_submissions(submission_id, tenant_id, publication_id, form_version_id,
                mutation_key_hash, verified_email, status, expires_at)
            VALUES (@id,@tenant,@publication,@version,@key,@email,'Draft',@expires)
            RETURNING submission_id, publication_id, form_version_id, status, answers_json, expires_at, updated_at
            """,connection,transaction);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("publication", value.PublicationId); command.Parameters.AddWithValue("version", value.FormVersionId);
        command.Parameters.AddWithValue("key", value.MutationKeyHash); command.Parameters.AddWithValue("email", NpgsqlDbType.Text, (object?)email ?? DBNull.Value);
        command.Parameters.AddWithValue("expires", value.ExpiresAt);
        var result=await ReadRequired(command,cancellationToken,"The published form is no longer accepting submissions.");
        await InsertSubmissionStartedAuditAsync(connection,transaction,value.TenantId,id,value.PublicationId,
            accessMode,email,value.ExpiresAt,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return result;
    }

    public async ValueTask<FormSubmissionDraft?> FindSubmissionAsync(string tenantId,Guid publicationId,Guid id,string key,CancellationToken cancellationToken=default)
    {
        ValidateSubmissionCapabilityIdentity(tenantId,publicationId,id,key);
        await using var command = dataSource.CreateCommand("""
            SELECT submission_id, publication_id, form_version_id, status, answers_json, expires_at, updated_at
            FROM form_submissions WHERE tenant_id=@tenant AND publication_id=@publication
              AND submission_id=@id AND mutation_key_hash=@key AND expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("publication",publicationId);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("key",key);
        return await Read(command, cancellationToken);
    }

    public async ValueTask<FormSubmissionDraft> SaveAnswersAsync(string tenantId,Guid publicationId,Guid id,string key,
        JsonElement answers,CancellationToken cancellationToken=default)
    {
        ValidateSubmissionCapabilityIdentity(tenantId,publicationId,id,key);
        if(answers.ValueKind!=JsonValueKind.Object)
            throw new FormValidationException("AnswersInvalid","The draft answers are invalid.");
        var answerJson=answers.GetRawText();var fieldCount=answers.EnumerateObject().Count();
        if(answerJson.Length>2_000_000||fieldCount>500)
            throw new FormValidationException("AnswersInvalid","The draft answers exceed the supported size.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE form_submissions SET answers_json=@answers, updated_at=now(), row_version=row_version+1
            WHERE tenant_id=@tenant AND publication_id=@publication AND submission_id=@id
              AND mutation_key_hash=@key AND status='Draft' AND expires_at > now()
            RETURNING submission_id, publication_id, form_version_id, status, answers_json, expires_at, updated_at
            """,connection,transaction);
        command.Parameters.AddWithValue("answers",NpgsqlDbType.Jsonb,answerJson);command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("publication",publicationId);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("key",key);
        var result=await ReadRequired(command,cancellationToken,"The submission is unavailable or already submitted.");
        await InsertDraftSavedAuditAsync(connection,transaction,tenantId,result,fieldCount,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return result;
    }

    public async ValueTask<FormSubmissionUpload> CreateUploadAsync(CreateFormUploadCommand value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if(value.SubmissionId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||value.TenantId.Length>200||
           value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.FieldKey)||value.FieldKey.Length>160||value.FieldKey.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.FileName)||value.FileName.Length>255||value.FileName.Any(char.IsControl)||
           value.FileName.Contains('/')||value.FileName.Contains('\\')||
           string.IsNullOrWhiteSpace(value.MediaType)||value.MediaType.Length>160||value.MediaType.Any(char.IsControl)||
           value.SizeBytes<=0||value.SizeBytes>25L*1024*1024||value.MaximumFiles is <1 or >100)
            throw new FormValidationException("UploadInvalid","The upload request is invalid.");
        var id = Guid.NewGuid();
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        DateTimeOffset expiresAt;
        await using(var submission=new NpgsqlCommand("""
            SELECT expires_at FROM form_submissions
            WHERE tenant_id=@tenant AND submission_id=@submission AND status='Draft' AND expires_at>now()
            FOR UPDATE
            """,connection,transaction))
        {
            submission.Parameters.AddWithValue("tenant",value.TenantId);submission.Parameters.AddWithValue("submission",value.SubmissionId);
            expiresAt=(DateTimeOffset?)await submission.ExecuteScalarAsync(cancellationToken)
                ??throw new FormValidationException("SubmissionUnavailable","The submission is unavailable or already submitted.");
        }
        await using(var count=new NpgsqlCommand("""
            SELECT count(*)::int FROM form_submission_uploads
            WHERE tenant_id=@tenant AND submission_id=@submission AND field_key=@field AND status NOT IN ('Expired','Rejected')
            """,connection,transaction))
        {
            count.Parameters.AddWithValue("tenant",value.TenantId);count.Parameters.AddWithValue("submission",value.SubmissionId);
            count.Parameters.AddWithValue("field",value.FieldKey);
            if((int)(await count.ExecuteScalarAsync(cancellationToken)??0)>=value.MaximumFiles)
                throw new FormValidationException("UploadCountExceeded","This field already has the maximum number of files.");
        }
        await using var command = new NpgsqlCommand("""
            INSERT INTO form_submission_uploads(upload_id,tenant_id,submission_id,field_key,file_name,media_type,declared_size_bytes,expires_at)
            VALUES (@id,@tenant,@submission,@field,@name,@media,@size,@expires)
            RETURNING upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,received_size_bytes,plaintext_sha256,status,expires_at
            """,connection,transaction);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("tenant", value.TenantId); command.Parameters.AddWithValue("submission", value.SubmissionId);
        command.Parameters.AddWithValue("field", value.FieldKey); command.Parameters.AddWithValue("name", value.FileName); command.Parameters.AddWithValue("media", value.MediaType);
        command.Parameters.AddWithValue("size", value.SizeBytes); command.Parameters.AddWithValue("expires", expiresAt);
        var result=await ReadUploadRequired(command,cancellationToken);
        await InsertUploadStartedAuditAsync(connection,transaction,value.TenantId,result,value.MaximumFiles,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return result;
    }

    public async ValueTask<int> CountUploadsAsync(string tenantId,Guid submissionId,string fieldKey,CancellationToken cancellationToken=default)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           submissionId==Guid.Empty||string.IsNullOrWhiteSpace(fieldKey)||fieldKey.Length>160||fieldKey.Any(char.IsControl))
            throw new FormValidationException("UploadIdentityInvalid","The upload identity is invalid.");
        await using var command = dataSource.CreateCommand("SELECT count(*)::int FROM form_submission_uploads WHERE tenant_id=@tenant AND submission_id=@submission AND field_key=@field AND status NOT IN ('Expired','Rejected')");
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("submission", submissionId); command.Parameters.AddWithValue("field", fieldKey);
        return (int)(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
    }

    public async ValueTask<FormSubmissionUpload?> FindUploadAsync(string tenantId, Guid submissionId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        await using var command=dataSource.CreateCommand("""
            SELECT upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,received_size_bytes,plaintext_sha256,status,expires_at
            FROM form_submission_uploads WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload AND expires_at>now()
            """);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("submission",submissionId);command.Parameters.AddWithValue("upload",uploadId);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);return await reader.ReadAsync(cancellationToken)?ReadUpload(reader):null;
    }

    public async ValueTask<AppendFormUploadChunkResult> AppendUploadChunkAsync(AppendFormUploadChunkCommand value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if(value.SubmissionId==Guid.Empty||value.UploadId==Guid.Empty||value.ChunkId==Guid.Empty||
           string.IsNullOrWhiteSpace(value.TenantId)||value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           value.ByteOffset<0||value.LengthBytes<1||value.LengthBytes>4*1024*1024||value.CiphertextSizeBytes<=0||value.CiphertextSizeBytes>8L*1024*1024||
           string.IsNullOrWhiteSpace(value.StorageId)||value.StorageId.Length>160||value.StorageId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.ObjectKey)||value.ObjectKey.Length>2000||value.ObjectKey.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.EncryptionKeyId)||value.EncryptionKeyId.Length>500||value.EncryptionKeyId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.Sha256)||value.Sha256.Length!=64||value.Sha256.Any(c=>!Uri.IsHexDigit(c)))
            throw new FormValidationException("UploadChunkInvalid","The upload chunk is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        FormSubmissionUpload upload;
        await using(var select=new NpgsqlCommand("SELECT upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,received_size_bytes,plaintext_sha256,status,expires_at FROM form_submission_uploads WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload FOR UPDATE",connection,transaction))
        { select.Parameters.AddWithValue("tenant",value.TenantId);select.Parameters.AddWithValue("submission",value.SubmissionId);select.Parameters.AddWithValue("upload",value.UploadId);await using var reader=await select.ExecuteReaderAsync(cancellationToken);if(!await reader.ReadAsync(cancellationToken))throw new FormNotFoundException("Upload not found.");upload=ReadUpload(reader); }
        if(upload.Status!=FormUploadStatus.Uploading||upload.ExpiresAt<=DateTimeOffset.UtcNow)throw new FormValidationException("UploadNotOpen","The upload is not open.");
        if(value.ByteOffset<upload.ReceivedSizeBytes)
        {
            await using var existing=new NpgsqlCommand("SELECT length_bytes,plaintext_sha256 FROM form_submission_upload_chunks WHERE tenant_id=@tenant AND upload_id=@upload AND byte_offset=@offset",connection,transaction);
            existing.Parameters.AddWithValue("tenant",value.TenantId);existing.Parameters.AddWithValue("upload",value.UploadId);existing.Parameters.AddWithValue("offset",value.ByteOffset);
            await using var reader=await existing.ExecuteReaderAsync(cancellationToken);
            int? existingLength=null;string? existingHash=null;if(await reader.ReadAsync(cancellationToken)){existingLength=reader.GetInt32(0);existingHash=reader.GetString(1);}
            if(PublicFormUploadProtocol.Validate(upload.ReceivedSizeBytes,upload.DeclaredSizeBytes,value.ByteOffset,value.LengthBytes,value.Sha256,existingLength,existingHash)==FormUploadChunkDecision.ExactReplay){await transaction.CommitAsync(cancellationToken);return new(upload,true);}
        }
        PublicFormUploadProtocol.Validate(upload.ReceivedSizeBytes,upload.DeclaredSizeBytes,value.ByteOffset,value.LengthBytes,value.Sha256);
        await using(var insert=new NpgsqlCommand("""
            INSERT INTO form_submission_upload_chunks(chunk_id,tenant_id,upload_id,chunk_ordinal,byte_offset,length_bytes,storage_id,object_key,encryption_key_id,ciphertext_size_bytes,plaintext_sha256)
            SELECT @chunk,@tenant,@upload,COALESCE(max(chunk_ordinal),0)+1,@offset,@length,@storage,@key,@encryption,@ciphertext,@sha
            FROM form_submission_upload_chunks WHERE tenant_id=@tenant AND upload_id=@upload
            """,connection,transaction))
        {insert.Parameters.AddWithValue("chunk",value.ChunkId);insert.Parameters.AddWithValue("tenant",value.TenantId);insert.Parameters.AddWithValue("upload",value.UploadId);insert.Parameters.AddWithValue("offset",value.ByteOffset);insert.Parameters.AddWithValue("length",value.LengthBytes);insert.Parameters.AddWithValue("storage",value.StorageId);insert.Parameters.AddWithValue("key",value.ObjectKey);insert.Parameters.AddWithValue("encryption",value.EncryptionKeyId);insert.Parameters.AddWithValue("ciphertext",value.CiphertextSizeBytes);insert.Parameters.AddWithValue("sha",value.Sha256);await insert.ExecuteNonQueryAsync(cancellationToken);}
        await using(var update=new NpgsqlCommand("UPDATE form_submission_uploads SET received_size_bytes=received_size_bytes+@length,updated_at=now() WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload",connection,transaction))
        {update.Parameters.AddWithValue("length",value.LengthBytes);update.Parameters.AddWithValue("tenant",value.TenantId);update.Parameters.AddWithValue("submission",value.SubmissionId);update.Parameters.AddWithValue("upload",value.UploadId);if(await update.ExecuteNonQueryAsync(cancellationToken)!=1)throw new FormValidationException("UploadNotOpen","The upload is not open.");}
        var appended=upload with{ReceivedSizeBytes=upload.ReceivedSizeBytes+value.LengthBytes};
        await InsertUploadChunkAuditAsync(connection,transaction,value.TenantId,appended,value.ByteOffset,value.LengthBytes,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return new(appended,false);
    }

    public async ValueTask<IReadOnlyList<FormUploadChunk>> ListUploadChunksAsync(string tenantId,Guid uploadId,CancellationToken cancellationToken=default)
    {
        await using var command=dataSource.CreateCommand("SELECT chunk_id,upload_id,chunk_ordinal,byte_offset,length_bytes,storage_id,object_key,encryption_key_id,ciphertext_size_bytes,plaintext_sha256 FROM form_submission_upload_chunks WHERE tenant_id=@tenant AND upload_id=@upload ORDER BY chunk_ordinal");command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("upload",uploadId);var result=new List<FormUploadChunk>();await using var reader=await command.ExecuteReaderAsync(cancellationToken);while(await reader.ReadAsync(cancellationToken))result.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetInt32(2),reader.GetInt64(3),reader.GetInt32(4),reader.GetString(5),reader.GetString(6),reader.GetString(7),reader.GetInt64(8),reader.GetString(9)));return result;
    }

    public async ValueTask DeleteUploadChunksAsync(string tenantId,Guid uploadId,CancellationToken cancellationToken=default)
    {await using var command=dataSource.CreateCommand("DELETE FROM form_submission_upload_chunks WHERE tenant_id=@tenant AND upload_id=@upload");command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("upload",uploadId);await command.ExecuteNonQueryAsync(cancellationToken);}

    public async ValueTask<FormSubmissionUpload> CommitUploadAsync(CommitFormUploadCommand value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if(value.SubmissionId==Guid.Empty||value.UploadId==Guid.Empty||value.ObjectId==Guid.Empty||
           string.IsNullOrWhiteSpace(value.TenantId)||value.TenantId.Length>200||value.TenantId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.StorageId)||value.StorageId.Length>160||value.StorageId.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.ObjectKey)||value.ObjectKey.Length>2000||value.ObjectKey.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(value.EncryptionKeyId)||value.EncryptionKeyId.Length>500||value.EncryptionKeyId.Any(char.IsControl)||
           value.SizeBytes<=0||value.SizeBytes>25L*1024*1024||string.IsNullOrWhiteSpace(value.Sha256)||
           value.Sha256.Length!=64||value.Sha256.Any(c=>!Uri.IsHexDigit(c))||
           string.IsNullOrWhiteSpace(value.MediaType)||value.MediaType.Length>160||value.MediaType.Any(char.IsControl))
            throw new FormValidationException("UploadInvalid","The completed upload is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE form_submission_uploads SET received_size_bytes=@size,plaintext_sha256=@sha,object_id=@object,
                storage_id=@storage,object_key=@key,encryption_key_id=@encryption,status='Quarantined',
                scan_next_attempt_at=now(),scan_error_code=NULL,updated_at=now()
            WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload AND status='Uploading'
              AND declared_size_bytes=@size AND media_type=@media
            RETURNING upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,received_size_bytes,plaintext_sha256,status,expires_at
            """,connection,transaction);
        command.Parameters.AddWithValue("size", value.SizeBytes); command.Parameters.AddWithValue("sha", value.Sha256); command.Parameters.AddWithValue("object", value.ObjectId);
        command.Parameters.AddWithValue("storage", value.StorageId); command.Parameters.AddWithValue("key", value.ObjectKey); command.Parameters.AddWithValue("encryption", value.EncryptionKeyId);
        command.Parameters.AddWithValue("tenant", value.TenantId); command.Parameters.AddWithValue("submission", value.SubmissionId); command.Parameters.AddWithValue("upload", value.UploadId);
        command.Parameters.AddWithValue("media",value.MediaType);
        var result=await ReadUploadRequired(command,cancellationToken);
        await InsertUploadStateAuditAsync(connection,transaction,value.TenantId,result,AuditAction.FormUploadQuarantined,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return result;
    }

    public async ValueTask<IReadOnlyList<FormUploadScanLease>> ClaimUploadsForScanAsync(int limit,TimeSpan lease,CancellationToken cancellationToken=default)
    {
        if(lease<TimeSpan.FromSeconds(30)||lease>TimeSpan.FromHours(1))
            throw new FormValidationException("UploadScanLeaseInvalid","Upload scan leases must be between 30 seconds and one hour.");
        await using var command=dataSource.CreateCommand("""
            WITH candidates AS (
                SELECT upload_id FROM form_submission_uploads
                WHERE status='Quarantined' AND expires_at>now()
                  AND (scan_next_attempt_at IS NULL OR scan_next_attempt_at<=now())
                  AND (scan_lease_until IS NULL OR scan_lease_until<now())
                ORDER BY created_at FOR UPDATE SKIP LOCKED LIMIT @limit)
            UPDATE form_submission_uploads u SET scan_lease_id=gen_random_uuid(),scan_lease_until=now()+@lease,
                scan_attempts=scan_attempts+1,updated_at=now()
            FROM candidates c WHERE u.upload_id=c.upload_id
            RETURNING u.upload_id,u.tenant_id,u.submission_id,u.file_name,u.media_type,u.storage_id,u.object_key,
                      u.encryption_key_id,u.received_size_bytes,u.plaintext_sha256,u.scan_lease_id,u.scan_attempts
            """);
        command.Parameters.AddWithValue("limit",Math.Clamp(limit,1,100));command.Parameters.AddWithValue("lease",lease);
        var result=new List<FormUploadScanLease>();await using var reader=await command.ExecuteReaderAsync(cancellationToken);
        while(await reader.ReadAsync(cancellationToken))result.Add(new(reader.GetGuid(0),reader.GetString(1),reader.GetGuid(2),reader.GetString(3),reader.GetString(4),reader.GetString(5),reader.GetString(6),reader.GetString(7),reader.GetInt64(8),reader.GetString(9),reader.GetGuid(10),reader.GetInt32(11)));return result;
    }

    public async ValueTask CompleteUploadScanAsync(string tenantId,Guid uploadId,Guid leaseId,FormMalwareScanResult result,DateTimeOffset? retryAt,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var now=DateTimeOffset.UtcNow;
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           uploadId==Guid.Empty||leaseId==Guid.Empty||
           !Enum.IsDefined(typeof(FormMalwareScanVerdict),result.Verdict)||
           (result.Code is not null&&(result.Code.Length>160||result.Code.Any(char.IsControl)))||
           (result.Verdict==FormMalwareScanVerdict.Unavailable&&(retryAt is null||retryAt<=now||retryAt>now.AddDays(1)))||
           (result.Verdict!=FormMalwareScanVerdict.Unavailable&&retryAt is not null))
            throw new FormValidationException("UploadScanResultInvalid","The upload scan result is invalid.");
        var status=result.Verdict switch{FormMalwareScanVerdict.Clean=>"Ready",FormMalwareScanVerdict.Infected=>"Rejected",_=>"Quarantined"};
        var action=result.Verdict switch{FormMalwareScanVerdict.Clean=>AuditAction.FormUploadScanPassed,
            FormMalwareScanVerdict.Infected=>AuditAction.FormUploadScanRejected,_=>AuditAction.FormUploadScanDeferred};
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command=new NpgsqlCommand("""
            UPDATE form_submission_uploads SET status=@status,scan_next_attempt_at=@retry,
                scan_lease_id=NULL,scan_lease_until=NULL,
                scan_error_code=@error,scanned_at=CASE WHEN @status IN ('Ready','Rejected') THEN now() ELSE scanned_at END,
                expires_at=CASE WHEN @status='Rejected' THEN now() ELSE expires_at END,updated_at=now()
            WHERE tenant_id=@tenant AND upload_id=@upload AND status='Quarantined'
              AND scan_lease_id=@lease AND scan_lease_until>=now()
            RETURNING upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,
                      received_size_bytes,plaintext_sha256,status,expires_at
            """,connection,transaction);
        command.Parameters.AddWithValue("status",status);command.Parameters.AddWithValue("retry",NpgsqlDbType.TimestampTz,(object?)retryAt??DBNull.Value);
        command.Parameters.AddWithValue("error",NpgsqlDbType.Text,(object?)result.Code??DBNull.Value);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("upload",uploadId);command.Parameters.AddWithValue("lease",leaseId);
        FormSubmissionUpload upload;
        await using(var reader=await command.ExecuteReaderAsync(cancellationToken))
        {
            if(!await reader.ReadAsync(cancellationToken))
                throw new FormValidationException("UploadScanLeaseLost","The upload scan lease is no longer active.");
            upload=ReadUpload(reader);
        }
        await InsertUploadStateAuditAsync(connection,transaction,tenantId,upload,action,cancellationToken,"form-upload-safety");
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<FormExpiredUploadPackage>> ListExpiredUploadPackagesAsync(int limit,CancellationToken cancellationToken=default)
    {
        await using var command=dataSource.CreateCommand("""
            SELECT u.upload_id,u.tenant_id,array_remove(array_agg(objects.object_key),NULL)
            FROM form_submission_uploads u
            LEFT JOIN LATERAL (
                SELECT u.object_key WHERE u.object_key IS NOT NULL
                UNION ALL SELECT c.object_key FROM form_submission_upload_chunks c WHERE c.upload_id=u.upload_id) objects ON true
            WHERE u.expires_at<=now() AND u.status IN ('Uploading','Quarantined','Rejected','Expired')
            GROUP BY u.upload_id,u.tenant_id ORDER BY min(u.expires_at) LIMIT @limit
            """);
        command.Parameters.AddWithValue("limit",Math.Clamp(limit,1,500));var result=new List<FormExpiredUploadPackage>();await using var reader=await command.ExecuteReaderAsync(cancellationToken);while(await reader.ReadAsync(cancellationToken))result.Add(new(reader.GetGuid(0),reader.GetString(1),reader.GetFieldValue<string[]>(2)));return result;
    }

    public async ValueTask DeleteExpiredUploadAsync(string tenantId,Guid uploadId,CancellationToken cancellationToken=default)
    {await using var command=dataSource.CreateCommand("DELETE FROM form_submission_uploads WHERE tenant_id=@tenant AND upload_id=@upload AND expires_at<=now()");command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("upload",uploadId);await command.ExecuteNonQueryAsync(cancellationToken);}

    public async ValueTask<FormExpiredUploadPackage?> CancelUploadAsync(string tenantId,Guid submissionId,Guid uploadId,CancellationToken cancellationToken=default)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           submissionId==Guid.Empty||uploadId==Guid.Empty)return null;
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        FormSubmissionUpload upload;
        await using(var select=new NpgsqlCommand("""
            SELECT upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,
                   received_size_bytes,plaintext_sha256,status,expires_at
            FROM form_submission_uploads
            WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload FOR UPDATE
            """,connection,transaction))
        {
            select.Parameters.AddWithValue("tenant",tenantId);select.Parameters.AddWithValue("submission",submissionId);
            select.Parameters.AddWithValue("upload",uploadId);await using var reader=await select.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))return null;upload=ReadUpload(reader);
        }
        if(upload.Status==FormUploadStatus.Ready)return null;
        var keys=new List<string>();
        await using(var objects=new NpgsqlCommand("""
            SELECT object_key FROM form_submission_uploads WHERE tenant_id=@tenant AND upload_id=@upload AND object_key IS NOT NULL
            UNION ALL SELECT object_key FROM form_submission_upload_chunks WHERE tenant_id=@tenant AND upload_id=@upload
            """,connection,transaction))
        {
            objects.Parameters.AddWithValue("tenant",tenantId);objects.Parameters.AddWithValue("upload",uploadId);
            await using var reader=await objects.ExecuteReaderAsync(cancellationToken);
            while(await reader.ReadAsync(cancellationToken))keys.Add(reader.GetString(0));
        }
        await using(var update=new NpgsqlCommand("""
            UPDATE form_submission_uploads SET status='Rejected',expires_at=now(),scan_lease_id=NULL,scan_lease_until=NULL,updated_at=now()
            WHERE tenant_id=@tenant AND submission_id=@submission AND upload_id=@upload AND status<>'Ready'
            """,connection,transaction))
        {
            update.Parameters.AddWithValue("tenant",tenantId);update.Parameters.AddWithValue("submission",submissionId);
            update.Parameters.AddWithValue("upload",uploadId);
            if(await update.ExecuteNonQueryAsync(cancellationToken)!=1)return null;
        }
        await InsertUploadStateAuditAsync(connection,transaction,tenantId,
            upload with{Status=FormUploadStatus.Rejected,ExpiresAt=DateTimeOffset.UtcNow},AuditAction.FormUploadCancelled,cancellationToken);
        await transaction.CommitAsync(cancellationToken);return new(uploadId,tenantId,keys);
    }

    public async ValueTask ExpirePublicFormStateAsync(CancellationToken cancellationToken=default)
    {
        await using var command=dataSource.CreateCommand("""
            WITH expired_submissions AS (
                UPDATE form_submissions SET status='Expired',updated_at=now(),row_version=row_version+1
                WHERE status='Draft' AND expires_at<=now()
                RETURNING submission_id,tenant_id,publication_id,expires_at
            ), submission_audits AS (
                INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
                SELECT gen_random_uuid(),tenant_id,'form-upload-safety',@submission_action,'FormSubmission',submission_id::text,true,
                       jsonb_build_object('publicationId',publication_id::text,'expiresAt',expires_at::text),now()
                FROM expired_submissions
            ), expired_uploads AS (
                UPDATE form_submission_uploads SET status='Expired',scan_lease_id=NULL,scan_lease_until=NULL,updated_at=now()
                WHERE status IN ('Uploading','Quarantined') AND expires_at<=now()
                RETURNING upload_id,tenant_id,submission_id,field_key,media_type,received_size_bytes,expires_at
            )
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            SELECT gen_random_uuid(),tenant_id,'form-upload-safety',@upload_action,'FormSubmissionUpload',upload_id::text,true,
                   jsonb_build_object('submissionId',submission_id::text,'fieldKey',field_key,'mediaType',media_type,
                                      'receivedSizeBytes',received_size_bytes::text,'expiresAt',expires_at::text),now()
            FROM expired_uploads;
            DELETE FROM form_verification_challenges WHERE expires_at<now()-interval '1 hour';
            DELETE FROM form_verification_capabilities WHERE expires_at<now()-interval '1 hour';
            DELETE FROM form_invitation_access_capabilities WHERE expires_at<now()-interval '1 hour';
            DELETE FROM form_public_rate_limits WHERE expires_at<now()-interval '1 hour';
            """);
        command.Parameters.AddWithValue("submission_action",AuditAction.FormSubmissionExpired);
        command.Parameters.AddWithValue("upload_action",AuditAction.FormUploadExpired);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<FormFinalizationLease>> ClaimFinalizationsAsync(
        int limit,TimeSpan lease,int maximumAttempts,string workerId,CancellationToken cancellationToken=default)
    {
        if(lease<TimeSpan.FromMinutes(1)||lease>TimeSpan.FromHours(4)||maximumAttempts is <1 or >50||
           string.IsNullOrWhiteSpace(workerId)||workerId.Length>320||workerId!=workerId.Trim()||workerId.Any(char.IsControl))
            throw new FormValidationException("FinalizationLeaseInvalid","Finalization leases must be between one minute and four hours.");
        await using(var exhausted=dataSource.CreateCommand("""
            WITH terminal AS (
                UPDATE form_submissions SET status='NeedsAttention',finalization_error_code='FinalizationAttemptsExhausted',
                    finalization_next_attempt_at=NULL,finalization_lease_id=NULL,finalization_lease_until=NULL,
                    updated_at=now(),row_version=row_version+1
                WHERE status IN ('Submitted','Processing') AND finalization_attempts>=@maximum
                  AND (finalization_lease_until IS NULL OR finalization_lease_until<now())
                RETURNING submission_id,tenant_id,publication_id,form_version_id,finalization_attempts
            )
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,failure_reason,metadata_json,occurred_at)
            SELECT gen_random_uuid(),tenant_id,@worker,@action,'FormSubmission',submission_id::text,false,
                   'FinalizationAttemptsExhausted',jsonb_build_object('publicationId',publication_id::text,
                   'formVersionId',form_version_id::text,'attempt',finalization_attempts::text,'terminal','True'),now()
            FROM terminal
            """))
        {
            exhausted.Parameters.AddWithValue("maximum",maximumAttempts);exhausted.Parameters.AddWithValue("worker",workerId);
            exhausted.Parameters.AddWithValue("action",AuditAction.FormSubmissionFailed);
            await exhausted.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var claim = dataSource.CreateCommand("""
            WITH candidates AS (
                SELECT tenant_id,submission_id FROM form_submissions
                WHERE status IN ('Submitted','Processing')
                  AND finalization_attempts<@maximum
                  AND (finalization_next_attempt_at IS NULL OR finalization_next_attempt_at <= now())
                  AND (finalization_lease_until IS NULL OR finalization_lease_until < now())
                ORDER BY submitted_at, submission_id
                FOR UPDATE SKIP LOCKED LIMIT @limit)
            UPDATE form_submissions s
            SET status='Processing', finalization_attempts=finalization_attempts+1,
                finalization_lease_id=gen_random_uuid(),finalization_lease_until=now()+@lease, finalization_error_code=NULL,
                updated_at=now(), row_version=row_version+1
            FROM candidates c WHERE s.tenant_id=c.tenant_id AND s.submission_id=c.submission_id
            RETURNING s.tenant_id,s.submission_id,s.finalization_lease_id
            """);
        claim.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 50));
        claim.Parameters.AddWithValue("lease", lease);
        claim.Parameters.AddWithValue("maximum",maximumAttempts);
        var ids = new List<(string TenantId,Guid SubmissionId,Guid LeaseId)>();
        await using (var reader = await claim.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) ids.Add((reader.GetString(0),reader.GetGuid(1),reader.GetGuid(2)));

        var result = new List<FormFinalizationLease>(ids.Count);
        foreach (var claimed in ids)
        {
            await using var command = dataSource.CreateCommand("""
                SELECT s.submission_id,s.tenant_id,s.publication_id,p.form_id,s.form_version_id,
                       v.version_number,f.name,v.definition_json,v.definition_hash,v.mapping_json,
                       s.answers_json,s.submitted_at,s.verified_email,s.receipt_requested,
                       v.room_id,v.base_folder_id,v.document_type_id,v.document_type_row_version,
                       v.workflow_id,v.workflow_version,v.destination_pattern,s.finalization_attempts,
                       o.object_id,o.tenant_id,o.storage_id,o.object_key,o.encryption_key_id,
                       t.media_type,t.original_file_name,o.plaintext_size_bytes,o.plaintext_sha256
                FROM form_submissions s
                JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
                JOIN forms f ON f.tenant_id=s.tenant_id AND f.form_id=p.form_id
                JOIN form_versions v ON v.tenant_id=s.tenant_id AND v.form_version_id=s.form_version_id
                LEFT JOIN form_pdf_templates t ON t.tenant_id=v.tenant_id AND t.object_id=v.pdf_template_object_id
                LEFT JOIN storage_objects o ON o.tenant_id=t.tenant_id AND o.object_id=t.object_id AND o.status='Available'
                WHERE s.tenant_id=@tenant AND s.submission_id=@id AND s.status='Processing'
                  AND s.finalization_lease_id=@lease AND s.finalization_lease_until>now()
                """);
            command.Parameters.AddWithValue("tenant",claimed.TenantId);command.Parameters.AddWithValue("id",claimed.SubmissionId);
            command.Parameters.AddWithValue("lease",claimed.LeaseId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) continue;
            if (reader.IsDBNull(14) || reader.IsDBNull(16) || reader.IsDBNull(17))
                throw new FormValidationException("FrozenDestinationMissing", "The published destination configuration is incomplete.");
            FormPdfTemplateStorageLocator? template = reader.IsDBNull(22) ? null : new(
                reader.GetGuid(22), reader.GetString(23), reader.GetString(24), reader.GetString(25),
                reader.GetString(26), reader.GetString(27), reader.GetString(28), reader.GetInt64(29), reader.GetString(30));
            var tenantId = reader.GetString(1);
            var uploads = await ReadFinalizationUploadsAsync(tenantId,claimed.SubmissionId,cancellationToken);
            result.Add(new(
                reader.GetGuid(0), tenantId, reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4),
                reader.GetInt32(5), reader.GetString(6), Json(reader.GetString(7)), reader.GetString(8),
                Json(reader.GetString(9)), Json(reader.GetString(10)), reader.GetFieldValue<DateTimeOffset>(11),
                reader.IsDBNull(12) ? null : reader.GetString(12), reader.GetBoolean(13), reader.GetGuid(14),
                reader.IsDBNull(15) ? null : reader.GetGuid(15), reader.GetGuid(16), reader.GetInt64(17),
                reader.IsDBNull(18) ? null : reader.GetGuid(18), reader.IsDBNull(19) ? null : reader.GetInt32(19),
                reader.IsDBNull(20) ? null : reader.GetString(20), reader.GetInt32(21),claimed.LeaseId,template,uploads));
        }
        return result;
    }

    public async ValueTask<IReadOnlyDictionary<Guid, long>> ReserveAutoSequencesAsync(
        string tenantId, Guid documentTypeId, IReadOnlyCollection<Guid> fieldIds,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<Guid, long>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var fieldId in fieldIds.Distinct().Order())
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO document_type_sequences(tenant_id,document_type_id,field_id,next_value)
                VALUES (@tenant,@type,@field,2)
                ON CONFLICT (tenant_id,document_type_id,field_id) DO UPDATE
                SET next_value=document_type_sequences.next_value+1
                RETURNING next_value-1
                """, connection, transaction);
            command.Parameters.AddWithValue("tenant", tenantId); command.Parameters.AddWithValue("type", documentTypeId);
            command.Parameters.AddWithValue("field", fieldId);
            result[fieldId] = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
        }
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async ValueTask CompleteFinalizationAsync(CompleteFormFinalizationCommand value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);ValidateFinalizationIdentity(value.TenantId,value.SubmissionId,value.LeaseId,value.ChangedBy);
        if(value.DocumentId==Guid.Empty||value.DocumentVersionId==Guid.Empty)
            throw new FormValidationException("FinalizationResultInvalid","The finalization result is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        string documentName;
        await using(var document=new NpgsqlCommand("""
            SELECT d.name
            FROM documents d
            JOIN document_versions dv ON dv.tenant_id=d.tenant_id AND dv.document_id=d.document_id AND dv.version_id=@version
            JOIN form_submissions s ON s.tenant_id=d.tenant_id AND s.submission_id=@submission
            JOIN form_versions fv ON fv.tenant_id=s.tenant_id AND fv.form_version_id=s.form_version_id
            WHERE d.tenant_id=@tenant AND d.document_id=@document AND d.current_version_id=@version
              AND d.status='Active' AND dv.state='Committed' AND d.room_id=fv.room_id
              AND d.folder_id IS NOT DISTINCT FROM @folder
            FOR SHARE OF d,dv
            """,connection,transaction))
        {
            document.Parameters.AddWithValue("version",value.DocumentVersionId);document.Parameters.AddWithValue("submission",value.SubmissionId);
            document.Parameters.AddWithValue("tenant",value.TenantId);document.Parameters.AddWithValue("document",value.DocumentId);
            document.Parameters.AddWithValue("folder",NpgsqlDbType.Uuid,(object?)value.DestinationFolderId??DBNull.Value);
            documentName=(string?)await document.ExecuteScalarAsync(cancellationToken)
                ??throw new FormValidationException("FinalizationDocumentMismatch","The finalized Document does not match the frozen Form destination.");
        }
        Guid publicationId;Guid formVersionId;
        await using(var complete=new NpgsqlCommand("""
            UPDATE form_submissions SET status='Completed',document_id=@document,document_version_id=@version,
                destination_folder_id=@folder,completed_at=COALESCE(completed_at,now()),staging_cleaned_at=now(),
                finalization_lease_id=NULL,finalization_lease_until=NULL,finalization_next_attempt_at=NULL,
                finalization_error_code=NULL,updated_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND submission_id=@submission AND status='Processing'
              AND finalization_lease_id=@lease AND finalization_lease_until>=now()
            RETURNING publication_id,form_version_id
            """,connection,transaction))
        {
            complete.Parameters.AddWithValue("document",value.DocumentId);complete.Parameters.AddWithValue("version",value.DocumentVersionId);
            complete.Parameters.AddWithValue("folder",NpgsqlDbType.Uuid,(object?)value.DestinationFolderId??DBNull.Value);
            complete.Parameters.AddWithValue("tenant",value.TenantId);complete.Parameters.AddWithValue("submission",value.SubmissionId);
            complete.Parameters.AddWithValue("lease",value.LeaseId);await using var reader=await complete.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))throw new FormValidationException("FinalizationLeaseLost","The form finalization lease is no longer active.");
            publicationId=reader.GetGuid(0);formVersionId=reader.GetGuid(1);
        }
        Guid formId;Guid? workflowId;int? workflowVersion;int supportingFileCount;
        bool receiptRequested;string? receiptEmail;DateTimeOffset submittedAt;string formName;Guid roomId;
        await using(var context=new NpgsqlCommand("""
            SELECT p.form_id,v.workflow_id,v.workflow_version,
                   (SELECT count(*)::int FROM form_submission_uploads u WHERE u.tenant_id=s.tenant_id AND u.submission_id=s.submission_id AND u.status='Ready'),
                   s.receipt_requested,s.verified_email,s.submitted_at,f.name,v.room_id
            FROM form_submissions s
            JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
            JOIN form_versions v ON v.tenant_id=s.tenant_id AND v.form_version_id=s.form_version_id
            JOIN forms f ON f.tenant_id=p.tenant_id AND f.form_id=p.form_id
            WHERE s.tenant_id=@tenant AND s.submission_id=@submission
            """,connection,transaction))
        {
            context.Parameters.AddWithValue("tenant",value.TenantId);context.Parameters.AddWithValue("submission",value.SubmissionId);
            await using var reader=await context.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))throw new FormValidationException("FinalizationContextMissing","The finalization context is unavailable.");
            formId=reader.GetGuid(0);workflowId=reader.IsDBNull(1)?null:reader.GetGuid(1);
            workflowVersion=reader.IsDBNull(2)?null:reader.GetInt32(2);supportingFileCount=reader.GetInt32(3);
            receiptRequested=reader.GetBoolean(4);receiptEmail=reader.IsDBNull(5)?null:reader.GetString(5);
            submittedAt=reader.GetFieldValue<DateTimeOffset>(6);formName=reader.GetString(7);roomId=reader.GetGuid(8);
        }
        await using(var expire=new NpgsqlCommand("""
            UPDATE form_submission_uploads SET status='Expired',expires_at=now(),scan_lease_id=NULL,scan_lease_until=NULL,updated_at=now()
            WHERE tenant_id=@tenant AND submission_id=@submission AND status='Ready'
            """,connection,transaction))
        {expire.Parameters.AddWithValue("tenant",value.TenantId);expire.Parameters.AddWithValue("submission",value.SubmissionId);await expire.ExecuteNonQueryAsync(cancellationToken);}
        var metadata=new Dictionary<string,string>
        {
            ["publicationId"]=publicationId.ToString(),["formId"]=formId.ToString(),["formVersionId"]=formVersionId.ToString(),
            ["documentId"]=value.DocumentId.ToString(),["folderId"]=value.DestinationFolderId?.ToString()??"Root",
            ["supportingFileCount"]=supportingFileCount.ToString(),["workflowId"]=workflowId?.ToString()??"None",
            ["workflowVersion"]=workflowVersion?.ToString()??"None",
            ["receiptQueued"]=(receiptRequested&&receiptEmail is not null).ToString()
        };
        if(receiptRequested&&receiptEmail is not null)
            await InsertReceiptEmailAsync(connection,transaction,value.TenantId,roomId,value.ChangedBy,
                value.SubmissionId,receiptEmail,formName,documentName,submittedAt,cancellationToken);
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,AuditAction.FormDocumentCreated,
            "Document",value.DocumentId,true,null,metadata,cancellationToken);
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,AuditAction.FormSubmissionCompleted,
            "FormSubmission",value.SubmissionId,true,null,metadata,cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask FailFinalizationAsync(FailFormFinalizationCommand value,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(value);ValidateFinalizationIdentity(value.TenantId,value.SubmissionId,value.LeaseId,value.ChangedBy);
        var now=DateTimeOffset.UtcNow;
        if(string.IsNullOrWhiteSpace(value.ErrorCode)||value.ErrorCode.Length>160||value.ErrorCode.Any(char.IsControl)||
           (value.Terminal&&value.RetryAt is not null)||(!value.Terminal&&(value.RetryAt is null||value.RetryAt<=now||value.RetryAt>now.AddDays(1))))
            throw new FormValidationException("FinalizationFailureInvalid","The finalization failure result is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE form_submissions SET status=@status,finalization_error_code=@error,
                finalization_next_attempt_at=@retry,finalization_lease_id=NULL,finalization_lease_until=NULL,
                updated_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND submission_id=@submission AND status='Processing'
              AND finalization_lease_id=@lease AND finalization_lease_until>=now()
            RETURNING publication_id,form_version_id,finalization_attempts
            """,connection,transaction);
        command.Parameters.AddWithValue("status",value.Terminal?"NeedsAttention":"Processing");command.Parameters.AddWithValue("error",value.ErrorCode);
        command.Parameters.AddWithValue("retry",NpgsqlDbType.TimestampTz,(object?)value.RetryAt??DBNull.Value);
        command.Parameters.AddWithValue("tenant",value.TenantId);command.Parameters.AddWithValue("submission",value.SubmissionId);command.Parameters.AddWithValue("lease",value.LeaseId);
        Guid publicationId;Guid formVersionId;int attempt;
        await using(var reader=await command.ExecuteReaderAsync(cancellationToken))
        {
            if(!await reader.ReadAsync(cancellationToken))throw new FormValidationException("FinalizationLeaseLost","The form finalization lease is no longer active.");
            publicationId=reader.GetGuid(0);formVersionId=reader.GetGuid(1);attempt=reader.GetInt32(2);
        }
        var metadata=new Dictionary<string,string>{{"publicationId",publicationId.ToString()},
            {"formVersionId",formVersionId.ToString()},{"attempt",attempt.ToString()},
            {"terminal",value.Terminal.ToString()},{"retryAt",value.RetryAt?.ToString("O")??"None"}};
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            value.Terminal?AuditAction.FormSubmissionFailed:AuditAction.FormSubmissionFinalizationDeferred,
            "FormSubmission",value.SubmissionId,false,value.ErrorCode,metadata,cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<FormSubmissionReceipt?> FindReceiptAsync(string publicationKeyHash,
        Guid submissionId, string mutationKeyHash, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT s.submission_id,s.status,s.submitted_at,s.document_id,s.completed_at
            FROM form_submissions s
            JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
            WHERE p.publication_key_hash=@publication AND s.submission_id=@submission
              AND s.mutation_key_hash=@mutation AND s.status IN ('Submitted','Processing','Completed','NeedsAttention')
              AND s.expires_at>now()
            """);
        command.Parameters.AddWithValue("publication",publicationKeyHash);command.Parameters.AddWithValue("submission",submissionId);
        command.Parameters.AddWithValue("mutation",mutationKeyHash);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);if(!await reader.ReadAsync(cancellationToken))return null;
        var submittedAt=reader.GetFieldValue<DateTimeOffset>(2);
        return new(reader.GetGuid(0),Enum.Parse<FormSubmissionStatus>(reader.GetString(1)),
            $"FRM-{submittedAt:yyyy}-{reader.GetGuid(0):N}",reader.IsDBNull(3)?null:reader.GetGuid(3),
            reader.IsDBNull(4)?null:reader.GetFieldValue<DateTimeOffset>(4));
    }

    private async ValueTask<IReadOnlyList<FormFinalizationUpload>> ReadFinalizationUploadsAsync(
        string tenantId, Guid submissionId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT upload_id,field_key,file_name,media_type,received_size_bytes,plaintext_sha256,
                   storage_id,object_key,encryption_key_id,created_at
            FROM form_submission_uploads
            WHERE tenant_id=@tenant AND submission_id=@submission AND status='Ready'
            ORDER BY created_at,upload_id
            """);
        command.Parameters.AddWithValue("tenant", tenantId); command.Parameters.AddWithValue("submission", submissionId);
        var result = new List<FormFinalizationUpload>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(
            reader.GetGuid(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetInt64(4),
            reader.GetString(5),reader.GetString(6),reader.GetString(7),reader.GetString(8),reader.GetFieldValue<DateTimeOffset>(9)));
        return result;
    }

    public async ValueTask<FormSubmissionDraft> SubmitAsync(string tenantId,Guid publicationId,Guid id,string key,
        string idempotencyKey,bool receiptRequested,CancellationToken cancellationToken=default)
    {
        ValidateSubmissionCapabilityIdentity(tenantId,publicationId,id,key);
        if(string.IsNullOrWhiteSpace(idempotencyKey)||idempotencyKey.Length>100||idempotencyKey.Any(char.IsControl))
            throw new FormValidationException("SubmissionCapabilityInvalid","Valid submission capabilities are required.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE form_submissions s SET status='Submitted',submit_idempotency_key=@idem,receipt_requested=@receipt,submitted_at=now(),
                expires_at=GREATEST(expires_at,now()+interval '30 days'),updated_at=now(),row_version=row_version+1
            WHERE s.tenant_id=@tenant AND s.publication_id=@publication AND s.submission_id=@id
              AND s.mutation_key_hash=@key AND s.status='Draft' AND s.expires_at > now()
              AND NOT EXISTS (SELECT 1 FROM form_submission_uploads u
                              WHERE u.tenant_id=s.tenant_id AND u.submission_id=s.submission_id AND u.status <> 'Ready')
            RETURNING submission_id, publication_id, form_version_id, status, answers_json, expires_at, updated_at
            """,connection,transaction);
        command.Parameters.AddWithValue("idem",idempotencyKey);command.Parameters.AddWithValue("receipt",receiptRequested);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("publication",publicationId);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("key",key);
        var result = await Read(command, cancellationToken);
        if(result is not null)
        {
            await InsertSubmissionSubmittedAuditAsync(connection,transaction,tenantId,result,receiptRequested,cancellationToken);
            await transaction.CommitAsync(cancellationToken);return result;
        }
        await transaction.RollbackAsync(cancellationToken);
        var existing=await FindSubmitted(tenantId,publicationId,id,key,idempotencyKey,cancellationToken);
        return existing ?? throw new FormValidationException("SubmissionNotReady", "Finish every upload before submitting.");
    }

    private async ValueTask<FormSubmissionDraft?> FindSubmitted(string tenantId,Guid publicationId,Guid id,string key,string idem,CancellationToken ct)
    {
        await using var command=dataSource.CreateCommand("SELECT submission_id,publication_id,form_version_id,status,answers_json,expires_at,updated_at FROM form_submissions WHERE tenant_id=@tenant AND publication_id=@publication AND submission_id=@id AND mutation_key_hash=@key AND submit_idempotency_key=@idem");
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("publication",publicationId);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("key",key);command.Parameters.AddWithValue("idem",idem);return await Read(command,ct);
    }
    private static string SafeSubjectName(string? value)
    {
        var result=new string((value??string.Empty).Trim().Where(c=>!char.IsControl(c)).Take(160).ToArray()).Trim();
        return result.Length==0?"your form":result;
    }
    private static async ValueTask InsertVerificationAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        FormVerificationChallenge challenge,string actor,string email,FormVerificationDeliveryKind deliveryKind,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormVerificationChallenge',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",challenge.TenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",AuditAction.FormVerificationChallengeCreated);
        command.Parameters.AddWithValue("entity",challenge.ChallengeId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["publicationId"]=challenge.PublicationId.ToString(),
            ["deliveryKind"]=deliveryKind.ToString(),
            ["recipientHash"]=PublicFormCapability.Hash(email),
            ["expiresAt"]=challenge.ExpiresAt.ToString("O")
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertVerificationCompletionAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        CompleteFormVerificationCommand value,string actor,string email,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormVerificationChallenge',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",AuditAction.FormVerificationCompleted);
        command.Parameters.AddWithValue("entity",value.ChallengeId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["publicationId"]=value.PublicationId.ToString(),
            ["deliveryKind"]=value.DeliveryKind.ToString(),
            ["recipientHash"]=PublicFormCapability.Hash(email),
            ["capabilityExpiresAt"]=value.CapabilityExpiresAt.ToString("O")
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertSubmissionStartedAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,Guid submissionId,Guid publicationId,string accessMode,string? email,DateTimeOffset expiresAt,CancellationToken ct)
    {
        var metadata=new Dictionary<string,string>
        {
            ["publicationId"]=publicationId.ToString(),["accessMode"]=accessMode,["expiresAt"]=expiresAt.ToString("O")
        };
        if(email is not null)metadata["verifiedRecipientHash"]=PublicFormCapability.Hash(email);
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'public-form',@action,'FormSubmission',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormSubmissionStarted);command.Parameters.AddWithValue("entity",submissionId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertSubmissionSubmittedAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,FormSubmissionDraft submission,bool receiptRequested,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'external-capability',@action,'FormSubmission',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormSubmissionSubmitted);
        command.Parameters.AddWithValue("entity",submission.SubmissionId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["publicationId"]=submission.PublicationId.ToString(),
            ["formVersionId"]=submission.FormVersionId.ToString(),
            ["receiptRequested"]=receiptRequested.ToString(),
            ["expiresAt"]=submission.ExpiresAt.ToString("O")
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertDraftSavedAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,FormSubmissionDraft submission,int fieldCount,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'external-capability',@action,'FormSubmission',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormSubmissionDraftSaved);
        command.Parameters.AddWithValue("entity",submission.SubmissionId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["publicationId"]=submission.PublicationId.ToString(),
            ["formVersionId"]=submission.FormVersionId.ToString(),
            ["fieldCount"]=fieldCount.ToString()
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertUploadStartedAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,FormSubmissionUpload upload,int maximumFiles,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'external-capability',@action,'FormSubmissionUpload',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormUploadStarted);command.Parameters.AddWithValue("entity",upload.UploadId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["submissionId"]=upload.SubmissionId.ToString(),["fieldKey"]=upload.FieldKey,
            ["mediaType"]=upload.MediaType,["declaredSizeBytes"]=upload.DeclaredSizeBytes.ToString(),
            ["maximumFiles"]=maximumFiles.ToString(),["expiresAt"]=upload.ExpiresAt.ToString("O")
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertUploadChunkAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,FormSubmissionUpload upload,long offset,int length,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,'external-capability',@action,'FormSubmissionUpload',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("action",AuditAction.FormUploadChunkAppended);command.Parameters.AddWithValue("entity",upload.UploadId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["submissionId"]=upload.SubmissionId.ToString(),["offset"]=offset.ToString(),
            ["lengthBytes"]=length.ToString(),["receivedSizeBytes"]=upload.ReceivedSizeBytes.ToString()
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertUploadStateAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,FormSubmissionUpload upload,string action,CancellationToken ct,string actor="external-capability")
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormSubmissionUpload',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",action);command.Parameters.AddWithValue("entity",upload.UploadId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
        {
            ["submissionId"]=upload.SubmissionId.ToString(),["fieldKey"]=upload.FieldKey,
            ["mediaType"]=upload.MediaType,["sizeBytes"]=upload.ReceivedSizeBytes.ToString(),
            ["status"]=upload.Status.ToString()
        }));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static void ValidateFinalizationIdentity(string tenantId,Guid submissionId,Guid leaseId,string changedBy)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           submissionId==Guid.Empty||leaseId==Guid.Empty||string.IsNullOrWhiteSpace(changedBy)||changedBy.Length>320||
           changedBy!=changedBy.Trim()||changedBy.Any(char.IsControl))
            throw new FormValidationException("FinalizationIdentityInvalid","The finalization identity is invalid.");
    }
    private static void ValidateSubmissionCapabilityIdentity(string tenantId,Guid publicationId,Guid submissionId,string mutationKeyHash)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           publicationId==Guid.Empty||submissionId==Guid.Empty||string.IsNullOrWhiteSpace(mutationKeyHash)||
           mutationKeyHash.Length!=64||mutationKeyHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new FormValidationException("SubmissionCapabilityInvalid","Valid submission capabilities are required.");
    }
    private static async ValueTask InsertAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,string actor,string action,string entityType,Guid entityId,bool succeeded,string? failureReason,
        IReadOnlyDictionary<string,string> metadata,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,failure_reason,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,@type,@entity,@succeeded,@failure,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",action);
        command.Parameters.AddWithValue("type",entityType);command.Parameters.AddWithValue("entity",entityId.ToString());
        command.Parameters.AddWithValue("succeeded",succeeded);
        command.Parameters.AddWithValue("failure",NpgsqlDbType.Text,(object?)failureReason??DBNull.Value);
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async ValueTask InsertReceiptEmailAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,Guid roomId,string actor,Guid submissionId,string recipient,string formName,string documentName,
        DateTimeOffset submittedAt,CancellationToken ct)
    {
        var email=recipient.Trim().ToLowerInvariant();
        if(email.Length is <3 or >320||!MailAddress.TryCreate(email,out var parsed)||
           !string.Equals(parsed.Address,email,StringComparison.OrdinalIgnoreCase))
            throw new FormValidationException("ReceiptEmailInvalid","The verified receipt email is invalid.");
        var safeForm=SafeSubjectName(formName);var safeDocument=SafeSubjectName(documentName);
        await using var command=new NpgsqlCommand("""
            INSERT INTO email_notification_jobs(notification_id,tenant_id,room_id,requested_by_user_id,
                idempotency_key,correlation_id,to_addresses_json,cc_addresses_json,bcc_addresses_json,
                subject,body,body_format,max_attempts,created_at)
            VALUES(@id,@tenant,@room,@actor,@idempotency,@correlation,@to,'[]'::jsonb,'[]'::jsonb,
                @subject,@body,'PlainText',8,now())
            ON CONFLICT (tenant_id,idempotency_key) WHERE idempotency_key IS NOT NULL DO NOTHING
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("room",roomId);command.Parameters.AddWithValue("actor",actor);
        command.Parameters.AddWithValue("idempotency",$"form-receipt:{submissionId:N}");
        command.Parameters.AddWithValue("correlation",submissionId.ToString("N"));
        command.Parameters.AddWithValue("to",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new[]{email}));
        command.Parameters.AddWithValue("subject",$"Submission received: {safeForm}");
        command.Parameters.AddWithValue("body",$"Your form submission was received and stored in Contentverse as '{safeDocument}'.\n\nReference: FRM-{submittedAt:yyyy}-{submissionId:N}");
        await command.ExecuteNonQueryAsync(ct);
    }
    private static JsonElement Json(string value) { using var doc=JsonDocument.Parse(value); return doc.RootElement.Clone(); }
    private static async ValueTask<FormSubmissionDraft?> Read(NpgsqlCommand command,CancellationToken ct) { await using var r=await command.ExecuteReaderAsync(ct); return await r.ReadAsync(ct) ? new(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),Enum.Parse<FormSubmissionStatus>(r.GetString(3)),Json(r.GetString(4)),r.GetFieldValue<DateTimeOffset>(5),r.GetFieldValue<DateTimeOffset>(6)) : null; }
    private static async ValueTask<FormSubmissionDraft> ReadRequired(NpgsqlCommand c,CancellationToken ct,string message) => await Read(c,ct) ?? throw new FormValidationException("SubmissionUnavailable",message);
    private static async ValueTask<FormSubmissionUpload> ReadUploadRequired(NpgsqlCommand c,CancellationToken ct) { await using var r=await c.ExecuteReaderAsync(ct); if(!await r.ReadAsync(ct)) throw new FormValidationException("UploadUnavailable","The upload is unavailable."); return new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetInt64(5),r.GetInt64(6),r.IsDBNull(7)?null:r.GetString(7),Enum.Parse<FormUploadStatus>(r.GetString(8)),r.GetFieldValue<DateTimeOffset>(9)); }
    private static FormSubmissionUpload ReadUpload(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetInt64(5),r.GetInt64(6),r.IsDBNull(7)?null:r.GetString(7),Enum.Parse<FormUploadStatus>(r.GetString(8)),r.GetFieldValue<DateTimeOffset>(9));
}
