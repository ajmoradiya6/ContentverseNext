using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlFormBrandingRepository(NpgsqlDataSource dataSource) : IFormBrandingRepository
{
    private const string ProfileColumns = "b.brand_profile_id,b.tenant_id,b.profile_name,b.organization_name,b.primary_color,b.primary_foreground,b.support_text,b.support_url,b.logo_object_id IS NOT NULL,b.logo_file_name,b.logo_media_type,b.row_version,b.updated_at";

    public async ValueTask<FormBrandProfile?> FindAsync(string tenantId, CancellationToken ct = default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        return await ReadProfileAsync(connection,null,tenantId,ct);
    }

    private static async ValueTask<FormBrandProfile?> ReadProfileAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction,string tenantId,CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT {ProfileColumns} FROM form_brand_profiles b WHERE b.tenant_id=@tenant",connection,transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask<FormBrandProfile?> FindPublishedAsync(string tenantId,Guid publicationId,CancellationToken ct=default)
    {
        await using var command = dataSource.CreateCommand($"SELECT {ProfileColumns} FROM form_publications p JOIN form_brand_profiles b ON b.tenant_id=p.tenant_id AND b.brand_profile_id=p.brand_profile_id WHERE p.tenant_id=@tenant AND p.publication_id=@publication");
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("publication",publicationId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask<FormBrandLogoLocator?> FindLogoAsync(string tenantId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT o.object_id,o.tenant_id,o.storage_id,o.object_key,o.encryption_key_id,
                   b.logo_media_type,b.logo_file_name,o.plaintext_size_bytes,o.plaintext_sha256
            FROM form_brand_profiles b JOIN storage_objects o ON o.tenant_id=b.tenant_id AND o.object_id=b.logo_object_id
            WHERE b.tenant_id=@tenant AND o.status='Available'
            """);
        command.Parameters.AddWithValue("tenant",tenantId);await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?ReadLogo(reader):null;
    }

    public async ValueTask<FormBrandLogoLocator?> FindPublishedLogoAsync(string tenantId,Guid publicationId,CancellationToken ct=default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT o.object_id,o.tenant_id,o.storage_id,o.object_key,o.encryption_key_id,
                   b.logo_media_type,b.logo_file_name,o.plaintext_size_bytes,o.plaintext_sha256
            FROM form_publications p
            JOIN form_brand_profiles b ON b.tenant_id=p.tenant_id AND b.brand_profile_id=p.brand_profile_id
            JOIN storage_objects o ON o.tenant_id=b.tenant_id AND o.object_id=b.logo_object_id
            WHERE p.tenant_id=@tenant AND p.publication_id=@publication AND o.status='Available'
            """);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("publication",publicationId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadLogo(reader) : null;
    }

    public async ValueTask<FormBrandProfile> SaveAsync(SaveFormBrandProfileCommand value, CancellationToken ct = default)
    {
        var name = Required(value.ProfileName, 120, "BrandProfileNameInvalid", "Enter a profile name.");
        var organization = Required(value.OrganizationName, 160, "BrandOrganizationNameInvalid", "Enter the organization name customers should see.");
        var color = FormBrandingPolicy.AccessibleColor(value.PrimaryColor);
        var supportUrl = FormBrandingPolicy.SafeSupportUrl(value.SupportUrl);
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO form_brand_profiles(brand_profile_id,tenant_id,profile_name,organization_name,
                primary_color,primary_foreground,support_text,support_url,created_by,updated_by)
            VALUES (@id,@tenant,@name,@organization,@color,@foreground,@support,@url,@user,@user)
            ON CONFLICT (tenant_id) DO UPDATE SET profile_name=EXCLUDED.profile_name,
                organization_name=EXCLUDED.organization_name,primary_color=EXCLUDED.primary_color,
                primary_foreground=EXCLUDED.primary_foreground,support_text=EXCLUDED.support_text,
                support_url=EXCLUDED.support_url,updated_by=EXCLUDED.updated_by,updated_at=now(),
                row_version=form_brand_profiles.row_version+1
            WHERE form_brand_profiles.row_version=@expected
            RETURNING brand_profile_id
            """,connection,transaction);
        command.Parameters.AddWithValue("id", value.BrandProfileId); command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("name", name); command.Parameters.AddWithValue("organization", organization);
        command.Parameters.AddWithValue("color", color.Color); command.Parameters.AddWithValue("foreground", color.Foreground);
        command.Parameters.AddWithValue("support", NpgsqlDbType.Text, Db(Trim(value.SupportText, 240)));
        command.Parameters.AddWithValue("url", NpgsqlDbType.Text, Db(supportUrl)); command.Parameters.AddWithValue("user", value.ChangedBy);
        command.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
        if (await command.ExecuteScalarAsync(ct) is null) throw new FormConcurrencyException("The brand profile changed after it was loaded. Refresh and try again.");
        var saved=await ReadProfileAsync(connection,transaction,value.TenantId,ct)
            ??throw new FormNotFoundException("The saved brand profile could not be reloaded.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormBrandProfileSaved,saved.BrandProfileId,
            new Dictionary<string,string>{{"primaryColor",saved.PrimaryColor}},ct);
        await transaction.CommitAsync(ct);return saved;
    }

    public async ValueTask<FormBrandLogoChange> SaveLogoAsync(SaveFormBrandLogoCommand value, CancellationToken ct = default)
    {
        var fileName=Path.GetFileName(value.OriginalFileName)?.Trim();
        if(string.IsNullOrWhiteSpace(fileName)||fileName.Length>255)
            throw new FormValidationException("BrandLogoNameInvalid","Use a logo file name of 255 characters or fewer.");
        if(value.MediaType is not ("image/png" or "image/jpeg"))
            throw new FormValidationException("BrandLogoMediaTypeInvalid","Use a PNG or JPEG logo.");
        if(value.StoredObject.PlaintextSizeBytes is <1 or >2L*1024*1024||
           value.StoredObject.PlaintextSha256.Length!=64||!value.StoredObject.PlaintextSha256.All(Uri.IsHexDigit))
            throw new FormValidationException("BrandLogoObjectInvalid","The stored logo must be between 1 byte and 2 MB with a valid content hash.");
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        FormBrandLogoLocator? replaced = null;
        await using (var current = new NpgsqlCommand("""
            SELECT o.object_id,o.tenant_id,o.storage_id,o.object_key,o.encryption_key_id,
                   b.logo_media_type,b.logo_file_name,o.plaintext_size_bytes,o.plaintext_sha256
            FROM form_brand_profiles b JOIN storage_objects o ON o.tenant_id=b.tenant_id AND o.object_id=b.logo_object_id
            WHERE b.tenant_id=@tenant FOR UPDATE
            """, connection, transaction))
        {
            current.Parameters.AddWithValue("tenant", value.TenantId);
            await using var reader = await current.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) replaced = ReadLogo(reader);
        }
        await using (var location = new NpgsqlCommand("""
            INSERT INTO storage_locations(tenant_id,storage_id,display_name,provider_type)
            VALUES (@tenant,@storage,@display,@provider)
            ON CONFLICT (tenant_id,storage_id) DO UPDATE SET display_name=EXCLUDED.display_name,
                provider_type=EXCLUDED.provider_type,status='Active',updated_at=now()
            """, connection, transaction))
        {
            location.Parameters.AddWithValue("tenant", value.TenantId); location.Parameters.AddWithValue("storage", value.StoredObject.StorageId);
            location.Parameters.AddWithValue("display", value.StorageDisplayName); location.Parameters.AddWithValue("provider", value.StorageProviderType);
            await location.ExecuteNonQueryAsync(ct);
        }
        await using (var storage = new NpgsqlCommand("""
            INSERT INTO storage_objects(object_id,tenant_id,storage_id,object_key,plaintext_size_bytes,
                ciphertext_size_bytes,plaintext_sha256,encryption_algorithm,encryption_key_id,encryption_chunk_size,status,created_at)
            VALUES (@object,@tenant,@storage,@key,@plain,@cipher,@sha,@algorithm,@keyid,@chunk,'Available',now())
            """, connection, transaction))
        {
            var item=value.StoredObject; storage.Parameters.AddWithValue("object",item.ObjectId);storage.Parameters.AddWithValue("tenant",value.TenantId);
            storage.Parameters.AddWithValue("storage",item.StorageId);storage.Parameters.AddWithValue("key",item.ObjectKey);storage.Parameters.AddWithValue("plain",item.PlaintextSizeBytes);
            storage.Parameters.AddWithValue("cipher",item.CiphertextSizeBytes);storage.Parameters.AddWithValue("sha",item.PlaintextSha256);storage.Parameters.AddWithValue("algorithm",item.EncryptionAlgorithm);
            storage.Parameters.AddWithValue("keyid",item.EncryptionKeyId);storage.Parameters.AddWithValue("chunk",item.EncryptionChunkSize);await storage.ExecuteNonQueryAsync(ct);
        }
        await using (var profile = new NpgsqlCommand("""
            UPDATE form_brand_profiles SET logo_object_id=@object,logo_file_name=@name,logo_media_type=@media,
                row_version=row_version+1,updated_by=@user,updated_at=now()
            WHERE tenant_id=@tenant AND brand_profile_id=@profile AND row_version=@expected
            """, connection, transaction))
        {
            profile.Parameters.AddWithValue("object",value.StoredObject.ObjectId);profile.Parameters.AddWithValue("name",fileName);
            profile.Parameters.AddWithValue("media",value.MediaType);profile.Parameters.AddWithValue("user",value.ChangedBy);profile.Parameters.AddWithValue("tenant",value.TenantId);
            profile.Parameters.AddWithValue("profile",value.BrandProfileId);profile.Parameters.AddWithValue("expected",value.ExpectedRowVersion);
            if(await profile.ExecuteNonQueryAsync(ct)!=1)throw new FormConcurrencyException("The brand profile changed after it was loaded. Refresh and try again.");
        }
        if(replaced is not null)
        {
            await using var deleting=new NpgsqlCommand("UPDATE storage_objects SET status='Deleting' WHERE tenant_id=@tenant AND object_id=@object AND status='Available'",connection,transaction);
            deleting.Parameters.AddWithValue("tenant",value.TenantId);deleting.Parameters.AddWithValue("object",replaced.ObjectId);await deleting.ExecuteNonQueryAsync(ct);
        }
        var saved=await ReadProfileAsync(connection,transaction,value.TenantId,ct)
            ??throw new FormNotFoundException("The brand profile with the saved logo could not be reloaded.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormBrandLogoSaved,saved.BrandProfileId,
            new Dictionary<string,string>{{"mediaType",value.MediaType},{"sha256",value.StoredObject.PlaintextSha256}},ct);
        await transaction.CommitAsync(ct);
        return new(saved,replaced);
    }

    public async ValueTask MarkLogoObjectDeletedAsync(string tenantId, Guid objectId, CancellationToken ct = default)
    {
        await using var command=dataSource.CreateCommand("UPDATE storage_objects SET status='Deleted',deleted_at=now() WHERE tenant_id=@tenant AND object_id=@object AND status='Deleting'");
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("object",objectId);await command.ExecuteNonQueryAsync(ct);
    }

    private static FormBrandProfile Read(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.IsDBNull(6)?null:r.GetString(6),r.IsDBNull(7)?null:r.GetString(7),r.GetBoolean(8),r.IsDBNull(9)?null:r.GetString(9),r.IsDBNull(10)?null:r.GetString(10),r.GetInt64(11),r.GetFieldValue<DateTimeOffset>(12));
    private static FormBrandLogoLocator ReadLogo(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetInt64(7),r.GetString(8));
    private static async ValueTask InsertAuditAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,
        string tenantId,string actor,string action,Guid profileId,IReadOnlyDictionary<string,string> metadata,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormBrandProfile',@entity,true,@metadata,now())
            """,connection,transaction);
        command.Parameters.AddWithValue("id",Guid.NewGuid());command.Parameters.AddWithValue("tenant",tenantId);
        command.Parameters.AddWithValue("actor",actor);command.Parameters.AddWithValue("action",action);
        command.Parameters.AddWithValue("entity",profileId.ToString());
        command.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static string Required(string value,int maximum,string code,string message){var result=value?.Trim()??"";if(result.Length is 0||result.Length>maximum)throw new FormValidationException(code,message);return result;}
    private static string? Trim(string? value,int maximum){if(string.IsNullOrWhiteSpace(value))return null;var result=value.Trim();if(result.Length>maximum)throw new FormValidationException("BrandTextInvalid",$"Brand text cannot exceed {maximum} characters.");return result;}
    private static object Db(string? value)=>(object?)value??DBNull.Value;
}
