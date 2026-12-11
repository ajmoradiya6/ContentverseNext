using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryAccessGovernancePostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Governance_queues_and_permission_function_execute_against_current_schema()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var command = dataSource.CreateCommand("""
            SELECT users.tenant_id, users.user_id, rooms.room_id, role.repository_role_id
            FROM users JOIN rooms ON rooms.tenant_id = users.tenant_id
            JOIN repository_roles role ON role.is_active AND (role.tenant_id IS NULL OR role.tenant_id = users.tenant_id)
            WHERE users.is_active AND rooms.status = 'Active'
              AND NOT EXISTS (SELECT 1 FROM repository_approval_scopes approval
                              WHERE approval.tenant_id = users.tenant_id AND approval.room_id = rooms.room_id
                                AND approval.folder_id IS NULL)
              AND NOT EXISTS (SELECT 1 FROM repository_role_permissions permission
                  WHERE permission.repository_role_id = role.repository_role_id AND permission.permission_code = 'repository.access.manage')
              AND NOT EXISTS (SELECT 1 FROM repository_access_requests pending
                  WHERE pending.tenant_id = users.tenant_id AND pending.requester_user_id = users.user_id
                    AND pending.room_id = rooms.room_id AND pending.folder_id IS NULL AND pending.status = 'Pending')
            ORDER BY users.tenant_id, users.user_id LIMIT 1
            """);
        string? tenantId = null; Guid userId = default; Guid roomId = default; Guid roleId = default;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return;
            tenantId = reader.GetString(0); userId = reader.GetGuid(1); roomId = reader.GetGuid(2); roleId = reader.GetGuid(3);
        }

        var governance = new PostgreSqlRepositoryAccessGovernanceRepository(dataSource);
        RepositoryAccessRequestRecord? created = null;
        RepositoryAccessRequestRecord? staged = null;
        var certificationIds = new List<Guid>();
        var certificationTemplateIds = new List<Guid>();
        var delegationCreated = false;
        try
        {
            created = await governance.CreateRequestAsync(new(tenantId, userId, roomId, null, roleId,
                "Integration test access request", DateTimeOffset.UtcNow.AddDays(30)));
            var decided = await governance.DecideRequestAsync(new(tenantId, created.RequestId, "Approved",
                userId, userId.ToString(), "Integration test approval", DateTimeOffset.UtcNow.AddDays(30)));
            Assert.Equal("Approved", decided?.Status);
            var reviews = await governance.ListGrantReviewsAsync(tenantId, false);
            var grant = Assert.Single(reviews, value => value.RequestId == created.RequestId);
            await using (var makeReviewOverdue = dataSource.CreateCommand("""
                UPDATE repository_temporary_access_grants SET review_due_at = now() - interval '1 day'
                WHERE tenant_id = @tenant_id AND grant_id = @grant_id
                """))
            {
                makeReviewOverdue.Parameters.AddWithValue("tenant_id", tenantId);
                makeReviewOverdue.Parameters.AddWithValue("grant_id", grant.GrantId);
                await makeReviewOverdue.ExecuteNonQueryAsync();
            }
            var risks = new PostgreSqlRepositoryAccessRiskRepository(dataSource);
            var riskScan = await risks.ScanAsync(tenantId);
            Assert.True(riskScan.DetectedCount > 0);
            var overdueRisk = Assert.Single(await risks.ListAsync(tenantId),
                value => value.SourceType == "TemporaryGrant" && value.SourceId == grant.GrantId);
            var acknowledgedRisk = await risks.SetStatusAsync(
                tenantId, overdueRisk.FindingId, "Acknowledged", overdueRisk.Version, "integration-test");
            Assert.Equal("Acknowledged", acknowledgedRisk?.Status);
            var reopenedRisk = await risks.SetStatusAsync(
                tenantId, overdueRisk.FindingId, "Open", acknowledgedRisk!.Version, "integration-test");
            Assert.Equal("Open", reopenedRisk?.Status);
            var certifications = new PostgreSqlRepositoryAccessCertificationRepository(dataSource);
            var template = await certifications.SaveTemplateAsync(new(null, tenantId,
                "Integration recurring certification", roomId, null, 3, 14,
                DateTimeOffset.UtcNow, true, null, "integration-test"));
            certificationTemplateIds.Add(template.TemplateId);
            Assert.Equal(1, await certifications.GenerateDueCampaignsAsync());
            Assert.Equal(0, await certifications.GenerateDueCampaignsAsync());
            var generatedCampaign = Assert.Single(await certifications.ListAsync(tenantId),
                value => value.TemplateId == template.TemplateId);
            certificationIds.Add(generatedCampaign.CampaignId);
            generatedCampaign = await certifications.SaveReviewersAsync(tenantId,
                generatedCampaign.CampaignId, [userId], generatedCampaign.Version, "integration-test");
            Assert.Equal([userId], generatedCampaign.ReviewerUserIds);
            var generatedItems = await certifications.ListItemsAsync(tenantId, generatedCampaign.CampaignId);
            Assert.NotEmpty(generatedItems);
            var bulkCount = await certifications.BulkAttestAsync(tenantId, generatedCampaign.CampaignId,
                generatedItems.Select(value => value.CertificationItemId).ToArray(), userId,
                userId.ToString(), "Integration bulk attestation");
            Assert.Equal(generatedItems.Count, bulkCount);
            Assert.All(await certifications.ListItemsAsync(tenantId, generatedCampaign.CampaignId),
                value => Assert.Equal("Attested", value.Decision));

            var cancelledCampaign = await certifications.CreateAsync(new(tenantId,
                "Integration cancelled certification", roomId, null, DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddDays(7), "integration-test"));
            certificationIds.Add(cancelledCampaign.CampaignId);
            cancelledCampaign = await certifications.CancelAsync(tenantId, cancelledCampaign.CampaignId,
                cancelledCampaign.Version, "integration-test", "Integration cancellation");
            Assert.Equal("Cancelled", cancelledCampaign.Status);
            Assert.NotNull(cancelledCampaign.CancelledAt);

            var campaign = await certifications.CreateAsync(new(tenantId, "Integration access certification",
                roomId, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7), "integration-test"));
            certificationIds.Add(campaign.CampaignId);
            var grantItem = Assert.Single(await certifications.ListItemsAsync(tenantId, campaign.CampaignId),
                value => value.ItemType == "TemporaryGrant" && value.SourceId == grant.GrantId);
            var extended = await certifications.DecideItemAsync(new(tenantId, campaign.CampaignId,
                grantItem.CertificationItemId, "Extended", userId, userId.ToString(), "Still required"));
            Assert.Equal("Extended", extended?.Decision);
            await risks.ScanAsync(tenantId);
            Assert.Equal("Resolved", Assert.Single(await risks.ListAsync(tenantId),
                value => value.SourceType == "TemporaryGrant" && value.SourceId == grant.GrantId).Status);

            var revokeCampaign = await certifications.CreateAsync(new(tenantId, "Integration revocation certification",
                roomId, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7), "integration-test"));
            certificationIds.Add(revokeCampaign.CampaignId);
            var revokeItem = Assert.Single(await certifications.ListItemsAsync(tenantId, revokeCampaign.CampaignId),
                value => value.ItemType == "TemporaryGrant" && value.SourceId == grant.GrantId);
            await using (var makeRemediationDue = dataSource.CreateCommand("""
                UPDATE repository_temporary_access_grants SET review_due_at = now() - interval '1 day'
                WHERE tenant_id = @tenant_id AND grant_id = @grant_id AND status = 'Active'
                """))
            {
                makeRemediationDue.Parameters.AddWithValue("tenant_id", tenantId);
                makeRemediationDue.Parameters.AddWithValue("grant_id", grant.GrantId);
                await makeRemediationDue.ExecuteNonQueryAsync();
            }
            await risks.ScanAsync(tenantId);
            var remediationRisk = Assert.Single(await risks.ListAsync(tenantId),
                value => value.SourceType == "TemporaryGrant" && value.SourceId == grant.GrantId && value.Status == "Open");
            var remediation = await risks.RemediateAsync(tenantId, remediationRisk.FindingId,
                "Revoke", null, remediationRisk.Version, "integration-test");
            Assert.Equal("Resolved", remediation?.Finding.Status);
            Assert.Equal("Revoke", remediation?.Finding.RemediationAction);
            Assert.Equal("integration-test", remediation?.Finding.RemediatedBy);
            var revoked = await certifications.DecideItemAsync(new(tenantId, revokeCampaign.CampaignId,
                revokeItem.CertificationItemId, "Revoked", userId, userId.ToString(), "Integration cleanup"));
            Assert.Equal("Revoked", revoked?.Decision);
            Assert.NotNull(await certifications.SweepAsync());

            var permissions = new PostgreSqlRepositoryPermissionRepository(dataSource);
            var allowed = await permissions.HasPermissionAsync(tenantId, roomId, null,
                new RepositoryPermissionPrincipal(userId, true, true, true, true, new HashSet<string>()),
                RepositoryPermissionCodes.Read);
            Assert.IsType<bool>(allowed);

            var delegations = new PostgreSqlRepositoryApprovalDelegationRepository(dataSource);
            var delegated = await delegations.SaveAsync(new(
                tenantId, roomId, null, [("User", userId)], false, 0, "integration-test"));
            delegationCreated = true;
            Assert.True(delegated?.HasLocalOverride);
            Assert.True(await delegations.CanApproveAsync(tenantId, userId, roomId, null, false));
            Assert.Contains(userId, await delegations.ListApproverUserIdsAsync(tenantId, roomId, null));
            Assert.NotNull(await governance.ListNotificationCandidatesAsync());

            await using var folderCommand = dataSource.CreateCommand("""
                SELECT folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND status = 'Active'
                  AND NOT EXISTS (SELECT 1 FROM repository_approval_scopes approval
                                  WHERE approval.tenant_id = @tenant_id AND approval.folder_id = repository_folders.folder_id)
                ORDER BY created_at LIMIT 1
                """);
            folderCommand.Parameters.AddWithValue("tenant_id", tenantId);
            folderCommand.Parameters.AddWithValue("room_id", roomId);
            if (await folderCommand.ExecuteScalarAsync() is Guid folderId)
            {
                var inherited = await delegations.ResolveAsync(tenantId, roomId, folderId);
                Assert.False(inherited?.HasLocalOverride);
                Assert.Equal("Room", inherited?.SourceType);
                Assert.True(await delegations.CanApproveAsync(tenantId, userId, roomId, folderId, false));

                var overridden = await delegations.SaveAsync(new(
                    tenantId, roomId, folderId, [], false, 0, "integration-test"));
                Assert.True(overridden?.HasLocalOverride);
                Assert.False(await delegations.CanApproveAsync(tenantId, userId, roomId, folderId, false));
                var restored = await delegations.ResetAsync(
                    tenantId, roomId, folderId, overridden!.LocalVersion, "integration-test");
                Assert.False(restored?.HasLocalOverride);
                Assert.True(await delegations.CanApproveAsync(tenantId, userId, roomId, folderId, false));
            }

            await using var secondUserCommand = dataSource.CreateCommand("""
                SELECT user_id FROM users
                WHERE tenant_id = @tenant_id AND is_active AND user_id <> @user_id
                ORDER BY user_id LIMIT 1
                """);
            secondUserCommand.Parameters.AddWithValue("tenant_id", tenantId);
            secondUserCommand.Parameters.AddWithValue("user_id", userId);
            if (await secondUserCommand.ExecuteScalarAsync() is Guid secondApproverId)
            {
                var sensitiveScope = await delegations.SaveAsync(new(
                    tenantId, roomId, null, [("User", userId)], true, delegated!.LocalVersion, "integration-test"));
                Assert.True(sensitiveScope?.RequireSecondApproval);
                staged = await governance.CreateRequestAsync(new(tenantId, userId, roomId, null, roleId,
                    "Two stage integration test request", DateTimeOffset.UtcNow.AddDays(30)));
                Assert.Equal(2, staged.RequiredApprovalSteps);
                var firstStage = await governance.DecideRequestAsync(new(tenantId, staged.RequestId, "Approved",
                    userId, userId.ToString(), "Stage one approval", DateTimeOffset.UtcNow.AddDays(30)));
                Assert.Equal("Pending", firstStage?.Status);
                Assert.Equal(1, firstStage?.CompletedApprovalSteps);
                Assert.False(await governance.CanCompleteSecondApprovalAsync(
                    tenantId, staged.RequestId, userId, userId.ToString(), true));
                await Assert.ThrowsAsync<ArgumentException>(async () => await governance.DecideRequestAsync(new(
                    tenantId, staged.RequestId, "Approved", userId, userId.ToString(),
                    "Invalid same person approval", DateTimeOffset.UtcNow.AddDays(30))));
                var configuredReviewer = (await governance.ListGovernanceReviewerUserIdsAsync(tenantId))
                    .FirstOrDefault(value => value != userId);
                var finalApproverId = configuredReviewer == Guid.Empty ? secondApproverId : configuredReviewer;
                if (configuredReviewer != Guid.Empty)
                    Assert.True(await governance.CanCompleteSecondApprovalAsync(
                        tenantId, staged.RequestId, configuredReviewer, configuredReviewer.ToString(), false));
                var finalStage = await governance.DecideRequestAsync(new(tenantId, staged.RequestId, "Approved",
                    finalApproverId, finalApproverId.ToString(), "Independent final approval", DateTimeOffset.UtcNow.AddDays(30)));
                Assert.Equal("Approved", finalStage?.Status);
                Assert.Equal(2, finalStage?.CompletedApprovalSteps);
                var stagedGrant = Assert.Single(await governance.ListGrantReviewsAsync(tenantId, false),
                    value => value.RequestId == staged.RequestId);
                await governance.ReviewGrantAsync(new(tenantId, stagedGrant.GrantId, "Revoke",
                    finalApproverId.ToString(), "Integration test cleanup", null));
            }
        }
        finally
        {
            if (created is not null)
            {
                await using var cleanupRisks = dataSource.CreateCommand(
                    "DELETE FROM repository_access_risk_findings WHERE tenant_id = @tenant_id AND source_id IN (SELECT grant_id FROM repository_temporary_access_grants WHERE request_id = @request_id)");
                cleanupRisks.Parameters.AddWithValue("tenant_id", tenantId!);
                cleanupRisks.Parameters.AddWithValue("request_id", created.RequestId);
                await cleanupRisks.ExecuteNonQueryAsync();
            }
            foreach (var campaignId in certificationIds)
            {
                await using var cleanup = dataSource.CreateCommand(
                    "DELETE FROM repository_access_certification_campaigns WHERE tenant_id = @tenant_id AND campaign_id = @campaign_id");
                cleanup.Parameters.AddWithValue("tenant_id", tenantId!);
                cleanup.Parameters.AddWithValue("campaign_id", campaignId);
                await cleanup.ExecuteNonQueryAsync();
            }
            foreach (var templateId in certificationTemplateIds)
            {
                await using var cleanup = dataSource.CreateCommand(
                    "DELETE FROM repository_access_certification_templates WHERE tenant_id = @tenant_id AND template_id = @template_id");
                cleanup.Parameters.AddWithValue("tenant_id", tenantId!);
                cleanup.Parameters.AddWithValue("template_id", templateId);
                await cleanup.ExecuteNonQueryAsync();
            }
            if (created is not null)
            {
                await using var cleanup = dataSource.CreateCommand(
                    "DELETE FROM repository_access_requests WHERE tenant_id = @tenant_id AND request_id = @request_id");
                cleanup.Parameters.AddWithValue("tenant_id", tenantId);
                cleanup.Parameters.AddWithValue("request_id", created.RequestId);
                await cleanup.ExecuteNonQueryAsync();
            }
            if (staged is not null)
            {
                await using var cleanup = dataSource.CreateCommand(
                    "DELETE FROM repository_access_requests WHERE tenant_id = @tenant_id AND request_id = @request_id");
                cleanup.Parameters.AddWithValue("tenant_id", tenantId);
                cleanup.Parameters.AddWithValue("request_id", staged.RequestId);
                await cleanup.ExecuteNonQueryAsync();
            }
            if (delegationCreated)
            {
                await using var cleanup = dataSource.CreateCommand("""
                    DELETE FROM repository_approval_scopes
                    WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id IS NULL
                      AND updated_by = 'integration-test'
                    """);
                cleanup.Parameters.AddWithValue("tenant_id", tenantId);
                cleanup.Parameters.AddWithValue("room_id", roomId);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }
}
