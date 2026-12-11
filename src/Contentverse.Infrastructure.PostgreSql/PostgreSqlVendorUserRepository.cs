using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorUserRepository(NpgsqlDataSource dataSource) : IVendorUserRepository
{
    private const string Columns = """
        vendor_user_id, provider_id, provider_subject, email, display_name,
        role, status, version, last_signed_in_at, created_by, updated_by,
        created_at, updated_at
        """;

    public async ValueTask<VendorUser?> ResolveAsync(
        VendorIdentity identity,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE vendor_users
            SET provider_subject = COALESCE(provider_subject, @subject),
                display_name = CASE WHEN provider_subject IS NULL THEN @display_name ELSE display_name END,
                email = CASE WHEN provider_subject IS NULL THEN @email ELSE email END,
                last_signed_in_at = @at,
                updated_at = @at
            WHERE provider_id = @provider_id
              AND (provider_subject = @subject
                   OR (provider_subject IS NULL AND @email_verified AND normalized_email = @normalized_email))
            RETURNING
            """ + " " + Columns + ";";
        await using var command = dataSource.CreateCommand(sql);
        AddIdentity(command, identity);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<VendorUser> BootstrapAsync(
        VendorIdentity identity,
        VendorUserRole role,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        if (!identity.EmailVerified)
            throw new InvalidOperationException("A verified email address is required for vendor access.");

        const string sql = """
            INSERT INTO vendor_users (
                vendor_user_id, provider_id, provider_subject, normalized_email, email,
                display_name, role, status, version, last_signed_in_at,
                created_by, updated_by, created_at, updated_at)
            VALUES (
                @id, @provider_id, @subject, @normalized_email, @email,
                @display_name, @role, 'Active', 1, @at,
                @subject, @subject, @at, @at)
            ON CONFLICT (provider_id, normalized_email) DO UPDATE
            SET provider_subject = COALESCE(vendor_users.provider_subject, EXCLUDED.provider_subject),
                last_signed_in_at = EXCLUDED.last_signed_in_at,
                updated_at = EXCLUDED.updated_at
            RETURNING
            """ + " " + Columns + ";";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        AddIdentity(command, identity);
        command.Parameters.AddWithValue("role", role.ToString());
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Read(reader);
    }

    public async ValueTask<IReadOnlyList<VendorUser>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {Columns} FROM vendor_users ORDER BY status, role, display_name, email;";
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var users = new List<VendorUser>();
        while (await reader.ReadAsync(cancellationToken)) users.Add(Read(reader));
        return users;
    }

    public async ValueTask<VendorUser> CreateAsync(
        CreateVendorUser request,
        string actorSubject,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var email = NormalizeEmail(request.Email);
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? email : request.DisplayName.Trim();
        const string sql = """
            INSERT INTO vendor_users (
                vendor_user_id, provider_id, provider_subject, normalized_email, email,
                display_name, role, status, version, last_signed_in_at,
                created_by, updated_by, created_at, updated_at)
            VALUES (
                @id, 'keycloak', NULL, @email, @email,
                @display_name, @role, 'Active', 1, NULL,
                @actor, @actor, @at, @at)
            RETURNING
            """ + " " + Columns + ";";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("display_name", displayName);
        command.Parameters.AddWithValue("role", request.Role.ToString());
        command.Parameters.AddWithValue("actor", actorSubject);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Read(reader);
    }

    public async ValueTask<VendorUser> UpdateAsync(
        Guid vendorUserId,
        UpdateVendorUser request,
        string actorSubject,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string currentSql = """
            SELECT role, status, version FROM vendor_users
            WHERE vendor_user_id = @id FOR UPDATE;
            """;
        await using var currentCommand = new NpgsqlCommand(currentSql, connection, transaction);
        currentCommand.Parameters.AddWithValue("id", vendorUserId);
        VendorUserRole currentRole;
        VendorUserStatus currentStatus;
        int currentVersion;
        await using (var reader = await currentCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) throw new KeyNotFoundException("Vendor user was not found.");
            currentRole = Enum.Parse<VendorUserRole>(reader.GetString(0), true);
            currentStatus = Enum.Parse<VendorUserStatus>(reader.GetString(1), true);
            currentVersion = reader.GetInt32(2);
        }
        if (currentVersion != request.Version)
            throw new InvalidOperationException($"Vendor user version mismatch. Current version is {currentVersion}.");
        if (currentRole is VendorUserRole.Administrator
            && currentStatus is VendorUserStatus.Active
            && (request.Role is not VendorUserRole.Administrator || request.Status is not VendorUserStatus.Active))
        {
            const string countSql = """
                SELECT count(*) FROM vendor_users
                WHERE vendor_user_id <> @id AND role = 'Administrator' AND status = 'Active';
                """;
            await using var countCommand = new NpgsqlCommand(countSql, connection, transaction);
            countCommand.Parameters.AddWithValue("id", vendorUserId);
            if ((long)(await countCommand.ExecuteScalarAsync(cancellationToken) ?? 0L) == 0)
                throw new InvalidOperationException("At least one active vendor administrator is required.");
        }

        const string updateSql = """
            UPDATE vendor_users
            SET role = @role, status = @status, version = version + 1,
                updated_by = @actor, updated_at = @at
            WHERE vendor_user_id = @id AND version = @version
            RETURNING
            """ + " " + Columns + ";";
        await using var updateCommand = new NpgsqlCommand(updateSql, connection, transaction);
        updateCommand.Parameters.AddWithValue("id", vendorUserId);
        updateCommand.Parameters.AddWithValue("role", request.Role.ToString());
        updateCommand.Parameters.AddWithValue("status", request.Status.ToString());
        updateCommand.Parameters.AddWithValue("version", request.Version);
        updateCommand.Parameters.AddWithValue("actor", actorSubject);
        updateCommand.Parameters.AddWithValue("at", at);
        VendorUser updated;
        await using (var reader = await updateCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Vendor user was changed by another administrator.");
            updated = Read(reader);
        }
        await transaction.CommitAsync(cancellationToken);
        return updated;
    }

    private static void AddIdentity(NpgsqlCommand command, VendorIdentity identity)
    {
        command.Parameters.AddWithValue("provider_id", identity.ProviderId);
        command.Parameters.AddWithValue("subject", identity.Subject);
        command.Parameters.AddWithValue("normalized_email", NormalizeEmail(identity.Email));
        command.Parameters.AddWithValue("email", identity.Email.Trim());
        command.Parameters.AddWithValue("email_verified", identity.EmailVerified);
        command.Parameters.AddWithValue("display_name", identity.DisplayName.Trim());
    }

    private static string NormalizeEmail(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length is < 3 or > 320 || !normalized.Contains('@'))
            throw new ArgumentException("Enter a valid email address.", nameof(value));
        return normalized;
    }

    private static VendorUser Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetString(3), reader.GetString(4), Enum.Parse<VendorUserRole>(reader.GetString(5), true),
        Enum.Parse<VendorUserStatus>(reader.GetString(6), true), reader.GetInt32(7),
        reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetString(9), reader.GetString(10), reader.GetFieldValue<DateTimeOffset>(11),
        reader.GetFieldValue<DateTimeOffset>(12));
}
