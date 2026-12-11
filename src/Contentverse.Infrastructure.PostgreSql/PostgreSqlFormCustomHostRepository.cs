using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlFormCustomHostRepository(NpgsqlDataSource dataSource):IFormCustomHostRepository
{
    public async ValueTask<IReadOnlyList<FormCustomHost>> ListAsync(string tenantId,CancellationToken ct=default)
    {
        await using var command=dataSource.CreateCommand($"SELECT {Columns} FROM form_custom_hosts h WHERE tenant_id=@tenant ORDER BY lower(hostname)");
        command.Parameters.AddWithValue("tenant",tenantId);await using var reader=await command.ExecuteReaderAsync(ct);var values=new List<FormCustomHost>();
        while(await reader.ReadAsync(ct))values.Add(Read(reader));return values;
    }

    public async ValueTask<FormCustomHost?> FindAsync(string tenantId,Guid id,CancellationToken ct=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        return await ReadAsync(connection,null,tenantId,id,ct);
    }

    private static async ValueTask<FormCustomHost?> ReadAsync(NpgsqlConnection connection,NpgsqlTransaction? transaction,
        string tenantId,Guid id,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand($"SELECT {Columns} FROM form_custom_hosts h WHERE tenant_id=@tenant AND custom_host_id=@id",connection,transaction);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("id",id);await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?Read(reader):null;
    }

    public async ValueTask<FormCustomHost> CreateAsync(CreateFormCustomHostCommand value,CancellationToken ct=default)
    {
        var host=FormCustomDomainPolicy.NormalizeHostname(value.Hostname);var origin=FormCustomDomainPolicy.NormalizeContentverseOrigin(value.ContentverseOrigin);
        var verification=value.VerificationValue?.Trim();
        if(string.IsNullOrWhiteSpace(verification)||verification.Length>512||verification.Any(char.IsControl))
            throw new FormValidationException("CustomDomainVerificationInvalid","The custom-domain verification value is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        await using var command=new NpgsqlCommand("""
            INSERT INTO form_custom_hosts(custom_host_id,tenant_id,hostname,contentverse_origin,status,
                verification_name,verification_value,created_by,updated_by)
            VALUES(@id,@tenant,@host,@origin,'PendingDns',@name,@value,@user,@user)
            """,connection,transaction);
        command.Parameters.AddWithValue("id",value.CustomHostId);command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("host",host);command.Parameters.AddWithValue("origin",origin);
        command.Parameters.AddWithValue("name",$"_contentverse-verify.{host}");command.Parameters.AddWithValue("value",verification);
        command.Parameters.AddWithValue("user",value.ChangedBy);
        try{await command.ExecuteNonQueryAsync(ct);}catch(PostgresException error)when(error.SqlState==PostgresErrorCodes.UniqueViolation)
        {throw new FormValidationException("CustomDomainUnavailable","That custom domain is already registered.");}
        var saved=await ReadAsync(connection,transaction,value.TenantId,value.CustomHostId,ct)
            ??throw new FormNotFoundException("The created custom domain could not be reloaded.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormCustomDomainCreated,"FormCustomHost",saved.CustomHostId.ToString(),
            new Dictionary<string,string>{{"hostname",saved.Hostname}},ct);
        await transaction.CommitAsync(ct);return saved;
    }

    public async ValueTask<FormCustomHost> MarkDnsVerifiedAsync(string tenantId,Guid id,long expected,string user,CancellationToken ct=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        await using var command=new NpgsqlCommand("""
            UPDATE form_custom_hosts SET status='CertificatePending',dns_verified_at=COALESCE(dns_verified_at,now()),
                certificate_status='Pending',last_health_error_code=NULL,health_lease_id=NULL,health_lease_until=NULL,
                row_version=row_version+1,updated_by=@user,updated_at=now()
            WHERE tenant_id=@tenant AND custom_host_id=@id AND row_version=@expected AND status IN ('PendingDns','Degraded')
            """,connection,transaction);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("expected",expected);command.Parameters.AddWithValue("user",user);
        if(await command.ExecuteNonQueryAsync(ct)!=1)throw new FormConcurrencyException("The custom domain changed after it was loaded. Refresh and try again.");
        var saved=await ReadAsync(connection,transaction,tenantId,id,ct)
            ??throw new FormNotFoundException("The verified custom domain could not be reloaded.");
        await InsertAuditAsync(connection,transaction,tenantId,user,AuditAction.FormCustomDomainDnsVerified,
            "FormCustomHost",id.ToString(),new Dictionary<string,string>{{"hostname",saved.Hostname}},ct);
        await transaction.CommitAsync(ct);return saved;
    }

    public async ValueTask<FormCustomHost> DisableAsync(string tenantId,Guid id,long expected,string user,CancellationToken ct=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        await using var detach=new NpgsqlCommand("""
            UPDATE form_publications SET custom_host_id=NULL,row_version=row_version+1,updated_by=@user,updated_at=now()
            WHERE tenant_id=@tenant AND custom_host_id=@id
            """,connection,transaction);
        detach.Parameters.AddWithValue("tenant",tenantId);detach.Parameters.AddWithValue("id",id);detach.Parameters.AddWithValue("user",user);
        await detach.ExecuteNonQueryAsync(ct);
        await using var disable=new NpgsqlCommand("""
            UPDATE form_custom_hosts SET status='Disabled',health_lease_id=NULL,health_lease_until=NULL,
                row_version=row_version+1,updated_by=@user,updated_at=now()
            WHERE tenant_id=@tenant AND custom_host_id=@id AND row_version=@expected AND status<>'Disabled'
            """,connection,transaction);
        disable.Parameters.AddWithValue("tenant",tenantId);disable.Parameters.AddWithValue("id",id);disable.Parameters.AddWithValue("expected",expected);disable.Parameters.AddWithValue("user",user);
        if(await disable.ExecuteNonQueryAsync(ct)!=1)throw new FormConcurrencyException("The custom domain changed after it was loaded. Refresh and try again.");
        var saved=await ReadAsync(connection,transaction,tenantId,id,ct)
            ??throw new FormNotFoundException("The disabled custom domain could not be reloaded.");
        await InsertAuditAsync(connection,transaction,tenantId,user,AuditAction.FormCustomDomainDisabled,
            "FormCustomHost",id.ToString(),new Dictionary<string,string>{{"hostname",saved.Hostname}},ct);
        await transaction.CommitAsync(ct);return saved;
    }

    public async ValueTask<FormPublicationDistribution> AssignAsync(AssignFormCustomHostCommand value,CancellationToken ct=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        await using var command=new NpgsqlCommand("""
            UPDATE form_publications p SET custom_host_id=@host,row_version=p.row_version+1,updated_by=@user,updated_at=now()
            WHERE p.tenant_id=@tenant AND p.form_id=@form AND p.row_version=@expected
              AND p.access_mode<>'InvitationOnly'
              AND (@host IS NULL OR EXISTS(SELECT 1 FROM form_custom_hosts h WHERE h.tenant_id=p.tenant_id
                  AND h.custom_host_id=@host AND h.status IN ('CertificatePending','Active','Degraded')))
            RETURNING p.publication_id
            """,connection,transaction);
        command.Parameters.AddWithValue("host",NpgsqlTypes.NpgsqlDbType.Uuid,(object?)value.CustomHostId??DBNull.Value);
        command.Parameters.AddWithValue("user",value.ChangedBy);command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("form",value.FormId);command.Parameters.AddWithValue("expected",value.ExpectedPublicationRowVersion);
        var updated=await command.ExecuteScalarAsync(ct);
        if(updated is not Guid publicationId)throw new FormConcurrencyException("The publication or custom domain changed after it was loaded. Refresh and try again.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormCustomDomainAssigned,"FormPublication",publicationId.ToString(),
            new Dictionary<string,string>{{"formId",value.FormId.ToString()},
                {"customHostId",value.CustomHostId?.ToString()??"hosted"}},ct);
        await transaction.CommitAsync(ct);
        var forms=new PostgreSqlFormRepository(dataSource);return (await forms.FindDistributionAsync(value.TenantId,value.FormId,ct))!;
    }

    public async ValueTask<IReadOnlyList<FormCustomHostHealthCandidate>> LeaseHealthCandidatesAsync(
        int maximum,TimeSpan lease,CancellationToken ct=default)
    {
        if(maximum is <1 or >100||lease<TimeSpan.FromMinutes(1)||lease>TimeSpan.FromMinutes(30))
            throw new FormValidationException("CustomDomainHealthLeaseInvalid","Custom-domain health leases are outside their safe range.");
        await using var command=dataSource.CreateCommand("""
            WITH candidates AS (
                SELECT tenant_id,custom_host_id FROM form_custom_hosts
                WHERE status IN ('CertificatePending','Active','Degraded')
                  AND (last_health_checked_at IS NULL OR last_health_checked_at<now()-interval '5 minutes')
                  AND (health_lease_until IS NULL OR health_lease_until<now())
                ORDER BY COALESCE(last_health_checked_at,'epoch'::timestamptz),tenant_id,custom_host_id
                FOR UPDATE SKIP LOCKED LIMIT @maximum)
            UPDATE form_custom_hosts h SET health_lease_id=gen_random_uuid(),health_lease_until=now()+@lease
            FROM candidates c
            WHERE h.tenant_id=c.tenant_id AND h.custom_host_id=c.custom_host_id
            RETURNING h.custom_host_id,h.tenant_id,h.hostname,h.status,h.health_lease_id
            """);
        command.Parameters.AddWithValue("maximum",maximum);command.Parameters.AddWithValue("lease",lease);
        await using var reader=await command.ExecuteReaderAsync(ct);var values=new List<FormCustomHostHealthCandidate>();
        while(await reader.ReadAsync(ct))values.Add(new(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),
            Enum.Parse<FormCustomHostStatus>(reader.GetString(3)),reader.GetGuid(4)));return values;
    }

    public async ValueTask RecordHealthAsync(FormCustomHostHealthResult value,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var error=string.IsNullOrWhiteSpace(value.ErrorCode)?null:value.ErrorCode.Trim();var now=DateTimeOffset.UtcNow;
        if(value.CustomHostId==Guid.Empty||value.LeaseId==Guid.Empty||string.IsNullOrWhiteSpace(value.TenantId)||
           value.TenantId.Length>200||value.TenantId!=value.TenantId.Trim()||value.TenantId.Any(char.IsControl)||
           (error is not null&&(error.Length>160||error.Any(char.IsControl)))||
           (value.CertificateReady&&value.CertificateExpiresAt is null)||
           (value.CertificateExpiresAt is not null&&(value.CertificateExpiresAt<now.AddYears(-10)||value.CertificateExpiresAt>now.AddYears(10))))
            throw new FormValidationException("CustomDomainHealthResultInvalid","The custom-domain health result is invalid.");
        await using var connection=await dataSource.OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        string hostname;string oldStatus;string oldCertificate;string? oldError;
        await using(var current=new NpgsqlCommand("""
            SELECT hostname,status,certificate_status,last_health_error_code
            FROM form_custom_hosts
            WHERE tenant_id=@tenant AND custom_host_id=@id AND health_lease_id=@lease
              AND health_lease_until>=now() AND status IN ('CertificatePending','Active','Degraded')
            FOR UPDATE
            """,connection,transaction))
        {
            current.Parameters.AddWithValue("tenant",value.TenantId);current.Parameters.AddWithValue("id",value.CustomHostId);
            current.Parameters.AddWithValue("lease",value.LeaseId);await using var reader=await current.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))throw new FormValidationException("CustomDomainHealthLeaseLost","The custom-domain health lease is no longer active.");
            hostname=reader.GetString(0);oldStatus=reader.GetString(1);oldCertificate=reader.GetString(2);
            oldError=reader.IsDBNull(3)?null:reader.GetString(3);
        }
        string newStatus;string newCertificate;string? newError;DateTimeOffset? expiresAt;int failures;
        await using(var command=new NpgsqlCommand("""
            UPDATE form_custom_hosts SET
              certificate_status=CASE WHEN @ready AND @expires<now()+interval '30 days' THEN 'Expiring' WHEN @ready THEN 'Ready' ELSE 'Failed' END,
              certificate_expires_at=CASE WHEN @ready THEN @expires ELSE certificate_expires_at END,
              consecutive_health_failures=CASE WHEN @ready THEN 0 ELSE consecutive_health_failures+1 END,
              status=CASE WHEN @ready THEN 'Active' WHEN status='CertificatePending' THEN 'CertificatePending'
                          WHEN consecutive_health_failures+1>=3 THEN 'Degraded' ELSE status END,
              last_health_checked_at=now(),last_health_error_code=@error,health_lease_id=NULL,health_lease_until=NULL,
              row_version=row_version+1,updated_by='form-domain-health',updated_at=now()
            WHERE tenant_id=@tenant AND custom_host_id=@id AND health_lease_id=@lease AND health_lease_until>=now()
            RETURNING status,certificate_status,last_health_error_code,certificate_expires_at,consecutive_health_failures
            """,connection,transaction))
        {
            command.Parameters.AddWithValue("ready",value.CertificateReady);
            command.Parameters.AddWithValue("expires",NpgsqlTypes.NpgsqlDbType.TimestampTz,(object?)value.CertificateExpiresAt??DBNull.Value);
            command.Parameters.AddWithValue("error",NpgsqlTypes.NpgsqlDbType.Text,(object?)error??DBNull.Value);
            command.Parameters.AddWithValue("tenant",value.TenantId);command.Parameters.AddWithValue("id",value.CustomHostId);
            command.Parameters.AddWithValue("lease",value.LeaseId);await using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))throw new FormValidationException("CustomDomainHealthLeaseLost","The custom-domain health lease is no longer active.");
            newStatus=reader.GetString(0);newCertificate=reader.GetString(1);newError=reader.IsDBNull(2)?null:reader.GetString(2);
            expiresAt=reader.IsDBNull(3)?null:reader.GetFieldValue<DateTimeOffset>(3);failures=reader.GetInt32(4);
        }
        if(!string.Equals(oldStatus,newStatus,StringComparison.Ordinal)||
           !string.Equals(oldCertificate,newCertificate,StringComparison.Ordinal)||
           !string.Equals(oldError,newError,StringComparison.Ordinal))
            await InsertAuditAsync(connection,transaction,value.TenantId,"form-domain-health",
                AuditAction.FormCustomDomainHealthChanged,"FormCustomHost",value.CustomHostId.ToString(),
                new Dictionary<string,string>{{"hostname",hostname},{"previousStatus",oldStatus},{"status",newStatus},
                    {"previousCertificateStatus",oldCertificate},{"certificateStatus",newCertificate},
                    {"errorCode",newError??"None"},{"certificateExpiresAt",expiresAt?.ToString("O")??"Unknown"},
                    {"consecutiveFailures",failures.ToString()}},ct);
        await transaction.CommitAsync(ct);
    }

    public async ValueTask<FormCustomHostRoute?> ResolveAsync(string hostname,string slug,CancellationToken ct=default)
    {
        var host=hostname.Trim().TrimEnd('.').ToLowerInvariant();var cleanSlug=slug.Trim('/');
        await using var command=dataSource.CreateCommand("""
            SELECT h.custom_host_id,h.tenant_id,p.form_id,p.publication_id,h.hostname,p.slug,h.contentverse_origin,p.publication_key_protected
            FROM form_custom_hosts h JOIN form_publications p ON p.tenant_id=h.tenant_id AND p.custom_host_id=h.custom_host_id
            WHERE lower(h.hostname)=@host AND lower(p.slug)=lower(@slug) AND h.status='Active' AND p.status='Active'
              AND p.access_mode<>'InvitationOnly'
              AND p.publication_key_protected IS NOT NULL AND (p.available_from IS NULL OR p.available_from<=now())
              AND (p.available_until IS NULL OR p.available_until>now())
            """);
        command.Parameters.AddWithValue("host",host);command.Parameters.AddWithValue("slug",cleanSlug);await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?new(reader.GetGuid(0),reader.GetString(1),reader.GetGuid(2),reader.GetGuid(3),reader.GetString(4),reader.GetString(5),reader.GetString(6),reader.GetString(7)):null;
    }

    private const string Columns="h.custom_host_id,h.tenant_id,h.hostname,h.contentverse_origin,h.status,h.verification_name,h.verification_value,h.dns_verified_at,h.certificate_status,h.certificate_expires_at,h.last_health_checked_at,h.last_health_error_code,h.consecutive_health_failures,h.row_version,h.updated_at";
    private static FormCustomHost Read(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),Enum.Parse<FormCustomHostStatus>(r.GetString(4)),r.GetString(5),r.GetString(6),r.IsDBNull(7)?null:r.GetFieldValue<DateTimeOffset>(7),Enum.Parse<FormCertificateStatus>(r.GetString(8)),r.IsDBNull(9)?null:r.GetFieldValue<DateTimeOffset>(9),r.IsDBNull(10)?null:r.GetFieldValue<DateTimeOffset>(10),r.IsDBNull(11)?null:r.GetString(11),r.GetInt32(12),r.GetInt64(13),r.GetFieldValue<DateTimeOffset>(14));
    private static async ValueTask InsertAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,string actor,string action,string entityType,string entityId,
        IReadOnlyDictionary<string,string> metadata,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,@entity_type,@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",action);
        command.Parameters.AddWithValue("entity_type",entityType);command.Parameters.AddWithValue("entity",entityId);
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(ct);
    }
}
