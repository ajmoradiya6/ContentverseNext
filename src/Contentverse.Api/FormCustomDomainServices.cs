using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Forms;

namespace Contentverse.Api;

internal interface IFormCustomDomainDnsVerifier
{
    ValueTask<bool> ContainsTxtAsync(string name,string expected,CancellationToken cancellationToken=default);
}

internal sealed class CloudflareFormCustomDomainDnsVerifier(IHttpClientFactory clients):IFormCustomDomainDnsVerifier
{
    internal const string HttpClientName="form-custom-domain-dns";
    public async ValueTask<bool> ContainsTxtAsync(string name,string expected,CancellationToken ct=default)
    {
        var client=clients.CreateClient(HttpClientName);using var request=new HttpRequestMessage(HttpMethod.Get,$"dns-query?name={Uri.EscapeDataString(name)}&type=TXT");
        request.Headers.Accept.ParseAdd("application/dns-json");using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode)return false;var body=await ExternalHttpContentReader.ReadAsStringAsync(response.Content,ExternalHttpContentReader.MetadataBodyLimitBytes,ct);if(body is null)return false;using var json=JsonDocument.Parse(body);
        if(!json.RootElement.TryGetProperty("Answer",out var answers)||answers.ValueKind!=JsonValueKind.Array)return false;
        return answers.EnumerateArray().Any(answer=>answer.TryGetProperty("data",out var data)&&
            string.Equals(data.GetString()?.Trim().Trim('"'),expected,StringComparison.Ordinal));
    }
}

internal static class FormCustomDomainTlsProbe
{
    public static async ValueTask<(bool Ready,DateTimeOffset? ExpiresAt,string? Error)> CheckAsync(string hostname,CancellationToken ct)
    {
        try
        {
            var addresses=await Dns.GetHostAddressesAsync(hostname,ct);var address=addresses.FirstOrDefault(IsPublic);
            if(address is null)return(false,null,"DnsNoPublicAddress");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var tcp=new TcpClient(address.AddressFamily);await tcp.ConnectAsync(address,443,timeout.Token);
            await using var tls=new SslStream(tcp.GetStream(),false);await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {TargetHost=hostname,CertificateRevocationCheckMode=X509RevocationMode.NoCheck},timeout.Token);
            if(tls.RemoteCertificate is null)return(false,null,"CertificateMissing");
            using var certificate=new X509Certificate2(tls.RemoteCertificate);var expires=new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
            return expires>DateTimeOffset.UtcNow?(true,expires,null):(false,expires,"CertificateExpired");
        }
        catch(AuthenticationException){return(false,null,"CertificateInvalid");}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return(false,null,"TlsTimeout");}
        catch(SocketException){return(false,null,"TlsUnavailable");}
        catch(HttpRequestException){return(false,null,"TlsUnavailable");}
    }

    private static bool IsPublic(IPAddress value)
    {
        if(IPAddress.IsLoopback(value)||value.IsIPv6LinkLocal||value.IsIPv6SiteLocal||value.IsIPv6Multicast)return false;
        var bytes=value.GetAddressBytes();if(value.AddressFamily==AddressFamily.InterNetwork)
            return !(bytes[0] is 10 or 127||bytes[0]==169&&bytes[1]==254||bytes[0]==172&&bytes[1] is >=16 and <=31||bytes[0]==192&&bytes[1]==168||bytes[0]>=224);
        return !value.Equals(IPAddress.IPv6None)&&!value.Equals(IPAddress.IPv6Any)&&
            !(bytes[0] is 0xfc or 0xfd);
    }
}

internal sealed class FormCustomDomainHealthWorker(IServiceScopeFactory scopes,ILogger<FormCustomDomainHealthWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(2));
        do
        {
            try
            {
                using var scope=scopes.CreateScope();var repository=scope.ServiceProvider.GetRequiredService<IFormCustomHostRepository>();
                foreach(var host in await repository.LeaseHealthCandidatesAsync(20,TimeSpan.FromMinutes(5),stoppingToken))
                {
                    var result=await FormCustomDomainTlsProbe.CheckAsync(host.Hostname,stoppingToken);
                    try{await repository.RecordHealthAsync(new(host.CustomHostId,host.TenantId,host.LeaseId,
                        result.Ready,result.ExpiresAt,result.Error),stoppingToken);}
                    catch(FormValidationException error)when(error.Code=="CustomDomainHealthLeaseLost")
                    {logger.LogInformation("Ignored stale custom-domain health result for {CustomHostId}.",host.CustomHostId);}
                }
            }
            catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception error){logger.LogError(error,"Custom-domain certificate health sweep failed.");}
        }while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
