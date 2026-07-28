using Contentverse.Platform.Deployment;

namespace Contentverse.Modules.Tenancy;

public sealed class DeploymentProfile
{
    public DeploymentProfile(DeploymentMode mode)
    {
        if (mode is DeploymentMode.Unknown)
        {
            throw new ArgumentException(
                "Deployment mode must be Saas or OnPremises.",
                nameof(mode));
        }

        Mode = mode;
        AdministrationExperience = mode.ToString();
        Capabilities = mode switch
        {
            DeploymentMode.Saas => new DeploymentAdministrationCapabilities(
                MemberInvitations: true,
                SubscriptionManagement: true,
                LicenseImport: false,
                GroupMappings: false,
                ConcurrentSeats: false),
            DeploymentMode.OnPremises => new DeploymentAdministrationCapabilities(
                MemberInvitations: false,
                SubscriptionManagement: false,
                LicenseImport: true,
                GroupMappings: true,
                ConcurrentSeats: true),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    public DeploymentMode Mode { get; }

    public string AdministrationExperience { get; }

    public DeploymentAdministrationCapabilities Capabilities { get; }

    public static DeploymentProfile Parse(string? configuredMode)
    {
        if (!Enum.TryParse<DeploymentMode>(
                configuredMode,
                ignoreCase: true,
                out var mode)
            || mode is DeploymentMode.Unknown)
        {
            throw new InvalidOperationException(
                "Deployment:Mode is required and must be Saas or OnPremises.");
        }

        return new DeploymentProfile(mode);
    }

    public void EnsureTenantCompatible(TenantRecord tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        EnsureCompatible(tenant.DeploymentMode, "tenant", tenant.TenantId);
    }

    public void EnsureLicenseCompatible(
        DeploymentMode licenseMode,
        string licenseId)
    {
        EnsureCompatible(licenseMode, "license", licenseId);
    }

    private void EnsureCompatible(
        DeploymentMode actualMode,
        string source,
        string identifier)
    {
        if (actualMode != Mode)
        {
            throw new DeploymentModeMismatchException(
                Mode,
                actualMode,
                source,
                identifier);
        }
    }
}

public sealed record DeploymentAdministrationCapabilities(
    bool MemberInvitations,
    bool SubscriptionManagement,
    bool LicenseImport,
    bool GroupMappings,
    bool ConcurrentSeats);

public sealed class DeploymentModeMismatchException(
    DeploymentMode configuredMode,
    DeploymentMode actualMode,
    string source,
    string identifier)
    : InvalidOperationException(
        $"Configured deployment mode '{configuredMode}' does not match {source} " +
        $"'{identifier}' mode '{actualMode}'.")
{
    public DeploymentMode ConfiguredMode { get; } = configuredMode;

    public DeploymentMode ActualMode { get; } = actualMode;

    public string MismatchSource { get; } = source;

    public string Identifier { get; } = identifier;
}
