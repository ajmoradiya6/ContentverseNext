using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlQuickBooksBillLinkRepository(NpgsqlDataSource dataSource) : IQuickBooksBillLinkRepository
{
    private const string Projection = """
        SELECT value.link_request_id, value.tenant_id, value.connection_id, value.document_id, value.source_version_id,
          value.workflow_instance_id, value.approval_outcome, value.vendor_id, value.vendor_name, value.expense_account_id,
          value.expense_account_name, value.invoice_number, value.amount, value.transaction_date, value.due_date, value.memo, value.status,
          value.external_bill_id, value.sync_token, value.payment_status, value.balance, value.total_amount, value.document_uri,
          value.last_status_sync_at, value.attempt, value.maximum_attempts, value.error_code, value.error_message, value.created_by,
          value.created_at, value.updated_at, value.completed_at
        FROM quickbooks_bill_links value
        """;

    public async ValueTask<QuickBooksBillLink> CreateAsync(CreateQuickBooksBillLinkCommand value, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO quickbooks_bill_links (link_request_id, tenant_id, connection_id, document_id,
              source_version_id, workflow_instance_id, approval_outcome, vendor_id, vendor_name,
              expense_account_id, expense_account_name, invoice_number, amount, transaction_date,
              due_date, memo, maximum_attempts, created_by)
            SELECT @id, @tenant, connection_id, @document, @version, @workflow, @outcome, @vendor,
              @vendor_name, @account, @account_name, @invoice, @amount, @transaction_date, @due_date,
              @memo, @maximum, @created_by FROM integration_connections
            WHERE connection_id=@connection AND tenant_id=@tenant AND provider_code='quickbooks-online' AND status='Active'
            ON CONFLICT (tenant_id, connection_id, document_id, source_version_id)
            DO UPDATE SET updated_at=quickbooks_bill_links.updated_at RETURNING link_request_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.LinkRequestId); command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId); command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.SourceVersionId); command.Parameters.AddWithValue("workflow", value.WorkflowInstanceId);
        command.Parameters.AddWithValue("outcome", value.ApprovalOutcome); command.Parameters.AddWithValue("vendor", value.VendorId);
        AddText(command, "vendor_name", value.VendorName); command.Parameters.AddWithValue("account", value.ExpenseAccountId);
        AddText(command, "account_name", value.ExpenseAccountName); AddText(command, "invoice", value.InvoiceNumber);
        command.Parameters.AddWithValue("amount", value.Amount); command.Parameters.AddWithValue("transaction_date", value.TransactionDate);
        command.Parameters.AddWithValue("due_date", NpgsqlDbType.Date, (object?)value.DueDate ?? DBNull.Value);
        AddText(command, "memo", value.Memo); command.Parameters.AddWithValue("maximum", value.MaximumAttempts);
        command.Parameters.AddWithValue("created_by", value.CreatedBy);
        var id = (Guid?)await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("The active QuickBooks Online connection is unavailable.");
        return (await FindAsync(value.TenantId, id, ct))!;
    }

    public async ValueTask<IReadOnlyList<QuickBooksBillLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(Projection + " WHERE tenant_id=@tenant AND document_id=@document ORDER BY created_at DESC");
        command.Parameters.AddWithValue("tenant", tenantId); command.Parameters.AddWithValue("document", documentId);
        var values = new List<QuickBooksBillLink>(); await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) values.Add(Read(reader)); return values;
    }

    public ValueTask<QuickBooksBillLink?> ClaimDueAsync(string workerId, TimeSpan lease, DateTimeOffset now, CancellationToken ct = default) =>
        ClaimAsync("status IN ('Pending','Failed','Publishing') AND next_attempt_at<=@now AND attempt<maximum_attempts AND (status<>'Publishing' OR lease_expires_at<=@now)", true, workerId, lease, now, ct);
    public ValueTask<QuickBooksBillLink?> ClaimStatusSyncDueAsync(string workerId, TimeSpan lease, DateTimeOffset now, CancellationToken ct = default) =>
        ClaimAsync("status='Published' AND next_status_sync_at<=@now", false, workerId, lease, now, ct);

    private async ValueTask<QuickBooksBillLink?> ClaimAsync(string predicate, bool publishing, string worker, TimeSpan lease, DateTimeOffset now, CancellationToken ct)
    {
        var sql = $"""
            WITH candidate AS (SELECT link_request_id FROM quickbooks_bill_links WHERE {predicate}
              AND (lease_expires_at IS NULL OR lease_expires_at<=@now) ORDER BY updated_at FOR UPDATE SKIP LOCKED LIMIT 1)
            UPDATE quickbooks_bill_links value SET status=CASE WHEN @publishing THEN 'Publishing' ELSE value.status END,
              attempt=CASE WHEN @publishing THEN value.attempt+1 ELSE value.attempt END, lease_owner=@worker,
              lease_expires_at=@now+@lease, updated_at=now() FROM candidate
            WHERE value.link_request_id=candidate.link_request_id RETURNING {Projection.Replace("SELECT ", "", StringComparison.Ordinal).Replace("FROM quickbooks_bill_links value", "", StringComparison.Ordinal).Trim()}
            """;
        await using var command = dataSource.CreateCommand(sql); command.Parameters.AddWithValue("publishing", publishing);
        command.Parameters.AddWithValue("worker", worker); command.Parameters.AddWithValue("now", now); command.Parameters.AddWithValue("lease", lease);
        await using var reader = await command.ExecuteReaderAsync(ct); return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask MarkPublishedAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        string billId, string syncToken, decimal balance, decimal total,
        QuickBooksPaymentStatus payment, string uri, DateTimeOffset next, DateTimeOffset completed, CancellationToken ct = default) =>
        await UpdateAsync("status='Published', external_bill_id=@bill, sync_token=@sync, balance=@balance, total_amount=@total," +
          " payment_status=@payment, document_uri=@uri, last_status_sync_at=now(), next_status_sync_at=@next," +
          " completed_at=@completed, error_code=NULL, error_message=NULL, lease_owner=NULL, lease_expires_at=NULL",
          tenantId, id, workerId, expectedAttempt, ct,
          ("bill", billId), ("sync", syncToken), ("balance", balance), ("total", total), ("payment", payment.ToString()),
          ("uri", uri), ("next", next), ("completed", completed));

    public async ValueTask MarkStatusSynchronizedAsync(string tenantId, Guid id, string workerId,
        string? sync, decimal? balance, decimal? total,
        QuickBooksPaymentStatus payment, DateTimeOffset next, CancellationToken ct = default) =>
        await UpdateAsync("sync_token=COALESCE(@sync,sync_token), balance=@balance, total_amount=@total," +
          " payment_status=@payment, last_status_sync_at=now(), next_status_sync_at=@next," +
          " error_code=NULL,error_message=NULL,lease_owner=NULL,lease_expires_at=NULL",
          tenantId, id, workerId, null, ct,
          ("sync", sync), ("balance", balance), ("total", total), ("payment", payment.ToString()), ("next", next));

    public async ValueTask RequestStatusSyncAsync(
        string tenantId, Guid connectionId, IReadOnlyCollection<string> billIds, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant is required.", nameof(tenantId));
        if (billIds.Count == 0) return;
        await using var command = dataSource.CreateCommand(
            "UPDATE quickbooks_bill_links SET next_status_sync_at=now(), updated_at=now() " +
            "WHERE tenant_id=@tenant AND connection_id=@connection " +
            "AND external_bill_id=ANY(@ids) AND status='Published'");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("ids", billIds.ToArray());
        await command.ExecuteNonQueryAsync(ct);
    }

    public async ValueTask ScheduleStatusSyncRetryAsync(string tenantId, Guid id, string workerId,
        string code, string message, DateTimeOffset next, CancellationToken ct = default) =>
        await UpdateAsync("next_status_sync_at=@next,error_code=@code,error_message=@message,lease_owner=NULL,lease_expires_at=NULL",
          tenantId, id, workerId, null, ct,
          ("next", next), ("code", Trim(code,120)), ("message", Trim(message,4000)));
    public async ValueTask ScheduleRetryAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        string code, string message, DateTimeOffset next, bool terminal, CancellationToken ct = default) =>
        await UpdateAsync("status=CASE WHEN @terminal THEN 'NeedsAttention' ELSE 'Failed' END,next_attempt_at=@next,error_code=@code,error_message=@message,lease_owner=NULL,lease_expires_at=NULL",
          tenantId, id, workerId, expectedAttempt, ct,
          ("terminal", terminal), ("next", next), ("code", Trim(code,120)), ("message", Trim(message,4000)));

    private async ValueTask UpdateAsync(string changes, string tenantId, Guid id, string workerId,
        int? expectedAttempt, CancellationToken ct, params (string Name, object? Value)[] values)
    {
        var ownership = expectedAttempt is null
            ? "status='Published'"
            : "status='Publishing' AND attempt=@attempt";
        await using var command = dataSource.CreateCommand($"UPDATE quickbooks_bill_links SET {changes},updated_at=now() WHERE tenant_id=@tenant AND link_request_id=@id AND {ownership} AND lease_owner=@worker AND lease_expires_at>now()");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        if (expectedAttempt is not null) command.Parameters.AddWithValue("attempt", expectedAttempt.Value);
        foreach (var value in values) command.Parameters.AddWithValue(value.Name, value.Value ?? DBNull.Value);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The QuickBooks integration lease was lost.");
    }
    private async ValueTask<QuickBooksBillLink?> FindAsync(string tenantId, Guid id, CancellationToken ct)
    {
        await using var command=dataSource.CreateCommand(Projection+" WHERE tenant_id=@tenant AND link_request_id=@id");
        command.Parameters.AddWithValue("tenant",tenantId); command.Parameters.AddWithValue("id",id);
        await using var reader=await command.ExecuteReaderAsync(ct); return await reader.ReadAsync(ct)?Read(reader):null;
    }
    private static QuickBooksBillLink Read(NpgsqlDataReader r) => new(r.GetGuid(0),r.GetString(1),r.GetGuid(2),r.GetGuid(3),r.GetGuid(4),r.GetGuid(5),r.GetString(6),r.GetString(7),
        r.IsDBNull(8)?null:r.GetString(8),r.GetString(9),r.IsDBNull(10)?null:r.GetString(10),r.IsDBNull(11)?null:r.GetString(11),r.GetDecimal(12),r.GetFieldValue<DateOnly>(13),r.IsDBNull(14)?null:r.GetFieldValue<DateOnly>(14),
        r.IsDBNull(15)?null:r.GetString(15),Enum.Parse<QuickBooksBillLinkStatus>(r.GetString(16)),r.IsDBNull(17)?null:r.GetString(17),r.IsDBNull(18)?null:r.GetString(18),Enum.Parse<QuickBooksPaymentStatus>(r.GetString(19)),
        r.IsDBNull(20)?null:r.GetDecimal(20),r.IsDBNull(21)?null:r.GetDecimal(21),r.IsDBNull(22)?null:r.GetString(22),r.IsDBNull(23)?null:r.GetFieldValue<DateTimeOffset>(23),r.GetInt32(24),r.GetInt32(25),
        r.IsDBNull(26)?null:r.GetString(26),r.IsDBNull(27)?null:r.GetString(27),r.GetString(28),r.GetFieldValue<DateTimeOffset>(29),r.GetFieldValue<DateTimeOffset>(30),r.IsDBNull(31)?null:r.GetFieldValue<DateTimeOffset>(31));
    private static void AddText(NpgsqlCommand command,string name,string? value)=>command.Parameters.AddWithValue(name,NpgsqlDbType.Text,(object?)value??DBNull.Value);
    private static string Trim(string value,int max)=>value.Trim()[..Math.Min(value.Trim().Length,max)];
}
