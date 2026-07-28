using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlEmailProfileRepository(NpgsqlDataSource dataSource) : IEmailProfileRepository
{
    public async ValueTask<IReadOnlyList<EmailProfile>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT email_profile_id, tenant_id, profile_code, display_name, smtp_host, smtp_port,
                   security_mode, username, password_secret_reference, sender_address, sender_name,
                   is_enabled, is_tenant_default, version, updated_at
            FROM email_profiles WHERE tenant_id = @tenant_id ORDER BY display_name
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var profiles = new List<EmailProfile>();
        while (await reader.ReadAsync(cancellationToken)) profiles.Add(Read(reader));
        return profiles;
    }

    public async ValueTask<EmailProfile?> GetEffectiveAsync(
        string tenantId, Guid? roomId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT p.email_profile_id, p.tenant_id, p.profile_code, p.display_name, p.smtp_host, p.smtp_port,
                   p.security_mode, p.username, p.password_secret_reference, p.sender_address, p.sender_name,
                   p.is_enabled, p.is_tenant_default, p.version, p.updated_at
            FROM email_profiles p
            LEFT JOIN room_email_profile_assignments a
              ON a.email_profile_id = p.email_profile_id AND a.room_id = @room_id
            WHERE p.tenant_id = @tenant_id AND (a.room_id IS NOT NULL OR p.is_tenant_default)
            ORDER BY CASE WHEN a.room_id IS NOT NULL THEN 1 ELSE 2 END
            LIMIT 1
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<EmailProfile> SaveAsync(
        SaveEmailProfileCommand value, CancellationToken cancellationToken = default)
    {
        Validate(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        if (value.PasswordSecretReference is not null)
        {
            const string secretSql = "SELECT EXISTS (SELECT 1 FROM secret_references WHERE tenant_id = @tenant_id AND secret_reference = @secret)";
            await using var secret = new NpgsqlCommand(secretSql, connection, transaction);
            secret.Parameters.AddWithValue("tenant_id", value.TenantId);
            secret.Parameters.AddWithValue("secret", value.PasswordSecretReference);
            if (!(bool)(await secret.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new ArgumentException("Password secret reference does not belong to the request tenant.");
        }

        const string currentSql = """
            SELECT email_profile_id, version FROM email_profiles
            WHERE tenant_id = @tenant_id AND profile_code = @profile_code FOR UPDATE
            """;
        Guid profileId;
        long currentVersion;
        await using (var current = new NpgsqlCommand(currentSql, connection, transaction))
        {
            current.Parameters.AddWithValue("tenant_id", value.TenantId);
            current.Parameters.AddWithValue("profile_code", value.ProfileCode);
            await using var reader = await current.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                profileId = reader.GetGuid(0);
                currentVersion = reader.GetInt64(1);
            }
            else
            {
                profileId = Guid.NewGuid();
                currentVersion = 0;
            }
        }

        if (value.ExpectedVersion.HasValue && value.ExpectedVersion.Value != currentVersion)
            throw new ConfigurationConcurrencyException($"Email profile version changed. Expected {value.ExpectedVersion.Value}, actual {currentVersion}.");

        if (value.IsTenantDefault)
        {
            const string clearDefaultSql = "UPDATE email_profiles SET is_tenant_default = false, updated_at = now() WHERE tenant_id = @tenant_id AND email_profile_id <> @profile_id AND is_tenant_default";
            await using var clearDefault = new NpgsqlCommand(clearDefaultSql, connection, transaction);
            clearDefault.Parameters.AddWithValue("tenant_id", value.TenantId);
            clearDefault.Parameters.AddWithValue("profile_id", profileId);
            await clearDefault.ExecuteNonQueryAsync(cancellationToken);
        }

        var nextVersion = currentVersion + 1;
        const string saveSql = """
            INSERT INTO email_profiles (
                email_profile_id, tenant_id, profile_code, display_name, smtp_host, smtp_port,
                security_mode, username, password_secret_reference, sender_address, sender_name,
                is_enabled, is_tenant_default, version, updated_by)
            VALUES (@id, @tenant_id, @profile_code, @display_name, @smtp_host, @smtp_port,
                    @security_mode, @username, @password_secret_reference, @sender_address, @sender_name,
                    @is_enabled, @is_tenant_default, @version, @updated_by)
            ON CONFLICT (tenant_id, profile_code) DO UPDATE SET
                display_name = EXCLUDED.display_name, smtp_host = EXCLUDED.smtp_host,
                smtp_port = EXCLUDED.smtp_port, security_mode = EXCLUDED.security_mode,
                username = EXCLUDED.username, password_secret_reference = EXCLUDED.password_secret_reference,
                sender_address = EXCLUDED.sender_address, sender_name = EXCLUDED.sender_name,
                is_enabled = EXCLUDED.is_enabled, is_tenant_default = EXCLUDED.is_tenant_default,
                version = EXCLUDED.version, updated_by = EXCLUDED.updated_by, updated_at = now()
            RETURNING email_profile_id, tenant_id, profile_code, display_name, smtp_host, smtp_port,
                      security_mode, username, password_secret_reference, sender_address, sender_name,
                      is_enabled, is_tenant_default, version, updated_at
            """;
        EmailProfile result;
        await using (var save = new NpgsqlCommand(saveSql, connection, transaction))
        {
            save.Parameters.AddWithValue("id", profileId);
            save.Parameters.AddWithValue("tenant_id", value.TenantId);
            save.Parameters.AddWithValue("profile_code", value.ProfileCode.Trim());
            save.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
            save.Parameters.AddWithValue("smtp_host", value.SmtpHost.Trim());
            save.Parameters.AddWithValue("smtp_port", value.SmtpPort);
            save.Parameters.AddWithValue("security_mode", value.SecurityMode.ToString());
            save.Parameters.AddWithValue("username", (object?)value.Username ?? DBNull.Value);
            save.Parameters.AddWithValue("password_secret_reference", (object?)value.PasswordSecretReference ?? DBNull.Value);
            save.Parameters.AddWithValue("sender_address", value.SenderAddress.Trim());
            save.Parameters.AddWithValue("sender_name", value.SenderName.Trim());
            save.Parameters.AddWithValue("is_enabled", value.IsEnabled);
            save.Parameters.AddWithValue("is_tenant_default", value.IsTenantDefault);
            save.Parameters.AddWithValue("version", nextVersion);
            save.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            await using var reader = await save.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            result = Read(reader);
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async ValueTask AssignToRoomAsync(
        string tenantId, Guid roomId, Guid emailProfileId, string assignedBy,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO room_email_profile_assignments (room_id, email_profile_id, assigned_by)
            SELECT r.room_id, p.email_profile_id, @assigned_by
            FROM rooms r JOIN email_profiles p ON p.tenant_id = r.tenant_id
            WHERE r.tenant_id = @tenant_id AND r.room_id = @room_id AND p.email_profile_id = @profile_id
            ON CONFLICT (room_id) DO UPDATE SET
                email_profile_id = EXCLUDED.email_profile_id,
                assigned_by = EXCLUDED.assigned_by,
                assigned_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("profile_id", emailProfileId);
        command.Parameters.AddWithValue("assigned_by", assignedBy);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            throw new ArgumentException("Room and email profile must belong to the request tenant.");
    }

    private static void Validate(SaveEmailProfileCommand value)
    {
        if (string.IsNullOrWhiteSpace(value.ProfileCode) || string.IsNullOrWhiteSpace(value.DisplayName) ||
            string.IsNullOrWhiteSpace(value.SmtpHost) || string.IsNullOrWhiteSpace(value.SenderAddress) ||
            string.IsNullOrWhiteSpace(value.SenderName))
            throw new ArgumentException("Profile code, display name, SMTP host, sender address, and sender name are required.");
        if (value.SmtpPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(value.SmtpPort));
    }

    private static EmailProfile Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetInt32(5), Enum.Parse<EmailSecurityMode>(reader.GetString(6), true),
        reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.GetString(9), reader.GetString(10), reader.GetBoolean(11), reader.GetBoolean(12),
        reader.GetInt64(13), reader.GetFieldValue<DateTimeOffset>(14));
}
