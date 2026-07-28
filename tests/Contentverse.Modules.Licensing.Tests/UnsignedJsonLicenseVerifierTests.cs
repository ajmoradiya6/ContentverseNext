using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class UnsignedJsonLicenseVerifierTests
{
    [Fact]
    public async Task Deployment_mode_mismatch_denies_entitlement()
    {
        var path = Path.GetTempFileName();
        try
        {
            var license = new UnsignedLicenseDocument(
                1,
                "license-a",
                "tenant-a",
                "Tenant A",
                DeploymentMode.OnPremises,
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddDays(1),
                ["repository.documents"],
                new Dictionary<string, long>(),
                null);
            var options = new JsonSerializerOptions();
            options.Converters.Add(new JsonStringEnumConverter());
            await File.WriteAllTextAsync(
                path,
                JsonSerializer.Serialize(license, options));

            var verifier = new UnsignedJsonLicenseVerifier(path);
            var result = await verifier.CheckEntitlementAsync(
                new TenantContext(
                    "tenant-a",
                    "Tenant A",
                    DeploymentMode.Saas),
                "repository.documents");

            Assert.False(result.IsEntitled);
            Assert.Contains(
                "does not match configured deployment mode",
                result.Reason);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
