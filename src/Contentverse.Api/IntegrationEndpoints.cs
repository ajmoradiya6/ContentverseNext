using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class IntegrationEndpoints
{
    public static void MapIntegrationEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var powerAutomateAllowedHosts = configuration.GetSection("PowerAutomate:AllowedHosts").Get<string[]>() ?? [];
        var group = app.MapGroup("/admin/integrations")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/catalog", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            return admin.User is null ? admin.Error! : Results.Ok(IntegrationCatalog.All);
        });

        group.MapGet("/connections", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository repository, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var values = await repository.ListAsync(tenant.Current.TenantId, cancellationToken);
            return Results.Ok(values.Select(ProjectConnection));
        });

        group.MapGet("/executions", async (int? limit, ITenantContextAccessor tenant,
            IIdentityResolver identity, IIntegrationExecutionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var values = await repository.ListAsync(
                tenant.Current.TenantId, Math.Clamp(limit ?? 50, 1, 200), cancellationToken);
            return Results.Ok(values.Select(ProjectExecution));
        });

        group.MapGet("/executions/health", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, IIntegrationExecutionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(await repository.GetHealthAsync(tenant.Current.TenantId, cancellationToken));
        });

        group.MapPost("/workflow-jobs/claim", async (WorkflowConnectorClaimRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowIntegrationJobQueue queue, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (!ValidWorkerInstance(request.WorkerInstance))
                return Results.BadRequest(new { error = "ConnectorWorkerInstanceInvalid" });
            var take = request.Take ?? 10;
            var leaseSeconds = request.LeaseSeconds ?? 300;
            if (take is < 1 or > 25 || leaseSeconds is < 30 or > 1_800)
                return Results.BadRequest(new { error = "ConnectorClaimBoundsInvalid" });
            var workerId = ConnectorWorkerId(
                tenant.Current.TenantId, admin.User.UserId, request.WorkerInstance);
            var leases = await queue.ClaimForTenantAsync(tenant.Current.TenantId,
                workerId, admin.User.UserId, take, TimeSpan.FromSeconds(leaseSeconds),
                cancellationToken);
            return Results.Ok(leases.Select(value => new WorkflowConnectorJobResponse(
                value.WorkflowIntegrationJobId, value.DocumentId,
                value.WorkflowInstanceId, value.NodeId, value.ConnectionId,
                value.ConnectionVersion, value.JobKind, value.OperationKey,
                JsonSerializer.Deserialize<JsonElement>(value.RequestJson),
                value.Attempt, value.MaximumAttempts, value.LeaseExpiresAt, value.IterationNumber)));
        });

        group.MapPost("/workflow-jobs/{jobId:guid}/complete", async (Guid jobId,
            WorkflowConnectorCompletionRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IWorkflowIntegrationJobQueue queue,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if(!ValidWorkerInstance(request.WorkerInstance)||request.Attempt<1
                || request.Response.HasValue
                    && request.Response.Value.ValueKind != JsonValueKind.Object
                || request.ErrorCode?.Length > 120 || request.ErrorMessage?.Length > 2_000
                || request.ErrorCode is not null && !ValidConnectorErrorCode(request.ErrorCode)
                || !request.Succeeded && string.IsNullOrWhiteSpace(request.ErrorCode))
                return Results.BadRequest(new { error = "ConnectorCompletionInvalid" });
            var workerId = ConnectorWorkerId(
                tenant.Current.TenantId, admin.User.UserId, request.WorkerInstance);
            try
            {
                await queue.CompleteForTenantAsync(tenant.Current.TenantId, jobId,
                    workerId,admin.User.UserId,request.Attempt,request.Succeeded,
                    request.Response?.GetRawText(),
                    request.ErrorCode, request.ErrorMessage, cancellationToken);
                return Results.Ok(new { status = "Accepted" });
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { error = "ConnectorLeaseLost" });
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "ConnectorCompletionInvalid" });
            }
        });

        group.MapPost("/workflow-jobs/{jobId:guid}/await-callback", async (Guid jobId,
            WorkflowConnectorAwaitCallbackRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IWorkflowIntegrationJobQueue queue,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if(!ValidWorkerInstance(request.WorkerInstance)||request.Attempt<1
                || request.ExpiresInMinutes is < 2 or > 10_080)
                return Results.BadRequest(new { error = "ConnectorCallbackInvalid" });
            var workerId = ConnectorWorkerId(
                tenant.Current.TenantId, admin.User.UserId, request.WorkerInstance);
            try
            {
                var callback = await queue.AwaitCallbackForTenantAsync(
                    tenant.Current.TenantId,jobId,workerId,admin.User.UserId,request.Attempt,
                    DateTimeOffset.UtcNow.AddMinutes(request.ExpiresInMinutes),
                    cancellationToken);
                return Results.Ok(new WorkflowConnectorCallbackResponse(
                    callback.CapabilityToken, callback.ExpiresAt,
                    $"/api/public/workflow-integration-callbacks/{callback.CapabilityToken}"));
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { error = "ConnectorLeaseLost" });
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "ConnectorCallbackInvalid" });
            }
        });

        group.MapGet("/executions/{executionId:guid}/items", async (Guid executionId, int? limit,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationExecutionRepository repository, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var values = await repository.ListItemsAsync(
                tenant.Current.TenantId, executionId, Math.Clamp(limit ?? 100, 1, 500), cancellationToken);
            return Results.Ok(values.Select(ProjectExecutionItem));
        });

        group.MapPut("/connections/{connectionId:guid}", async (Guid connectionId,
            SaveIntegrationConnectionRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;

            var settings = request.Settings?.Clone()
                ?? JsonSerializer.SerializeToElement(new Dictionary<string, string>());
            var command = new SaveIntegrationConnectionCommand(
                connectionId, tenant.Current.TenantId, request.ProviderCode, request.DisplayName,
                request.Status, request.AuthenticationMode, request.EndpointUri,
                request.SecretReference, settings, request.ExpectedVersion, admin.User.UserId);
            var errors = IntegrationConnectionValidator.Validate(command);
            if (errors.Count > 0)
                return Results.BadRequest(new
                {
                    error = "IntegrationConnectionInvalid",
                    message = errors[0],
                    errors
                });

            IntegrationConnection saved;
            try
            {
                saved = await repository.SaveAsync(command, cancellationToken);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new
                {
                    error = "IntegrationConnectionInvalid",
                    message = "The integration connection is invalid."
                });
            }

            return Results.Ok(ProjectConnection(saved));
        });

        group.MapPost("/connections/{connectionId:guid}/test", async (Guid connectionId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository repository, ISecretValueResolver secrets,
            IHttpClientFactory clients, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var connection = await repository.FindAsync(tenant.Current.TenantId, connectionId, cancellationToken);
            if (connection is null) return Results.NotFound();
            if (connection.ProviderCode.Equals(PowerAutomateSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var powerAutomateFailure = await TestPowerAutomateAsync(connection, secrets, clients,
                    powerAutomateAllowedHosts, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    powerAutomateFailure is null, powerAutomateFailure, admin.User.UserId,
                    cancellationToken);
                return powerAutomateFailure is null
                    ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: powerAutomateFailure);
            }
            if (connection.ProviderCode.Equals(AdobeSignSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var adobeFailure = await TestAdobeSignAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    adobeFailure is null, adobeFailure, admin.User.UserId, cancellationToken);
                return adobeFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: adobeFailure);
            }
            if (connection.ProviderCode.Equals(HubSpotSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var hubSpotFailure = await TestHubSpotAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    hubSpotFailure is null, hubSpotFailure, admin.User.UserId, cancellationToken);
                return hubSpotFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: hubSpotFailure);
            }
            if (connection.ProviderCode.Equals(QuickBooksOnlineSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var quickBooksFailure = await TestQuickBooksAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    quickBooksFailure is null, quickBooksFailure, admin.User.UserId, cancellationToken);
                return quickBooksFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: quickBooksFailure);
            }
            if(connection.ProviderCode.Equals(BusinessCentralSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
            {
                var businessCentralFailure=await TestBusinessCentralAsync(connection,secrets,clients,cancellationToken);
                await repository.RecordTestAsync(connection.TenantId,connectionId,businessCentralFailure is null,businessCentralFailure,admin.User.UserId,cancellationToken);
                return businessCentralFailure is null?Results.Ok(new{succeeded=true,testedAt=DateTimeOffset.UtcNow}):Results.Problem(statusCode:502,title:"Connection test failed",detail:businessCentralFailure);
            }
            if(connection.ProviderCode.Equals(NetSuiteSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
            {
                var netSuiteFailure=await TestNetSuiteAsync(connection,secrets,clients,cancellationToken);
                await repository.RecordTestAsync(connection.TenantId,connectionId,netSuiteFailure is null,netSuiteFailure,admin.User.UserId,cancellationToken);
                return netSuiteFailure is null?Results.Ok(new{succeeded=true,testedAt=DateTimeOffset.UtcNow}):Results.Problem(statusCode:502,title:"Connection test failed",detail:netSuiteFailure);
            }
            if(connection.ProviderCode.Equals(XeroSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
            {
                var xeroFailure=await TestXeroAsync(connection,secrets,clients,cancellationToken);
                await repository.RecordTestAsync(connection.TenantId,connectionId,xeroFailure is null,xeroFailure,admin.User.UserId,cancellationToken);
                return xeroFailure is null?Results.Ok(new{succeeded=true,testedAt=DateTimeOffset.UtcNow}):Results.Problem(statusCode:502,title:"Connection test failed",detail:xeroFailure);
            }
            if(connection.ProviderCode.Equals(SageIntacctSettings.ProviderCode,StringComparison.OrdinalIgnoreCase))
            {var sageIntacctFailure=await TestSageIntacctAsync(connection,secrets,clients,cancellationToken);await repository.RecordTestAsync(connection.TenantId,connectionId,sageIntacctFailure is null,sageIntacctFailure,admin.User.UserId,cancellationToken);return sageIntacctFailure is null?Results.Ok(new{succeeded=true,testedAt=DateTimeOffset.UtcNow}):Results.Problem(statusCode:502,title:"Connection test failed",detail:sageIntacctFailure);}
            if (connection.ProviderCode.Equals(MicrosoftTeamsSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var teamsFailure = await TestMicrosoftTeamsAsync(connection, repository, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    teamsFailure is null, teamsFailure, admin.User.UserId, cancellationToken);
                return teamsFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: teamsFailure);
            }
            if (connection.ProviderCode.Equals(SalesforceSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var salesforceFailure = await TestSalesforceAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    salesforceFailure is null, salesforceFailure, admin.User.UserId, cancellationToken);
                return salesforceFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: salesforceFailure);
            }
            if (connection.ProviderCode.Equals(SapSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var sapFailure = await TestSapAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    sapFailure is null, sapFailure, admin.User.UserId, cancellationToken);
                return sapFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: sapFailure);
            }
            if (connection.ProviderCode.Equals(GmailIngestionSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                var gmailFailure = await TestGmailAsync(connection, secrets, clients, cancellationToken);
                await repository.RecordTestAsync(connection.TenantId, connectionId,
                    gmailFailure is null, gmailFailure, admin.User.UserId, cancellationToken);
                return gmailFailure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                    : Results.Problem(statusCode: 502, title: "Connection test failed", detail: gmailFailure);
            }
            string testUri;
            IReadOnlyList<string> validation;
            if (connection.ProviderCode.Equals(EmailIngestionSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                validation = EmailIngestionSettings.Validate(connection.Settings, out var email);
                if (email is null) return Results.BadRequest(new { error = "IntegrationSettingsInvalid", errors = validation });
                testUri = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(email.Mailbox)}/mailFolders/{Uri.EscapeDataString(email.FolderId)}?$select=id,displayName";
            }
            else if (connection.ProviderCode.Equals(Microsoft365DriveSettings.ProviderCode, StringComparison.OrdinalIgnoreCase))
            {
                validation = Microsoft365DriveSettings.Validate(connection.Settings, out var drive);
                if (drive is null) return Results.BadRequest(new { error = "IntegrationSettingsInvalid", errors = validation });
                testUri = $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(drive.DriveId)}/items/{Uri.EscapeDataString(drive.FolderItemId)}?$select=id,name,folder";
            }
            else return Results.BadRequest(new { error = "ConnectionTestUnsupported" });

            string? failure = null;
            try
            {
                var secret = connection.SecretReference is null ? null
                    : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
                if (string.IsNullOrWhiteSpace(secret)) failure = "Microsoft Graph OAuth credential is unavailable.";
                else
                {
                    var credential = MicrosoftGraphOAuthCredential.Parse(secret);
                    using var tokenRequest = new HttpRequestMessage(HttpMethod.Post,
                        $"https://login.microsoftonline.com/{Uri.EscapeDataString(credential.TenantId)}/oauth2/v2.0/token")
                    {
                        Content = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["client_id"] = credential.ClientId,
                            ["client_secret"] = credential.ClientSecret,
                            ["scope"] = "https://graph.microsoft.com/.default",
                            ["grant_type"] = "client_credentials"
                        })
                    };
                    using var tokenResponse = await clients.CreateClient("CaptureRemoteImport")
                        .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    if (!tokenResponse.IsSuccessStatusCode)
                        throw new HttpRequestException($"Microsoft identity platform returned HTTP {(int)tokenResponse.StatusCode}.");
                    var tokenBody = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
                        ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken);
                    if (tokenBody is null)
                        throw new HttpRequestException("Microsoft identity platform response exceeded the configured size limit.");
                    using var tokenDocument = JsonDocument.Parse(tokenBody);
                    var token = tokenDocument.RootElement.GetProperty("access_token").GetString();
                    if (string.IsNullOrWhiteSpace(token)) throw new JsonException("OAuth token was missing.");
                    using var request = new HttpRequestMessage(HttpMethod.Get, testUri);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var response = await clients.CreateClient("CaptureRemoteImport")
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                        failure = $"Microsoft Graph returned HTTP {(int)response.StatusCode}.";
                }
            }
            catch (HttpRequestException) { failure = "Microsoft Graph could not be reached."; }
            catch (ArgumentException) { failure = "Microsoft Graph credential or settings are invalid."; }
            catch (JsonException) { failure = "Microsoft Graph OAuth response was invalid."; }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            { failure = "Microsoft Graph timed out."; }

            await repository.RecordTestAsync(connection.TenantId, connectionId,
                failure is null, failure, admin.User.UserId, cancellationToken);
            return failure is null ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                : Results.Problem(statusCode: 502, title: "Connection test failed", detail: failure);
        });

        group.MapPost("/connections/{connectionId:guid}/run", async (Guid connectionId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var connection = await repository.FindAsync(tenant.Current.TenantId, connectionId, cancellationToken);
            if (connection is null) return Results.NotFound();
            var errors = connection.ProviderCode switch
            {
                EmailIngestionSettings.ProviderCode => EmailIngestionSettings.Validate(connection.Settings, out _).ToList(),
                GmailIngestionSettings.ProviderCode => GmailIngestionSettings.Validate(connection.Settings, out _).ToList(),
                Microsoft365DriveSettings.ProviderCode => Microsoft365DriveSettings.Validate(connection.Settings, out _).ToList(),
                MicrosoftTeamsSettings.ProviderCode => MicrosoftTeamsSettings.Validate(connection.Settings, out _).ToList(),
                PowerAutomateSettings.ProviderCode => PowerAutomateSettings.Validate(connection.Settings, out _).ToList(),
                _ => ["This provider does not support scheduled runs."]
            };
            if (string.IsNullOrWhiteSpace(connection.SecretReference))
                errors.Add("A managed provider credential is required.");
            if (errors.Count > 0)
                return Results.BadRequest(new { error = "IntegrationSettingsInvalid", errors });
            if (!await repository.RequestRunAsync(tenant.Current.TenantId, connectionId,
                    admin.User.UserId, cancellationToken))
                return Results.NotFound();
            return Results.Accepted();
        });
    }

    private static async ValueTask<string?> TestPowerAutomateAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, IReadOnlyList<string> allowedHosts,
        CancellationToken cancellationToken)
    {
        try
        {
            var settingsErrors = PowerAutomateSettings.Validate(connection.Settings, out _);
            if (settingsErrors.Count > 0) return string.Join(' ', settingsErrors);
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "Power Automate managed credential is unavailable.";
            var credential = PowerAutomateCredential.Parse(secret);
            var uri = new Uri(credential.WebhookUrl);
            if (!allowedHosts.Any(pattern => pattern.StartsWith("*.", StringComparison.Ordinal)
                    ? uri.Host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && uri.Host.Length > pattern.Length - 1
                    : uri.Host.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
                return "Power Automate webhook host is not allow-listed.";
            var deliveryId = Guid.NewGuid();
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                specVersion = "1.0", id = deliveryId, type = "contentverse.connection.test",
                source = $"contentverse/tenants/{connection.TenantId}", time = DateTimeOffset.UtcNow,
                data = new { connectionId = connection.ConnectionId, connectionName = connection.DisplayName }
            });
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
            var signed = new byte[prefix.Length + payload.Length];
            prefix.CopyTo(signed, 0);
            payload.CopyTo(signed, prefix.Length);
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(credential.SignatureSecret), signed));
            using var request = new HttpRequestMessage(HttpMethod.Post, credential.WebhookUrl)
            {
                Content = new ByteArrayContent(payload)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.TryAddWithoutValidation("X-Contentverse-Delivery", deliveryId.ToString());
            request.Headers.TryAddWithoutValidation("X-Contentverse-Timestamp", timestamp);
            request.Headers.TryAddWithoutValidation("X-Contentverse-Signature", $"sha256={signature}");
            request.Headers.TryAddWithoutValidation("X-Contentverse-Event", "contentverse.connection.test");
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"Power Automate trigger returned HTTP {(int)response.StatusCode}.";
        }
        catch (ArgumentException) { return "Power Automate credential or settings are invalid."; }
        catch (HttpRequestException) { return "Power Automate trigger could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "Power Automate trigger timed out."; }
    }

    private static async ValueTask<string?> TestSalesforceAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (SalesforceSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "Salesforce settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "Salesforce connected-app credential is unavailable.";
            var credential = SalesforceClientCredential.Parse(secret);
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{settings.LoginBaseUri}/services/oauth2/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials", ["client_id"] = credential.ClientId, ["client_secret"] = credential.ClientSecret
                })
            };
            using var tokenResponse = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode) return $"Salesforce OAuth returned HTTP {(int)tokenResponse.StatusCode}.";
            var tokenBody = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
                ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken);
            if (tokenBody is null) return "Salesforce OAuth response exceeded the configured size limit.";
            using var tokenJson = JsonDocument.Parse(tokenBody);
            var token = tokenJson.RootElement.GetProperty("access_token").GetString();
            var instance = tokenJson.RootElement.GetProperty("instance_url").GetString()?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(token) || !SalesforceSettings.IsTrustedInstanceUri(instance))
                return "Salesforce OAuth response was invalid.";
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{instance}/services/data/{settings.ApiVersion}/limits");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"Salesforce REST API returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "Salesforce could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "Salesforce timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "Salesforce credential or response is invalid."; }
    }

    private static async ValueTask<string?> TestHubSpotAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "HubSpot settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "HubSpot OAuth credential is unavailable.";
            var credential = HubSpotOAuthCredential.Parse(secret);
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUri}/oauth/v3/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = credential.ClientId,
                    ["client_secret"] = credential.ClientSecret, ["refresh_token"] = credential.RefreshToken
                })
            };
            using var tokenResponse = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode) return $"HubSpot OAuth returned HTTP {(int)tokenResponse.StatusCode}.";
            var tokenBody = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
                ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken);
            if (tokenBody is null) return "HubSpot OAuth response exceeded the configured size limit.";
            using var tokenJson = JsonDocument.Parse(tokenBody);
            var token = tokenJson.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(token)) return "HubSpot OAuth response was invalid.";
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{settings.ApiBaseUri}/crm/objects/{settings.ApiVersion}/companies?limit=1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"HubSpot CRM API returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "HubSpot could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "HubSpot timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "HubSpot credential or response is invalid."; }
    }

    private static async ValueTask<string?> TestAdobeSignAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (AdobeSignSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "Adobe Acrobat Sign settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "Adobe Acrobat Sign OAuth credential is unavailable.";
            var credential = AdobeSignOAuthCredential.Parse(secret);
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUri}/oauth/v2/refresh")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = credential.ClientId,
                    ["client_secret"] = credential.ClientSecret, ["refresh_token"] = credential.RefreshToken
                })
            };
            using var tokenResponse = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode)
                return $"Adobe Acrobat Sign OAuth returned HTTP {(int)tokenResponse.StatusCode}.";
            var tokenBody = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
                ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken);
            if (tokenBody is null) return "Adobe Acrobat Sign OAuth response exceeded the configured size limit.";
            using var tokenJson = JsonDocument.Parse(tokenBody);
            var token = tokenJson.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(token)) return "Adobe Acrobat Sign OAuth response was invalid.";
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.ApiBaseUri}/api/rest/v6/baseUris");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"Adobe Acrobat Sign REST API returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "Adobe Acrobat Sign could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "Adobe Acrobat Sign timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "Adobe Acrobat Sign credential or response is invalid."; }
    }

    private static async ValueTask<string?> TestGmailAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (GmailIngestionSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "Gmail settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "Gmail OAuth credential is unavailable.";
            var credential = GmailOAuthCredential.Parse(secret);
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = credential.ClientId,
                    ["client_secret"] = credential.ClientSecret,
                    ["refresh_token"] = credential.RefreshToken,
                    ["grant_type"] = "refresh_token"
                })
            };
            using var tokenResponse = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode) return $"Google OAuth returned HTTP {(int)tokenResponse.StatusCode}.";
            var tokenBody = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
                ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken);
            if (tokenBody is null) return "Google OAuth response exceeded the configured size limit.";
            using var tokenJson = JsonDocument.Parse(tokenBody);
            var token = tokenJson.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(token)) return "Google OAuth response was invalid.";
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/labels/{Uri.EscapeDataString(settings.LabelId)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"Gmail returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "Gmail could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "Gmail timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "Gmail credential or response is invalid."; }
    }

    private static async ValueTask<string?> TestSapAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (SapSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "SAP settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "SAP service-account credential is unavailable.";
            var credential = SapServiceCredential.Parse(secret);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{settings.ServiceBaseUri}/{settings.AttachmentEntityPath}?$top=1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Password}")));
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", "Fetch");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return $"SAP attachment service returned HTTP {(int)response.StatusCode}.";
            return response.Headers.TryGetValues("X-CSRF-Token", out var values) && !string.IsNullOrWhiteSpace(values.FirstOrDefault())
                ? null : "SAP attachment service did not return an X-CSRF-Token.";
        }
        catch (HttpRequestException) { return "SAP could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "SAP timed out."; }
        catch (ArgumentException) { return "SAP credential or settings are invalid."; }
    }

    private static async ValueTask<string?> TestQuickBooksAsync(IntegrationConnection connection,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        if (QuickBooksOnlineSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
            return "QuickBooks Online settings are invalid.";
        try
        {
            var secret = connection.SecretReference is null ? null : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return "QuickBooks OAuth credential is unavailable.";
            var client = clients.CreateClient(QuickBooksOnlineEndpoints.HttpClientName);
            var token = await QuickBooksOnlineEndpoints.AuthenticateAsync(connection.TenantId, connection.SecretReference!, secrets, client, cancellationToken);
            using var request = QuickBooksOnlineEndpoints.Authorized(HttpMethod.Get,
                $"{settings.ApiBaseUri}/v3/company/{settings.RealmId}/companyinfo/{settings.RealmId}", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? null : $"QuickBooks Online Accounting API returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "QuickBooks Online could not be reached."; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return "QuickBooks Online timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "QuickBooks Online credential or response is invalid."; }
        catch (InvalidOperationException) { return "QuickBooks credential encryption or renewal needs administrator attention. Check deployment configuration and whether a previous renewal is unresolved."; }
    }

    private static async ValueTask<string?> TestBusinessCentralAsync(IntegrationConnection connection,ISecretValueResolver secrets,IHttpClientFactory clients,CancellationToken ct)
    {
        if(BusinessCentralSettings.Validate(connection.Settings,out var settings).Count>0||settings is null)return "Business Central settings are invalid.";
        try{var secret=connection.SecretReference is null?null:await secrets.ResolveAsync(connection.TenantId,connection.SecretReference,ct);if(string.IsNullOrWhiteSpace(secret))return "Business Central credential is unavailable.";var client=clients.CreateClient(BusinessCentralEndpoints.HttpClientName);var token=await BusinessCentralEndpoints.AuthenticateAsync(client,settings,BusinessCentralCredential.Parse(secret),ct);using var request=BusinessCentralEndpoints.Authorized(HttpMethod.Get,$"{settings.ApiBaseUri}/companies({settings.CompanyId:D})?$select=id,displayName",token);using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);return response.IsSuccessStatusCode?null:$"Business Central API returned HTTP {(int)response.StatusCode}.";}catch(HttpRequestException){return "Business Central could not be reached.";}catch(TaskCanceledException)when(!ct.IsCancellationRequested){return "Business Central timed out.";}catch(Exception ex)when(ex is ArgumentException or JsonException){return "Business Central credential or response is invalid.";}
    }
    private static async ValueTask<string?> TestNetSuiteAsync(IntegrationConnection connection,ISecretValueResolver secrets,IHttpClientFactory clients,CancellationToken ct)
    {
        if(NetSuiteSettings.Validate(connection.Settings,out var settings).Count>0||settings is null)return "NetSuite settings are invalid.";
        try{var secret=connection.SecretReference is null?null:await secrets.ResolveAsync(connection.TenantId,connection.SecretReference,ct);if(string.IsNullOrWhiteSpace(secret))return "NetSuite certificate credential is unavailable.";var client=clients.CreateClient(NetSuiteEndpoints.HttpClientName);var token=await NetSuiteEndpoints.AuthenticateAsync(client,settings,NetSuiteM2MCredential.Parse(secret),ct);using var request=NetSuiteEndpoints.Authorized(HttpMethod.Get,$"{settings.ApiBaseUri}/record/v1/metadata-catalog?select=vendorBill",token);using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);return response.IsSuccessStatusCode?null:$"NetSuite REST API returned HTTP {(int)response.StatusCode}.";}catch(HttpRequestException){return "NetSuite could not be reached.";}catch(TaskCanceledException)when(!ct.IsCancellationRequested){return "NetSuite timed out.";}catch(Exception ex)when(ex is ArgumentException or JsonException or CryptographicException){return "NetSuite credential or response is invalid.";}
    }
    private static async ValueTask<string?> TestXeroAsync(IntegrationConnection connection,ISecretValueResolver secrets,IHttpClientFactory clients,CancellationToken ct)
    {
        if(XeroSettings.Validate(connection.Settings,out var settings).Count>0||settings is null)return "Xero settings are invalid.";
        try{var secret=connection.SecretReference is null?null:await secrets.ResolveAsync(connection.TenantId,connection.SecretReference,ct);if(string.IsNullOrWhiteSpace(secret))return "Xero Custom Connection credential is unavailable.";var client=clients.CreateClient(XeroEndpoints.HttpClientName);var token=await XeroEndpoints.AuthenticateAsync(client,XeroCustomConnectionCredential.Parse(secret),ct);using var request=XeroEndpoints.Authorized(HttpMethod.Get,$"{XeroSettings.ApiBaseUri}/Organisation",token);using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);return response.IsSuccessStatusCode?null:$"Xero Accounting API returned HTTP {(int)response.StatusCode}.";}catch(HttpRequestException){return "Xero could not be reached.";}catch(TaskCanceledException)when(!ct.IsCancellationRequested){return "Xero timed out.";}catch(Exception ex)when(ex is ArgumentException or JsonException){return "Xero credential or response is invalid.";}
    }
    private static async ValueTask<string?> TestSageIntacctAsync(IntegrationConnection connection,ISecretValueResolver secrets,IHttpClientFactory clients,CancellationToken ct){if(SageIntacctSettings.Validate(connection.Settings,out var settings).Count>0||settings is null)return "Sage Intacct settings are invalid.";try{var secret=connection.SecretReference is null?null:await secrets.ResolveAsync(connection.TenantId,connection.SecretReference,ct);if(string.IsNullOrWhiteSpace(secret))return "Sage Intacct Web Services credential is unavailable.";var function=SageIntacctXmlClient.ReadByQuery("VENDOR","VENDORID","",1);await SageIntacctXmlClient.ExecuteAsync(clients.CreateClient(SageIntacctEndpoints.HttpClientName),settings,SageIntacctCredential.Parse(secret),function,ct);return null;}catch(HttpRequestException){return "Sage Intacct could not be reached.";}catch(TaskCanceledException)when(!ct.IsCancellationRequested){return "Sage Intacct timed out.";}catch(Exception ex)when(ex is ArgumentException or InvalidOperationException){return "Sage Intacct credential or response is invalid.";}}
    private static async ValueTask<string?> TestMicrosoftTeamsAsync(IntegrationConnection connection,
        IIntegrationConnectionRepository connections, ISecretValueResolver secrets, IHttpClientFactory clients,
        CancellationToken ct)
    {
        try
        {
            var resolved = await MicrosoftTeamsEndpoints.ResolveAsync(connection.TenantId, connection.ConnectionId,
                connections, secrets, clients, ct);
            if (resolved is null) return "Microsoft Teams settings or credential are invalid.";
            var (settings, client, token) = resolved.Value;
            using var request = MicrosoftTeamsEndpoints.Authorized(HttpMethod.Get,
                $"https://graph.microsoft.com/v1.0/teams/{Uri.EscapeDataString(settings.TeamId)}/channels/{Uri.EscapeDataString(settings.ChannelId)}?$select=id,displayName,membershipType", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.IsSuccessStatusCode ? null : $"Microsoft Graph returned HTTP {(int)response.StatusCode}.";
        }
        catch (HttpRequestException) { return "Microsoft Graph could not be reached."; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return "Microsoft Graph timed out."; }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        { return "Microsoft Teams credential or response is invalid."; }
    }

    private static IntegrationConnection ProjectConnection(IntegrationConnection value) => value with
    {
        LastError = value.LastError is null ? null : "Integration connection requires attention.",
        ContinuationCursor = null,
        LeaseExpiresAt = null
    };

    private static IntegrationExecution ProjectExecution(IntegrationExecution value) => value with
    {
        ContinuationCursor = null,
        ErrorMessage = value.ErrorMessage is null ? null : "Integration execution failed.",
        WorkerId = string.Empty
    };

    private static IntegrationExecutionItem ProjectExecutionItem(IntegrationExecutionItem value) => value with
    {
        SourceKey = string.Empty,
        ErrorMessage = value.ErrorMessage is null ? null : "Integration item processing failed."
    };

    private static bool ValidWorkerInstance(string? value) => value is null
        || value.Length is >= 1 and <= 64
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool ValidConnectorErrorCode(string value)
    {
        var code = value.Trim();
        return code.Length is > 0 and <= 120
            && char.IsAsciiLetter(code[0])
            && code.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.');
    }

    private static string ConnectorWorkerId(
        string tenantId, string userId, string? workerInstance)
    {
        var identity = $"{tenantId}\n{userId}\n{workerInstance ?? "default"}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
        return $"connector:{hash[..40]}";
    }

    internal sealed record WorkflowConnectorClaimRequest(
        string? WorkerInstance, int? Take, int? LeaseSeconds);
    internal sealed record WorkflowConnectorCompletionRequest(
        string? WorkerInstance,int Attempt,bool Succeeded,JsonElement? Response,
        string? ErrorCode, string? ErrorMessage);
    internal sealed record WorkflowConnectorAwaitCallbackRequest(
        string? WorkerInstance,int Attempt,int ExpiresInMinutes);
    internal sealed record WorkflowConnectorJobResponse(
        Guid JobId, Guid DocumentId, Guid WorkflowInstanceId, Guid NodeId,
        Guid ConnectionId, long ConnectionVersion, string JobKind, string OperationKey,
        JsonElement Request,
        int Attempt, int MaximumAttempts, DateTimeOffset LeaseExpiresAt, int IterationNumber = 0);
    internal sealed record WorkflowConnectorCallbackResponse(
        string CapabilityToken, DateTimeOffset ExpiresAt, string CallbackPath);

    internal sealed record SaveIntegrationConnectionRequest(
        string ProviderCode,
        string DisplayName,
        IntegrationConnectionStatus Status,
        IntegrationAuthenticationMode AuthenticationMode,
        string? EndpointUri,
        string? SecretReference,
        JsonElement? Settings,
        long? ExpectedVersion);
}
