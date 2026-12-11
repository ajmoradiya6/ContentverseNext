using Contentverse.Modules.Capture;
using Microsoft.AspNetCore.DataProtection;

namespace Contentverse.Capture.Hosting;

internal sealed class CaptureAiProviderSecrets(IDataProtectionProvider provider) : ICaptureAiSecretProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("Contentverse.CaptureAi.ProviderKeys.v1");
    public string Protect(string secret) => protector.Protect(secret);
    public string Unprotect(string secret) => protector.Unprotect(secret);
}
