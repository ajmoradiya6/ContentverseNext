using System.Text.Json;
using System.Security.Cryptography;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.FeatureFlags;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using ZXing;
using ZXing.Common;

namespace Contentverse.Api;

internal static class FormEndpoints
{
    public static void MapFormEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/forms").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/branding", async ([FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity, [FromServices] IFeatureFlagEvaluator features,
            [FromServices] IFormBrandingRepository branding, CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            return access.User is null ? access.Error! : Results.Ok(await branding.FindAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/branding", async ([FromBody] SaveFormBrandProfileRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormBrandingRepository branding,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var current = await branding.FindAsync(tenant.Current.TenantId, ct);
            var saved = await branding.SaveAsync(new(current?.BrandProfileId ?? Guid.NewGuid(), tenant.Current.TenantId,
                request.ProfileName, request.OrganizationName, request.PrimaryColor, "", request.SupportText,
                request.SupportUrl, request.RowVersion, access.User.UserId), ct);
            return Results.Ok(saved);
        });

        if (configuration.GetValue<bool>("Storage:Enabled"))
        {
            group.MapGet("/branding/logo",async([FromServices]ITenantContextAccessor tenant,
                [FromServices]IIdentityResolver identity,[FromServices]IFeatureFlagEvaluator features,
                [FromServices]IFormBrandingRepository branding,[FromServices]IEncryptedObjectStore objectStore,CancellationToken ct)=>
            {
                var access=await AuthorizeAsync(tenant,identity,features,manage:false,ct);if(access.User is null)return access.Error!;
                var locator=await branding.FindLogoAsync(tenant.Current.TenantId,ct);if(locator is null)return Results.NotFound();
                await using var output=new MemoryStream((int)Math.Min(locator.PlaintextSizeBytes,int.MaxValue));
                await objectStore.CopyToAsync(locator.TenantId,new(locator.ObjectId,locator.TenantId,locator.StorageId,
                    locator.ObjectKey,locator.EncryptionKeyId,locator.MediaType,locator.OriginalFileName,
                    locator.PlaintextSizeBytes,locator.PlaintextSha256),output,ct);
                return Results.File(output.ToArray(),locator.MediaType,enableRangeProcessing:false);
            });

            group.MapPut("/branding/logo", async (HttpRequest request,
                [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
                [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormBrandingRepository branding,
                [FromServices] IEncryptedObjectStore objectStore,
                [FromServices] ILoggerFactory loggerFactory, CancellationToken ct) =>
            {
                const long maximumLogoBytes = 2L * 1024 * 1024;
                var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
                if (access.User is null) return access.Error!;
                var current = await branding.FindAsync(tenant.Current.TenantId, ct);
                if (current is null) return Results.BadRequest(new { error = "BrandProfileRequired", message = "Save the brand profile before uploading a logo." });
                if (!request.HasFormContentType) return Results.BadRequest(new { error = "BrandLogoMultipartRequired", message = "Upload the logo as multipart form data." });
                var submitted = await request.ReadFormAsync(ct); var file = submitted.Files.GetFile("file");
                if (file is null || file.Length is <= 0 or > maximumLogoBytes) return Results.BadRequest(new { error = "BrandLogoSizeInvalid", message = "Choose a logo between 1 byte and 2 MB." });
                if (file.ContentType is not ("image/png" or "image/jpeg")) return Results.BadRequest(new { error = "BrandLogoMediaTypeInvalid", message = "Use a PNG or JPEG logo." });
                if (!long.TryParse(submitted["rowVersion"], out var rowVersion)) return Results.BadRequest(new { error = "BrandLogoVersionRequired", message = "Reload the brand profile before uploading." });
                await using var content = new MemoryStream((int)file.Length); await file.CopyToAsync(content, ct);
                var bytes=content.GetBuffer().AsSpan(0,(int)content.Length);
                var valid=file.ContentType=="image/png" ? bytes.Length>=8&&bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) : bytes.Length>=3&&bytes[..3].SequenceEqual(new byte[]{255,216,255});
                if(!valid)return Results.BadRequest(new{error="BrandLogoInvalid",message="The uploaded file does not match its image type."});
                content.Position=0;var objectId=Guid.NewGuid();var objectKey=FormBrandingPolicy.LogoObjectKey(tenant.Current.TenantId,objectId);
                var stored=await objectStore.PutAsync(tenant.Current.TenantId,objectKey,content,ct);FormBrandLogoChange change;
                try { change=await branding.SaveLogoAsync(new(tenant.Current.TenantId,current.BrandProfileId,Path.GetFileName(file.FileName),file.ContentType,stored,objectStore.ProviderType,objectStore.DisplayName,rowVersion,access.User.UserId),ct); }
                catch { await objectStore.DeleteAsync(tenant.Current.TenantId,objectKey,ct);throw; }
                await DeleteReplacedBrandLogoAsync(change.ReplacedObject,tenant.Current.TenantId,objectStore,branding,loggerFactory.CreateLogger("FormBranding"),ct);
                return Results.Ok(change.Profile);
            }).DisableAntiforgery();
        }

        group.MapGet("", async ([FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity, [FromServices] IFeatureFlagEvaluator features,
            [FromServices] IFormRepository repository, CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            return access.User is null ? access.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/templates", async ([FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity, [FromServices] IFeatureFlagEvaluator features,
            [FromServices] IFormRepository repository, CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            return access.User is null ? access.Error! : Results.Ok(await repository.ListTemplatesAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/{formId:guid}/distribution",async(Guid formId,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormRepository repository,
            [FromServices]IDataProtectionProvider protection,CancellationToken ct)=>
        {
            var access=await AuthorizeAsync(tenant,identity,features,manage:false,ct);if(access.User is null)return access.Error!;
            var distribution=await repository.FindDistributionAsync(tenant.Current.TenantId,formId,ct);if(distribution is null)return Results.NotFound();
            var key=UnprotectPublicationKey(protection,distribution,tenant.Current.TenantId);
            return Results.Ok(DistributionResponse(distribution,key));
        });

        group.MapPost("/{formId:guid}/distribution/rotate",async(Guid formId,[FromBody]RotatePublicationLinkRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormRepository repository,
            [FromServices]IDataProtectionProvider protection,CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var current=await repository.FindDistributionAsync(tenant.Current.TenantId,formId,ct);if(current is null)return Results.NotFound();
            if(current.AccessMode==FormAccessMode.InvitationOnly)return Results.BadRequest(new{error="InvitationOnlyDistribution",message="Invitation-only forms use recipient links instead of a general public link."});
            var key=SecureToken();var hash=Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
            var saved=await repository.RotatePublicationKeyAsync(new(tenant.Current.TenantId,formId,hash,
                ProtectPublicationKey(protection,tenant.Current.TenantId,formId,key),request.RowVersion,access.User.UserId),ct);
            return Results.Ok(DistributionResponse(saved,key));
        });

        group.MapPut("/{formId:guid}/distribution/embed-origins",async(Guid formId,[FromBody]SaveEmbedOriginsRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormRepository repository,
            [FromServices]IDataProtectionProvider protection,CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var current=await repository.FindDistributionAsync(tenant.Current.TenantId,formId,ct);if(current is null)return Results.NotFound();
            if(current.AccessMode==FormAccessMode.InvitationOnly)return Results.BadRequest(new{error="InvitationOnlyEmbed",message="Invitation-only forms cannot be embedded."});
            var saved=await repository.SaveEmbedOriginsAsync(new(tenant.Current.TenantId,formId,request.Origins,
                request.RowVersion,access.User.UserId),ct);
            return Results.Ok(DistributionResponse(saved,UnprotectPublicationKey(protection,saved,tenant.Current.TenantId)));
        });

        group.MapGet("/custom-hosts",async([FromServices]ITenantContextAccessor tenant,
            [FromServices]IIdentityResolver identity,[FromServices]IFeatureFlagEvaluator features,
            [FromServices]IFormCustomHostRepository domains,CancellationToken ct)=>
        {
            var access=await AuthorizeAsync(tenant,identity,features,manage:false,ct);if(access.User is null)return access.Error!;
            return Results.Ok(new{hosts=await domains.ListAsync(tenant.Current.TenantId,ct),
                cnameTarget=configuration["Forms:CustomDomains:CnameTarget"]});
        });

        group.MapPost("/custom-hosts",async([FromBody]CreateCustomHostRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormCustomHostRepository domains,
            CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var created=await domains.CreateAsync(new(Guid.NewGuid(),tenant.Current.TenantId,request.Hostname,
                request.ContentverseOrigin,$"contentverse-verification={SecureToken()}",access.User.UserId),ct);
            return Results.Created($"/api/forms/custom-hosts/{created.CustomHostId}",created);
        });

        group.MapPost("/custom-hosts/{customHostId:guid}/verify",async(Guid customHostId,[FromBody]CustomHostVersionRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormCustomHostRepository domains,
            [FromServices]IFormCustomDomainDnsVerifier dns,CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var current=await domains.FindAsync(tenant.Current.TenantId,customHostId,ct);if(current is null)return Results.NotFound();
            if(current.RowVersion!=request.RowVersion)return Results.Conflict(new{error="CustomDomainChanged",message="The custom domain changed after it was loaded. Refresh and try again."});
            if(!await dns.ContainsTxtAsync(current.VerificationName,current.VerificationValue,ct))
                return Results.BadRequest(new{error="CustomDomainDnsNotVerified",message="The verification TXT record is not visible yet. DNS changes can take time; check the exact name and value, then retry."});
            var saved=await domains.MarkDnsVerifiedAsync(tenant.Current.TenantId,customHostId,request.RowVersion,access.User.UserId,ct);
            return Results.Ok(saved);
        });

        group.MapPost("/custom-hosts/{customHostId:guid}/disable",async(Guid customHostId,[FromBody]CustomHostVersionRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormCustomHostRepository domains,
            CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var saved=await domains.DisableAsync(tenant.Current.TenantId,customHostId,request.RowVersion,access.User.UserId,ct);
            return Results.Ok(saved);
        });

        group.MapPut("/{formId:guid}/distribution/custom-host",async(Guid formId,[FromBody]AssignCustomHostRequest request,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormCustomHostRepository domains,
            [FromServices]IFormRepository forms,[FromServices]IDataProtectionProvider protection,
            CancellationToken ct)=>
        {
            var access=await AuthorizePublishAsync(tenant,identity,features,ct);if(access.User is null)return access.Error!;
            var current=await forms.FindDistributionAsync(tenant.Current.TenantId,formId,ct);if(current is null)return Results.NotFound();
            if(current.AccessMode==FormAccessMode.InvitationOnly)return Results.BadRequest(new{error="InvitationOnlyCustomDomain",message="Invitation-only forms use recipient-specific links and cannot use a general custom-domain URL."});
            var saved=await domains.AssignAsync(new(tenant.Current.TenantId,formId,request.CustomHostId,
                request.RowVersion,access.User.UserId),ct);
            return Results.Ok(DistributionResponse(saved,UnprotectPublicationKey(protection,saved,tenant.Current.TenantId)));
        });

        group.MapGet("/{formId:guid}/distribution/qr",async(Guid formId,HttpContext http,[FromQuery]string? origin,
            [FromServices]ITenantContextAccessor tenant,[FromServices]IIdentityResolver identity,
            [FromServices]IFeatureFlagEvaluator features,[FromServices]IFormRepository repository,
            [FromServices]IDataProtectionProvider protection,[FromServices]IAuditTrail audit,CancellationToken ct)=>
        {
            var access=await AuthorizeAsync(tenant,identity,features,manage:false,ct);if(access.User is null)return access.Error!;
            var distribution=await repository.FindDistributionAsync(tenant.Current.TenantId,formId,ct);if(distribution is null)return Results.NotFound();
            if(distribution.AccessMode==FormAccessMode.InvitationOnly)return Results.BadRequest(new{error="InvitationOnlyDistribution",message="Invitation-only forms do not have a general QR code."});
            var key=UnprotectPublicationKey(protection,distribution,tenant.Current.TenantId);
            if(key is null)return Results.Conflict(new{error="PublicationLinkUnavailable",message="Replace the legacy publication link once before downloading its QR code."});
            var path=$"/f/{key}";var publicOrigin=PublicFormOrigin(origin,http);var url=new Uri(publicOrigin,path).AbsoluteUri;
            var svg=QrSvg(url);await audit.AppendAsync(new(Guid.NewGuid(),tenant.Current.TenantId,access.User.UserId,
                AuditAction.FormPublicationQrDownloaded,"FormPublication",distribution.PublicationId.ToString(),true,null,
                new Dictionary<string,string>{{"formId",formId.ToString()}},DateTimeOffset.UtcNow),ct);
            return Results.File(System.Text.Encoding.UTF8.GetBytes(svg),"image/svg+xml",$"form-{formId:N}-qr.svg");
        });

        group.MapPost("/{formId:guid}/templates", async (Guid formId, [FromBody] SaveFormTemplateRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var template = await repository.SaveAsTemplateAsync(new(tenant.Current.TenantId, formId,
                request.TemplateCode, request.Name, request.Description, request.FormRowVersion,
                request.DraftRowVersion, access.User.UserId), ct);
            return Results.Created($"/api/forms/templates/{template.TemplateId}", template);
        });

        group.MapPost("/templates/{templateId:guid}/create-form", async (Guid templateId,
            [FromBody] CreateFormFromTemplateRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var created = await repository.CreateFromTemplateAsync(new(tenant.Current.TenantId, templateId,
                request.FormCode, request.Name, request.Description, access.User.UserId), ct);
            return Results.Created($"/api/forms/{created.FormId}", created);
        });

        group.MapGet("/{formId:guid}/invitations", async (Guid formId,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormInvitationRepository invitations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            return access.User is null ? access.Error! : Results.Ok(await invitations.ListAsync(tenant.Current.TenantId, formId, ct));
        });

        group.MapPost("/{formId:guid}/invitations", async (Guid formId, HttpRequest http,
            [FromBody] CreateFormInvitationRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormInvitationRepository invitations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var token = SecureToken();
            var publicPath = $"/fi/{token}";
            var deliveryUrl=request.SendEmail?$"{http.Scheme}://{http.Host}{publicPath}":null;
            var created = await invitations.CreateAsync(new(tenant.Current.TenantId, formId, request.RecipientEmail,
                request.Prefill, request.SingleUse, request.ExpiresAt, PublicFormCapability.Hash(token),
                access.User.UserId, deliveryUrl), ct);
            return Results.Created($"/api/forms/{formId}/invitations/{created.InvitationId}",
                new { invitation = created, publicPath, emailQueued = request.SendEmail });
        });

        group.MapPost("/{formId:guid}/invitations/{invitationId:guid}/revoke", async (Guid formId, Guid invitationId,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormInvitationRepository invitations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            if (!await invitations.RevokeAsync(
                    tenant.Current.TenantId, formId, invitationId, access.User.UserId, ct))
                return Results.NotFound();
            return Results.NoContent();
        });

        group.MapGet("/submissions", async (Guid? formId, FormSubmissionStatus? status, string? search, int? limit,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormOperationsRepository operations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeSubmissionsAsync(tenant, identity, features, retry: false, ct);
            return access.User is null ? access.Error! : Results.Ok(await operations.ListSubmissionsAsync(
                tenant.Current.TenantId, formId, status, search, limit ?? 200, ct));
        });

        group.MapGet("/submissions/{submissionId:guid}", async (Guid submissionId,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormOperationsRepository operations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeSubmissionsAsync(tenant, identity, features, retry: false, ct);
            if (access.User is null) return access.Error!;
            var submission = await operations.FindSubmissionAsync(tenant.Current.TenantId, submissionId, ct);
            return submission is null ? Results.NotFound() : Results.Ok(submission);
        });

        group.MapPost("/submissions/{submissionId:guid}/retry", async (Guid submissionId,
            [FromBody] FormSubmissionOperationRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormOperationsRepository operations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeSubmissionsAsync(tenant, identity, features, retry: true, ct);
            if (access.User is null) return access.Error!;
            var result = await operations.RetryAsync(tenant.Current.TenantId, submissionId,
                request.RowVersion, request.Note, access.User.UserId, ct);
            return Results.Accepted($"/api/forms/submissions/{submissionId}", result);
        });

        group.MapPost("/submissions/{submissionId:guid}/resolve-committed", async (Guid submissionId,
            [FromBody] FormSubmissionOperationRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormOperationsRepository operations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeSubmissionsAsync(tenant, identity, features, retry: true, ct);
            if (access.User is null) return access.Error!;
            var result = await operations.ResolveCommittedAsync(tenant.Current.TenantId, submissionId,
                request.RowVersion, request.Note, access.User.UserId, ct);
            return Results.Ok(result);
        });

        group.MapGet("/operations/jobs", async (int? limit,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormOperationsRepository operations,
            CancellationToken ct) =>
        {
            var access = await AuthorizeSubmissionsAsync(tenant, identity, features, retry: false, ct);
            return access.User is null ? access.Error! : Results.Ok(await operations.GetProcessingSnapshotAsync(
                tenant.Current.TenantId, limit ?? 200, ct));
        });

        group.MapGet("/{formId:guid}", async (Guid formId, [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity, [FromServices] IFeatureFlagEvaluator features,
            [FromServices] IFormRepository repository, CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            if (access.User is null) return access.Error!;
            var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
            return form is null ? Results.NotFound() : Results.Ok(form);
        });

        group.MapPost("/{formId:guid}/validate", async (Guid formId, [FromBody] ValidateFormRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            if (access.User is null) return access.Error!;
            var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
            if (form is null) return Results.NotFound();
            var definition = request.Definition ?? form.Draft?.Definition;
            return definition is null
                ? Results.BadRequest(new { error = "FormDraftUnavailable", message = "The form does not have a draft to validate." })
                : Results.Ok(FormSchemaRegistry.Validate(definition.Value));
        });

        group.MapPost("/{formId:guid}/preview", async (Guid formId, [FromBody] PreviewFormRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            if (access.User is null) return access.Error!;
            var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
            if (form is null) return Results.NotFound();
            var definition = request.Definition ?? form.Draft?.Definition;
            if (definition is null) return Results.BadRequest(new { error = "FormDraftUnavailable" });
            var validation = FormSchemaRegistry.Validate(definition.Value);
            return !validation.IsValid
                ? Results.BadRequest(new { error = "FormDefinitionInvalid", validation.Issues })
                : Results.Ok(new { validation, states = FormRuleEvaluator.Evaluate(definition.Value, request.Values) });
        });

        group.MapGet("/configuration-options", async (Guid roomId,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IDocumentTypeRepository documentTypes,
            [FromServices] IWorkflowRepository workflows, [FromServices] IRepositoryWorkspaceRepository workspace,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var types = await documentTypes.ListAvailableAsync(tenant.Current.TenantId, roomId, ct);
            var folders = await workspace.ListFolderOptionsAsync(tenant.Current.TenantId, roomId, ct);
            var options = await Task.WhenAll(types.Select(async type => new
            {
                type.DocumentTypeId, type.TypeCode, type.Name, type.Description, type.RowVersion,
                type.NamingPattern, type.AllowMultipleFiles, type.MaximumDocumentSizeBytes,
                Fields = type.Fields.Where(field => !field.IsRetired).OrderBy(field => field.Ordinal),
                Workflows = await workflows.ListDocumentTypeAssignmentsAsync(tenant.Current.TenantId, type.DocumentTypeId, ct)
            }));
            return Results.Ok(new { documentTypes = options, folders });
        });

        group.MapPost("/{formId:guid}/publish-review", async (Guid formId, [FromBody] FormPublishReviewRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            [FromServices] IDocumentTypeRepository documentTypes, [FromServices] IWorkflowRepository workflows,
            [FromServices] IRepositoryWorkspaceRepository workspace, CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
            if (access.User is null) return access.Error!;
            var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
            return form is null ? Results.NotFound() : Results.Ok(await ReviewAsync(form, tenant.Current.TenantId,
                request.SampleValues, documentTypes, workflows, workspace, ct));
        });

        group.MapPost("/{formId:guid}/publish", async (Guid formId, [FromBody] PublishFormRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            [FromServices] IDocumentTypeRepository documentTypes, [FromServices] IWorkflowRepository workflows,
            [FromServices] IRepositoryWorkspaceRepository workspace,
            [FromServices] IDataProtectionProvider protection,
            CancellationToken ct) =>
        {
            var access = await AuthorizePublishAsync(tenant, identity, features, ct);
            if (access.User is null) return access.Error!;
            var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
            if (form?.Draft is null) return Results.NotFound();
            var review = await ReviewAsync(form, tenant.Current.TenantId, request.SampleValues,
                documentTypes, workflows, workspace, ct);
            if (!review.CanPublish) return Results.BadRequest(new { error = "FormPublishValidationFailed", review });
            if (review.Diagnostics.Any(item => item.Severity == "Warning") && !request.WarningsAcknowledged)
                return Results.BadRequest(new { error = "FormPublishWarningsRequireAcknowledgement", review });
            var policy = ReadAccessPolicy(form.Draft.AccessPolicy);
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var hash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
            var published = await repository.PublishAsync(new(tenant.Current.TenantId, formId,
                request.FormRowVersion, request.DraftRowVersion, hash, policy.AccessMode,
                string.IsNullOrWhiteSpace(policy.Slug) ? form.FormCode : policy.Slug, policy.AvailableFrom,
                policy.AvailableUntil, policy.SubmissionLimit, access.User.UserId,
                ProtectPublicationKey(protection,tenant.Current.TenantId,formId,key)), ct);
            return Results.Ok(new { published.Form, published.PublicationId, published.PublicationStatus,
                published.AccessMode, published.Slug, published.AvailableFrom, published.AvailableUntil,
                published.SubmissionLimit, publicationKey = key, publicPath = $"/f/{key}" });
        });

        if (configuration.GetValue<bool>("Storage:Enabled"))
        {
            group.MapGet("/{formId:guid}/pdf-template", async (Guid formId,
                [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
                [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
                CancellationToken ct) =>
            {
                var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
                if (access.User is null) return access.Error!;
                if (await repository.FindAsync(tenant.Current.TenantId, formId, ct) is null) return Results.NotFound();
                var template = await repository.FindPdfTemplateAsync(tenant.Current.TenantId, formId, ct);
                return template is null ? Results.NotFound() : Results.Ok(template);
            });

            group.MapGet("/{formId:guid}/pdf-template/content", async (Guid formId, HttpContext context,
                [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
                [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
                [FromServices] IEncryptedObjectStore objectStore, CancellationToken ct) =>
            {
                var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
                if (access.User is null) return access.Error!;
                var locator = await repository.FindPdfTemplateStorageAsync(tenant.Current.TenantId, formId, ct);
                if (locator is null) return Results.NotFound();
                await using var output = new MemoryStream((int)Math.Min(locator.PlaintextSizeBytes, int.MaxValue));
                await objectStore.CopyToAsync(tenant.Current.TenantId, PdfLocator(locator), output, ct);
                context.Response.Headers.CacheControl = "private, no-store";
                context.Response.Headers.Pragma = "no-cache";
                return Results.File(output.ToArray(), locator.MediaType, locator.OriginalFileName, enableRangeProcessing: false);
            });

            group.MapPut("/{formId:guid}/pdf-template", async (Guid formId, HttpRequest request,
                [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
                [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
                [FromServices] IEncryptedObjectStore objectStore, [FromServices] IFormPdfProcessor processor,
                [FromServices] ILoggerFactory loggerFactory, CancellationToken ct) =>
            {
                const long maximumPdfBytes = 50L * 1024 * 1024;
                var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
                if (access.User is null) return access.Error!;
                var current = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
                if (current?.Draft is null) return Results.NotFound();
                if (!request.HasFormContentType) return Results.BadRequest(new { error = "PdfTemplateMultipartRequired", message = "Upload the PDF template as multipart form data." });
                var submitted = await request.ReadFormAsync(ct);
                var file = submitted.Files.GetFile("file");
                if (file is null || file.Length is <= 0 or > maximumPdfBytes)
                    return Results.BadRequest(new { error = "PdfTemplateSizeInvalid", message = "Choose a PDF between 1 byte and 50 MB." });
                if (!string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "PdfTemplateMediaTypeInvalid", message = "Only PDF templates are supported." });
                if (!long.TryParse(submitted["formRowVersion"], out var formRowVersion) ||
                    !long.TryParse(submitted["draftRowVersion"], out var draftRowVersion))
                    return Results.BadRequest(new { error = "PdfTemplateVersionRequired", message = "Reload the form before uploading the template." });
                await using var content = new MemoryStream((int)file.Length);
                await file.CopyToAsync(content, ct);
                if (content.Length < 5 || !content.GetBuffer().AsSpan(0, 5).SequenceEqual("%PDF-"u8))
                    return Results.BadRequest(new { error = "PdfTemplateInvalid", message = "The uploaded file is not a valid PDF." });
                FormPdfInspection inspection;
                try { content.Position = 0; inspection = processor.Inspect(content); }
                catch (Exception error) when (error is not OperationCanceledException)
                { return Results.BadRequest(new { error = "PdfTemplateInvalid", message = "The PDF could not be opened. It may be damaged or password protected." }); }
                content.Position = 0;
                var objectId = Guid.NewGuid();
                var objectKey = FormPdfObjectKey.Create(tenant.Current.TenantId, formId, current.Draft.FormVersionId, objectId);
                var stored = await objectStore.PutAsync(tenant.Current.TenantId, objectKey, content, ct);
                FormPdfTemplateChange change;
                try
                {
                    var definition = FormPdfDefinition.AttachTemplate(current.Draft.Definition,
                        Path.GetFileName(file.FileName), stored.PlaintextSha256, inspection.PageCount, inspection.SourceFields.Count);
                    change = await repository.SavePdfTemplateAsync(new(tenant.Current.TenantId, formId,
                        current.Draft.FormVersionId, Path.GetFileName(file.FileName), "application/pdf",
                        inspection.PageCount, inspection.SourceFields, definition, stored.ObjectId, stored.StorageId,
                        stored.ObjectKey, stored.PlaintextSizeBytes, stored.CiphertextSizeBytes, stored.PlaintextSha256,
                        stored.EncryptionAlgorithm, stored.EncryptionKeyId, stored.EncryptionChunkSize,
                        objectStore.ProviderType, objectStore.DisplayName, formRowVersion, draftRowVersion,
                        access.User.UserId), ct);
                }
                catch
                {
                    await objectStore.DeleteAsync(tenant.Current.TenantId, objectKey, ct);
                    throw;
                }
                await DeleteReplacedPdfAsync(change.ReplacedObject, tenant.Current.TenantId, objectStore,
                    repository, loggerFactory.CreateLogger("FormPdfTemplates"), ct);
                return Results.Ok(new { form = change.Form, template = change.Template });
            }).DisableAntiforgery();

            group.MapPost("/{formId:guid}/pdf-preview", async (Guid formId, [FromBody] PdfPreviewRequest request,
                [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
                [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
                [FromServices] IEncryptedObjectStore objectStore, [FromServices] IFormPdfProcessor processor,
                [FromServices] IAuditTrail audit, CancellationToken ct) =>
            {
                var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
                if (access.User is null) return access.Error!;
                var form = await repository.FindAsync(tenant.Current.TenantId, formId, ct);
                var locator = await repository.FindPdfTemplateStorageAsync(tenant.Current.TenantId, formId, ct);
                if (form?.Draft is null || locator is null) return Results.NotFound();
                var definition = request.Definition ?? form.Draft.Definition;
                var validation = FormSchemaRegistry.Validate(definition);
                if (!validation.IsValid) return Results.BadRequest(new { error = "FormDefinitionInvalid", validation.Issues });
                await using var template = new MemoryStream((int)Math.Min(locator.PlaintextSizeBytes, int.MaxValue));
                await objectStore.CopyToAsync(tenant.Current.TenantId, PdfLocator(locator), template, ct);
                template.Position = 0;
                await using var output = new MemoryStream();
                await processor.RenderCompletedAsync(template, definition, request.Values,
                    new(request.Reference?.Trim() is { Length: > 0 } reference ? reference : "PREVIEW",
                        request.SubmittedAt ?? DateTimeOffset.UtcNow, form.Draft.VersionNumber.ToString(),
                        FormDefinitionValidator.Hash(definition), request.SupportingFileNames ?? []), output, ct);
                await AuditAsync(audit, AuditAction.FormPdfPreviewRendered, form, access.User.UserId, ct);
                return Results.File(output.ToArray(), "application/pdf", $"{form.FormCode}-preview.pdf");
            });
        }

        group.MapPost("", async ([FromBody] CreateFormRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var created = await repository.CreateAsync(new CreateFormCommand(tenant.Current.TenantId,
                request.FormCode, request.Name, request.Description, request.StartMode, access.User.UserId), ct);
            return Results.Created($"/api/forms/{created.FormId}", created);
        });

        group.MapPatch("/{formId:guid}/draft", async (Guid formId, [FromBody] SaveFormDraftRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var saved = await repository.SaveDraftAsync(new SaveFormDraftCommand(tenant.Current.TenantId, formId,
                request.Name, request.Description, request.SchemaVersion, request.Definition,
                request.Mapping, request.AccessPolicy, request.FormRowVersion, request.DraftRowVersion,
                access.User.UserId, request.RoomId, request.BaseFolderId, request.DocumentTypeId,
                request.DocumentTypeRowVersion, request.WorkflowId, request.WorkflowVersion,
                request.DestinationPattern), ct);
            return Results.Ok(saved);
        });

        group.MapPost("/{formId:guid}/duplicate", async (Guid formId, [FromBody] DuplicateFormRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var duplicate = await repository.DuplicateAsync(new DuplicateFormCommand(tenant.Current.TenantId,
                formId, request.FormCode, request.Name, request.Description, access.User.UserId), ct);
            return Results.Created($"/api/forms/{duplicate.FormId}", duplicate);
        });

        group.MapPost("/{formId:guid}/archive", async (Guid formId, [FromBody] FormRowVersionRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IFeatureFlagEvaluator features, [FromServices] IFormRepository repository,
            CancellationToken ct) =>
        {
            var access = await AuthorizeAsync(tenant, identity, features, manage: true, ct);
            if (access.User is null) return access.Error!;
            var archived = await repository.ArchiveAsync(new ArchiveFormCommand(tenant.Current.TenantId,
                formId, request.RowVersion, access.User.UserId), ct);
            return Results.Ok(archived);
        });
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> AuthorizeAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, IFeatureFlagEvaluator features,
        bool manage, CancellationToken ct)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
        if (user is null) return (null, Results.Unauthorized());
        if (manage ? !user.CanManageForms() : !user.CanViewForms())
            return (null, Results.Json(new { error = "FormsAccessDenied", message = "You do not have permission to access Forms." }, statusCode: 403));
        var feature = await features.IsEnabledAsync(FormPermissions.FeatureCode, ct);
        if (!feature.IsEnabled)
            return (null, Results.Json(new { error = "FormsNotEntitled", message = feature.Reason }, statusCode: 403));
        return (user, null);
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> AuthorizeSubmissionsAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, IFeatureFlagEvaluator features,
        bool retry, CancellationToken ct)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
        if (user is null) return (null, Results.Unauthorized());
        if (retry ? !user.CanRetryFormSubmissions() : !user.CanViewFormSubmissions())
            return (null, Results.Json(new { error = "FormSubmissionsAccessDenied",
                message = "You do not have permission to access form submissions." }, statusCode: 403));
        var feature = await features.IsEnabledAsync(FormPermissions.FeatureCode, ct);
        return feature.IsEnabled ? (user, null) : (null, Results.Json(new
            { error = "FormsNotEntitled", message = feature.Reason }, statusCode: 403));
    }

    private static ValueTask AuditAsync(IAuditTrail audit, string action, FormDefinition form,
        string userId, CancellationToken ct, IReadOnlyDictionary<string, string>? extra = null)
    {
        var details = new Dictionary<string, string>
        {
            ["formCode"] = form.FormCode,
            ["status"] = form.Status.ToString(),
            ["rowVersion"] = form.RowVersion.ToString()
        };
        if (extra is not null) foreach (var pair in extra) details[pair.Key] = pair.Value;
        return audit.AppendAsync(new AuditEvent(Guid.NewGuid(), form.TenantId, userId, action,
            "Form", form.FormId.ToString(), true, null, details, DateTimeOffset.UtcNow), ct);
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> AuthorizePublishAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, IFeatureFlagEvaluator features, CancellationToken ct)
    {
        var access = await AuthorizeAsync(tenant, identity, features, manage: false, ct);
        if (access.User is null) return access;
        return access.User.CanPublishForms() ? access : (null, Results.Json(new
        { error = "FormsPublishDenied", message = "You do not have permission to publish forms." }, statusCode: 403));
    }

    private static async ValueTask<FormPublishReview> ReviewAsync(FormDefinition form, string tenantId,
        JsonElement sampleValues, IDocumentTypeRepository documentTypes, IWorkflowRepository workflows,
        IRepositoryWorkspaceRepository workspace, CancellationToken ct)
    {
        var draft = form.Draft;
        DocumentTypeDefinition? type = draft?.DocumentTypeId is Guid typeId
            ? await documentTypes.FindAsync(tenantId, typeId, ct) : null;
        RepositoryFolderRecord? folder = draft?.RoomId is Guid roomId && draft.BaseFolderId is Guid folderId
            ? await workspace.FindFolderAsync(tenantId, roomId, folderId, ct) : null;
        var assignments = type is null ? [] : await workflows.ListDocumentTypeAssignmentsAsync(tenantId, type.DocumentTypeId, ct);
        var folderPath = folder is null || draft?.RoomId is null ? null
            : (await workspace.ListFolderOptionsAsync(tenantId, draft.RoomId.Value, ct))
                .FirstOrDefault(item => item.FolderId == folder.FolderId)?.Path;
        return FormPublicationValidator.Review(form, type, folder, assignments, sampleValues, null, folderPath);
    }

    private static (FormAccessMode AccessMode, string? Slug, DateTimeOffset? AvailableFrom,
        DateTimeOffset? AvailableUntil, long? SubmissionLimit) ReadAccessPolicy(JsonElement value)
    {
        var mode = value.TryGetProperty("accessMode", out var access) && Enum.TryParse<FormAccessMode>(access.GetString(), out var parsed)
            ? parsed : FormAccessMode.Public;
        string? Text(string name) => value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
        DateTimeOffset? Date(string name) => DateTimeOffset.TryParse(Text(name), out var date) ? date : null;
        long? limit = value.TryGetProperty("submissionLimit", out var count) && count.TryGetInt64(out var number) ? number : null;
        return (mode, Text("slug"), Date("availableFrom"), Date("availableUntil"), limit);
    }

    private static ArtifactStorageLocator PdfLocator(FormPdfTemplateStorageLocator value) => new(
        value.ObjectId, value.TenantId, value.StorageId, value.ObjectKey, value.EncryptionKeyId,
        value.MediaType, value.OriginalFileName, value.PlaintextSizeBytes, value.PlaintextSha256);

    private static async ValueTask DeleteReplacedBrandLogoAsync(FormBrandLogoLocator? replaced,string tenantId,
        IEncryptedObjectStore objectStore,IFormBrandingRepository repository,ILogger logger,CancellationToken ct)
    {
        if(replaced is null)return;
        try { await objectStore.DeleteAsync(tenantId,replaced.ObjectKey,ct);await repository.MarkLogoObjectDeletedAsync(tenantId,replaced.ObjectId,ct); }
        catch(Exception error){logger.LogWarning(error,"Replaced form brand logo object {ObjectId} remains queued for reconciliation.",replaced.ObjectId);}
    }

    private static async ValueTask DeleteReplacedPdfAsync(FormPdfTemplateStorageLocator? replaced,
        string tenantId, IEncryptedObjectStore objectStore, IFormRepository repository, ILogger logger, CancellationToken ct)
    {
        if (replaced is null) return;
        try
        {
            await objectStore.DeleteAsync(tenantId, replaced.ObjectKey, ct);
            await repository.MarkPdfTemplateObjectDeletedAsync(tenantId, replaced.ObjectId, ct);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Replaced form PDF object {ObjectId} remains queued for reconciliation.", replaced.ObjectId);
        }
    }

    private static string ProtectPublicationKey(IDataProtectionProvider protection,string tenantId,Guid formId,string key)=>
        protection.CreateProtector("Contentverse.Forms.PublicationKey.v1").Protect($"{tenantId}\n{formId:N}\n{key}");

    private static string? UnprotectPublicationKey(IDataProtectionProvider protection,FormPublicationDistribution value,string tenantId)
    {
        if(string.IsNullOrWhiteSpace(value.PublicationKeyProtected))return null;
        try
        {
            var parts=protection.CreateProtector("Contentverse.Forms.PublicationKey.v1").Unprotect(value.PublicationKeyProtected).Split('\n');
            return parts.Length==3&&parts[0]==tenantId&&parts[1]==value.FormId.ToString("N")&&parts[2].Length is >=32 and <=100?parts[2]:null;
        }
        catch(CryptographicException){return null;}
    }

    private static object DistributionResponse(FormPublicationDistribution value,string? key)=>new
    {
        value.PublicationId,value.Status,value.AccessMode,value.Slug,value.AvailableFrom,value.AvailableUntil,
        value.SubmissionLimit,value.LinkRotatedAt,value.RowVersion,value.UpdatedAt,value.EmbedOrigins,value.CustomHostId,linkAvailable=key is not null,
        publicPath=key is null?null:$"/f/{key}"
    };

    private static string QrSvg(string payload)
    {
        var matrix=new MultiFormatWriter().encode(payload,BarcodeFormat.QR_CODE,360,360,new Dictionary<EncodeHintType,object>
        { [EncodeHintType.CHARACTER_SET]="UTF-8",[EncodeHintType.MARGIN]=2 });
        var path=new System.Text.StringBuilder(matrix.Width*matrix.Height/4);
        for(var y=0;y<matrix.Height;y++)for(var x=0;x<matrix.Width;x++)if(matrix[x,y])path.Append('M').Append(x).Append(' ').Append(y).Append("h1v1h-1z");
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {matrix.Width} {matrix.Height}\" role=\"img\" aria-label=\"Public form QR code\"><rect width=\"100%\" height=\"100%\" fill=\"white\"/><path d=\"{path}\" fill=\"black\"/></svg>";
    }

    private static Uri PublicFormOrigin(string? requested,HttpContext http)
    {
        var fallback=new Uri($"{http.Request.Scheme}://{http.Request.Host}/");
        if(string.IsNullOrWhiteSpace(requested)||!Uri.TryCreate(requested,UriKind.Absolute,out var value))return fallback;
        if(value.Scheme is not ("https" or "http")||!string.IsNullOrEmpty(value.UserInfo)||value.AbsolutePath!="/"||!string.IsNullOrEmpty(value.Query)||!string.IsNullOrEmpty(value.Fragment))return fallback;
        return value;
    }

    private static string SecureToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal sealed record CreateFormRequest(string FormCode, string Name, string? Description, FormStartMode StartMode);
    internal sealed record RotatePublicationLinkRequest(long RowVersion);
    internal sealed record SaveEmbedOriginsRequest(IReadOnlyList<string> Origins,long RowVersion);
    internal sealed record CreateCustomHostRequest(string Hostname,string ContentverseOrigin);
    internal sealed record CustomHostVersionRequest(long RowVersion);
    internal sealed record AssignCustomHostRequest(Guid? CustomHostId,long RowVersion);
    internal sealed record SaveFormBrandProfileRequest(string ProfileName,string OrganizationName,string PrimaryColor,
        string? SupportText,string? SupportUrl,long RowVersion);
    internal sealed record SaveFormTemplateRequest(string TemplateCode, string Name, string? Description,
        long FormRowVersion, long DraftRowVersion);
    internal sealed record CreateFormFromTemplateRequest(string FormCode, string Name, string? Description);
    internal sealed record CreateFormInvitationRequest(string RecipientEmail, JsonElement Prefill,
        bool SingleUse, DateTimeOffset ExpiresAt, bool SendEmail);
    internal sealed record SaveFormDraftRequest(string Name, string? Description, string SchemaVersion,
        JsonElement Definition, JsonElement Mapping, JsonElement AccessPolicy, long FormRowVersion, long DraftRowVersion,
        Guid? RoomId, Guid? BaseFolderId, Guid? DocumentTypeId, long? DocumentTypeRowVersion,
        Guid? WorkflowId, int? WorkflowVersion, string? DestinationPattern);
    internal sealed record DuplicateFormRequest(string FormCode, string Name, string? Description);
    internal sealed record FormRowVersionRequest(long RowVersion);
    internal sealed record FormSubmissionOperationRequest(long RowVersion, string? Note);
    internal sealed record ValidateFormRequest(JsonElement? Definition);
    internal sealed record PreviewFormRequest(JsonElement? Definition, JsonElement Values);
    internal sealed record PdfPreviewRequest(JsonElement? Definition, JsonElement Values, string? Reference,
        DateTimeOffset? SubmittedAt, IReadOnlyList<string>? SupportingFileNames);
    internal sealed record FormPublishReviewRequest(JsonElement SampleValues);
    internal sealed record PublishFormRequest(long FormRowVersion, long DraftRowVersion, JsonElement SampleValues,
        bool WarningsAcknowledged);
}
