using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Contentverse.Api;

internal static class FormPublicRateLimiting
{
    internal const string PolicyName="forms-public";

    public static IServiceCollection AddFormPublicRateLimiting(this IServiceCollection services,IConfiguration configuration)
    {
        var permitLimit=Math.Clamp(configuration.GetValue("Forms:Public:RateLimit:PermitLimit",120),10,2000);
        var windowSeconds=Math.Clamp(configuration.GetValue("Forms:Public:RateLimit:WindowSeconds",60),10,3600);
        services.AddRateLimiter(options=>
        {
            options.RejectionStatusCode=StatusCodes.Status429TooManyRequests;
            options.OnRejected=async(context,ct)=>
            {
                context.HttpContext.Response.Headers.RetryAfter=windowSeconds.ToString(CultureInfo.InvariantCulture);
                await context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    error="PublicFormRateLimitExceeded",
                    message="Too many form requests were received. Wait briefly and try again."
                },cancellationToken:ct);
            };
            options.AddPolicy(PolicyName,http=>RateLimitPartition.GetFixedWindowLimiter(
                PartitionKey(http.Connection.RemoteIpAddress,http.Request.Path),
                _=>new FixedWindowRateLimiterOptions
                {
                    PermitLimit=permitLimit,
                    Window=TimeSpan.FromSeconds(windowSeconds),
                    QueueLimit=0,
                    AutoReplenishment=true
                }));
        });
        return services;
    }

    internal static string PartitionKey(IPAddress? address,PathString path)
    {
        var client=(address?.MapToIPv6().ToString()??"unknown").ToLowerInvariant();
        var segments=path.Value?.Split('/',StringSplitOptions.RemoveEmptyEntries);
        var endpointFamily=segments is {Length:>=3}&&segments[0]=="api"&&segments[1]=="public"
            ? segments[2] switch
            {
                "forms" => "forms",
                "workflow-requests" => "workflow-requests",
                "workflow-integration-callbacks" => "workflow-integration-callbacks",
                _ => "other"
            }
            : "unknown";
        return client+":"+endpointFamily;
    }
}
