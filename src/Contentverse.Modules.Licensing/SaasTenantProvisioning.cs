using System.Net.Mail;

namespace Contentverse.Modules.Licensing;

public sealed record ProvisionSaasTenantCommand(
    string TenantId,
    string TenantName,
    string PlanCode,
    string PlanName,
    int PurchasedSeats,
    IReadOnlySet<string> FeatureCodes,
    string OwnerEmail,
    string OwnerDisplayName,
    SaasContentRole? OwnerContentRole,
    string IdentityProviderId,
    string KeycloakAuthority,
    string KeycloakClientId,
    bool CreateStarterRoom)
{
    public SaasSubscriptionStatus SubscriptionStatus { get; init; } =
        SaasSubscriptionStatus.Active;
}

public sealed record SaasTenantProvisioningResult(
    string TenantId,
    string TenantName,
    string PlanCode,
    int PurchasedSeats,
    Guid OwnerUserId,
    string OwnerEmail,
    SaasContentRole? OwnerContentRole,
    Guid AdministratorProfileId,
    Guid MemberProfileId,
    Guid ViewerProfileId,
    string DeploymentId,
    Guid? StarterRoomId,
    bool WasCreated);

public sealed class SaasProvisioningConflictException(
    string reasonCode,
    string message) : InvalidOperationException(message)
{
    public string ReasonCode { get; } = reasonCode;
}

public interface ISaasTenantProvisioner
{
    ValueTask<SaasTenantProvisioningResult> ProvisionAsync(
        ProvisionSaasTenantCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

public static class SaasProvisioningRules
{
    public static void Validate(ProvisionSaasTenantCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.FeatureCodes);
        RequireCode(command.TenantId, nameof(command.TenantId), 64);
        RequireName(command.TenantName, nameof(command.TenantName), 200);
        RequireCode(command.PlanCode, nameof(command.PlanCode), 100);
        RequireName(command.PlanName, nameof(command.PlanName), 200);
        if (command.PurchasedSeats is < 0 or > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(command.PurchasedSeats),
                "Purchased seats must be between 0 and 1,000,000.");
        }
        if (command.SubscriptionStatus is SaasSubscriptionStatus.Setup
            && command.PurchasedSeats != 0)
        {
            throw new ArgumentException(
                "A setup subscription must have zero purchased seats.");
        }
        if (command.SubscriptionStatus is not SaasSubscriptionStatus.Setup
            && command.PurchasedSeats == 0)
        {
            throw new ArgumentException(
                "A paid or trial subscription must have at least one purchased seat.");
        }
        if (command.FeatureCodes.Count == 0)
        {
            throw new ArgumentException("At least one plan feature is required.");
        }
        if (!command.FeatureCodes.Contains("repository.documents"))
        {
            throw new ArgumentException(
                "A Contentverse SaaS plan must include the repository.documents feature.");
        }
        foreach (var featureCode in command.FeatureCodes)
        {
            RequireCode(featureCode, "FeatureCode", 100);
        }
        RequireName(command.OwnerDisplayName, nameof(command.OwnerDisplayName), 200);
        ValidateEmail(command.OwnerEmail);
        RequireCode(command.IdentityProviderId, nameof(command.IdentityProviderId), 100);
        RequireAbsoluteHttpUri(command.KeycloakAuthority, nameof(command.KeycloakAuthority));
        RequireName(command.KeycloakClientId, nameof(command.KeycloakClientId), 200);
    }

    private static void RequireCode(string value, string parameterName, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximumLength
            || !char.IsLetterOrDigit(value[0])
            || value.Any(character =>
                !(char.IsLower(character)
                  || char.IsDigit(character)
                  || character is '-' or '_' or '.')))
        {
            throw new ArgumentException(
                $"{parameterName} must start with a letter or number and contain only lowercase letters, numbers, dots, underscores, or hyphens.");
        }
    }

    private static void RequireName(string value, string parameterName, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maximumLength)
        {
            throw new ArgumentException(
                $"{parameterName} is required and cannot exceed {maximumLength} characters.");
        }
    }

    private static void ValidateEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 320)
        {
            throw new ArgumentException("OwnerEmail must be a valid email address.");
        }
        try
        {
            var parsed = new MailAddress(value.Trim());
            if (!string.Equals(parsed.Address, value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("OwnerEmail must contain one valid email address.");
            }
        }
        catch (FormatException)
        {
            throw new ArgumentException("OwnerEmail must be a valid email address.");
        }
    }

    private static void RequireAbsoluteHttpUri(string value, string parameterName)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"{parameterName} must be an absolute HTTP or HTTPS URL.");
        }
    }
}
