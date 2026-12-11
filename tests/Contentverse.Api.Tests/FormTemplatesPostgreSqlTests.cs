using System.Text.Json;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Forms;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormTemplatesPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSqlLive")]
    public async Task Template_is_an_immutable_tenant_snapshot_and_creates_an_independent_pdf_form()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var suffix = Guid.NewGuid().ToString("N");
        var tenantId = $"forms-template-{suffix}";
        var otherTenantId = $"forms-template-other-{suffix}";
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using (var tenants = dataSource.CreateCommand("""
            INSERT INTO tenants(tenant_id,display_name,deployment_mode,status)
            VALUES(@tenant,'Forms Templates','OnPremises','Active'),
                  (@other,'Other Forms Templates','OnPremises','Active')
            """))
        {
            tenants.Parameters.AddWithValue("tenant", tenantId);
            tenants.Parameters.AddWithValue("other", otherTenantId);
            await tenants.ExecuteNonQueryAsync();
        }
        var repository = new PostgreSqlFormRepository(dataSource);
        var source = await repository.CreateAsync(new(tenantId, $"source-{suffix}", "Source intake",
            "Reusable customer intake", FormStartMode.BlankWeb, "author"));
        using var definition = FormDefinitionValidator.CreateInitialDefinition("Original snapshot", FormStartMode.BlankWeb);
        using var mapping = JsonDocument.Parse("""{"schemaVersion":"1.0","fields":[]}""");
        using var access = JsonDocument.Parse("""{"accessMode":"VerifiedEmail"}""");
        source = await repository.SaveDraftAsync(new(tenantId, source.FormId, source.Name, source.Description,
            FormDefinitionValidator.CurrentSchemaVersion, definition.RootElement, mapping.RootElement,
            access.RootElement, source.RowVersion, source.Draft!.RowVersion, "author",
            DestinationPattern: "customers/{email}"));

        var objectId = Guid.NewGuid();
        await using (var pdf = dataSource.CreateCommand("""
            INSERT INTO storage_locations(tenant_id,storage_id,display_name,provider_type)
            VALUES(@tenant,'forms-test','Forms test','Filesystem');
            INSERT INTO storage_objects(object_id,tenant_id,storage_id,object_key,plaintext_size_bytes,
                ciphertext_size_bytes,plaintext_sha256,encryption_algorithm,encryption_key_id,
                encryption_chunk_size,status)
            VALUES(@object,@tenant,'forms-test',@key,100,140,@hash,'AES-256-GCM-CHUNKED','test-key',65536,'Available');
            UPDATE form_versions SET pdf_template_object_id=@object
            WHERE tenant_id=@tenant AND form_version_id=@version;
            INSERT INTO form_pdf_templates(form_version_id,form_id,tenant_id,object_id,original_file_name,
                media_type,page_count,source_fields_json,created_by,updated_by)
            VALUES(@version,@form,@tenant,@object,'source.pdf','application/pdf',2,'[]','author','author');
            """))
        {
            pdf.Parameters.AddWithValue("tenant", tenantId);
            pdf.Parameters.AddWithValue("object", objectId);
            pdf.Parameters.AddWithValue("key", $"forms/tests/{suffix}.pdf");
            pdf.Parameters.AddWithValue("hash", suffix + suffix);
            pdf.Parameters.AddWithValue("version", source.Draft!.FormVersionId);
            pdf.Parameters.AddWithValue("form", source.FormId);
            await pdf.ExecuteNonQueryAsync();
        }

        var template = await repository.SaveAsTemplateAsync(new(tenantId, source.FormId,
            $"template-{suffix}", "Customer intake template", "Immutable snapshot",
            source.RowVersion, source.Draft!.RowVersion, "author"));
        Assert.True(template.HasPdfTemplate);
        Assert.Single(await repository.ListTemplatesAsync(tenantId));
        Assert.Empty(await repository.ListTemplatesAsync(otherTenantId));

        using var changedDefinition = FormDefinitionValidator.CreateInitialDefinition("Changed source", FormStartMode.BlankWeb);
        await repository.SaveDraftAsync(new(tenantId, source.FormId, source.Name, source.Description,
            FormDefinitionValidator.CurrentSchemaVersion, changedDefinition.RootElement, mapping.RootElement,
            access.RootElement, source.RowVersion, source.Draft.RowVersion, "editor",
            DestinationPattern: "changed/{email}"));

        var created = await repository.CreateFromTemplateAsync(new(tenantId, template.TemplateId,
            $"created-{suffix}", "Created from template", null, "creator"));
        Assert.Equal("Original snapshot", created.Draft!.Definition.GetProperty("title").GetString());
        Assert.Equal("customers/{email}", created.Draft.DestinationPattern);
        Assert.Equal("VerifiedEmail", created.Draft.AccessPolicy.GetProperty("accessMode").GetString());
        Assert.Equal(objectId, created.Draft.PdfTemplateObjectId);
        Assert.NotNull(await repository.FindPdfTemplateAsync(tenantId, created.FormId));

        await using var mutate = dataSource.CreateCommand("UPDATE form_templates SET name='Mutated' WHERE template_id=@template");
        mutate.Parameters.AddWithValue("template", template.TemplateId);
        var error = await Assert.ThrowsAsync<PostgresException>(() => mutate.ExecuteNonQueryAsync());
        Assert.Contains("immutable", error.MessageText, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<FormValidationException>(async () => await repository.CreateFromTemplateAsync(new(
            otherTenantId, template.TemplateId, $"blocked-{suffix}", "Blocked", null, "other")));
    }
}
