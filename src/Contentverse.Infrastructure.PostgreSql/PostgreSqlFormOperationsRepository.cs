using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlFormOperationsRepository(NpgsqlDataSource dataSource) : IFormOperationsRepository
{
    public async ValueTask<IReadOnlyList<FormSubmissionOperationsSummary>> ListSubmissionsAsync(
        string tenantId, Guid? formId, FormSubmissionStatus? status, string? search,
        int limit, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand($"""
            {SummarySelect}
            WHERE s.tenant_id=@tenant
              AND (@form IS NULL OR f.form_id=@form)
              AND (@status IS NULL OR s.status=@status)
              AND (@search IS NULL OR s.submission_id::text ILIKE '%'||@search||'%'
                   OR COALESCE(s.verified_email,'') ILIKE '%'||@search||'%'
                   OR f.name ILIKE '%'||@search||'%' OR f.form_code ILIKE '%'||@search||'%'
                   OR COALESCE(s.finalization_error_code,'') ILIKE '%'||@search||'%')
            ORDER BY s.updated_at DESC, s.submission_id DESC
            LIMIT @limit
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("form", NpgsqlDbType.Uuid, (object?)formId ?? DBNull.Value);
        command.Parameters.AddWithValue("status", NpgsqlDbType.Text, status is null ? DBNull.Value : status.ToString()!);
        command.Parameters.AddWithValue("search", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<FormSubmissionOperationsSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSummary(reader));
        return result;
    }

    public async ValueTask<FormSubmissionOperationsDetail?> FindSubmissionAsync(
        string tenantId, Guid submissionId, CancellationToken cancellationToken = default)
    {
        FormSubmissionOperationsSummary summary;
        Guid publicationId;
        Guid formVersionId;
        Guid? documentVersionId;
        Guid? destinationFolderId;
        DateTimeOffset createdAt;
        DateTimeOffset expiresAt;
        DateTimeOffset? stagingCleanedAt;
        await using (var command = dataSource.CreateCommand($"""
            {SummarySelect}
            WHERE s.tenant_id=@tenant AND s.submission_id=@submission
            """))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("submission", submissionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            summary = ReadSummary(reader);
            publicationId = reader.GetGuid(16);
            formVersionId = reader.GetGuid(17);
            documentVersionId = reader.IsDBNull(18) ? null : reader.GetGuid(18);
            destinationFolderId = reader.IsDBNull(19) ? null : reader.GetGuid(19);
            createdAt = reader.GetFieldValue<DateTimeOffset>(20);
            expiresAt = reader.GetFieldValue<DateTimeOffset>(21);
            stagingCleanedAt = reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22);
        }

        var uploads = new List<FormSubmissionUpload>();
        await using (var command = dataSource.CreateCommand("""
            SELECT upload_id,submission_id,field_key,file_name,media_type,declared_size_bytes,
                received_size_bytes,plaintext_sha256,status,expires_at
            FROM form_submission_uploads
            WHERE tenant_id=@tenant AND submission_id=@submission
            ORDER BY created_at,upload_id
            """))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("submission", submissionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) uploads.Add(new(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                Enum.Parse<FormUploadStatus>(reader.GetString(8)), reader.GetFieldValue<DateTimeOffset>(9)));
        }

        var timeline = new List<FormSubmissionTimelineItem>
        {
            new("Created", "Submission draft created", null, null, createdAt)
        };
        if (summary.SubmittedAt is { } submitted)
            timeline.Add(new("Submitted", "Respondent submitted the form", $"{summary.UploadCount} supporting file(s)", null, submitted));
        await using (var command = dataSource.CreateCommand("""
            SELECT operation_id,operation_type,previous_status,resulting_status,note,performed_by,occurred_at
            FROM form_submission_operations
            WHERE tenant_id=@tenant AND submission_id=@submission ORDER BY occurred_at,operation_id
            """))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("submission", submissionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var operation = new FormSubmissionOperation(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
                    reader.GetFieldValue<DateTimeOffset>(6));
                timeline.Add(new(operation.OperationType,
                    operation.OperationType == "Retry" ? "Finalization retried" : "Committed document acknowledged",
                    operation.Note, operation.PerformedBy, operation.OccurredAt));
            }
        }
        if (summary.FinalizationErrorCode is { } error)
            timeline.Add(new("NeedsAttention", "Finalization needs attention", error, null, summary.UpdatedAt));
        if (summary.CompletedAt is { } completed)
            timeline.Add(new("Completed", "Contentverse document completed",
                summary.DocumentId?.ToString(), null, completed));
        timeline.Sort((left, right) => left.OccurredAt.CompareTo(right.OccurredAt));
        return new(summary, publicationId, formVersionId, documentVersionId, destinationFolderId,
            createdAt, expiresAt, stagingCleanedAt, uploads, timeline);
    }

    public ValueTask<FormSubmissionOperationsDetail> RetryAsync(
        string tenantId, Guid submissionId, long expectedRowVersion, string? note,
        string performedBy, CancellationToken cancellationToken = default) =>
        ChangeAsync(tenantId, submissionId, expectedRowVersion, note, performedBy,
            resolveCommitted: false, cancellationToken);

    public ValueTask<FormSubmissionOperationsDetail> ResolveCommittedAsync(
        string tenantId, Guid submissionId, long expectedRowVersion, string? note,
        string performedBy, CancellationToken cancellationToken = default) =>
        ChangeAsync(tenantId, submissionId, expectedRowVersion, note, performedBy,
            resolveCommitted: true, cancellationToken);

    public async ValueTask<FormProcessingSnapshot> GetProcessingSnapshotAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        FormProcessingHealth health;
        await using (var command = dataSource.CreateCommand("""
            SELECT count(*) FILTER(WHERE status='Submitted')::int,
                count(*) FILTER(WHERE status='Processing')::int,
                count(*) FILTER(WHERE status='NeedsAttention')::int,
                (SELECT count(*)::int FROM form_submission_uploads WHERE tenant_id=@tenant AND status='Quarantined'),
                min(COALESCE(submitted_at,created_at)) FILTER(WHERE status IN ('Submitted','Processing'))
            FROM form_submissions WHERE tenant_id=@tenant
            """))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            health = new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
        }
        var jobs = new List<FormProcessingJob>();
        await using (var command = dataSource.CreateCommand("""
            SELECT 'Finalization',s.submission_id,f.form_id,f.name,s.status,
                CASE WHEN s.status='NeedsAttention' THEN 'Operator review' ELSE 'Creating governed document' END,
                s.finalization_attempts,s.finalization_error_code,s.updated_at
            FROM form_submissions s
            JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
            JOIN forms f ON f.tenant_id=s.tenant_id AND f.form_id=p.form_id
            WHERE s.tenant_id=@tenant AND s.status IN ('Submitted','Processing','NeedsAttention')
            UNION ALL
            SELECT 'UploadScan',u.upload_id,f.form_id,f.name,u.status,'Security scan',
                u.scan_attempts,u.scan_error_code,u.updated_at
            FROM form_submission_uploads u
            JOIN form_submissions s ON s.tenant_id=u.tenant_id AND s.submission_id=u.submission_id
            JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
            JOIN forms f ON f.tenant_id=s.tenant_id AND f.form_id=p.form_id
            WHERE u.tenant_id=@tenant AND u.status='Quarantined'
            ORDER BY updated_at DESC LIMIT @limit
            """))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) jobs.Add(new(reader.GetString(0), reader.GetGuid(1),
                reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return new(health, jobs);
    }

    private async ValueTask<FormSubmissionOperationsDetail> ChangeAsync(
        string tenantId, Guid submissionId, long expectedRowVersion, string? note,
        string performedBy, bool resolveCommitted, CancellationToken cancellationToken)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           submissionId==Guid.Empty||expectedRowVersion<1||string.IsNullOrWhiteSpace(performedBy)||performedBy.Length>320||
           performedBy!=performedBy.Trim()||performedBy.Any(char.IsControl))
            throw new FormValidationException("FormOperationIdentityInvalid","The Form operation identity is invalid.");
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 1000) throw new FormValidationException("FormOperationNoteTooLong", "The operation note cannot exceed 1,000 characters.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string previous;
        Guid? documentId;
        Guid? versionId;
        Guid formId;
        int attempts;
        long rowVersion;
        await using (var select = new NpgsqlCommand("""
            SELECT s.status,s.document_id,s.document_version_id,s.row_version,p.form_id,s.finalization_attempts
            FROM form_submissions s
            JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
            WHERE s.tenant_id=@tenant AND s.submission_id=@submission FOR UPDATE OF s
            """, connection, transaction))
        {
            select.Parameters.AddWithValue("tenant", tenantId);
            select.Parameters.AddWithValue("submission", submissionId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new FormNotFoundException("The form submission was not found.");
            previous = reader.GetString(0);
            documentId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            versionId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            rowVersion = reader.GetInt64(3);
            formId=reader.GetGuid(4);attempts=reader.GetInt32(5);
        }
        if (rowVersion != expectedRowVersion) throw new FormConcurrencyException("The submission changed after it was loaded. Refresh and try again.");
        if (previous != "NeedsAttention") throw new FormValidationException("FormSubmissionNotActionable", "Only submissions that need attention can be retried or resolved.");
        if (resolveCommitted && (documentId is null || versionId is null))
            throw new FormValidationException("FormSubmissionDocumentNotCommitted", "This submission has no committed document to acknowledge. Retry finalization instead.");
        var resulting = resolveCommitted ? "Completed" : "Processing";
        await using (var update = new NpgsqlCommand(resolveCommitted ? """
            UPDATE form_submissions SET status='Completed',completed_at=COALESCE(completed_at,now()),
                finalization_error_code=NULL,finalization_lease_id=NULL,finalization_lease_until=NULL,finalization_next_attempt_at=NULL,
                row_version=row_version+1,updated_at=now()
            WHERE tenant_id=@tenant AND submission_id=@submission
            """ : """
            UPDATE form_submissions SET status='Processing',finalization_error_code=NULL,
                finalization_lease_id=NULL,finalization_lease_until=NULL,finalization_next_attempt_at=now(),
                row_version=row_version+1,updated_at=now()
            WHERE tenant_id=@tenant AND submission_id=@submission
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("submission", submissionId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var operation = new NpgsqlCommand("""
            INSERT INTO form_submission_operations(operation_id,tenant_id,submission_id,operation_type,
                previous_status,resulting_status,note,performed_by)
            VALUES(@id,@tenant,@submission,@type,@previous,@resulting,@note,@actor)
            """, connection, transaction))
        {
            operation.Parameters.AddWithValue("id", Guid.NewGuid());
            operation.Parameters.AddWithValue("tenant", tenantId);
            operation.Parameters.AddWithValue("submission", submissionId);
            operation.Parameters.AddWithValue("type", resolveCommitted ? "ResolveCommitted" : "Retry");
            operation.Parameters.AddWithValue("previous", previous);
            operation.Parameters.AddWithValue("resulting", resulting);
            operation.Parameters.AddWithValue("note", NpgsqlDbType.Text, (object?)note ?? DBNull.Value);
            operation.Parameters.AddWithValue("actor", performedBy);
            await operation.ExecuteNonQueryAsync(cancellationToken);
        }
        await using(var audit=new NpgsqlCommand("""
            INSERT INTO audit_events(audit_event_id,tenant_id,user_id,action,entity_type,entity_id,succeeded,metadata_json,occurred_at)
            VALUES(@id,@tenant,@actor,@action,'FormSubmission',@entity,true,@metadata,now())
            """,connection,transaction))
        {
            audit.Parameters.AddWithValue("id",Guid.NewGuid());audit.Parameters.AddWithValue("tenant",tenantId);
            audit.Parameters.AddWithValue("actor",performedBy);
            audit.Parameters.AddWithValue("action",resolveCommitted?AuditAction.FormSubmissionResolved:AuditAction.FormSubmissionRetried);
            audit.Parameters.AddWithValue("entity",submissionId.ToString());
            audit.Parameters.AddWithValue("metadata",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(new Dictionary<string,string>
            {{"formId",formId.ToString()},{"status",resulting},{"attempts",attempts.ToString()}}));
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return await FindSubmissionAsync(tenantId, submissionId, cancellationToken)
            ?? throw new FormNotFoundException("The updated form submission was not found.");
    }

    private static FormSubmissionOperationsSummary ReadSummary(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3),
        Enum.Parse<FormSubmissionStatus>(reader.GetString(4)), reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt32(7), reader.GetInt64(8),
        reader.GetInt32(9), reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetGuid(11),
        reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
        reader.GetFieldValue<DateTimeOffset>(14), reader.GetInt64(15));

    private const string SummarySelect = """
        SELECT s.submission_id,f.form_id,f.name,v.version_number,s.status,
            'FRM-'||COALESCE(to_char(s.submitted_at,'YYYY'),'DRAFT')||'-'||replace(s.submission_id::text,'-',''),
            s.verified_email,COALESCE(upload.count,0)::int,COALESCE(upload.bytes,0)::bigint,
            s.finalization_attempts,s.finalization_error_code,s.document_id,s.submitted_at,s.completed_at,
            s.updated_at,s.row_version,s.publication_id,s.form_version_id,s.document_version_id,
            s.destination_folder_id,s.created_at,s.expires_at,s.staging_cleaned_at
        FROM form_submissions s
        JOIN form_publications p ON p.tenant_id=s.tenant_id AND p.publication_id=s.publication_id
        JOIN forms f ON f.tenant_id=s.tenant_id AND f.form_id=p.form_id
        JOIN form_versions v ON v.tenant_id=s.tenant_id AND v.form_version_id=s.form_version_id
        LEFT JOIN LATERAL (SELECT count(*) count,COALESCE(sum(received_size_bytes),0) bytes
            FROM form_submission_uploads u WHERE u.tenant_id=s.tenant_id AND u.submission_id=s.submission_id) upload ON true
        """;
}
