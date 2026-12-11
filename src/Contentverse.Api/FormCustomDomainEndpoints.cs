using System.Net;
using System.Security.Cryptography;
using Contentverse.Modules.Forms;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

namespace Contentverse.Api;

internal static class FormCustomDomainEndpoints
{
    public static void MapFormCustomDomainRoute(this WebApplication app)
    {
        app.MapGet("/{customSlug}",async(string customSlug,HttpContext http,
            IFormCustomHostRepository domains,IDataProtectionProvider protection,CancellationToken ct)=>
        {
            if(customSlug.Length is <1 or >160)return Results.NotFound();
            var route=await domains.ResolveAsync(http.Request.Host.Host,customSlug,ct);
            if(route is null)return Results.NotFound();
            var key=Unprotect(protection,route);if(key is null)return Results.NotFound();

            var origin=FormCustomDomainPolicy.NormalizeContentverseOrigin(route.ContentverseOrigin);
            var source=$"{origin}/f/{Uri.EscapeDataString(key)}?customDomain=1";
            http.Response.Headers.ContentSecurityPolicy=$"default-src 'none'; frame-ancestors 'none'; frame-src {origin}; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            http.Response.Headers["Referrer-Policy"]="no-referrer";
            http.Response.Headers["Permissions-Policy"]="camera=(), microphone=(), geolocation=(), payment=()";
            var html=$$"""
                <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
                <title>Secure document intake</title><style>html,body{height:100%;margin:0;background:#f8fafc}iframe{display:block;width:100%;height:100%;min-height:680px;border:0;background:white}</style></head>
                <body><iframe src="{{WebUtility.HtmlEncode(source)}}" title="Secure document intake" loading="eager"
                referrerpolicy="no-referrer" sandbox="allow-forms allow-scripts allow-same-origin allow-downloads allow-popups"></iframe></body></html>
                """;
            return Results.Content(html,"text/html; charset=utf-8");
        }).RequireRateLimiting(FormPublicRateLimiting.PolicyName);
    }

    private static string? Unprotect(IDataProtectionProvider protection,FormCustomHostRoute route)
    {
        try
        {
            var parts=protection.CreateProtector("Contentverse.Forms.PublicationKey.v1")
                .Unprotect(route.PublicationKeyProtected).Split('\n');
            return parts.Length==3&&parts[0]==route.TenantId&&parts[1]==route.FormId.ToString("N")&&
                parts[2].Length is >=32 and <=100?parts[2]:null;
        }
        catch(CryptographicException){return null;}
    }
}
