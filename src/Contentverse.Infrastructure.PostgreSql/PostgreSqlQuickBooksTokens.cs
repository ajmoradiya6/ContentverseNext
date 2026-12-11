using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlQuickBooksTokens(NpgsqlDataSource dataSource, CredentialEncryption encryption) : IQuickBooksTokenProvider
{
    public async ValueTask<string> GetAccessTokenAsync(string tenantId, string secretReference, HttpClient client, CancellationToken ct = default)
    {
        if (!encryption.IsConfigured) throw new InvalidOperationException("Configure integration credential encryption in the Contentverse deployment before renewing QuickBooks credentials.");
        string stored;
        var operation = Guid.NewGuid();
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            // The reference row serializes bootstrap across API and workers; the durable operation
            // marker survives process death. An uncertain refresh is never automatically repeated.
            await using var read = new NpgsqlCommand("""
                SELECT provider, locator FROM secret_references
                WHERE tenant_id=@tenant AND secret_reference=@reference FOR UPDATE
                """, connection, transaction);
            Bind(read, tenantId, secretReference);
            string provider, locator; string? protectedValue = null; bool refreshing = false;
            await using (var reader = await read.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Credential reference was not found for this tenant.");
                provider = reader.GetString(0); locator = reader.GetString(1);
            }
            // Read the value in a NEW statement after obtaining the lock, so a waiter does
            // not use a joined-row snapshot taken before another renewal claimed ownership.
            await using var state = new NpgsqlCommand("SELECT protected_value,refresh_operation FROM encrypted_secret_values WHERE tenant_id=@tenant AND secret_reference=@reference", connection, transaction);
            Bind(state, tenantId, secretReference);
            await using (var reader = await state.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct)) { protectedValue = reader.GetString(0); refreshing = !reader.IsDBNull(1); }
            }
            if (refreshing) throw new InvalidOperationException("QuickBooks credential renewal is in progress or its result is uncertain. Do not retry with the old token; an administrator must verify and reauthorize the connection.");
            if (provider.Equals("EncryptedDatabase", StringComparison.OrdinalIgnoreCase) && protectedValue is not null)
            {
                stored = encryption.Unprotect(tenantId, secretReference, protectedValue);
                if (QuickBooksTokenRefresh.CachedAccessToken(stored) is { } cached)
                { await transaction.CommitAsync(ct); return cached; }
            }
            else if (provider.Equals("Environment", StringComparison.OrdinalIgnoreCase) && protectedValue is null)
            {
                stored = Environment.GetEnvironmentVariable(locator) ?? throw new InvalidOperationException("QuickBooks credential is unavailable.");
                // Environment credentials are bootstrap only; never trust a supplied access-token cache.
                var bootstrap = System.Text.Json.Nodes.JsonNode.Parse(stored)!.AsObject();
                bootstrap.Remove("_quickBooksAccessToken"); bootstrap.Remove("_quickBooksAccessExpiresAt");
                stored = bootstrap.ToJsonString();
            }
            else throw new InvalidOperationException("QuickBooks requires an environment bootstrap credential or configured encrypted database credential.");
            _ = QuickBooksOAuthCredential.Parse(stored);
            await using var claim = new NpgsqlCommand("""
                INSERT INTO encrypted_secret_values(tenant_id,secret_reference,protected_value,refresh_operation,refresh_started_at)
                VALUES(@tenant,@reference,@value,@operation,now())
                ON CONFLICT(tenant_id,secret_reference) DO UPDATE SET
                  refresh_operation=@operation,refresh_started_at=now(),updated_at=now();
                UPDATE secret_references SET provider='EncryptedDatabase',locator='managed',updated_at=now()
                  WHERE tenant_id=@tenant AND secret_reference=@reference AND provider='Environment';
                INSERT INTO credential_rotation_history(event_id,tenant_id,secret_reference,operation_id,event_type)
                  VALUES(@event,@tenant,@reference,@operation,'Started');
                """, connection, transaction);
            Bind(claim, tenantId, secretReference);
            claim.Parameters.AddWithValue("value", encryption.Protect(tenantId, secretReference, stored));
            claim.Parameters.AddWithValue("operation", operation); claim.Parameters.AddWithValue("event", Guid.NewGuid());
            await claim.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Do not clear the marker on transport, cancellation, parsing or persistence failures.
        var updated = await QuickBooksTokenRefresh.RefreshAsync(stored, client, ct);
        var encrypted = encryption.Protect(tenantId, secretReference, updated);
        // Persist a received rotation even when the originating HTTP request was disconnected.
        using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var saveConnection = await dataSource.OpenConnectionAsync(persistenceTimeout.Token);
        await using var saveTransaction = await saveConnection.BeginTransactionAsync(persistenceTimeout.Token);
        await using var save = new NpgsqlCommand("""
            UPDATE encrypted_secret_values SET protected_value=@value,version=version+1,
              refresh_operation=NULL,refresh_started_at=NULL,updated_at=now()
            WHERE tenant_id=@tenant AND secret_reference=@reference AND refresh_operation=@operation;
            """, saveConnection, saveTransaction);
        Bind(save, tenantId, secretReference);
        save.Parameters.AddWithValue("value", encrypted); save.Parameters.AddWithValue("operation", operation);
        if (await save.ExecuteNonQueryAsync(persistenceTimeout.Token) != 1)
            throw new InvalidOperationException("QuickBooks credential changed during renewal. The result needs administrator review.");
        await using var history = new NpgsqlCommand("""
            INSERT INTO credential_rotation_history(event_id,tenant_id,secret_reference,operation_id,event_type)
            VALUES(@event,@tenant,@reference,@operation,'Persisted')
            """, saveConnection, saveTransaction);
        Bind(history, tenantId, secretReference);
        history.Parameters.AddWithValue("operation", operation); history.Parameters.AddWithValue("event", Guid.NewGuid());
        await history.ExecuteNonQueryAsync(persistenceTimeout.Token);
        await saveTransaction.CommitAsync(persistenceTimeout.Token);
        return QuickBooksTokenRefresh.CachedAccessToken(updated) ?? throw new InvalidOperationException("QuickBooks access token expired before persistence completed.");
    }

    private static void Bind(NpgsqlCommand command, string tenant, string reference)
    { command.Parameters.AddWithValue("tenant", tenant); command.Parameters.AddWithValue("reference", reference); }
}
