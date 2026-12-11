namespace Contentverse.Modules.Forms;

public enum FormCustomHostStatus { PendingDns, CertificatePending, Active, Degraded, Disabled }
public enum FormCertificateStatus { Pending, Ready, Expiring, Failed }

public sealed record FormCustomHost(Guid CustomHostId,string TenantId,string Hostname,string ContentverseOrigin,
    FormCustomHostStatus Status,string VerificationName,string VerificationValue,DateTimeOffset? DnsVerifiedAt,
    FormCertificateStatus CertificateStatus,DateTimeOffset? CertificateExpiresAt,DateTimeOffset? LastHealthCheckedAt,
    string? LastHealthErrorCode,int ConsecutiveHealthFailures,long RowVersion,DateTimeOffset UpdatedAt);

public sealed record CreateFormCustomHostCommand(Guid CustomHostId,string TenantId,string Hostname,
    string ContentverseOrigin,string VerificationValue,string ChangedBy);
public sealed record AssignFormCustomHostCommand(string TenantId,Guid FormId,Guid? CustomHostId,long ExpectedPublicationRowVersion,string ChangedBy);
public sealed record FormCustomHostHealthCandidate(Guid CustomHostId,string TenantId,string Hostname,
    FormCustomHostStatus Status,Guid LeaseId);
public sealed record FormCustomHostHealthResult(Guid CustomHostId,string TenantId,Guid LeaseId,
    bool CertificateReady,DateTimeOffset? CertificateExpiresAt,string? ErrorCode);
public sealed record FormCustomHostRoute(Guid CustomHostId,string TenantId,Guid FormId,Guid PublicationId,
    string Hostname,string Slug,string ContentverseOrigin,string PublicationKeyProtected);

public interface IFormCustomHostRepository
{
    ValueTask<IReadOnlyList<FormCustomHost>> ListAsync(string tenantId,CancellationToken cancellationToken=default);
    ValueTask<FormCustomHost> CreateAsync(CreateFormCustomHostCommand command,CancellationToken cancellationToken=default);
    ValueTask<FormCustomHost?> FindAsync(string tenantId,Guid customHostId,CancellationToken cancellationToken=default);
    ValueTask<FormCustomHost> MarkDnsVerifiedAsync(string tenantId,Guid customHostId,long expectedRowVersion,string changedBy,CancellationToken cancellationToken=default);
    ValueTask<FormCustomHost> DisableAsync(string tenantId,Guid customHostId,long expectedRowVersion,string changedBy,CancellationToken cancellationToken=default);
    ValueTask<FormPublicationDistribution> AssignAsync(AssignFormCustomHostCommand command,CancellationToken cancellationToken=default);
    ValueTask<IReadOnlyList<FormCustomHostHealthCandidate>> LeaseHealthCandidatesAsync(int maximum,TimeSpan lease,CancellationToken cancellationToken=default);
    ValueTask RecordHealthAsync(FormCustomHostHealthResult result,CancellationToken cancellationToken=default);
    ValueTask<FormCustomHostRoute?> ResolveAsync(string hostname,string slug,CancellationToken cancellationToken=default);
}

public static class FormCustomDomainPolicy
{
    public static string NormalizeHostname(string value)
    {
        var host=value.Trim().TrimEnd('.').ToLowerInvariant();
        if(host.Length is <3 or >253||host=="localhost"||System.Net.IPAddress.TryParse(host,out _)||
           !Uri.CheckHostName(host).Equals(UriHostNameType.Dns)||host.Split('.').Length<2||
           host.Split('.').Any(label=>label.Length is 0 or >63||label.StartsWith('-')||label.EndsWith('-')))
            throw new FormValidationException("CustomDomainInvalid","Enter a valid fully qualified domain name, for example forms.example.com.");
        return new UriBuilder(Uri.UriSchemeHttps,host).Host;
    }

    public static string NormalizeContentverseOrigin(string value)
    {
        if(!Uri.TryCreate(value.Trim(),UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||
           (uri.Scheme=="http"&&!uri.IsLoopback)||!string.IsNullOrEmpty(uri.UserInfo)||uri.AbsolutePath!="/"||
           !string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment))
            throw new FormValidationException("ContentverseOriginInvalid","The Contentverse public origin must be HTTPS; HTTP is limited to local development.");
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }
}
