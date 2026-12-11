using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Contentverse.Api;

internal static class PublicFormEndpoints
{
    private const long MaximumUploadBytes = 25L * 1024 * 1024;
    private const int UploadChunkBytes = 4 * 1024 * 1024;
    private static readonly HashSet<string> AllowedMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    { "application/pdf", "image/jpeg", "image/png", "image/tiff", "text/plain",
      "application/msword", "application/vnd.openxmlformats-officedocument.wordprocessingml.document" };

    public static void MapPublicFormEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/public/forms").RequireRateLimiting(FormPublicRateLimiting.PolicyName);
        group.MapGet("/invitations/{token}", async (string token,
            [FromServices] IFormInvitationRepository invitations,
            [FromServices] IFormBrandingRepository branding,
            [FromServices] IConfiguration configuration, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length is < 32 or > 100) return Unavailable();
            var invitation = await invitations.FindPublicAsync(Hash(token), ct);
            if (invitation is null || !IsActive(invitation.Publication)) return Unavailable();
            var completion = CompletionPolicy(invitation.Publication.AccessPolicy);
            var brand = await PublicBrandAsync(invitation.Publication.TenantId,invitation.Publication.PublicationId,
                $"/api/public/forms/invitations/{token}/brand-logo", branding, ct);
            return Results.Ok(new
            {
                invitation.Publication.PublicationId, invitation.Publication.FormVersionId,
                invitation.Publication.Name, invitation.Publication.Description,
                invitation.Publication.AccessMode, invitation.Publication.Definition,
                invitation.Publication.AvailableUntil, invitation.Publication.SubmissionLimit,
                confirmationTitle = completion.Title, confirmationMessage = completion.Message,
                receiptEmailEnabled = completion.ReceiptEnabled, captchaRequired = false,
                invitation = true, recipientEmail = MaskEmail(invitation.RecipientEmail),
                invitationExpiresAt = invitation.ExpiresAt, brand
            });
        });

        group.MapGet("/invitations/{token}/brand-logo", async (string token,
            [FromServices] IFormInvitationRepository invitations,[FromServices] IFormBrandingRepository branding,
            [FromServices] IEncryptedObjectStore store,CancellationToken ct) =>
        {
            var invitation=await invitations.FindPublicAsync(Hash(token),ct);
            return invitation is null||!IsActive(invitation.Publication)
                ? Unavailable() : await BrandLogoAsync(invitation.Publication.TenantId,invitation.Publication.PublicationId,branding,store,ct);
        });

        group.MapPost("/invitations/{token}/verification", async (string token, HttpContext http,
            [FromBody] InvitationVerificationRequest request,
            [FromServices] IFormInvitationRepository invitations, [FromServices] IPublicFormRepository repository,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length is < 32 or > 100) return Unavailable();
            var invitation=await invitations.FindPublicAsync(Hash(token),ct);
            if(invitation is null||!IsActive(invitation.Publication))return Unavailable();
            var address=http.Connection.RemoteIpAddress?.ToString()??"unknown";
            if(!await repository.TryAcquireRateLimitAsync(Hash($"form-invite-otp:{invitation.InvitationId}:{address}"),5,TimeSpan.FromMinutes(15),ct))
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var challengeId=Guid.NewGuid();var code=RandomNumberGenerator.GetInt32(100000,1000000).ToString();
            await repository.CreateVerificationChallengeAsync(new(
                new(challengeId,invitation.Publication.TenantId,invitation.Publication.PublicationId,
                    invitation.RecipientEmail,OtpHash(challengeId,code),0,DateTimeOffset.UtcNow.AddMinutes(10),null),
                code,invitation.Publication.Name,FormVerificationDeliveryKind.Invitation),ct);
            return Results.Accepted(value:new{challengeId,expiresInSeconds=600});
        });

        group.MapPost("/invitations/{token}/verification/complete", async (string token,
            [FromBody] CompleteVerificationRequest request,[FromServices] IFormInvitationRepository invitations,
            [FromServices] IPublicFormRepository repository,CancellationToken ct)=>
        {
            if(string.IsNullOrWhiteSpace(token)||token.Length is <32 or >100)return Unavailable();
            var invitation=await invitations.FindPublicAsync(Hash(token),ct);if(invitation is null)return Unavailable();
            var challenge=await repository.FindVerificationChallengeAsync(invitation.Publication.TenantId,
                invitation.Publication.PublicationId,request.ChallengeId,ct);
            if(challenge is null||!string.Equals(challenge.Email,invitation.RecipientEmail,StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new{error="VerificationExpired",message="Request a new verification code."});
            var code=NormalizeOtp(request.Code);
            if(code is null||!PublicFormCapability.Matches(challenge.CodeHash,OtpHash(request.ChallengeId,code)))
            {await repository.RecordVerificationFailureAsync(new(invitation.Publication.TenantId,
                invitation.Publication.PublicationId,request.ChallengeId,FormVerificationDeliveryKind.Invitation),ct);
                return Results.BadRequest(new{error="VerificationFailed",message="The verification code is incorrect."});}
            var capability=Token();
            await repository.CompleteVerificationAsync(new(invitation.Publication.TenantId,
                invitation.Publication.PublicationId,request.ChallengeId,Hash(capability),invitation.RecipientEmail,
                DateTimeOffset.UtcNow.AddMinutes(30),FormVerificationDeliveryKind.Invitation),ct);
            return Results.Ok(new{verificationToken=capability,expiresInSeconds=1800});
        });

        group.MapPost("/invitations/{token}/submissions", async (string token,
            [FromBody] StartSubmissionRequest request,[FromServices] IFormInvitationRepository invitations,
            [FromServices] IPublicFormRepository repository,CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length is < 32 or > 100) return Unavailable();
            var invitation=await invitations.FindPublicAsync(Hash(token),ct);if(invitation is null)return Unavailable();
            if(string.IsNullOrWhiteSpace(request.VerificationToken)||request.VerificationToken.Length is < 32 or > 100)
                return Results.Json(new{error="VerificationRequired",message="Verify the invited email before continuing."},statusCode:403);
            var mutationKey=Token(); var accessKey=Token(); var now=DateTimeOffset.UtcNow;
            StartInvitedSubmissionResult result;
            try{result=await invitations.StartSubmissionAsync(new(Hash(token),Hash(accessKey),Hash(mutationKey),Hash(request.VerificationToken),
                now.AddHours(24),now.AddHours(24)),ct);}
            catch(FormValidationException error) when(error.Code=="VerificationRequired")
            {return Results.Json(new{error="VerificationRequired",message="Verify the invited email before continuing."},statusCode:403);}
            return Results.Created($"/api/public/forms/{accessKey}/submissions/{result.Submission.SubmissionId}",
                new { submission=result.Submission, mutationKey, accessKey });
        });

        group.MapGet("/{key}", async (string key, [FromServices] IPublicFormRepository repository,
            [FromServices] IFormBrandingRepository branding,
            [FromServices] IConfiguration configuration, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct);
            if (publication is null) return Unavailable();
            var completion = CompletionPolicy(publication.AccessPolicy);
            var captchaRequired = configuration.GetValue<bool>("Forms:Public:CaptchaRequired");
            var captchaProvider = captchaRequired ? configuration["Forms:Public:Captcha:Provider"] : null;
            var captchaSiteKey = captchaRequired && string.Equals(captchaProvider, "CloudflareTurnstile", StringComparison.OrdinalIgnoreCase)
                ? configuration["Forms:Public:Captcha:SiteKey"]
                : null;
            var brand=await PublicBrandAsync(publication.TenantId,publication.PublicationId,$"/api/public/forms/{key}/brand-logo",branding,ct);
            return Results.Ok(new PublicFormBootstrap(publication.PublicationId,
                publication.FormVersionId, publication.Name, publication.Description, publication.AccessMode,
                publication.Definition, publication.AvailableUntil, publication.SubmissionLimit,
                completion.Title, completion.Message, completion.ReceiptEnabled,
                captchaRequired, captchaProvider, captchaSiteKey, brand));
        });

        group.MapGet("/{key}/embed",async(string key,HttpContext http,[FromQuery]string formOrigin,
            [FromServices]IPublicFormRepository repository,CancellationToken ct)=>
        {
            var publication=await ActivePublication(key,repository,ct);if(publication is null)return Unavailable();
            if(publication.AccessMode==FormAccessMode.InvitationOnly||publication.EmbedOrigins.Count==0)
                return Results.Json(new{error="EmbeddingUnavailable",message="Embedding is not enabled for this form."},statusCode:403);
            var hostingOrigin=FormEmbedPolicy.NormalizeOrigins([formOrigin]).Single();
            var ancestors=string.Join(' ',publication.EmbedOrigins);
            http.Response.Headers.ContentSecurityPolicy=$"default-src 'none'; frame-ancestors {ancestors}; frame-src {hostingOrigin}; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            http.Response.Headers["Permissions-Policy"]="camera=(), microphone=(), geolocation=(), payment=()";
            var source=$"{hostingOrigin}/f/{Uri.EscapeDataString(key)}?embedded=1";
            var title=WebUtility.HtmlEncode(publication.Name);var safeSource=WebUtility.HtmlEncode(source);
            var html=$$"""
                <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>{{title}}</title><style>html,body{height:100%;margin:0;background:#f8fafc}iframe{display:block;width:100%;height:100%;min-height:680px;border:0;background:white}</style></head>
                <body><iframe src="{{safeSource}}" title="{{title}}" loading="eager" referrerpolicy="no-referrer"
                sandbox="allow-forms allow-scripts allow-same-origin allow-downloads allow-popups"></iframe></body></html>
                """;
            return Results.Content(html,"text/html; charset=utf-8");
        });

        group.MapGet("/{key}/brand-logo",async(string key,[FromServices]IPublicFormRepository repository,
            [FromServices]IFormBrandingRepository branding,[FromServices]IEncryptedObjectStore store,CancellationToken ct)=>
        {
            var publication=await ActivePublication(key,repository,ct);
            return publication is null?Unavailable():await BrandLogoAsync(publication.TenantId,publication.PublicationId,branding,store,ct);
        });

        group.MapPost("/{key}/verification", async (string key, HttpContext http, [FromBody] StartVerificationRequest request,
            [FromServices] IPublicFormRepository repository,
            [FromServices] IConfiguration configuration, [FromServices] IFormCaptchaVerifier captcha, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct);
            if (publication is null) return Unavailable();
            if (publication.AccessMode != FormAccessMode.VerifiedEmail)
                return Results.BadRequest(new { error = "VerificationNotRequired" });
            var normalized=(request.Email??string.Empty).Trim().ToLowerInvariant();
            if(normalized.Length is <3 or >320||!System.Net.Mail.MailAddress.TryCreate(normalized,out var parsed)||
               !string.Equals(parsed.Address,normalized,StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "EmailInvalid", message = "Enter a valid email address." });
            var address = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var captchaError = await VerifyCaptchaAsync(configuration, captcha, request.CaptchaToken, address, ct);
            if (captchaError is not null) return captchaError;
            var rateKey = Hash($"form-otp:{publication.PublicationId}:{address}");
            if (!await repository.TryAcquireRateLimitAsync(rateKey, 5, TimeSpan.FromMinutes(15), ct))
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var challengeId = Guid.NewGuid();
            var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            await repository.CreateVerificationChallengeAsync(new(
                new(challengeId, publication.TenantId, publication.PublicationId, normalized,
                    OtpHash(challengeId, code), 0, DateTimeOffset.UtcNow.AddMinutes(10), null),
                code, publication.Name, FormVerificationDeliveryKind.VerifiedEmail), ct);
            return Results.Accepted(value: new { challengeId, expiresInSeconds = 600 });
        });

        group.MapPost("/{key}/verification/complete", async (string key, [FromBody] CompleteVerificationRequest request,
            [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct);
            if (publication is null) return Unavailable();
            var challenge=await repository.FindVerificationChallengeAsync(publication.TenantId,
                publication.PublicationId,request.ChallengeId,ct);
            if (challenge is null)
                return Results.BadRequest(new { error = "VerificationExpired", message = "Request a new verification code." });
            var code=NormalizeOtp(request.Code);
            if(code is null||!PublicFormCapability.Matches(challenge.CodeHash,OtpHash(request.ChallengeId,code)))
            {
                await repository.RecordVerificationFailureAsync(new(publication.TenantId,publication.PublicationId,
                    request.ChallengeId,FormVerificationDeliveryKind.VerifiedEmail),ct);
                return Results.BadRequest(new { error = "VerificationFailed", message = "The verification code is incorrect." });
            }
            var capability = Token();
            await repository.CompleteVerificationAsync(new(publication.TenantId,publication.PublicationId,
                request.ChallengeId,Hash(capability),null,DateTimeOffset.UtcNow.AddMinutes(30),
                FormVerificationDeliveryKind.VerifiedEmail),ct);
            return Results.Ok(new { verificationToken = capability, expiresInSeconds = 1800 });
        });

        group.MapPost("/{key}/submissions", async (string key, HttpContext http, [FromBody] StartSubmissionRequest request,
            [FromServices] IPublicFormRepository repository, [FromServices] IConfiguration configuration,
            [FromServices] IFormCaptchaVerifier captcha, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct);
            if (publication is null) return Unavailable();
            string? verificationCapabilityHash = null;
            if (publication.AccessMode == FormAccessMode.Public)
            {
                var captchaError = await VerifyCaptchaAsync(configuration, captcha, request.CaptchaToken,
                    http.Connection.RemoteIpAddress?.ToString(), ct);
                if (captchaError is not null) return captchaError;
            }
            if (publication.AccessMode == FormAccessMode.VerifiedEmail)
            {
                if (string.IsNullOrWhiteSpace(request.VerificationToken) || request.VerificationToken.Length is < 32 or > 100)
                    return Results.Json(new { error = "VerificationRequired", message = "Verify your email before continuing." }, statusCode: 403);
                verificationCapabilityHash = Hash(request.VerificationToken);
            }
            if (publication.AccessMode == FormAccessMode.InvitationOnly)
                return Results.Json(new { error = "InvitationRequired", message = "Use the invitation link provided by the organization." }, statusCode: 403);
            var mutationKey = Token();
            FormSubmissionDraft draft;
            try{draft=await repository.CreateSubmissionAsync(new(publication.TenantId,publication.PublicationId,
                publication.FormVersionId,Hash(mutationKey),verificationCapabilityHash,DateTimeOffset.UtcNow.AddHours(24)),ct);}
            catch(FormValidationException error) when(error.Code=="VerificationRequired")
            {return Results.Json(new{error="VerificationRequired",message="Verify your email before continuing."},statusCode:403);}
            return Results.Created($"/api/public/forms/{key}/submissions/{draft.SubmissionId}", new { submission = draft, mutationKey });
        });

        group.MapPut("/{key}/submissions/{submissionId:guid}/answers", async (string key, Guid submissionId,
            HttpRequest http, [FromBody] SaveAnswersRequest request, [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            if (request.Answers.ValueKind != JsonValueKind.Object) return Results.BadRequest(new { error = "AnswersInvalid" });
            var answerError = ValidateAnswers(publication.Definition, request.Answers, false);
            if (answerError is not null) return Results.BadRequest(new { error = "AnswersInvalid", message = answerError });
            return Results.Ok(await repository.SaveAnswersAsync(publication.TenantId,publication.PublicationId,
                submissionId,mutationHash,request.Answers,ct));
        });

        group.MapPost("/{key}/submissions/{submissionId:guid}/uploads/start", async (string key, Guid submissionId,
            [FromBody] StartUploadRequest request, [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            var submission=await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                submissionId,mutationHash,ct);if(submission is null)return Results.NotFound();
            var policy = UploadPolicy(publication.Definition, request.FieldKey);
            if (policy is null) return Results.BadRequest(new { error = "UploadFieldInvalid", message = "The upload field is not part of this published form." });
            var maximumBytes = Math.Min(MaximumUploadBytes, policy.Value.MaximumBytes);
            if (request.SizeBytes is <= 0 || request.SizeBytes > maximumBytes) return Results.Json(new { error = "UploadSizeInvalid", message = $"Choose a file up to {maximumBytes / 1024 / 1024} MB." }, statusCode: 413);
            if (!AllowedMediaTypes.Contains(request.MediaType) || (policy.Value.AllowedTypes.Count > 0 && !policy.Value.AllowedTypes.Contains(request.MediaType))) return Results.BadRequest(new { error = "UploadTypeRejected", message = "This file type is not allowed." });
            if (await repository.CountUploadsAsync(publication.TenantId,submissionId,request.FieldKey,ct) >= policy.Value.MaximumFiles) return Results.BadRequest(new { error = "UploadCountExceeded", message = "This field already has the maximum number of files." });
            var upload = await repository.CreateUploadAsync(new(publication.TenantId, submissionId, request.FieldKey,
                Path.GetFileName(request.FileName), request.MediaType, request.SizeBytes, policy.Value.MaximumFiles), ct);
            return Results.Created($"{basePath(key, submissionId)}/uploads/{upload.UploadId}", new { upload, chunkSizeBytes = UploadChunkBytes });
        });

        group.MapPut("/{key}/submissions/{submissionId:guid}/uploads/{uploadId:guid}/chunks/{offset:long}", async (
            string key, Guid submissionId, Guid uploadId, long offset, HttpRequest request,
            [FromServices] IPublicFormRepository repository, [FromServices] IEncryptedObjectStore store, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = MutationHash(request); if (mutationHash is null) return Results.Unauthorized();
            if(await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                   submissionId,mutationHash,ct) is null)return Results.NotFound();
            var upload = await repository.FindUploadAsync(publication.TenantId, submissionId, uploadId, ct); if (upload is null) return Results.NotFound();
            if (request.ContentLength is null or <= 0 || request.ContentLength > UploadChunkBytes || request.ContentLength > int.MaxValue)
                return Results.Json(new { error = "UploadChunkSizeInvalid", message = "Each chunk must be between 1 byte and 4 MB." }, statusCode: 413);
            var chunkId = Guid.NewGuid(); var objectKey = $"forms/staging/{publication.TenantId}/{submissionId:N}/{uploadId:N}/chunks/{chunkId:N}";
            var stored = await store.PutAsync(publication.TenantId, objectKey, request.Body, ct);
            AppendFormUploadChunkResult appended;
            try { appended = await repository.AppendUploadChunkAsync(new(publication.TenantId, submissionId, uploadId,
                chunkId, offset, checked((int)stored.PlaintextSizeBytes), stored.StorageId, stored.ObjectKey,
                stored.EncryptionKeyId, stored.CiphertextSizeBytes, stored.PlaintextSha256), ct); }
            catch { await store.DeleteAsync(publication.TenantId, objectKey, CancellationToken.None); throw; }
            if (appended.AlreadyExisted) await store.DeleteAsync(publication.TenantId, objectKey, CancellationToken.None);
            return Results.Ok(new { upload = appended.Upload, appended.AlreadyExisted, nextOffset = appended.Upload.ReceivedSizeBytes });
        }).DisableAntiforgery();

        group.MapPost("/{key}/submissions/{submissionId:guid}/uploads/{uploadId:guid}/complete", async (
            string key, Guid submissionId, Guid uploadId, [FromBody] CompleteUploadRequest request,
            [FromServices] IPublicFormRepository repository, [FromServices] IEncryptedObjectStore store, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            if(await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                   submissionId,mutationHash,ct) is null)return Results.NotFound();
            var upload = await repository.FindUploadAsync(publication.TenantId, submissionId, uploadId, ct); if (upload is null) return Results.NotFound();
            if (upload.Status is FormUploadStatus.Quarantined or FormUploadStatus.Ready)
            {
                var retainedChunks=await repository.ListUploadChunksAsync(publication.TenantId,uploadId,ct);
                foreach(var retained in retainedChunks)await store.DeleteAsync(publication.TenantId,retained.ObjectKey,ct);
                await repository.DeleteUploadChunksAsync(publication.TenantId,uploadId,ct);
                return Results.Ok(upload);
            }
            if (upload.ReceivedSizeBytes != upload.DeclaredSizeBytes) return Results.BadRequest(new { error = "UploadIncomplete", expectedOffset = upload.ReceivedSizeBytes });
            var chunks = await repository.ListUploadChunksAsync(publication.TenantId, uploadId, ct);
            await using var assembled = new MemoryStream(checked((int)upload.DeclaredSizeBytes)); long expectedOffset = 0;
            foreach (var chunk in chunks)
            {
                if (chunk.ByteOffset != expectedOffset || chunk.StorageId != store.StorageId) return Results.BadRequest(new { error = "UploadChunkSequenceInvalid" });
                await store.CopyToAsync(publication.TenantId, new ArtifactStorageLocator(chunk.ChunkId, publication.TenantId,
                    chunk.StorageId, chunk.ObjectKey, chunk.EncryptionKeyId, upload.MediaType, upload.FileName,
                    chunk.LengthBytes, chunk.Sha256), assembled, ct); expectedOffset += chunk.LengthBytes;
            }
            if (expectedOffset != upload.DeclaredSizeBytes) return Results.BadRequest(new { error = "UploadChunkSequenceInvalid" });
            assembled.Position = 0; var signature = new byte[Math.Min(8, (int)assembled.Length)]; _ = await assembled.ReadAsync(signature, ct); assembled.Position = 0;
            if (!MediaLooksValid(upload.MediaType, signature)) return Results.BadRequest(new { error = "UploadContentMismatch", message = "The file content does not match its declared type." });
            // Encrypted object storage derives the object ID from the final path segment,
            // so the completed upload must end with a GUID rather than a label such as
            // "content". Keep it under a dedicated directory to distinguish it from chunks.
            var finalKey = $"forms/staging/{publication.TenantId}/{submissionId:N}/{uploadId:N}/content/{uploadId:N}";
            var stored = await store.PutAsync(publication.TenantId, finalKey, assembled, ct);
            try { upload = await repository.CommitUploadAsync(new(publication.TenantId, submissionId, uploadId,
                stored.ObjectId, stored.StorageId, stored.ObjectKey, stored.EncryptionKeyId,
                stored.PlaintextSizeBytes, stored.PlaintextSha256, upload.MediaType), ct); }
            catch { await store.DeleteAsync(publication.TenantId, finalKey, CancellationToken.None); throw; }
            foreach (var chunk in chunks) await store.DeleteAsync(publication.TenantId, chunk.ObjectKey, CancellationToken.None);
            await repository.DeleteUploadChunksAsync(publication.TenantId, uploadId, ct);
            return Results.Ok(upload);
        });

        group.MapPost("/{key}/submissions/{submissionId:guid}/uploads/{uploadId:guid}/status", async (
            string key, Guid submissionId, Guid uploadId, [FromBody] UploadCapabilityRequest request,
            [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            if(await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                   submissionId,mutationHash,ct) is null)return Results.NotFound();
            var upload = await repository.FindUploadAsync(publication.TenantId, submissionId, uploadId, ct);
            return upload is null ? Results.NotFound() : Results.Ok(upload);
        });

        group.MapPost("/{key}/submissions/{submissionId:guid}/uploads/{uploadId:guid}/cancel", async (
            string key, Guid submissionId, Guid uploadId, [FromBody] UploadCapabilityRequest request,
            [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            if(await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                   submissionId,mutationHash,ct) is null)return Results.NotFound();
            var cancelled = await repository.CancelUploadAsync(publication.TenantId, submissionId, uploadId, ct);
            return cancelled is null ? Results.Conflict(new { error = "UploadCannotBeCancelled" }) : Results.Accepted();
        });

        group.MapPost("/{key}/submissions/{submissionId:guid}/uploads", async (string key, Guid submissionId,
            HttpRequest http, [FromServices] IPublicFormRepository repository, [FromServices] IEncryptedObjectStore store, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            if (!http.HasFormContentType) return Results.BadRequest(new { error = "UploadMultipartRequired" });
            var form = await http.ReadFormAsync(ct); var file = form.Files.GetFile("file"); var fieldKey = form["fieldKey"].ToString();
            var mutationKey = form["mutationKey"].ToString(); var mutationHash = string.IsNullOrWhiteSpace(mutationKey) ? null : Hash(mutationKey); if (mutationHash is null) return Results.Unauthorized();
            var submission=await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                submissionId,mutationHash,ct);if(submission is null)return Results.NotFound();
            var policy = UploadPolicy(publication.Definition, fieldKey);
            if (policy is null) return Results.BadRequest(new { error = "UploadFieldInvalid", message = "The upload field is not part of this published form." });
            var maximumBytes = Math.Min(MaximumUploadBytes, policy.Value.MaximumBytes);
            if (file is null || file.Length is <= 0 || file.Length > maximumBytes) return Results.Json(new { error = "UploadSizeInvalid", message = $"Choose a file up to {maximumBytes / 1024 / 1024} MB." }, statusCode: 413);
            if (!AllowedMediaTypes.Contains(file.ContentType) || (policy.Value.AllowedTypes.Count > 0 && !policy.Value.AllowedTypes.Contains(file.ContentType))) return Results.BadRequest(new { error = "UploadTypeRejected", message = "This file type is not allowed." });
            if(await repository.CountUploadsAsync(publication.TenantId,submissionId,fieldKey,ct)>=policy.Value.MaximumFiles)return Results.BadRequest(new { error = "UploadCountExceeded", message = "This field already has the maximum number of files." });
            await using var stream = file.OpenReadStream();
            var signature = new byte[Math.Min(8, (int)file.Length)]; _ = await stream.ReadAsync(signature, ct); stream.Position = 0;
            if (!MediaLooksValid(file.ContentType, signature)) return Results.BadRequest(new { error = "UploadContentMismatch", message = "The file content does not match its declared type." });
            var upload = await repository.CreateUploadAsync(new(publication.TenantId, submissionId, fieldKey,
                Path.GetFileName(file.FileName), file.ContentType, file.Length, policy.Value.MaximumFiles), ct);
            var objectKey = $"forms/staging/{publication.TenantId}/{submissionId:N}/{upload.UploadId:N}";
            var stored = await store.PutAsync(publication.TenantId, objectKey, stream, ct);
            try { upload = await repository.CommitUploadAsync(new(publication.TenantId, submissionId, upload.UploadId,
                stored.ObjectId, stored.StorageId, stored.ObjectKey, stored.EncryptionKeyId, stored.PlaintextSizeBytes,
                stored.PlaintextSha256, file.ContentType), ct); }
            catch { await store.DeleteAsync(publication.TenantId, objectKey, CancellationToken.None); throw; }
            return Results.Ok(upload);
        }).DisableAntiforgery();

        group.MapPost("/{key}/submissions/{submissionId:guid}/submit", async (string key, Guid submissionId,
            HttpRequest http, [FromBody] SubmitRequest request, [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            var publication = await ActivePublication(key, repository, ct); if (publication is null) return Unavailable();
            var mutationHash = string.IsNullOrWhiteSpace(request.MutationKey) ? null : Hash(request.MutationKey); if (mutationHash is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 100) return Results.BadRequest(new { error = "IdempotencyKeyRequired" });
            var draft=await repository.FindSubmissionAsync(publication.TenantId,publication.PublicationId,
                submissionId,mutationHash,ct);if(draft is null)return Results.NotFound();
            var answerError = ValidateAnswers(publication.Definition, draft.Answers, true);
            if (answerError is not null) return Results.BadRequest(new { error = "SubmissionValidationFailed", message = answerError });
            foreach (var fieldKey in RequiredUploadFields(publication.Definition, draft.Answers))
                if(await repository.CountUploadsAsync(publication.TenantId,submissionId,fieldKey,ct)==0)
                    return Results.BadRequest(new { error = "SubmissionValidationFailed", message = $"Upload a file for required field '{fieldKey}'." });
            var receiptEnabled = CompletionPolicy(publication.AccessPolicy).ReceiptEnabled;
            var submitted=await repository.SubmitAsync(publication.TenantId,publication.PublicationId,
                submissionId,mutationHash,request.IdempotencyKey,receiptEnabled&&request.ReceiptRequested,ct);
            return Results.Accepted(value: new { submitted.SubmissionId, submitted.Status, message = "Your submission was received securely." });
        });

        group.MapPost("/{key}/submissions/{submissionId:guid}/receipt", async (string key, Guid submissionId,
            [FromBody] ReceiptRequest request, [FromServices] IPublicFormRepository repository, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(request.MutationKey)) return Results.NotFound();
            var receipt = await repository.FindReceiptAsync(Hash(key), submissionId, Hash(request.MutationKey), ct);
            if (receipt is null) return Results.NotFound();
            var message = receipt.Status switch
            {
                FormSubmissionStatus.Completed => "Your submission has been stored successfully.",
                FormSubmissionStatus.NeedsAttention => "Your submission was received but requires staff attention.",
                _ => "Your submission is being processed securely."
            };
            return Results.Ok(new { receipt.SubmissionId, receipt.Status, receipt.SubmissionReference,
                receipt.CompletedAt, message });
        });
    }

    private static async ValueTask<PublicFormBrand?> PublicBrandAsync(string tenantId,Guid publicationId,string logoPath,
        IFormBrandingRepository repository,CancellationToken ct)
    {
        var profile=await repository.FindPublishedAsync(tenantId,publicationId,ct);
        return profile is null?null:new(profile.OrganizationName,profile.PrimaryColor,profile.PrimaryForeground,
            profile.SupportText,profile.SupportUrl,profile.HasLogo?logoPath:null);
    }

    private static async ValueTask<IResult> BrandLogoAsync(string tenantId,Guid publicationId,IFormBrandingRepository repository,
        IEncryptedObjectStore store,CancellationToken ct)
    {
        var locator=await repository.FindPublishedLogoAsync(tenantId,publicationId,ct);if(locator is null)return Results.NotFound();
        await using var output=new MemoryStream((int)Math.Min(locator.PlaintextSizeBytes,int.MaxValue));
        await store.CopyToAsync(locator.TenantId,new(locator.ObjectId,locator.TenantId,locator.StorageId,locator.ObjectKey,
            locator.EncryptionKeyId,locator.MediaType,locator.OriginalFileName,locator.PlaintextSizeBytes,locator.PlaintextSha256),output,ct);
        return Results.File(output.ToArray(),locator.MediaType,enableRangeProcessing:false);
    }

    private static async ValueTask<PublicFormPublication?> ActivePublication(string key, IPublicFormRepository repository, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length is < 32 or > 100) return null;
        var p = await repository.FindPublicationAsync(Hash(key), ct); var now = DateTimeOffset.UtcNow;
        return p is not null && p.Status == FormPublicationStatus.Active && (p.AvailableFrom is null || p.AvailableFrom <= now)
            && (p.AvailableUntil is null || p.AvailableUntil > now) && (p.SubmissionLimit is null || p.SubmissionCount < p.SubmissionLimit) ? p : null;
    }
    private static bool IsActive(PublicFormPublication p)
    {
        var now=DateTimeOffset.UtcNow;
        return p.Status==FormPublicationStatus.Active && (p.AvailableFrom is null||p.AvailableFrom<=now)
            && (p.AvailableUntil is null||p.AvailableUntil>now) && (p.SubmissionLimit is null||p.SubmissionCount<p.SubmissionLimit);
    }
    private static IResult Unavailable() => Results.Json(new { error = "FormUnavailable", message = "This form is not accepting submissions." }, statusCode: 404);
    private static string basePath(string key, Guid submissionId) => $"/api/public/forms/{key}/submissions/{submissionId}";
    private static string? MutationHash(HttpRequest request) => request.Headers.TryGetValue("X-Form-Mutation-Key", out var value) && !string.IsNullOrWhiteSpace(value) ? Hash(value.ToString()) : null;
    private static string Hash(string value) => PublicFormCapability.Hash(value);
    private static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string OtpHash(Guid challengeId, string code) => PublicFormCapability.OtpHash(challengeId, code);
    private static string? NormalizeOtp(string? value)
    {
        var code=value?.Trim();
        return code is {Length:6}&&code.All(c=>c is >= '0' and <= '9')?code:null;
    }
    private static string MaskEmail(string email)
    {
        var at=email.IndexOf('@');if(at<=0)return "the invited address";
        var local=email[..at];var visible=local.Length<=2?local[..1]:local[..2];
        return $"{visible}{new string('•',Math.Max(3,local.Length-visible.Length))}{email[at..]}";
    }
    private static (int MaximumFiles, long MaximumBytes, HashSet<string> AllowedTypes)? UploadPolicy(JsonElement definition, string fieldKey)
    {
        if (!definition.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return null;
        foreach (var page in pages.EnumerateArray()) if (page.TryGetProperty("elements", out var elements)) foreach (var element in elements.EnumerateArray())
        {
            if (!element.TryGetProperty("elementKey", out var key) || key.GetString() != fieldKey || !element.TryGetProperty("kind", out var kind) || kind.GetString() != "fileUpload") continue;
            var maximumFiles = 1; var maximumBytes = MaximumUploadBytes; var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (element.TryGetProperty("upload", out var upload) && upload.ValueKind == JsonValueKind.Object)
            {
                if (upload.TryGetProperty("maximumFiles", out var files) && files.TryGetInt32(out var fileCount)) maximumFiles = Math.Clamp(fileCount, 1, 50);
                if (upload.TryGetProperty("maximumBytesPerFile", out var bytes) && bytes.TryGetInt64(out var size)) maximumBytes = Math.Clamp(size, 1, MaximumUploadBytes);
                if (upload.TryGetProperty("allowedMediaTypes", out var types) && types.ValueKind == JsonValueKind.Array) foreach (var type in types.EnumerateArray()) if (type.GetString() is { } value) allowed.Add(value);
            }
            return (maximumFiles, maximumBytes, allowed);
        }
        return null;
    }
    private static bool MediaLooksValid(string mediaType, ReadOnlySpan<byte> bytes) => mediaType.ToLowerInvariant() switch
    {
        "application/pdf" => bytes.StartsWith("%PDF-"u8),
        "image/jpeg" => bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff,
        "image/png" => bytes.Length >= 8 && bytes.SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }),
        "image/tiff" => bytes.Length >= 4 && ((bytes[0] == 0x49 && bytes[1] == 0x49) || (bytes[0] == 0x4d && bytes[1] == 0x4d)),
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => bytes.Length >= 2 && bytes[0] == 0x50 && bytes[1] == 0x4b,
        _ => true
    };
    private static string? ValidateAnswers(JsonElement definition, JsonElement answers, bool requireComplete)
        => PublicFormResponseValidator.Validate(definition, answers, requireComplete);
    private static IEnumerable<string> RequiredUploadFields(JsonElement definition, JsonElement answers)
    {
        var states = FormRuleEvaluator.Evaluate(definition, answers);
        return InputElements(definition).Where(item => item.GetProperty("kind").GetString() == "fileUpload")
            .Select(item => item.GetProperty("elementKey").GetString()!).Where(key => states[key].Visible && states[key].Required);
    }
    private static IEnumerable<JsonElement> InputElements(JsonElement definition) => definition.GetProperty("pages").EnumerateArray()
        .SelectMany(page => page.GetProperty("elements").EnumerateArray())
        .Where(element => element.GetProperty("kind").GetString() is not ("heading" or "instructions" or "section" or "pageBreak"));
    private static (string Title,string Message,bool ReceiptEnabled) CompletionPolicy(JsonElement access)
    {
        var title=access.TryGetProperty("confirmationTitle",out var t)&&!string.IsNullOrWhiteSpace(t.GetString())?t.GetString()!:"Thank you";
        var message=access.TryGetProperty("confirmationMessage",out var m)&&!string.IsNullOrWhiteSpace(m.GetString())?m.GetString()!:"Your submission has been received.";
        var receipt=access.TryGetProperty("receiptEmailEnabled",out var r)&&r.ValueKind==JsonValueKind.True;
        return(title,message,receipt);
    }
    private static async ValueTask<IResult?> VerifyCaptchaAsync(IConfiguration configuration,IFormCaptchaVerifier verifier,string? token,string? address,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Forms:Public:CaptchaRequired"))return null;
        if(string.IsNullOrWhiteSpace(token))return Results.BadRequest(new{error="CaptchaRequired",message="Complete the security check."});
        var result=await verifier.VerifyAsync(token,address,ct);
        if(result.Accepted)return null;
        var code=result.ErrorCode??"CaptchaFailed";
        return Results.Json(new{error=code,message="The security check could not be verified."},
            statusCode:code=="CaptchaProviderUnavailable"?StatusCodes.Status503ServiceUnavailable:StatusCodes.Status403Forbidden);
    }
    private sealed record StartVerificationRequest(string Email, string? CaptchaToken);
    private sealed record InvitationVerificationRequest(string? CaptchaToken);
    private sealed record CompleteVerificationRequest(Guid ChallengeId, string Code);
    private sealed record StartSubmissionRequest(string? VerificationToken, string? CaptchaToken);
    private sealed record SaveAnswersRequest(JsonElement Answers, string MutationKey);
    private sealed record StartUploadRequest(string FieldKey, string FileName, string MediaType, long SizeBytes, string MutationKey);
    private sealed record CompleteUploadRequest(string MutationKey);
    private sealed record UploadCapabilityRequest(string MutationKey);
    private sealed record SubmitRequest(string IdempotencyKey, string MutationKey, bool ReceiptRequested);
    private sealed record ReceiptRequest(string MutationKey);
}
