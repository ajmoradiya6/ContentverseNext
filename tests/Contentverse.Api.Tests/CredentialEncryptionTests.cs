using System.Net;
using System.Text.Json.Nodes;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Configuration;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class CredentialEncryptionTests
{
    private const string Credential = """{"clientId":"test-client","clientSecret":"test-secret","refreshToken":"old-refresh","webhookVerifierToken":"keep-verifier","extra":"keep-extra"}""";
    private const string Response = """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}""";
    private static CredentialEncryption Encryption() => new(key => key switch
        { "CredentialEncryption:ActiveKeyId" => "test", "CredentialEncryption:Keys:test" => Convert.ToBase64String(new byte[32]), _ => null });

    [Fact]
    public void Ciphertext_is_randomized_and_bound_to_tenant_and_reference()
    {
        var encryption=Encryption(); var first=encryption.Protect("tenant-a","ref",Credential);
        Assert.DoesNotContain("test-secret",first); Assert.DoesNotContain("old-refresh",first);
        Assert.NotEqual(first,encryption.Protect("tenant-a","ref",Credential));
        Assert.Equal(Credential,encryption.Unprotect("tenant-a","ref",first));
        Assert.Throws<InvalidOperationException>(()=>encryption.Unprotect("tenant-b","ref",first));
        Assert.Throws<InvalidOperationException>(()=>encryption.Unprotect("tenant-a","other",first));
        var corrupted=JsonNode.Parse(first)!; corrupted["Tag"]=Convert.ToBase64String(new byte[16]);
        Assert.Throws<InvalidOperationException>(()=>encryption.Unprotect("tenant-a","ref",corrupted.ToJsonString()));
    }

    [Fact]
    public void Missing_key_fails_closed()
    {
        var encryption=new CredentialEncryption(_ => null);
        Assert.False(encryption.IsConfigured);
        Assert.Throws<InvalidOperationException>(()=>encryption.Protect("tenant","ref",Credential));
    }

    [Fact]
    public void New_active_key_keeps_previous_envelopes_readable_only_when_old_key_retained()
    {
        var old=Encryption().Protect("tenant","ref",Credential);
        var rotated=new CredentialEncryption(key=>key switch {
            "CredentialEncryption:ActiveKeyId"=>"next", "CredentialEncryption:Keys:test"=>Convert.ToBase64String(new byte[32]),
            "CredentialEncryption:Keys:next"=>Convert.ToBase64String(Enumerable.Repeat((byte)9,32).ToArray()), _=>null });
        Assert.Equal(Credential,rotated.Unprotect("tenant","ref",old));
        var next=rotated.Protect("tenant","ref",Credential);
        Assert.Equal(Credential,rotated.Unprotect("tenant","ref",next));
        Assert.Throws<InvalidOperationException>(()=>Encryption().Unprotect("tenant","ref",next));
    }

    [Fact]
    public async Task Refresh_preserves_other_properties_and_updates_both_tokens()
    {
        using var client=new HttpClient(new Handler((request,ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Response)})));
        var refreshed=await QuickBooksTokenRefresh.RefreshAsync(Credential,client,default);
        var json=JsonNode.Parse(refreshed)!;
        Assert.Equal("keep-verifier",json["webhookVerifierToken"]!.GetValue<string>());
        Assert.Equal("keep-extra",json["extra"]!.GetValue<string>());
        Assert.Equal("new-refresh",json["refreshToken"]!.GetValue<string>());
        Assert.Equal("new-access",QuickBooksTokenRefresh.CachedAccessToken(refreshed));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"access_token\":\"a\",\"expires_in\":3600}")]
    [InlineData("{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":0}")]
    public async Task Incomplete_refresh_cannot_return_access(string response)
    {
        using var client=new HttpClient(new Handler((request,ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(response)})));
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await QuickBooksTokenRefresh.RefreshAsync(Credential,client,default));
    }

    [Fact]
    public async Task Rotation_persists_encrypted_and_cache_survives_new_service_instance()
    {
        await using var db=await Fixture.Create(); if(db is null)return;
        var calls=0;
        using var client=new HttpClient(new Handler((request,ct)=>{calls++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Response)});}));
        Assert.Equal("new-access",await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client));
        Assert.Equal("new-access",await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client));
        Assert.Equal(1,calls);
        var payload=(string)(await db.Scalar("SELECT protected_value FROM encrypted_secret_values"))!;
        Assert.DoesNotContain("new-refresh",payload);
        Assert.Equal("EncryptedDatabase",await db.Scalar("SELECT provider FROM secret_references"));
        Assert.Equal(2L,await db.Scalar("SELECT count(*) FROM credential_rotation_history"));
        var resolver=new PostgreSqlSecretValueResolver(db.Source,Encryption());
        Assert.Equal("new-refresh",JsonNode.Parse((await resolver.ResolveAsync("tenant-a","ref"))!)!["refreshToken"]!.GetValue<string>());
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await db.Tokens().GetAccessTokenAsync("tenant-b","ref",client));
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await resolver.ResolveAsync("tenant-b","ref"));
        Assert.Equal(1,calls);
    }

    [Fact]
    public async Task Lost_response_remains_blocked_across_restart_without_second_send()
    {
        await using var db=await Fixture.Create(); if(db is null)return;
        var calls=0;
        using var client=new HttpClient(new Handler((request,ct)=>{calls++;throw new HttpRequestException("lost response");}));
        await Assert.ThrowsAsync<HttpRequestException>(async()=>await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client));
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client));
        Assert.Equal(1,calls); Assert.Equal(1L,await db.Scalar("SELECT count(*) FROM credential_rotation_history"));
    }

    [Fact]
    public async Task Concurrent_worker_cannot_refresh_same_reference()
    {
        await using var db=await Fixture.Create(); if(db is null)return;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=0;
        using var client=new HttpClient(new Handler(async(request,ct)=>{calls++; entered.SetResult(); await release.Task.WaitAsync(ct); return new(HttpStatusCode.OK){Content=new StringContent(Response)};}));
        var first=db.Tokens().GetAccessTokenAsync("tenant-a","ref",client).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try { await Assert.ThrowsAsync<InvalidOperationException>(async()=>await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client)); }
        finally { release.TrySetResult(); }
        Assert.Equal("new-access",await first); Assert.Equal(1,calls);
    }

    [Fact]
    public async Task Fenced_persistence_never_returns_uncommitted_access_token()
    {
        await using var db=await Fixture.Create(); if(db is null)return;
        using var client=new HttpClient(new Handler(async(request,ct)=>{
            await db.Scalar("UPDATE encrypted_secret_values SET refresh_operation='11111111-1111-1111-1111-111111111111'");
            return new(HttpStatusCode.OK){Content=new StringContent(Response)};
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await db.Tokens().GetAccessTokenAsync("tenant-a","ref",client));
        Assert.Equal(1L,await db.Scalar("SELECT count(*) FROM credential_rotation_history"));
        Assert.DoesNotContain("new-refresh",Encryption().Unprotect("tenant-a","ref",(string)(await db.Scalar("SELECT protected_value FROM encrypted_secret_values"))!));
    }

    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request,ct); }

    private sealed class Fixture(NpgsqlDataSource source,string connectionString,string schema,string environment):IAsyncDisposable
    {
        public NpgsqlDataSource Source=>source;
        public PostgreSqlQuickBooksTokens Tokens()=>new(source,Encryption());
        public async Task<object?> Scalar(string sql){await using var command=source.CreateCommand(sql);return await command.ExecuteScalarAsync();}
        public static async Task<Fixture?> Create()
        {
            var connection=Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES"); if(string.IsNullOrWhiteSpace(connection))return null;
            var schema="credential_test_"+Guid.NewGuid().ToString("N");
            await using(var admin=NpgsqlDataSource.Create(connection)){await using var create=admin.CreateCommand($"CREATE SCHEMA {schema}");await create.ExecuteNonQueryAsync();}
            var builder=new NpgsqlConnectionStringBuilder(connection){SearchPath=schema};
            var source=NpgsqlDataSource.Create(builder.ConnectionString);
            var environment="CV_TEST_CREDENTIAL_"+Guid.NewGuid().ToString("N");
            var fixture=new Fixture(source,connection,schema,environment);
            try
            {
                await fixture.Scalar("CREATE TABLE secret_references(secret_reference text PRIMARY KEY, tenant_id text NOT NULL, provider text NOT NULL, locator text NOT NULL, updated_at timestamptz NOT NULL DEFAULT now())");
                var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"ContentverseNext.sln")))root=root.Parent;
                await fixture.Scalar(await File.ReadAllTextAsync(Path.Combine(root!.FullName,"database/migrations/0172_encrypted_rotating_credentials_postgresql.sql")));
                Environment.SetEnvironmentVariable(environment,Credential);
                await using var insert=source.CreateCommand("INSERT INTO secret_references(secret_reference,tenant_id,provider,locator) VALUES('ref','tenant-a','Environment',@locator)");
                insert.Parameters.AddWithValue("locator",environment);await insert.ExecuteNonQueryAsync();return fixture;
            }
            catch {await fixture.DisposeAsync();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            Environment.SetEnvironmentVariable(environment,null);await source.DisposeAsync();
            await using var admin=NpgsqlDataSource.Create(connectionString);
            await using var drop=admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");await drop.ExecuteNonQueryAsync();
        }
    }
}
