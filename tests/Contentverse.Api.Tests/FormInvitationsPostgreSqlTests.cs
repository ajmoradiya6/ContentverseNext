using System.Text.Json;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Forms;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormInvitationsPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSqlLive")]
    public async Task Invitation_prefill_is_server_side_recipient_bound_single_use_and_revocable()
    {
        var connectionString=Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if(string.IsNullOrWhiteSpace(connectionString))return;
        var suffix=Guid.NewGuid().ToString("N");var tenant=$"forms-invite-{suffix}";
        var form=Guid.NewGuid();var version=Guid.NewGuid();var publication=Guid.NewGuid();
        var definition="""{"schemaVersion":"1.0","title":"Invited intake","pages":[{"pageKey":"details","title":"Details","elements":[{"elementKey":"customerName","kind":"shortText","label":"Customer name","required":true}]}],"rules":[],"pdfLayout":null}""";
        await using var dataSource=NpgsqlDataSource.Create(connectionString);
        await using(var seed=dataSource.CreateCommand("""
            INSERT INTO tenants(tenant_id,display_name,deployment_mode,status) VALUES(@tenant,'Forms Invitations','OnPremises','Active');
            INSERT INTO forms(form_id,tenant_id,form_code,name,status,row_version,created_by,updated_by)
            VALUES(@form,@tenant,@code,'Invited intake','Published',1,'test','test');
            INSERT INTO form_versions(form_version_id,form_id,tenant_id,version_number,lifecycle,schema_version,
                definition_json,definition_hash,mapping_json,access_policy_json,published_by,published_at,created_by,updated_by)
            VALUES(@version,@form,@tenant,1,'Published','1.0',@definition,@hash,'{}','{"accessMode":"InvitationOnly"}','test',now(),'test','test');
            UPDATE forms SET current_published_version_id=@version WHERE form_id=@form;
            INSERT INTO form_publications(publication_id,tenant_id,form_id,current_form_version_id,publication_key_hash,
                access_mode,status,created_by,updated_by)
            VALUES(@publication,@tenant,@form,@version,@public_hash,'InvitationOnly','Active','test','test');
            """))
        {
            seed.Parameters.AddWithValue("tenant",tenant);seed.Parameters.AddWithValue("form",form);seed.Parameters.AddWithValue("code",$"invite-{suffix}");
            seed.Parameters.AddWithValue("version",version);seed.Parameters.AddWithValue("publication",publication);seed.Parameters.AddWithValue("definition",NpgsqlTypes.NpgsqlDbType.Jsonb,definition);
            seed.Parameters.AddWithValue("hash",suffix+suffix);seed.Parameters.AddWithValue("public_hash",new string(suffix.Reverse().ToArray())+new string(suffix.Reverse().ToArray()));
            await seed.ExecuteNonQueryAsync();
        }
        var invitations=new PostgreSqlFormInvitationRepository(dataSource);var publicForms=new PostgreSqlPublicFormRepository(dataSource);
        using var prefill=JsonDocument.Parse("""{"customerName":"Ada Lovelace"}""");
        var invitationHash=PublicFormCapability.Hash($"invitation-{suffix}");
        var created=await invitations.CreateAsync(new(tenant,form,"Customer@Example.com",prefill.RootElement,true,
            DateTimeOffset.UtcNow.AddDays(7),invitationHash,"operator"));
        Assert.Equal("customer@example.com",created.RecipientEmail);Assert.Equal("Active",created.Status);
        var visible=await invitations.FindPublicAsync(invitationHash);Assert.NotNull(visible);
        Assert.Equal("Ada Lovelace",visible!.Prefill.GetProperty("customerName").GetString());

        var accessHash=PublicFormCapability.Hash($"access-{suffix}");
        var challengeId=Guid.NewGuid();const string verificationCode="123456";
        await publicForms.CreateVerificationChallengeAsync(new(new(challengeId,tenant,publication,"customer@example.com",
            PublicFormCapability.OtpHash(challengeId,verificationCode),0,DateTimeOffset.UtcNow.AddMinutes(10),null),
            verificationCode,"Invited intake",FormVerificationDeliveryKind.Invitation));
        var verificationHash=PublicFormCapability.Hash($"verification-{suffix}");
        await publicForms.CompleteVerificationAsync(new(tenant,publication,challengeId,verificationHash,"customer@example.com",
            DateTimeOffset.UtcNow.AddMinutes(30),FormVerificationDeliveryKind.Invitation));
        var started=await invitations.StartSubmissionAsync(new(invitationHash,accessHash,
            PublicFormCapability.Hash($"mutation-{suffix}"),verificationHash,DateTimeOffset.UtcNow.AddHours(24),DateTimeOffset.UtcNow.AddHours(24)));
        Assert.Equal("customer@example.com",started.RecipientEmail);
        Assert.Equal("Ada Lovelace",started.Submission.Answers.GetProperty("customerName").GetString());
        Assert.NotNull(await publicForms.FindPublicationAsync(accessHash));
        await Assert.ThrowsAsync<FormValidationException>(async()=>await invitations.StartSubmissionAsync(new(invitationHash,
            PublicFormCapability.Hash($"access-second-{suffix}"),PublicFormCapability.Hash($"mutation-second-{suffix}"),
            verificationHash,DateTimeOffset.UtcNow.AddHours(24),DateTimeOffset.UtcNow.AddHours(24))));

        var secondHash=PublicFormCapability.Hash($"invitation-revoke-{suffix}");
        var second=await invitations.CreateAsync(new(tenant,form,"second@example.com",prefill.RootElement,false,
            DateTimeOffset.UtcNow.AddDays(2),secondHash,"operator"));
        Assert.True(await invitations.RevokeAsync(tenant,form,second.InvitationId,"test-user"));
        Assert.Null(await invitations.FindPublicAsync(secondHash));
        using var invalid=JsonDocument.Parse("""{"unknown":"value"}""");
        await Assert.ThrowsAsync<FormValidationException>(async()=>await invitations.CreateAsync(new(tenant,form,
            "invalid@example.com",invalid.RootElement,true,DateTimeOffset.UtcNow.AddDays(1),
            PublicFormCapability.Hash($"invalid-{suffix}"),"operator")));
    }
}
