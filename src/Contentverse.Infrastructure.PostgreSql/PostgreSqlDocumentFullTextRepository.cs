using Contentverse.Modules.Repository;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentFullTextRepository(NpgsqlDataSource dataSource) : IDocumentFullTextRepository
{
    public async ValueTask<IReadOnlyList<DocumentFullTextPage>> ReadPagesAsync(
        string tenantId, Guid documentId, Guid versionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT page_number, content_text
            FROM document_full_text_pages
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            ORDER BY page_number
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var pages = new List<DocumentFullTextPage>();
        while (await reader.ReadAsync(cancellationToken))
            pages.Add(new DocumentFullTextPage(reader.GetInt32(0), reader.GetString(1)));
        return pages;
    }

    public async ValueTask ReplaceAsync(
        ReplaceDocumentFullTextCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.TenantId)) throw new ArgumentException("Tenant is required.");
        if (command.Pages.Count > 100_000) throw new ArgumentException("Full-text indexing cannot exceed 100,000 pages per document version.");
        if (command.Pages.Any(page => page.PageNumber <= 0 || page.Text.Length > 10_000_000))
            throw new ArgumentException("A full-text page is invalid or exceeds the 10 MB text limit.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var owned = new NpgsqlCommand("""
            UPDATE document_processing_jobs
            SET lease_expires_at = now() + interval '30 minutes', updated_at = now()
            WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
              AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
              AND job_type = 'BatchScanImport'
              AND metadata_json ->> 'captureSessionId' = @session::text
            RETURNING 1
            """, connection, transaction))
        {
            owned.Parameters.AddWithValue("tenant", command.TenantId);
            owned.Parameters.AddWithValue("job", command.ProcessingClaim.JobId);
            owned.Parameters.AddWithValue("lease", command.ProcessingClaim.LeaseId);
            owned.Parameters.AddWithValue("attempt", command.ProcessingClaim.Attempt);
            owned.Parameters.AddWithValue("session", command.CaptureSessionId);
            if (await owned.ExecuteScalarAsync(cancellationToken) is null)
                throw new InvalidOperationException("The capture document-processing lease is no longer owned by this attempt.");
        }
        await using (var delete = new NpgsqlCommand("""
            DELETE FROM document_full_text_pages
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            """, connection, transaction))
        {
            delete.Parameters.AddWithValue("tenant", command.TenantId);
            delete.Parameters.AddWithValue("document", command.DocumentId);
            delete.Parameters.AddWithValue("version", command.VersionId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var page in command.Pages.Where(page => !string.IsNullOrWhiteSpace(page.Text)).OrderBy(page => page.PageNumber))
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO document_full_text_pages
                    (tenant_id, document_id, version_id, room_id, page_number, content_text, indexed_at)
                VALUES (@tenant, @document, @version, @room, @page, @text, now())
                """, connection, transaction);
            insert.Parameters.AddWithValue("tenant", command.TenantId);
            insert.Parameters.AddWithValue("document", command.DocumentId);
            insert.Parameters.AddWithValue("version", command.VersionId);
            insert.Parameters.AddWithValue("room", command.RoomId);
            insert.Parameters.AddWithValue("page", page.PageNumber);
            insert.Parameters.AddWithValue("text", page.Text);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask DeleteAsync(
        string tenantId,
        Guid documentId,
        Guid? versionId = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            DELETE FROM document_full_text_pages
            WHERE tenant_id = @tenant AND document_id = @document
              AND (@version IS NULL OR version_id = @version)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.Add("version", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)versionId ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
