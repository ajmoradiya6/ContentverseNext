using System.Net.Http.Json;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Integration;

public sealed class QuickBooksBillWorker(IServiceScopeFactory scopes,IHttpClientFactory clients,
    QuickBooksWorkerOptions options,ILogger<QuickBooksBillWorker> logger):BackgroundService
{
    public const string HttpClientName="QuickBooksOnlineIntegration";
    private readonly string _workerId=$"{Environment.MachineName}:{Environment.ProcessId}:quickbooks";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("QuickBooks Online bill worker {WorkerId} started.",_workerId);
        while(!stoppingToken.IsCancellationRequested) try
        {
            await using var scope=scopes.CreateAsyncScope(); var repository=scope.ServiceProvider.GetRequiredService<IQuickBooksBillLinkRepository>();
            var link=await repository.ClaimDueAsync(_workerId,TimeSpan.FromMinutes(options.LeaseMinutes),DateTimeOffset.UtcNow,stoppingToken);
            if(link is not null){await PublishAsync(scope.ServiceProvider,link,stoppingToken);continue;}
            link=await repository.ClaimStatusSyncDueAsync(_workerId,TimeSpan.FromMinutes(options.LeaseMinutes),DateTimeOffset.UtcNow,stoppingToken);
            if(link is not null){await SynchronizeAsync(scope.ServiceProvider,link,stoppingToken);continue;}
            await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds),stoppingToken);
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){}
        catch(Exception exception){logger.LogError("QuickBooks worker polling failed with {ErrorType}.",IntegrationFailure.ErrorType(exception));await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds),stoppingToken);}
    }
    private async ValueTask PublishAsync(IServiceProvider services,QuickBooksBillLink link,CancellationToken ct)
    {
        var repository=services.GetRequiredService<IQuickBooksBillLinkRepository>();
        try
        {
            var context=await ResolveAsync(services,link,ct); var uri=$"{context.Settings.ContentverseBaseUri}/documents/{link.DocumentId:D}";
            if(!QuickBooksBillRecovery.MayCreate(link))
            {
                using var lookup=Authorized(HttpMethod.Get,QuickBooksBillRecovery.LookupUri(context.Settings),context.Token);
                using var found=await context.Client.SendAsync(lookup,HttpCompletionOption.ResponseHeadersRead,ct);
                if(!found.IsSuccessStatusCode)throw new HttpRequestException($"QuickBooks reconciliation returned HTTP {(int)found.StatusCode}.");
                var payload=await IntegrationResponseBody.RequiredAsync(found,ExternalHttpContentReader.ReferenceBodyLimitBytes,"QuickBooks reconciliation",ct);
                var recovered=QuickBooksBillRecovery.Reconcile(payload,link);
                if(recovered is null)
                {
                    await repository.ScheduleRetryAsync(link.TenantId,link.LinkRequestId,_workerId,link.Attempt,"QuickBooksResultUncertain",
                        "The previous submission could not be matched to exactly one verified bill. Check QuickBooks before taking further action. No new bill was sent.",DateTimeOffset.UtcNow,true,ct);
                    await AuditAsync(services,link,"quickbooks.bill_reconciliation_required",false,"Previous submission requires internal review.",null,ct);
                    return;
                }
                await repository.MarkPublishedAsync(link.TenantId,link.LinkRequestId,_workerId,link.Attempt,recovered.Id,recovered.SyncToken,recovered.Balance,recovered.Total,
                    Status(recovered.Balance,recovered.Total,recovered.Voided),uri,DateTimeOffset.UtcNow.AddMinutes(context.Settings.StatusSyncIntervalMinutes),DateTimeOffset.UtcNow,ct);
                await AuditAsync(services,link,"quickbooks.bill_reconciled",true,null,recovered.Id,ct);
                return;
            }
            using var request=Authorized(HttpMethod.Post,QuickBooksBillRecovery.CreateUri(context.Settings,link.LinkRequestId),context.Token);
            request.Content=JsonContent.Create(new Dictionary<string,object?>
            {
                ["VendorRef"]=new{value=link.VendorId},["TxnDate"]=link.TransactionDate.ToString("yyyy-MM-dd"),
                ["DueDate"]=link.DueDate?.ToString("yyyy-MM-dd"),["DocNumber"]=link.InvoiceNumber,
                ["PrivateNote"]=$"{link.Memo}{(string.IsNullOrWhiteSpace(link.Memo)?"":" | ")}Contentverse governed document: {uri} | CV-{link.LinkRequestId:N}",
                ["Line"]=new[]{new{Amount=link.Amount,DetailType="AccountBasedExpenseLineDetail",AccountBasedExpenseLineDetail=new{AccountRef=new{value=link.ExpenseAccountId}}}}
            });
            using var response=await context.Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode)throw new HttpRequestException($"QuickBooks bill creation returned HTTP {(int)response.StatusCode}.");
            var body=await IntegrationResponseBody.RequiredAsync(response,ExternalHttpContentReader.ReferenceBodyLimitBytes,"QuickBooks bill creation",ct);
            var bill=ParseBill(body);
            if(bill.Total!=link.Amount || bill.Voided)throw new JsonException("QuickBooks returned an inconsistent bill creation result.");
            await repository.MarkPublishedAsync(link.TenantId,link.LinkRequestId,_workerId,link.Attempt,bill.Id,bill.SyncToken,bill.Balance,bill.Total,Status(bill.Balance,bill.Total,false),uri,DateTimeOffset.UtcNow.AddMinutes(context.Settings.StatusSyncIntervalMinutes),DateTimeOffset.UtcNow,ct);
            await AuditAsync(services,link,"quickbooks.bill_created",true,null,bill.Id,ct);
        }
        catch(Exception exception) when(exception is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal=link.Attempt>=link.MaximumAttempts;var safeDetail="Bill submission is not confirmed. Subsequent attempts only search for an existing bill; do not submit another bill manually until the result is checked.";
            await repository.ScheduleRetryAsync(link.TenantId,link.LinkRequestId,_workerId,link.Attempt,"QuickBooksBillResultUncertain",safeDetail,DateTimeOffset.UtcNow+IntegrationRetryPolicy.DelayForAttempt(link.Attempt),terminal,ct);
            await AuditAsync(services,link,"quickbooks.bill_submission_failed",false,safeDetail,null,ct);logger.LogWarning("QuickBooks bill {LinkRequestId} failed with {ErrorType}.",link.LinkRequestId,IntegrationFailure.ErrorType(exception));
        }
    }
    private async ValueTask SynchronizeAsync(IServiceProvider services,QuickBooksBillLink link,CancellationToken ct)
    {
        var repository=services.GetRequiredService<IQuickBooksBillLinkRepository>();
        try
        {
            if(string.IsNullOrWhiteSpace(link.ExternalBillId))throw new InvalidOperationException("QuickBooks bill ID is missing.");
            var context=await ResolveAsync(services,link,ct);using var request=Authorized(HttpMethod.Get,$"{context.Settings.ApiBaseUri}/v3/company/{context.Settings.RealmId}/bill/{link.ExternalBillId}",context.Token);
            using var response=await context.Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode)throw new HttpRequestException($"QuickBooks bill status returned HTTP {(int)response.StatusCode}.");
            var body=await IntegrationResponseBody.RequiredAsync(response,ExternalHttpContentReader.ReferenceBodyLimitBytes,"QuickBooks bill status",ct);
            var bill=ParseBill(body);if(bill.Id!=link.ExternalBillId)throw new JsonException("QuickBooks returned a different bill.");
            var status=Status(bill.Balance,bill.Total,bill.Voided);await repository.MarkStatusSynchronizedAsync(link.TenantId,link.LinkRequestId,_workerId,bill.SyncToken,bill.Balance,bill.Total,status,DateTimeOffset.UtcNow.AddMinutes(context.Settings.StatusSyncIntervalMinutes),ct);
            if(status!=link.PaymentStatus)await AuditAsync(services,link,"quickbooks.payment_status_synchronized",true,null,bill.Id,ct);
        }
        catch(Exception exception) when(exception is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or TaskCanceledException)
        {var safeDetail=IntegrationFailure.SafeDetail("QuickBooks status synchronization",exception);await repository.ScheduleStatusSyncRetryAsync(link.TenantId,link.LinkRequestId,_workerId,"QuickBooksStatusSyncFailed",safeDetail,DateTimeOffset.UtcNow+IntegrationRetryPolicy.DelayForAttempt(Math.Max(1,link.Attempt)),ct);logger.LogWarning("QuickBooks status sync failed for {LinkRequestId} with {ErrorType}.",link.LinkRequestId,IntegrationFailure.ErrorType(exception));}
    }
    private async ValueTask<(QuickBooksOnlineSettings Settings,HttpClient Client,string Token)> ResolveAsync(IServiceProvider services,QuickBooksBillLink link,CancellationToken ct)
    {
        var connection=await services.GetRequiredService<IIntegrationConnectionRepository>().FindAsync(link.TenantId,link.ConnectionId,ct);
        if(connection is null||connection.Status!=IntegrationConnectionStatus.Active||QuickBooksOnlineSettings.Validate(connection.Settings,out var settings).Count>0||settings is null||string.IsNullOrWhiteSpace(connection.SecretReference))throw new InvalidOperationException("QuickBooks connection is inactive or invalid.");
        if(connection.TenantId!=link.TenantId || connection.ConnectionId!=link.ConnectionId || connection.ProviderCode!=QuickBooksOnlineSettings.ProviderCode
            || connection.UpdatedAt>link.CreatedAt)throw new InvalidOperationException("QuickBooks connection changed after this bill request. Review the company binding before continuing.");
        if(services.GetRequiredService<ISecretValueResolver>() is not IQuickBooksTokenProvider tokens)throw new InvalidOperationException("Persistent QuickBooks credential renewal is not configured.");
        var client=clients.CreateClient(HttpClientName);return(settings,client,await tokens.GetAccessTokenAsync(link.TenantId,connection.SecretReference,client,ct));
    }
    private static QuickBooksVerifiedBill ParseBill(string body)=>QuickBooksBillRecovery.Parse(body);
    private static QuickBooksPaymentStatus Status(decimal balance,decimal total,bool voided)=>voided?QuickBooksPaymentStatus.Voided:balance<=0?QuickBooksPaymentStatus.Paid:balance<total?QuickBooksPaymentStatus.PartiallyPaid:QuickBooksPaymentStatus.Open;
    private static HttpRequestMessage Authorized(HttpMethod method,string uri,string token){var request=new HttpRequestMessage(method,uri);request.Headers.Authorization=new("Bearer",token);request.Headers.Accept.Add(new("application/json"));return request;}
    private static ValueTask AuditAsync(IServiceProvider services,QuickBooksBillLink link,string action,bool success,string? failure,string? billId,CancellationToken ct)=>services.GetRequiredService<IAuditTrail>().AppendAsync(new(Guid.NewGuid(),link.TenantId,"integration-worker",action,"Document",link.DocumentId.ToString(),success,failure,new Dictionary<string,string>{{"linkRequestId",link.LinkRequestId.ToString()},{"workflowInstanceId",link.WorkflowInstanceId.ToString()},{"sourceVersionId",link.SourceVersionId.ToString()},{"externalBillId",billId??""},{"provider",QuickBooksOnlineSettings.ProviderCode}},DateTimeOffset.UtcNow),ct);
}
public sealed record QuickBooksWorkerOptions(int PollIntervalSeconds,int LeaseMinutes)
{
    public static QuickBooksWorkerOptions From(IConfiguration configuration)=>new(configuration.GetValue("Integration:QuickBooks:PollIntervalSeconds",5),configuration.GetValue("Integration:QuickBooks:LeaseMinutes",5));
}
