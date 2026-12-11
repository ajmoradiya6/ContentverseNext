using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Forms;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlFormRepository(NpgsqlDataSource dataSource) : IFormRepository
{
    public async ValueTask<IReadOnlyList<FormSummary>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT f.form_id, f.form_code, f.name, f.description, f.status,
                    p.access_mode, COALESCE((SELECT count(*) FROM form_submissions s
                        WHERE s.tenant_id=p.tenant_id AND s.publication_id=p.publication_id
                          AND s.status <> 'Expired'), 0)::bigint AS submission_count,
                   f.row_version, f.updated_at
            FROM forms f
            LEFT JOIN form_publications p ON p.tenant_id = f.tenant_id AND p.form_id = f.form_id
            WHERE f.tenant_id = @tenant AND f.status <> 'Archived'
            ORDER BY CASE f.status WHEN 'Published' THEN 0 WHEN 'Paused' THEN 1 ELSE 2 END,
                     f.updated_at DESC, lower(f.name)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<FormSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new FormSummary(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Enum.Parse<FormLifecycleStatus>(reader.GetString(4)),
                reader.IsDBNull(5) ? null : Enum.Parse<FormAccessMode>(reader.GetString(5)),
                reader.GetInt64(6), reader.GetInt64(7), reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return results;
    }

    public async ValueTask<FormDefinition?> FindAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadAsync(connection, null, tenantId, formId, cancellationToken);
    }

    public async ValueTask<FormDefinition> CreateAsync(CreateFormCommand command, CancellationToken cancellationToken = default)
    {
        FormDefinitionValidator.Validate(command);
        using var definition = FormDefinitionValidator.CreateInitialDefinition(command.Name, command.StartMode);
        using var empty = JsonDocument.Parse("{}");
        var formId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var insertForm = new NpgsqlCommand("""
            INSERT INTO forms (form_id, tenant_id, form_code, name, description, status,
                               row_version, created_by, updated_by)
            VALUES (@id, @tenant, @code, @name, @description, 'DraftOnly', 1, @user, @user)
            """, connection, transaction))
        {
            insertForm.Parameters.AddWithValue("id", formId);
            insertForm.Parameters.AddWithValue("tenant", command.TenantId);
            insertForm.Parameters.AddWithValue("code", FormDefinitionValidator.NormalizeCode(command.FormCode));
            insertForm.Parameters.AddWithValue("name", command.Name.Trim());
            insertForm.Parameters.AddWithValue("description", NpgsqlDbType.Text, Db(command.Description));
            insertForm.Parameters.AddWithValue("user", command.ChangedBy);
            try
            {
                await insertForm.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException exception) when (
                exception.SqlState == PostgresErrorCodes.UniqueViolation
                && exception.ConstraintName == "ux_forms_tenant_code_ci")
            {
                throw FormCodeConflict();
            }
        }
        await InsertDraftAsync(connection, transaction, command.TenantId, formId, versionId, 1,
            definition.RootElement, empty.RootElement, empty.RootElement, command.ChangedBy, cancellationToken);
        await using (var point = new NpgsqlCommand("""
            UPDATE forms SET current_draft_version_id = @version WHERE tenant_id = @tenant AND form_id = @id
            """, connection, transaction))
        {
            point.Parameters.AddWithValue("version", versionId);
            point.Parameters.AddWithValue("tenant", command.TenantId);
            point.Parameters.AddWithValue("id", formId);
            await point.ExecuteNonQueryAsync(cancellationToken);
        }
        var saved = await ReadAsync(connection, transaction, command.TenantId, formId, cancellationToken)
            ?? throw new FormNotFoundException("The created form could not be reloaded.");
        var createdMetadata = FormAuditMetadata(saved);
        if (command.SourceFormId is Guid sourceFormId)
            createdMetadata["sourceFormId"] = sourceFormId.ToString();
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormCreated, "Form", formId.ToString(), createdMetadata, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormDefinition> SaveDraftAsync(SaveFormDraftCommand command, CancellationToken cancellationToken = default)
    {
        FormDefinitionValidator.Validate(command);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken);
        if (current.Status == FormLifecycleStatus.Archived)
            throw new FormValidationException("FormArchived", "Archived forms are read-only.");
        if (current.RowVersion != command.ExpectedFormRowVersion || current.DraftVersionId is null)
            throw new FormConcurrencyException("The form changed after it was loaded. Refresh before saving.");

        await using (var updateVersion = new NpgsqlCommand("""
            UPDATE form_versions
            SET schema_version = @schema, definition_json = @definition,
                definition_hash = @hash, mapping_json = @mapping,
                access_policy_json = @access, room_id = @room, base_folder_id = @folder,
                document_type_id = @document_type, document_type_row_version = @document_type_version,
                workflow_id = @workflow, workflow_version = @workflow_version,
                destination_pattern = @destination, updated_by = @user,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @form AND form_version_id = @version
              AND lifecycle = 'Draft' AND row_version = @expected
            """, connection, transaction))
        {
            updateVersion.Parameters.AddWithValue("schema", command.SchemaVersion);
            updateVersion.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb, command.Definition.GetRawText());
            updateVersion.Parameters.AddWithValue("hash", FormDefinitionValidator.Hash(command.Definition));
            updateVersion.Parameters.AddWithValue("mapping", NpgsqlDbType.Jsonb, command.Mapping.GetRawText());
            updateVersion.Parameters.AddWithValue("access", NpgsqlDbType.Jsonb, command.AccessPolicy.GetRawText());
            updateVersion.Parameters.AddWithValue("room", NpgsqlDbType.Uuid, (object?)command.RoomId ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("folder", NpgsqlDbType.Uuid, (object?)command.BaseFolderId ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("document_type", NpgsqlDbType.Uuid, (object?)command.DocumentTypeId ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("document_type_version", NpgsqlDbType.Bigint, (object?)command.DocumentTypeRowVersion ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("workflow", NpgsqlDbType.Uuid, (object?)command.WorkflowId ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("workflow_version", NpgsqlDbType.Integer, (object?)command.WorkflowVersion ?? DBNull.Value);
            updateVersion.Parameters.AddWithValue("destination", NpgsqlDbType.Text, Db(command.DestinationPattern));
            updateVersion.Parameters.AddWithValue("user", command.ChangedBy);
            updateVersion.Parameters.AddWithValue("tenant", command.TenantId);
            updateVersion.Parameters.AddWithValue("form", command.FormId);
            updateVersion.Parameters.AddWithValue("version", current.DraftVersionId.Value);
            updateVersion.Parameters.AddWithValue("expected", command.ExpectedDraftRowVersion);
            if (await updateVersion.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form draft changed after it was loaded. Refresh before saving.");
        }
        await using (var updateForm = new NpgsqlCommand("""
            UPDATE forms SET name = @name, description = @description, updated_by = @user,
                             updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @id AND row_version = @expected
            """, connection, transaction))
        {
            updateForm.Parameters.AddWithValue("name", command.Name.Trim());
            updateForm.Parameters.AddWithValue("description", NpgsqlDbType.Text, Db(command.Description));
            updateForm.Parameters.AddWithValue("user", command.ChangedBy);
            updateForm.Parameters.AddWithValue("tenant", command.TenantId);
            updateForm.Parameters.AddWithValue("id", command.FormId);
            updateForm.Parameters.AddWithValue("expected", command.ExpectedFormRowVersion);
            if (await updateForm.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form changed after it was loaded. Refresh before saving.");
        }
        var saved = await ReadAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken)
            ?? throw new FormNotFoundException("The saved form draft could not be reloaded.");
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormDraftSaved, "Form", command.FormId.ToString(),
            FormAuditMetadata(saved), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormDefinition> DuplicateAsync(DuplicateFormCommand command, CancellationToken cancellationToken = default)
    {
        FormDefinitionValidator.Validate(command);
        var source = await FindAsync(command.TenantId, command.SourceFormId, cancellationToken)
            ?? throw new FormNotFoundException("The source form was not found.");
        var sourceVersion = source.Draft
            ?? throw new FormValidationException("DraftUnavailable", "The source form does not have a draft to duplicate.");
        var created = await CreateAsync(new CreateFormCommand(command.TenantId, command.FormCode, command.Name,
            command.Description, FormStartMode.BlankWeb, command.ChangedBy, command.SourceFormId), cancellationToken);
        return await SaveDraftAsync(new SaveFormDraftCommand(command.TenantId, created.FormId, command.Name,
            command.Description, sourceVersion.SchemaVersion, sourceVersion.Definition, sourceVersion.Mapping,
            sourceVersion.AccessPolicy, created.RowVersion, created.Draft!.RowVersion, command.ChangedBy,
            sourceVersion.RoomId, sourceVersion.BaseFolderId, sourceVersion.DocumentTypeId,
            sourceVersion.DocumentTypeRowVersion, sourceVersion.WorkflowId, sourceVersion.WorkflowVersion,
            sourceVersion.DestinationPattern), cancellationToken);
    }

    public async ValueTask<IReadOnlyList<FormTemplateSummary>> ListTemplatesAsync(string tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT template_id, template_code, name, description, source_form_id,
                   pdf_template_object_id IS NOT NULL, created_by, created_at
            FROM form_templates
            WHERE tenant_id = @tenant
            ORDER BY lower(name), created_at DESC
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<FormTemplateSummary>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(ReadTemplateSummary(reader));
        return results;
    }

    public async ValueTask<FormTemplateSummary> SaveAsTemplateAsync(SaveFormTemplateCommand command,
        CancellationToken cancellationToken = default)
    {
        FormDefinitionValidator.Validate(command);
        var templateId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, command.TenantId, command.SourceFormId, cancellationToken);
        if (current.Status == FormLifecycleStatus.Archived)
            throw new FormValidationException("FormArchived", "Archived forms cannot be saved as reusable templates.");
        if (current.RowVersion != command.ExpectedFormRowVersion || current.DraftVersionId is null)
            throw new FormConcurrencyException("The form changed after it was loaded. Save or refresh it before creating a template.");

        await using var insert = new NpgsqlCommand("""
            INSERT INTO form_templates (template_id, tenant_id, template_code, name, description,
                source_form_id, source_form_version_id, schema_version, definition_json, definition_hash,
                mapping_json, access_policy_json, room_id, base_folder_id, document_type_id,
                document_type_row_version, workflow_id, workflow_version, destination_pattern,
                pdf_template_object_id, pdf_original_file_name, pdf_media_type, pdf_page_count,
                pdf_source_fields_json, created_by)
            SELECT @template, v.tenant_id, @code, @name, @description, v.form_id, v.form_version_id,
                v.schema_version, v.definition_json, v.definition_hash, v.mapping_json, v.access_policy_json,
                v.room_id, v.base_folder_id, v.document_type_id, v.document_type_row_version,
                v.workflow_id, v.workflow_version, v.destination_pattern, v.pdf_template_object_id,
                p.original_file_name, p.media_type, p.page_count, p.source_fields_json, @user
            FROM form_versions v
            LEFT JOIN form_pdf_templates p ON p.tenant_id=v.tenant_id AND p.form_version_id=v.form_version_id
            WHERE v.tenant_id=@tenant AND v.form_id=@form AND v.form_version_id=@version
              AND v.lifecycle='Draft' AND v.row_version=@expected_draft
            RETURNING template_id, template_code, name, description, source_form_id,
                      pdf_template_object_id IS NOT NULL, created_by, created_at
            """, connection, transaction);
        insert.Parameters.AddWithValue("template", templateId);
        insert.Parameters.AddWithValue("tenant", command.TenantId);
        insert.Parameters.AddWithValue("form", command.SourceFormId);
        insert.Parameters.AddWithValue("version", current.DraftVersionId.Value);
        insert.Parameters.AddWithValue("expected_draft", command.ExpectedDraftRowVersion);
        insert.Parameters.AddWithValue("code", FormDefinitionValidator.NormalizeCode(command.TemplateCode));
        insert.Parameters.AddWithValue("name", command.Name.Trim());
        insert.Parameters.AddWithValue("description", NpgsqlDbType.Text, Db(command.Description));
        insert.Parameters.AddWithValue("user", command.ChangedBy);
        await using var reader = await insert.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new FormConcurrencyException("The form draft changed after it was loaded. Save or refresh it before creating a template.");
        var saved = ReadTemplateSummary(reader);
        await reader.DisposeAsync();
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormTemplateCreated, "FormTemplate", saved.TemplateId.ToString(),
            new Dictionary<string, string>
            {
                ["templateCode"] = saved.TemplateCode,
                ["sourceFormId"] = saved.SourceFormId.ToString(),
                ["hasPdfTemplate"] = saved.HasPdfTemplate.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormDefinition> CreateFromTemplateAsync(CreateFormFromTemplateCommand command,
        CancellationToken cancellationToken = default)
    {
        FormDefinitionValidator.Validate(command);
        var formId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var insertForm = new NpgsqlCommand("""
            INSERT INTO forms (form_id, tenant_id, form_code, name, description, status,
                               row_version, created_by, updated_by)
            VALUES (@id, @tenant, @code, @name, @description, 'DraftOnly', 1, @user, @user)
            """, connection, transaction))
        {
            insertForm.Parameters.AddWithValue("id", formId);
            insertForm.Parameters.AddWithValue("tenant", command.TenantId);
            insertForm.Parameters.AddWithValue("code", FormDefinitionValidator.NormalizeCode(command.FormCode));
            insertForm.Parameters.AddWithValue("name", command.Name.Trim());
            insertForm.Parameters.AddWithValue("description", NpgsqlDbType.Text, Db(command.Description));
            insertForm.Parameters.AddWithValue("user", command.ChangedBy);
            try
            {
                await insertForm.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException exception) when (
                exception.SqlState == PostgresErrorCodes.UniqueViolation
                && exception.ConstraintName == "ux_forms_tenant_code_ci")
            {
                throw FormCodeConflict();
            }
        }
        await using (var insertVersion = new NpgsqlCommand("""
            INSERT INTO form_versions (form_version_id, form_id, tenant_id, version_number, lifecycle,
                schema_version, definition_json, definition_hash, pdf_template_object_id, room_id,
                base_folder_id, document_type_id, document_type_row_version, workflow_id, workflow_version,
                destination_pattern, mapping_json, access_policy_json, created_by, updated_by)
            SELECT @version, @form, t.tenant_id, 1, 'Draft', t.schema_version, t.definition_json,
                t.definition_hash, t.pdf_template_object_id, t.room_id, t.base_folder_id,
                t.document_type_id, t.document_type_row_version, t.workflow_id, t.workflow_version,
                t.destination_pattern, t.mapping_json, t.access_policy_json, @user, @user
            FROM form_templates t WHERE t.tenant_id=@tenant AND t.template_id=@template
            """, connection, transaction))
        {
            insertVersion.Parameters.AddWithValue("version", versionId);
            insertVersion.Parameters.AddWithValue("form", formId);
            insertVersion.Parameters.AddWithValue("tenant", command.TenantId);
            insertVersion.Parameters.AddWithValue("template", command.TemplateId);
            insertVersion.Parameters.AddWithValue("user", command.ChangedBy);
            if (await insertVersion.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormValidationException("TemplateUnavailable", "The selected reusable template is unavailable.");
        }
        await using (var insertPdf = new NpgsqlCommand("""
            INSERT INTO form_pdf_templates (form_version_id, form_id, tenant_id, object_id,
                original_file_name, media_type, page_count, source_fields_json, created_by, updated_by)
            SELECT @version, @form, tenant_id, pdf_template_object_id, pdf_original_file_name,
                pdf_media_type, pdf_page_count, pdf_source_fields_json, @user, @user
            FROM form_templates
            WHERE tenant_id=@tenant AND template_id=@template AND pdf_template_object_id IS NOT NULL
            """, connection, transaction))
        {
            insertPdf.Parameters.AddWithValue("version", versionId);
            insertPdf.Parameters.AddWithValue("form", formId);
            insertPdf.Parameters.AddWithValue("tenant", command.TenantId);
            insertPdf.Parameters.AddWithValue("template", command.TemplateId);
            insertPdf.Parameters.AddWithValue("user", command.ChangedBy);
            await insertPdf.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var point = new NpgsqlCommand("""
            UPDATE forms SET current_draft_version_id=@version
            WHERE tenant_id=@tenant AND form_id=@form
            """, connection, transaction))
        {
            point.Parameters.AddWithValue("version", versionId);
            point.Parameters.AddWithValue("tenant", command.TenantId);
            point.Parameters.AddWithValue("form", formId);
            await point.ExecuteNonQueryAsync(cancellationToken);
        }
        var saved = await ReadAsync(connection, transaction, command.TenantId, formId, cancellationToken)
            ?? throw new FormNotFoundException("The form created from the template could not be reloaded.");
        var metadata = FormAuditMetadata(saved);
        metadata["templateId"] = command.TemplateId.ToString();
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormCreatedFromTemplate, "Form", formId.ToString(), metadata, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormDefinition> ArchiveAsync(ArchiveFormCommand command, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var db = new NpgsqlCommand("""
            UPDATE forms SET status = 'Archived', updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @id AND row_version = @expected AND status <> 'Archived'
            """, connection, transaction);
        db.Parameters.AddWithValue("user", command.ChangedBy);
        db.Parameters.AddWithValue("tenant", command.TenantId);
        db.Parameters.AddWithValue("id", command.FormId);
        db.Parameters.AddWithValue("expected", command.ExpectedRowVersion);
        if (await db.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            if (await ReadAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken) is null)
                throw new FormNotFoundException("The form was not found.");
            throw new FormConcurrencyException("The form changed after it was loaded. Refresh before archiving.");
        }
        var saved = await ReadAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken)
            ?? throw new FormNotFoundException("The archived form could not be reloaded.");
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormArchived, "Form", command.FormId.ToString(),
            FormAuditMetadata(saved), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private static FormConflictException FormCodeConflict() => new(
        "FormCodeUnavailable",
        "A form with this name already exists, including archived forms. Use a different name.");

    public async ValueTask<PublishedFormResult> PublishAsync(PublishFormCommand command, CancellationToken cancellationToken = default)
    {
        if (command.PublicationKeyHash.Length != 64)
            throw new FormValidationException("PublicationKeyInvalid", "A secure publication key is required.");
        if (command.SubmissionLimit is <= 0)
            throw new FormValidationException("SubmissionLimitInvalid", "Submission limit must be greater than zero.");
        if (command.AvailableFrom is not null && command.AvailableUntil <= command.AvailableFrom)
            throw new FormValidationException("AvailabilityWindowInvalid", "Availability end must be after its start.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken);
        if (current.Status == FormLifecycleStatus.Archived)
            throw new FormValidationException("FormArchived", "Archived forms cannot be published.");
        if (current.RowVersion != command.ExpectedFormRowVersion || current.DraftVersionId is null)
            throw new FormConcurrencyException("The form changed after review. Review it again before publishing.");

        Guid publishedVersionId;
        int publishedVersionNumber;
        await using (var draft = new NpgsqlCommand("""
            SELECT form_version_id, version_number FROM form_versions
            WHERE tenant_id = @tenant AND form_id = @form AND form_version_id = @version
              AND lifecycle = 'Draft' AND row_version = @expected FOR UPDATE
            """, connection, transaction))
        {
            draft.Parameters.AddWithValue("tenant", command.TenantId);
            draft.Parameters.AddWithValue("form", command.FormId);
            draft.Parameters.AddWithValue("version", current.DraftVersionId.Value);
            draft.Parameters.AddWithValue("expected", command.ExpectedDraftRowVersion);
            await using var reader = await draft.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new FormConcurrencyException("The form draft changed after review. Review it again before publishing.");
            publishedVersionId = reader.GetGuid(0);
            publishedVersionNumber = reader.GetInt32(1);
        }

        await using (var supersede = new NpgsqlCommand("""
            UPDATE form_versions SET lifecycle = 'Superseded', updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @form AND lifecycle = 'Published'
            """, connection, transaction))
        {
            supersede.Parameters.AddWithValue("user", command.ChangedBy);
            supersede.Parameters.AddWithValue("tenant", command.TenantId);
            supersede.Parameters.AddWithValue("form", command.FormId);
            await supersede.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var publish = new NpgsqlCommand("""
            UPDATE form_versions SET lifecycle = 'Published', published_by = @user, published_at = now(),
                updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_version_id = @version AND lifecycle = 'Draft'
            """, connection, transaction))
        {
            publish.Parameters.AddWithValue("user", command.ChangedBy);
            publish.Parameters.AddWithValue("tenant", command.TenantId);
            publish.Parameters.AddWithValue("version", publishedVersionId);
            if (await publish.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form draft changed while it was being published.");
        }

        var nextDraftId = Guid.NewGuid();
        await using (var nextDraft = new NpgsqlCommand("""
            INSERT INTO form_versions (form_version_id, form_id, tenant_id, version_number, lifecycle,
                schema_version, definition_json, definition_hash, pdf_template_object_id,
                room_id, base_folder_id, document_type_id, document_type_row_version,
                workflow_id, workflow_version, destination_pattern, mapping_json, access_policy_json,
                created_by, updated_by)
            SELECT @next, form_id, tenant_id, @number, 'Draft', schema_version, definition_json,
                definition_hash, pdf_template_object_id, room_id, base_folder_id, document_type_id,
                document_type_row_version, workflow_id, workflow_version, destination_pattern,
                mapping_json, access_policy_json, @user, @user
            FROM form_versions WHERE tenant_id = @tenant AND form_version_id = @published
            """, connection, transaction))
        {
            nextDraft.Parameters.AddWithValue("next", nextDraftId);
            nextDraft.Parameters.AddWithValue("number", publishedVersionNumber + 1);
            nextDraft.Parameters.AddWithValue("user", command.ChangedBy);
            nextDraft.Parameters.AddWithValue("tenant", command.TenantId);
            nextDraft.Parameters.AddWithValue("published", publishedVersionId);
            await nextDraft.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var form = new NpgsqlCommand("""
            UPDATE forms SET status = 'Published', current_published_version_id = @published,
                current_draft_version_id = @draft, updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @form AND row_version = @expected
            """, connection, transaction))
        {
            form.Parameters.AddWithValue("published", publishedVersionId);
            form.Parameters.AddWithValue("draft", nextDraftId);
            form.Parameters.AddWithValue("user", command.ChangedBy);
            form.Parameters.AddWithValue("tenant", command.TenantId);
            form.Parameters.AddWithValue("form", command.FormId);
            form.Parameters.AddWithValue("expected", command.ExpectedFormRowVersion);
            if (await form.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form changed while it was being published.");
        }

        var publicationId = Guid.NewGuid();
        await using (var publication = new NpgsqlCommand("""
            INSERT INTO form_publications (publication_id, tenant_id, form_id, current_form_version_id,
                publication_key_hash, slug, access_mode, status, available_from, available_until,
                submission_limit, brand_profile_id, publication_key_protected, created_by, updated_by)
            VALUES (@id, @tenant, @form, @version, @key, @slug, @access, 'Active', @from, @until, @limit,
                (SELECT brand_profile_id FROM form_brand_profiles WHERE tenant_id=@tenant), @protected, @user, @user)
            ON CONFLICT (tenant_id, form_id) DO UPDATE SET
                current_form_version_id = EXCLUDED.current_form_version_id,
                publication_key_hash = EXCLUDED.publication_key_hash, slug = EXCLUDED.slug,
                access_mode = EXCLUDED.access_mode, status = 'Active',
                available_from = EXCLUDED.available_from, available_until = EXCLUDED.available_until,
                submission_limit = EXCLUDED.submission_limit, brand_profile_id = EXCLUDED.brand_profile_id,
                publication_key_protected = EXCLUDED.publication_key_protected, link_rotated_at = now(),
                row_version = form_publications.row_version + 1,
                updated_by = EXCLUDED.updated_by, updated_at = now()
            RETURNING publication_id
            """, connection, transaction))
        {
            publication.Parameters.AddWithValue("id", publicationId);
            publication.Parameters.AddWithValue("tenant", command.TenantId);
            publication.Parameters.AddWithValue("form", command.FormId);
            publication.Parameters.AddWithValue("version", publishedVersionId);
            publication.Parameters.AddWithValue("key", command.PublicationKeyHash);
            publication.Parameters.AddWithValue("protected", NpgsqlDbType.Text, Db(command.PublicationKeyProtected));
            publication.Parameters.AddWithValue("slug", NpgsqlDbType.Text, Db(command.Slug));
            publication.Parameters.AddWithValue("access", command.AccessMode.ToString());
            publication.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, (object?)command.AvailableFrom ?? DBNull.Value);
            publication.Parameters.AddWithValue("until", NpgsqlDbType.TimestampTz, (object?)command.AvailableUntil ?? DBNull.Value);
            publication.Parameters.AddWithValue("limit", NpgsqlDbType.Bigint, (object?)command.SubmissionLimit ?? DBNull.Value);
            publication.Parameters.AddWithValue("user", command.ChangedBy);
            try { publicationId = (Guid)(await publication.ExecuteScalarAsync(cancellationToken))!; }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation &&
                                                   error.ConstraintName == "ux_form_publications_tenant_slug_ci")
            { throw new FormValidationException("PublicationSlugUnavailable", "That friendly form URL is already in use."); }
        }

        var result = await ReadAsync(connection, transaction, command.TenantId, command.FormId, cancellationToken)
            ?? throw new FormNotFoundException("The published form could not be reloaded.");
        var metadata = FormAuditMetadata(result);
        metadata["publicationId"] = publicationId.ToString();
        metadata["version"] = publishedVersionNumber.ToString();
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.FormPublished, "Form", command.FormId.ToString(), metadata, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(result, publicationId, FormPublicationStatus.Active, command.AccessMode,
            string.IsNullOrWhiteSpace(command.Slug) ? null : command.Slug.Trim(), command.AvailableFrom,
            command.AvailableUntil, command.SubmissionLimit);
    }

    public async ValueTask<FormPublicationDistribution?> FindDistributionAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadDistributionAsync(connection,null,tenantId,formId,cancellationToken);
    }

    private static async ValueTask<FormPublicationDistribution?> ReadDistributionAsync(
        NpgsqlConnection connection,NpgsqlTransaction? transaction,string tenantId,Guid formId,
        CancellationToken cancellationToken)
    {
        await using var command=new NpgsqlCommand("""
            SELECT publication_id,form_id,status,access_mode,slug,available_from,available_until,
                   submission_limit,publication_key_protected,link_rotated_at,row_version,updated_at,
                   embed_origins_json::text,custom_host_id
            FROM form_publications WHERE tenant_id=@tenant AND form_id=@form
            """,connection,transaction);
        command.Parameters.AddWithValue("tenant",tenantId);command.Parameters.AddWithValue("form",formId);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)?ReadDistribution(reader):null;
    }

    public async ValueTask<FormPublicationDistribution> RotatePublicationKeyAsync(RotateFormPublicationKeyCommand value,CancellationToken cancellationToken=default)
    {
        if(value.PublicationKeyHash.Length!=64||string.IsNullOrWhiteSpace(value.PublicationKeyProtected))
            throw new FormValidationException("PublicationKeyInvalid","A secure publication key is required.");
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command=new NpgsqlCommand("""
            UPDATE form_publications SET publication_key_hash=@hash,publication_key_protected=@protected,
                link_rotated_at=now(),updated_by=@user,updated_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND form_id=@form AND row_version=@expected AND status IN ('Active','Paused')
            """,connection,transaction);
        command.Parameters.AddWithValue("hash",value.PublicationKeyHash);command.Parameters.AddWithValue("protected",value.PublicationKeyProtected);
        command.Parameters.AddWithValue("user",value.ChangedBy);command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("form",value.FormId);command.Parameters.AddWithValue("expected",value.ExpectedRowVersion);
        if(await command.ExecuteNonQueryAsync(cancellationToken)!=1)
        {
            if(await ReadDistributionAsync(connection,transaction,value.TenantId,value.FormId,cancellationToken)is null)throw new FormNotFoundException("The form publication was not found.");
            throw new FormConcurrencyException("The publication changed after it was loaded. Refresh before replacing its link.");
        }
        var saved=await ReadDistributionAsync(connection,transaction,value.TenantId,value.FormId,cancellationToken)
            ??throw new FormNotFoundException("The updated form publication could not be reloaded.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormPublicationLinkRotated,"FormPublication",saved.PublicationId.ToString(),
            new Dictionary<string,string>{{"formId",value.FormId.ToString()}},cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormPublicationDistribution> SaveEmbedOriginsAsync(SaveFormEmbedOriginsCommand value,CancellationToken cancellationToken=default)
    {
        var origins=FormEmbedPolicy.NormalizeOrigins(value.Origins);
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using var command=new NpgsqlCommand("""
            UPDATE form_publications SET embed_origins_json=@origins,updated_by=@user,updated_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND form_id=@form AND row_version=@expected AND status IN ('Active','Paused')
            """,connection,transaction);
        command.Parameters.AddWithValue("origins",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(origins));
        command.Parameters.AddWithValue("user",value.ChangedBy);command.Parameters.AddWithValue("tenant",value.TenantId);
        command.Parameters.AddWithValue("form",value.FormId);command.Parameters.AddWithValue("expected",value.ExpectedRowVersion);
        if(await command.ExecuteNonQueryAsync(cancellationToken)!=1)
        {
            if(await ReadDistributionAsync(connection,transaction,value.TenantId,value.FormId,cancellationToken)is null)throw new FormNotFoundException("The form publication was not found.");
            throw new FormConcurrencyException("The publication changed after it was loaded. Refresh before saving embed origins.");
        }
        var saved=await ReadDistributionAsync(connection,transaction,value.TenantId,value.FormId,cancellationToken)
            ??throw new FormNotFoundException("The updated form publication could not be reloaded.");
        await InsertAuditAsync(connection,transaction,value.TenantId,value.ChangedBy,
            AuditAction.FormEmbedOriginsSaved,"FormPublication",saved.PublicationId.ToString(),
            new Dictionary<string,string>{{"formId",value.FormId.ToString()},{"originCount",saved.EmbedOrigins.Count.ToString()}},cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<FormPdfTemplate?> FindPdfTemplateAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT v.form_version_id, t.object_id, t.original_file_name, t.media_type,
                   o.plaintext_size_bytes, o.plaintext_sha256, t.page_count,
                   t.source_fields_json::text, t.row_version, t.updated_at
            FROM forms f
            JOIN form_versions v ON v.tenant_id = f.tenant_id AND v.form_version_id = f.current_draft_version_id
            JOIN form_pdf_templates t ON t.tenant_id = v.tenant_id AND t.object_id = v.pdf_template_object_id
            JOIN storage_objects o ON o.tenant_id = t.tenant_id AND o.object_id = t.object_id
            WHERE f.tenant_id = @tenant AND f.form_id = @form AND o.status = 'Available'
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("form", formId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPdfTemplate(reader) : null;
    }

    public async ValueTask<FormPdfTemplateStorageLocator?> FindPdfTemplateStorageAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT o.object_id, o.tenant_id, o.storage_id, o.object_key, o.encryption_key_id,
                   t.media_type, t.original_file_name, o.plaintext_size_bytes, o.plaintext_sha256
            FROM forms f
            JOIN form_versions v ON v.tenant_id = f.tenant_id AND v.form_version_id = f.current_draft_version_id
            JOIN form_pdf_templates t ON t.tenant_id = v.tenant_id AND t.object_id = v.pdf_template_object_id
            JOIN storage_objects o ON o.tenant_id = t.tenant_id AND o.object_id = t.object_id
            WHERE f.tenant_id = @tenant AND f.form_id = @form AND o.status = 'Available'
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("form", formId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPdfStorage(reader) : null;
    }

    public async ValueTask<FormPdfTemplateChange> SavePdfTemplateAsync(SaveFormPdfTemplateCommand value, CancellationToken cancellationToken = default)
    {
        FormSchemaRegistry.EnsureValid(value.Definition);
        if (value.PageCount is < 1 or > 500) throw new FormValidationException("PdfPageCountInvalid", "PDF templates must contain between 1 and 500 pages.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, value.TenantId, value.FormId, cancellationToken);
        if (current.Status == FormLifecycleStatus.Archived) throw new FormValidationException("FormArchived", "Archived forms are read-only.");
        if (current.RowVersion != value.ExpectedFormRowVersion || current.DraftVersionId != value.FormVersionId)
            throw new FormConcurrencyException("The form changed after it was loaded. Refresh before replacing the PDF template.");
        var replaced = await ReadPdfStorageAsync(connection, transaction, value.TenantId, value.FormVersionId, cancellationToken);

        await EnsureStorageLocationAsync(connection, transaction, value, cancellationToken);
        await InsertStorageObjectAsync(connection, transaction, value, cancellationToken);
        await using (var template = new NpgsqlCommand("""
            INSERT INTO form_pdf_templates (form_version_id, form_id, tenant_id, object_id,
                original_file_name, media_type, page_count, source_fields_json,
                row_version, created_by, updated_by)
            VALUES (@version, @form, @tenant, @object, @name, @media, @pages, @fields, 1, @user, @user)
            ON CONFLICT (form_version_id) DO UPDATE SET
                object_id = EXCLUDED.object_id, original_file_name = EXCLUDED.original_file_name,
                media_type = EXCLUDED.media_type, page_count = EXCLUDED.page_count,
                source_fields_json = EXCLUDED.source_fields_json,
                row_version = form_pdf_templates.row_version + 1,
                updated_by = EXCLUDED.updated_by, updated_at = now()
            """, connection, transaction))
        {
            template.Parameters.AddWithValue("version", value.FormVersionId);
            template.Parameters.AddWithValue("form", value.FormId);
            template.Parameters.AddWithValue("tenant", value.TenantId);
            template.Parameters.AddWithValue("object", value.ObjectId);
            template.Parameters.AddWithValue("name", value.OriginalFileName);
            template.Parameters.AddWithValue("media", value.MediaType);
            template.Parameters.AddWithValue("pages", value.PageCount);
            template.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.SourceFields));
            template.Parameters.AddWithValue("user", value.ChangedBy);
            await template.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var version = new NpgsqlCommand("""
            UPDATE form_versions SET pdf_template_object_id = @object, definition_json = @definition,
                definition_hash = @hash, updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @form AND form_version_id = @version
              AND lifecycle = 'Draft' AND row_version = @expected
            """, connection, transaction))
        {
            version.Parameters.AddWithValue("object", value.ObjectId);
            version.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb, value.Definition.GetRawText());
            version.Parameters.AddWithValue("hash", FormDefinitionValidator.Hash(value.Definition));
            version.Parameters.AddWithValue("user", value.ChangedBy);
            version.Parameters.AddWithValue("tenant", value.TenantId);
            version.Parameters.AddWithValue("form", value.FormId);
            version.Parameters.AddWithValue("version", value.FormVersionId);
            version.Parameters.AddWithValue("expected", value.ExpectedDraftRowVersion);
            if (await version.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form draft changed after it was loaded. Refresh before replacing the PDF template.");
        }
        await using (var form = new NpgsqlCommand("""
            UPDATE forms SET updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND form_id = @form AND row_version = @expected
            """, connection, transaction))
        {
            form.Parameters.AddWithValue("user", value.ChangedBy);
            form.Parameters.AddWithValue("tenant", value.TenantId);
            form.Parameters.AddWithValue("form", value.FormId);
            form.Parameters.AddWithValue("expected", value.ExpectedFormRowVersion);
            if (await form.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new FormConcurrencyException("The form changed after it was loaded. Refresh before replacing the PDF template.");
        }
        if (replaced is not null)
        {
            await using var referenced = new NpgsqlCommand("""
                SELECT EXISTS (
                    SELECT 1 FROM form_versions
                    WHERE tenant_id = @tenant AND pdf_template_object_id = @object
                      AND form_version_id <> @version
                    UNION ALL
                    SELECT 1 FROM form_templates
                    WHERE tenant_id = @tenant AND pdf_template_object_id = @object
                )
                """, connection, transaction);
            referenced.Parameters.AddWithValue("tenant", value.TenantId);
            referenced.Parameters.AddWithValue("object", replaced.ObjectId);
            referenced.Parameters.AddWithValue("version", value.FormVersionId);
            if ((bool)(await referenced.ExecuteScalarAsync(cancellationToken))!) replaced = null;
        }
        if (replaced is not null)
        {
            await using var deleting = new NpgsqlCommand("""
                UPDATE storage_objects SET status = 'Deleting'
                WHERE tenant_id = @tenant AND object_id = @object AND status = 'Available'
                """, connection, transaction);
            deleting.Parameters.AddWithValue("tenant", value.TenantId);
            deleting.Parameters.AddWithValue("object", replaced.ObjectId);
            await deleting.ExecuteNonQueryAsync(cancellationToken);
        }
        var updatedInTransaction = await ReadAsync(
            connection, transaction, value.TenantId, value.FormId, cancellationToken)
            ?? throw new FormNotFoundException("The form with the saved PDF template could not be reloaded.");
        var auditMetadata = FormAuditMetadata(updatedInTransaction);
        auditMetadata["sha256"] = value.PlaintextSha256;
        auditMetadata["pageCount"] = value.PageCount.ToString();
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.FormPdfTemplateSaved, "Form", value.FormId.ToString(),
            auditMetadata, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var updated = (await FindAsync(value.TenantId, value.FormId, cancellationToken))!;
        var saved = (await FindPdfTemplateAsync(value.TenantId, value.FormId, cancellationToken))!;
        return new(updated, saved, replaced);
    }

    public async ValueTask MarkPdfTemplateObjectDeletedAsync(string tenantId, Guid objectId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE storage_objects SET status = 'Deleted', deleted_at = now()
            WHERE tenant_id = @tenant AND object_id = @object AND status = 'Deleting'
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("object", objectId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertDraftAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid formId, Guid versionId, int number, JsonElement definition,
        JsonElement mapping, JsonElement access, string user, CancellationToken cancellationToken)
    {
        await using var insert = new NpgsqlCommand("""
            INSERT INTO form_versions (form_version_id, form_id, tenant_id, version_number, lifecycle,
                schema_version, definition_json, definition_hash, mapping_json, access_policy_json,
                created_by, updated_by)
            VALUES (@version, @form, @tenant, @number, 'Draft', @schema, @definition, @hash,
                    @mapping, @access, @user, @user)
            """, connection, transaction);
        insert.Parameters.AddWithValue("version", versionId);
        insert.Parameters.AddWithValue("form", formId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("number", number);
        insert.Parameters.AddWithValue("schema", FormDefinitionValidator.CurrentSchemaVersion);
        insert.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb, definition.GetRawText());
        insert.Parameters.AddWithValue("hash", FormDefinitionValidator.Hash(definition));
        insert.Parameters.AddWithValue("mapping", NpgsqlDbType.Jsonb, mapping.GetRawText());
        insert.Parameters.AddWithValue("access", NpgsqlDbType.Jsonb, access.GetRawText());
        insert.Parameters.AddWithValue("user", user);
        await insert.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask EnsureStorageLocationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SaveFormPdfTemplateCommand value, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO storage_locations (tenant_id, storage_id, display_name, provider_type)
            VALUES (@tenant, @storage, @display, @provider)
            ON CONFLICT (tenant_id, storage_id) DO UPDATE SET display_name = EXCLUDED.display_name,
                provider_type = EXCLUDED.provider_type, status = 'Active', updated_at = now()
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("storage", value.StorageId);
        command.Parameters.AddWithValue("display", value.StorageDisplayName);
        command.Parameters.AddWithValue("provider", value.StorageProviderType);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async ValueTask InsertStorageObjectAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SaveFormPdfTemplateCommand value, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO storage_objects (object_id, tenant_id, storage_id, object_key,
                plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, encryption_algorithm,
                encryption_key_id, encryption_chunk_size, status, created_at)
            VALUES (@object, @tenant, @storage, @key, @plain, @cipher, @sha, @algorithm,
                    @key_id, @chunk, 'Available', now())
            """, connection, transaction);
        command.Parameters.AddWithValue("object", value.ObjectId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("storage", value.StorageId);
        command.Parameters.AddWithValue("key", value.ObjectKey);
        command.Parameters.AddWithValue("plain", value.PlaintextSizeBytes);
        command.Parameters.AddWithValue("cipher", value.CiphertextSizeBytes);
        command.Parameters.AddWithValue("sha", value.PlaintextSha256);
        command.Parameters.AddWithValue("algorithm", value.EncryptionAlgorithm);
        command.Parameters.AddWithValue("key_id", value.EncryptionKeyId);
        command.Parameters.AddWithValue("chunk", value.EncryptionChunkSize);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async ValueTask<FormPdfTemplateStorageLocator?> ReadPdfStorageAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid formVersionId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT o.object_id, o.tenant_id, o.storage_id, o.object_key, o.encryption_key_id,
                   t.media_type, t.original_file_name, o.plaintext_size_bytes, o.plaintext_sha256
            FROM form_versions v
            JOIN form_pdf_templates t ON t.tenant_id = v.tenant_id AND t.object_id = v.pdf_template_object_id
            JOIN storage_objects o ON o.tenant_id = t.tenant_id AND o.object_id = t.object_id
            WHERE v.tenant_id = @tenant AND v.form_version_id = @version AND o.status = 'Available'
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("version", formVersionId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPdfStorage(reader) : null;
    }

    private static FormPdfTemplate ReadPdfTemplate(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
        reader.GetInt64(4), reader.GetString(5), reader.GetInt32(6),
        JsonSerializer.Deserialize<List<FormPdfSourceField>>(reader.GetString(7)) ?? [],
        reader.GetInt64(8), reader.GetFieldValue<DateTimeOffset>(9));

    private static FormPdfTemplateStorageLocator ReadPdfStorage(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8));

    private static FormTemplateSummary ReadTemplateSummary(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetGuid(4), reader.GetBoolean(5),
        reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7));

    private static FormPublicationDistribution ReadDistribution(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), Enum.Parse<FormPublicationStatus>(reader.GetString(2)),
        Enum.Parse<FormAccessMode>(reader.GetString(3)), reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
        reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9), reader.GetInt64(10),
        reader.GetFieldValue<DateTimeOffset>(11),JsonSerializer.Deserialize<string[]>(reader.GetString(12))??[],
        reader.IsDBNull(13)?null:reader.GetGuid(13));

    private static async ValueTask<(FormLifecycleStatus Status, long RowVersion, Guid? DraftVersionId)> LockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid formId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status, row_version, current_draft_version_id FROM forms
            WHERE tenant_id = @tenant AND form_id = @id FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", formId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new FormNotFoundException("The form was not found.");
        return (Enum.Parse<FormLifecycleStatus>(reader.GetString(0)), reader.GetInt64(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2));
    }

    private static async ValueTask<FormDefinition?> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string tenantId, Guid formId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT f.form_id, f.tenant_id, f.form_code, f.name, f.description, f.status,
                   f.current_draft_version_id, f.current_published_version_id, f.row_version,
                   f.created_at, f.updated_at,
                   v.form_version_id, v.version_number, v.lifecycle, v.schema_version,
                   v.definition_json::text, v.definition_hash, v.pdf_template_object_id,
                   v.room_id, v.base_folder_id, v.document_type_id, v.document_type_row_version,
                   v.workflow_id, v.workflow_version, v.destination_pattern,
                   v.mapping_json::text, v.access_policy_json::text, v.row_version,
                   v.created_at, v.updated_at
            FROM forms f
            LEFT JOIN form_versions v ON v.tenant_id = f.tenant_id
             AND v.form_version_id = f.current_draft_version_id
            WHERE f.tenant_id = @tenant AND f.form_id = @id
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", formId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        FormVersionDefinition? draft = null;
        if (!reader.IsDBNull(11))
        {
            draft = new FormVersionDefinition(reader.GetGuid(11), reader.GetInt32(12),
                Enum.Parse<FormVersionLifecycle>(reader.GetString(13)), reader.GetString(14),
                Parse(reader.GetString(15)), reader.GetString(16),
                reader.IsDBNull(17) ? null : reader.GetGuid(17), reader.IsDBNull(18) ? null : reader.GetGuid(18),
                reader.IsDBNull(19) ? null : reader.GetGuid(19), reader.IsDBNull(20) ? null : reader.GetGuid(20),
                reader.IsDBNull(21) ? null : reader.GetInt64(21), reader.IsDBNull(22) ? null : reader.GetGuid(22),
                reader.IsDBNull(23) ? null : reader.GetInt32(23), reader.IsDBNull(24) ? null : reader.GetString(24),
                Parse(reader.GetString(25)), Parse(reader.GetString(26)), reader.GetInt64(27),
                reader.GetFieldValue<DateTimeOffset>(28), reader.GetFieldValue<DateTimeOffset>(29));
        }
        return new FormDefinition(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), Enum.Parse<FormLifecycleStatus>(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetGuid(6), reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.GetInt64(8), draft, reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10));
    }

    private static Dictionary<string, string> FormAuditMetadata(FormDefinition form)
        => new()
        {
            ["formCode"] = form.FormCode,
            ["status"] = form.Status.ToString(),
            ["rowVersion"] = form.RowVersion.ToString()
        };

    private static async ValueTask InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actor,
        string action,
        string entityType,
        string? entityId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, @entity_type, @entity_id,
                true, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity_type", entityType);
        command.Parameters.AddWithValue("entity_id", NpgsqlDbType.Text, (object?)entityId ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static object Db(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();
}
