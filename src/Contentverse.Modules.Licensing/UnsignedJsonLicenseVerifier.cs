using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Licensing;

public sealed class UnsignedJsonLicenseVerifier(string licensePath) : ILicenseVerifier
{
    private const int MaximumLicenseBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    static UnsignedJsonLicenseVerifier()
    {
        JsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public async ValueTask<EntitlementDecision> CheckEntitlementAsync(
        TenantContext tenant,
        string featureName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        if (string.IsNullOrWhiteSpace(featureName))
        {
            return EntitlementDecision.Denied(featureName, "Feature name is required.");
        }

        if (string.IsNullOrWhiteSpace(licensePath))
        {
            return EntitlementDecision.Denied(featureName, "Unsigned license path is not configured.");
        }

        if (!File.Exists(licensePath))
        {
            return EntitlementDecision.Denied(
                featureName,
                $"Unsigned license file was not found at '{licensePath}'.",
                LicenseTrustLevel.None);
        }

        await using var source = File.OpenRead(licensePath);
        if (source.Length > MaximumLicenseBytes)
            return EntitlementDecision.Denied(featureName, "Unsigned license file exceeds the configured size limit.");
        using var licenseStream = new MemoryStream((int)source.Length);
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (licenseStream.Length + read > MaximumLicenseBytes)
                return EntitlementDecision.Denied(featureName, "Unsigned license file exceeds the configured size limit.");
            await licenseStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        licenseStream.Position = 0;
        var license = await JsonSerializer.DeserializeAsync<UnsignedLicenseDocument>(
            licenseStream,
            JsonOptions,
            cancellationToken);

        if (license is null)
        {
            return EntitlementDecision.Denied(featureName, "Unsigned license file is empty or invalid.");
        }

        if (!string.IsNullOrWhiteSpace(license.Signature))
        {
            return EntitlementDecision.Denied(
                featureName,
                "Unsigned license verifier cannot validate signed licenses.");
        }

        if (!string.Equals(license.TenantId, tenant.TenantId, StringComparison.OrdinalIgnoreCase))
        {
            return EntitlementDecision.Denied(
                featureName,
                "License tenant does not match the request tenant.",
                LicenseTrustLevel.UnsignedDevelopment);
        }

        if (license.DeploymentMode != tenant.DeploymentMode)
        {
            return EntitlementDecision.Denied(
                featureName,
                $"License deployment mode '{license.DeploymentMode}' does not match " +
                $"configured deployment mode '{tenant.DeploymentMode}'.",
                LicenseTrustLevel.UnsignedDevelopment);
        }

        if (license.ExpiresAt is not null && license.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            return EntitlementDecision.Denied(
                featureName,
                "License has expired.",
                LicenseTrustLevel.UnsignedDevelopment);
        }

        if (!license.Features.Contains(featureName, StringComparer.OrdinalIgnoreCase))
        {
            return EntitlementDecision.Denied(
                featureName,
                "Feature is not included in the unsigned license.",
                LicenseTrustLevel.UnsignedDevelopment);
        }

        return EntitlementDecision.Allowed(
            featureName,
            "Feature is included in the unsigned development license.",
            LicenseTrustLevel.UnsignedDevelopment);
    }
}
