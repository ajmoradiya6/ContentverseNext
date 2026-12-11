using Contentverse.Modules.Repository;

namespace Contentverse.Modules.Forms;

public sealed record FormBrandProfile(Guid BrandProfileId, string TenantId, string ProfileName,
    string OrganizationName, string PrimaryColor, string PrimaryForeground, string? SupportText,
    string? SupportUrl, bool HasLogo, string? LogoFileName, string? LogoMediaType, long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record SaveFormBrandProfileCommand(Guid BrandProfileId, string TenantId, string ProfileName,
    string OrganizationName, string PrimaryColor, string PrimaryForeground, string? SupportText,
    string? SupportUrl, long ExpectedRowVersion, string ChangedBy);

public sealed record SaveFormBrandLogoCommand(string TenantId, Guid BrandProfileId, string OriginalFileName,
    string MediaType, StoredObjectDescriptor StoredObject, string StorageProviderType, string StorageDisplayName,
    long ExpectedRowVersion, string ChangedBy);

public sealed record FormBrandLogoLocator(Guid ObjectId, string TenantId, string StorageId, string ObjectKey,
    string EncryptionKeyId, string MediaType, string OriginalFileName, long PlaintextSizeBytes,
    string PlaintextSha256);

public sealed record FormBrandLogoChange(FormBrandProfile Profile, FormBrandLogoLocator? ReplacedObject);

public interface IFormBrandingRepository
{
    ValueTask<FormBrandProfile?> FindAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<FormBrandLogoLocator?> FindLogoAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<FormBrandProfile?> FindPublishedAsync(string tenantId, Guid publicationId, CancellationToken cancellationToken = default);
    ValueTask<FormBrandLogoLocator?> FindPublishedLogoAsync(string tenantId, Guid publicationId, CancellationToken cancellationToken = default);
    ValueTask<FormBrandProfile> SaveAsync(SaveFormBrandProfileCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormBrandLogoChange> SaveLogoAsync(SaveFormBrandLogoCommand command, CancellationToken cancellationToken = default);
    ValueTask MarkLogoObjectDeletedAsync(string tenantId, Guid objectId, CancellationToken cancellationToken = default);
}

public static class FormBrandingPolicy
{
    public static string LogoObjectKey(string tenantId, Guid objectId)
    {
        var tenant = string.Concat(tenantId.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-')).Trim('-');
        if (tenant.Length == 0) throw new ArgumentException("Tenant ID cannot produce an empty storage key.", nameof(tenantId));
        return $"tenants/{tenant}/forms/branding/{objectId:N}.cvobj";
    }

    public static (string Color, string Foreground) AccessibleColor(string? value)
    {
        var color = string.IsNullOrWhiteSpace(value) ? "#2563eb" : value.Trim().ToLowerInvariant();
        if (color.Length != 7 || color[0] != '#' || !color[1..].All(Uri.IsHexDigit))
            throw new FormValidationException("BrandColorInvalid", "Choose a six-digit hexadecimal brand color.");
        static double Channel(int value) { var channel = value / 255d; return channel <= .03928 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4); }
        var luminance = .2126 * Channel(Convert.ToInt32(color[1..3], 16)) + .7152 * Channel(Convert.ToInt32(color[3..5], 16)) + .0722 * Channel(Convert.ToInt32(color[5..7], 16));
        var white = 1.05 / (luminance + .05);
        var black = (luminance + .05) / .05;
        return (color, white >= black ? "#ffffff" : "#111827");
    }

    public static string? SafeSupportUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Trim().Length > 1000 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new FormValidationException("BrandSupportUrlInvalid", "The support link must be an HTTPS URL.");
        return uri.AbsoluteUri;
    }
}
