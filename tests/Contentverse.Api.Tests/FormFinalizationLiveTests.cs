using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormFinalizationLiveTests
{
    [Fact]
    [Trait("Category", "PostgreSqlLive")]
    public async Task Public_submission_creates_one_governed_compound_document_and_recovers_idempotently()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_FORM_E2E_POSTGRESQL");
        var baseUrl = Environment.GetEnvironmentVariable("CONTENTVERSE_FORM_E2E_BASE_URL");
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(baseUrl)) return;
        var fixture = Fixture.Create();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await SeedAsync(dataSource, fixture);
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

        using var bootstrap = await GetJsonAsync(http, $"/api/public/forms/{fixture.PublicationToken}");
        Assert.Equal("Live customer request", bootstrap.RootElement.GetProperty("name").GetString());
        using var started = await PostJsonAsync(http, $"/api/public/forms/{fixture.PublicationToken}/submissions",
            new { verificationToken = (string?)null, captchaToken = (string?)null });
        var submissionId = started.RootElement.GetProperty("submission").GetProperty("submissionId").GetGuid();
        var mutationKey = started.RootElement.GetProperty("mutationKey").GetString()!;
        await ExecuteAsync(dataSource, "UPDATE form_submissions SET verified_email='e2e@example.test' WHERE submission_id=@id", ("id", submissionId));

        using var saved = await PutJsonAsync(http,
            $"/api/public/forms/{fixture.PublicationToken}/submissions/{submissionId}/answers",
            new { answers = new { customer_name = "AdaCorp" }, mutationKey });
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("evidence"), "fieldKey"); multipart.Add(new StringContent(mutationKey), "mutationKey");
        multipart.Add(new ByteArrayContent("live evidence"u8.ToArray()) { Headers = { ContentType = new("text/plain") } }, "file", "evidence.txt");
        using var uploadResponse = await http.PostAsync($"/api/public/forms/{fixture.PublicationToken}/submissions/{submissionId}/uploads", multipart);
        uploadResponse.EnsureSuccessStatusCode();
        using var uploaded = JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        var uploadId = uploaded.RootElement.GetProperty("uploadId").GetGuid();
        await PollAsync(async () =>
        {
            using var status = await PostJsonAsync(http,
                $"/api/public/forms/{fixture.PublicationToken}/submissions/{submissionId}/uploads/{uploadId}/status",
                new { mutationKey });
            return status.RootElement.GetProperty("status").GetString() == "Ready";
        }, TimeSpan.FromSeconds(30), "The upload did not become Ready.");

        using var submitted = await PostJsonAsync(http,
            $"/api/public/forms/{fixture.PublicationToken}/submissions/{submissionId}/submit",
            new { mutationKey, idempotencyKey = $"live-{submissionId:N}", receiptRequested = true });
        await ExecuteAsync(dataSource, """
            UPDATE form_submissions SET status='Processing',finalization_attempts=1,
                finalization_lease_until=now()-interval '1 minute'
            WHERE submission_id=@id AND status='Submitted'
            """, ("id", submissionId));
        await WaitForReceiptAsync(http, fixture.PublicationToken, submissionId, mutationKey, "Completed");
        await AssertCommittedAsync(dataSource, fixture, submissionId, expectedAttemptsAtLeast: 2);

        await ExecuteAsync(dataSource, """
            UPDATE form_submissions SET status='Processing',document_id=NULL,document_version_id=NULL,
                destination_folder_id=NULL,completed_at=NULL,staging_cleaned_at=NULL,
                finalization_lease_until=now()-interval '1 minute',finalization_next_attempt_at=now()
            WHERE submission_id=@id
            """, ("id", submissionId));
        await WaitForReceiptAsync(http, fixture.PublicationToken, submissionId, mutationKey, "Completed");
        await AssertCommittedAsync(dataSource, fixture, submissionId, expectedAttemptsAtLeast: 3);
    }

    private static async Task SeedAsync(NpgsqlDataSource dataSource, Fixture value)
    {
        const string sql = """
            INSERT INTO tenants(tenant_id,display_name,deployment_mode,status) VALUES (@tenant,'Forms E2E','OnPremises','Active');
            INSERT INTO deployments(deployment_id,tenant_id,display_name,deployment_mode,status) VALUES (@deployment,@tenant,'Forms E2E','OnPremises','Active');
            INSERT INTO rooms(room_id,tenant_id,deployment_id,room_code,display_name,data_isolation_mode,status)
            VALUES (@room,@tenant,@deployment,'FORMS','Forms E2E','SharedDatabase','Active');
            INSERT INTO document_types(document_type_id,tenant_id,type_code,lifecycle_status,row_version,created_by,updated_by,
                name,room_scope,naming_pattern,allow_multiple_files,maximum_document_size_bytes)
            VALUES (@type,@tenant,'FORM','Active',7,'e2e','e2e','Live Form','AllRooms',
                'FORM-{customer}-{sequence}',true,10485760);
            INSERT INTO document_type_fields(document_type_id,field_id,field_key,label,field_type,ordinal,is_required,
                is_searchable,is_sensitive,uniqueness_scope,options_json,is_retired)
            VALUES (@type,@customer_field,'customer','Customer','Text',0,true,true,false,'None','[]',false),
                   (@type,@sequence_field,'sequence','Sequence','AutoSequence',1,true,true,false,'Tenant','[]',false);
            INSERT INTO workflows(workflow_id,tenant_id,workflow_code,lifecycle_status,active_version,row_version,created_by,updated_by)
            VALUES (@workflow,@tenant,'FORM_AUTO','Active',1,1,'e2e','e2e');
            INSERT INTO workflow_versions(workflow_id,version_number,version_status,name,graph_json,created_by,updated_by,room_scope)
            VALUES (@workflow,1,'Active','Automatic form completion',@graph,'e2e','e2e','AllRooms');
            INSERT INTO document_type_workflow_assignments(document_type_id,workflow_id,workflow_version_number,assigned_by)
            VALUES (@type,@workflow,1,'e2e');
            INSERT INTO forms(form_id,tenant_id,form_code,name,status,row_version,created_by,updated_by)
            VALUES (@form,@tenant,'LIVE_FORM','Live customer request','Published',1,'e2e','e2e');
            INSERT INTO form_versions(form_version_id,form_id,tenant_id,version_number,lifecycle,schema_version,definition_json,
                definition_hash,room_id,document_type_id,document_type_row_version,workflow_id,workflow_version,destination_pattern,
                mapping_json,access_policy_json,published_by,published_at,created_by,updated_by,row_version)
            VALUES (@version,@form,@tenant,1,'Published','1.0',@definition,@definition_hash,@room,@type,7,@workflow,1,
                'customers/{customer}/{sequence}',@mapping,@access,'e2e',now(),'e2e','e2e',1);
            UPDATE forms SET current_published_version_id=@version WHERE form_id=@form;
            INSERT INTO form_publications(publication_id,tenant_id,form_id,current_form_version_id,publication_key_hash,
                access_mode,status,created_by,updated_by)
            VALUES (@publication,@tenant,@form,@version,@publication_hash,'Public','Active','e2e','e2e');
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", value.TenantId); command.Parameters.AddWithValue("deployment", value.DeploymentId);
        command.Parameters.AddWithValue("room", value.RoomId); command.Parameters.AddWithValue("type", value.DocumentTypeId);
        command.Parameters.AddWithValue("customer_field", value.CustomerFieldId); command.Parameters.AddWithValue("sequence_field", value.SequenceFieldId);
        command.Parameters.AddWithValue("workflow", value.WorkflowId); command.Parameters.AddWithValue("form", value.FormId);
        command.Parameters.AddWithValue("version", value.FormVersionId); command.Parameters.AddWithValue("publication", value.PublicationId);
        command.Parameters.AddWithValue("graph", NpgsqlDbType.Jsonb, value.GraphJson);
        command.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb, value.DefinitionJson);
        command.Parameters.AddWithValue("definition_hash", Sha256(value.DefinitionJson));
        command.Parameters.AddWithValue("mapping", NpgsqlDbType.Jsonb, value.MappingJson);
        command.Parameters.AddWithValue("access", NpgsqlDbType.Jsonb, value.AccessJson);
        command.Parameters.AddWithValue("publication_hash", Sha256(value.PublicationToken));
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertCommittedAsync(NpgsqlDataSource dataSource, Fixture fixture, Guid submissionId, int expectedAttemptsAtLeast)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT s.status,s.document_id,s.staging_cleaned_at,s.finalization_attempts,d.name,
              (SELECT count(*) FROM document_versions WHERE document_id=d.document_id),
              (SELECT count(*) FROM document_content_items WHERE document_id=d.document_id),
              (SELECT string_agg(name,'/' ORDER BY depth) FROM (
                 WITH RECURSIVE path AS (SELECT folder_id,parent_folder_id,name,1 depth FROM repository_folders WHERE folder_id=d.folder_id
                   UNION ALL SELECT f.folder_id,f.parent_folder_id,f.name,p.depth+1 FROM repository_folders f JOIN path p ON f.folder_id=p.parent_folder_id)
                 SELECT name,-depth depth FROM path) names),
              (SELECT count(*) FROM workflow_instances WHERE document_id=d.document_id),
              (SELECT count(*) FROM email_notification_jobs WHERE tenant_id=s.tenant_id AND idempotency_key='form-receipt:'||replace(s.submission_id::text,'-','')),
              (SELECT count(*) FROM form_submission_uploads WHERE submission_id=s.submission_id AND status='Expired')
            FROM form_submissions s JOIN documents d ON d.tenant_id=s.tenant_id AND d.document_id=s.document_id
            WHERE s.submission_id=@submission
            """);
        command.Parameters.AddWithValue("submission", submissionId);
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
        Assert.Equal("Completed", reader.GetString(0)); Assert.Equal(submissionId, reader.GetGuid(1)); Assert.False(reader.IsDBNull(2));
        Assert.True(reader.GetInt32(3) >= expectedAttemptsAtLeast); Assert.Equal("FORM-AdaCorp-1", reader.GetString(4));
        Assert.Equal(1L, reader.GetInt64(5)); Assert.Equal(2L, reader.GetInt64(6));
        Assert.Equal("customers/AdaCorp/1", reader.GetString(7)); Assert.Equal(1L, reader.GetInt64(8));
        Assert.Equal(1L, reader.GetInt64(9)); Assert.Equal(1L, reader.GetInt64(10));
    }

    private static async Task WaitForReceiptAsync(HttpClient http, string token, Guid submissionId, string mutationKey, string expected)
    {
        await PollAsync(async () =>
        {
            using var receipt = await PostJsonAsync(http, $"/api/public/forms/{token}/submissions/{submissionId}/receipt", new { mutationKey });
            return receipt.RootElement.GetProperty("status").GetString() == expected;
        }, TimeSpan.FromSeconds(45), $"The submission did not reach {expected}.");
    }

    private static async Task PollAsync(Func<Task<bool>> condition, TimeSpan timeout, string message)
    {
        var until = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < until) { if (await condition()) return; await Task.Delay(500); }
        throw new TimeoutException(message);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient http, string uri)
    { var response = await http.GetAsync(uri); response.EnsureSuccessStatusCode(); return JsonDocument.Parse(await response.Content.ReadAsStringAsync()); }
    private static async Task<JsonDocument> PostJsonAsync<T>(HttpClient http, string uri, T value)
    { var response = await http.PostAsJsonAsync(uri, value); response.EnsureSuccessStatusCode(); return JsonDocument.Parse(await response.Content.ReadAsStringAsync()); }
    private static async Task<JsonDocument> PutJsonAsync<T>(HttpClient http, string uri, T value)
    { var response = await http.PutAsJsonAsync(uri, value); response.EnsureSuccessStatusCode(); return JsonDocument.Parse(await response.Content.ReadAsStringAsync()); }
    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql, params (string Name, object Value)[] parameters)
    { await using var command=source.CreateCommand(sql); foreach(var parameter in parameters)command.Parameters.AddWithValue(parameter.Name,parameter.Value); await command.ExecuteNonQueryAsync(); }
    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed record Fixture(string TenantId,string DeploymentId,Guid RoomId,Guid DocumentTypeId,Guid CustomerFieldId,
        Guid SequenceFieldId,Guid WorkflowId,Guid FormId,Guid FormVersionId,Guid PublicationId,string PublicationToken,
        string DefinitionJson,string MappingJson,string AccessJson,string GraphJson)
    {
        public static Fixture Create()
        {
            var suffix=Guid.NewGuid().ToString("N");var start=Guid.NewGuid();var end=Guid.NewGuid();
            var graph=JsonSerializer.Serialize(new { nodes=new object[]{new{nodeId=start,nodeKey="start",name="Start",nodeType="Start",positionX=0,positionY=0,configuration=new Dictionary<string,string>{{"triggerMode","Automatic"}}},new{nodeId=end,nodeKey="end",name="Complete",nodeType="End",positionX=200,positionY=0,configuration=new Dictionary<string,string>()}},edges=new[]{new{edgeId=Guid.NewGuid(),sourceNodeId=start,targetNodeId=end,label=(string?)null,condition=(string?)null}}});
            const string definition="""{"schemaVersion":"1.0","title":"Live customer request","pages":[{"pageKey":"page_1","title":"Request","elements":[{"elementKey":"customer_name","kind":"shortText","label":"Customer","required":true},{"elementKey":"evidence","kind":"fileUpload","label":"Evidence","required":true,"upload":{"maximumFiles":1,"maximumBytesPerFile":1048576,"allowedMediaTypes":["text/plain"]}}]}],"rules":[],"pdfLayout":null}""";
            const string mapping="""{"fields":[{"fieldKey":"customer","sourceKind":"FormField","elementKey":"customer_name"},{"fieldKey":"sequence","sourceKind":"AutoSequence"}]}""";
            const string access="""{"accessMode":"Public","confirmationTitle":"Stored","confirmationMessage":"Your document is ready.","receiptEmailEnabled":true}""";
            return new($"forms-e2e-{suffix}",$"forms-e2e-{suffix}",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
                Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),$"phase6-live-publication-{suffix}",definition,mapping,access,graph);
        }
    }
}
