using Contentverse.Modules.Repository;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlAssistantConversationRepository(NpgsqlDataSource dataSource)
    : IAssistantConversationRepository
{
    public async ValueTask<AssistantConversationSnapshot?> FindAsync(
        string tenantId, string userId, Guid conversationId, int maximumMessages = 20,
        int maximumReferences = 100, CancellationToken cancellationToken = default)
    {
        maximumMessages = Math.Clamp(maximumMessages, 1, 100);
        maximumReferences = Math.Clamp(maximumReferences, 1, 200);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        const string conversationSql = """
            SELECT created_at, updated_at
            FROM assistant_conversations
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id AND user_id = @user_id;
            """;
        DateTimeOffset createdAt;
        DateTimeOffset updatedAt;
        await using (var command = new NpgsqlCommand(conversationSql, connection))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("user_id", userId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            createdAt = reader.GetFieldValue<DateTimeOffset>(0);
            updatedAt = reader.GetFieldValue<DateTimeOffset>(1);
        }

        var messages = new List<AssistantConversationMessageRecord>();
        const string messageSql = """
            SELECT role, message, response_kind, created_at
            FROM assistant_conversation_messages
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
            ORDER BY message_sequence DESC
            LIMIT @limit;
            """;
        await using (var command = new NpgsqlCommand(messageSql, connection))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("limit", maximumMessages);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                messages.Add(new(reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3)));
        }
        messages.Reverse();

        var references = new List<AssistantConversationReferenceRecord>();
        var seen = new HashSet<(string Kind, Guid Id)>();
        const string referenceSql = """
            SELECT kind, entity_id, name, room_id, parent_id, ordinal, version_number
            FROM assistant_conversation_references
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
            ORDER BY reference_sequence DESC
            LIMIT @scan_limit;
            """;
        await using (var command = new NpgsqlCommand(referenceSql, connection))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("scan_limit", Math.Min(1000, maximumReferences * 5));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (references.Count < maximumReferences && await reader.ReadAsync(cancellationToken))
            {
                var kind = reader.GetString(0);
                var id = reader.GetGuid(1);
                if (!seen.Add((kind.ToUpperInvariant(), id))) continue;
                references.Add(new(kind, id, reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3),
                    reader.IsDBNull(4) ? null : reader.GetGuid(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6)));
            }
        }
        return new(conversationId, tenantId, userId, messages, references, createdAt, updatedAt);
    }

    public async ValueTask AppendExchangeAsync(
        string tenantId, string userId, Guid conversationId,
        AssistantConversationMessageRecord userMessage,
        AssistantConversationMessageRecord assistantMessage,
        IReadOnlyList<AssistantConversationReferenceRecord> references,
        CancellationToken cancellationToken = default)
    {
        if (!userMessage.Role.Equals("user", StringComparison.OrdinalIgnoreCase) ||
            !assistantMessage.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("An assistant exchange must contain one user and one assistant message.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string conversationSql = """
            INSERT INTO assistant_conversations(tenant_id, conversation_id, user_id, created_at, updated_at)
            VALUES (@tenant_id, @conversation_id, @user_id, @created_at, @updated_at)
            ON CONFLICT (tenant_id, conversation_id) DO UPDATE
            SET updated_at = EXCLUDED.updated_at
            WHERE assistant_conversations.user_id = EXCLUDED.user_id
            RETURNING user_id;
            """;
        await using (var command = new NpgsqlCommand(conversationSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("created_at", userMessage.CreatedAt);
            command.Parameters.AddWithValue("updated_at", assistantMessage.CreatedAt);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
                throw new UnauthorizedAccessException("The assistant conversation belongs to another user.");
        }

        const string messageSql = """
            INSERT INTO assistant_conversation_messages
                (tenant_id, conversation_id, role, message, response_kind, created_at)
            VALUES (@tenant_id, @conversation_id, @role, @message, @response_kind, @created_at);
            """;
        foreach (var message in new[] { userMessage, assistantMessage })
        await using (var command = new NpgsqlCommand(messageSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("role", message.Role.ToLowerInvariant());
            command.Parameters.AddWithValue("message", message.Message);
            command.Parameters.AddWithValue("response_kind", (object?)message.Kind ?? DBNull.Value);
            command.Parameters.AddWithValue("created_at", message.CreatedAt);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string referenceSql = """
            INSERT INTO assistant_conversation_references
                (tenant_id, conversation_id, kind, entity_id, name, room_id, parent_id, ordinal, version_number, created_at)
            VALUES
                (@tenant_id, @conversation_id, @kind, @entity_id, @name, @room_id, @parent_id, @ordinal, @version_number, @created_at);
            """;
        foreach (var reference in references.Take(100))
        await using (var command = new NpgsqlCommand(referenceSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            command.Parameters.AddWithValue("kind", reference.Kind);
            command.Parameters.AddWithValue("entity_id", reference.Id);
            command.Parameters.AddWithValue("name", reference.Name);
            command.Parameters.AddWithValue("room_id", (object?)reference.RoomId ?? DBNull.Value);
            command.Parameters.AddWithValue("parent_id", (object?)reference.ParentId ?? DBNull.Value);
            command.Parameters.AddWithValue("ordinal", (object?)reference.Ordinal ?? DBNull.Value);
            command.Parameters.AddWithValue("version_number", (object?)reference.VersionNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("created_at", assistantMessage.CreatedAt);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string cleanupSql = """
            DELETE FROM assistant_conversation_messages
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
              AND message_sequence NOT IN (
                  SELECT message_sequence FROM assistant_conversation_messages
                  WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
                  ORDER BY message_sequence DESC LIMIT 100);
            DELETE FROM assistant_conversation_references
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
              AND reference_sequence NOT IN (
                  SELECT reference_sequence FROM assistant_conversation_references
                  WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
                  ORDER BY reference_sequence DESC LIMIT 500);
            """;
        await using (var command = new NpgsqlCommand(cleanupSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("conversation_id", conversationId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
