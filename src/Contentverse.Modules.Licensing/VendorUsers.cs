namespace Contentverse.Modules.Licensing;

public enum VendorUserRole
{
    Administrator,
    Support,
    Viewer
}

public enum VendorUserStatus
{
    Active,
    Suspended
}

public sealed record VendorIdentity(
    string ProviderId,
    string Subject,
    string Email,
    bool EmailVerified,
    string DisplayName);

public sealed record VendorUser(
    Guid VendorUserId,
    string ProviderId,
    string? ProviderSubject,
    string Email,
    string DisplayName,
    VendorUserRole Role,
    VendorUserStatus Status,
    int Version,
    DateTimeOffset? LastSignedInAt,
    string CreatedBy,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateVendorUser(
    string Email,
    string DisplayName,
    VendorUserRole Role);

public sealed record UpdateVendorUser(
    VendorUserRole Role,
    VendorUserStatus Status,
    int Version);

public interface IVendorUserRepository
{
    ValueTask<VendorUser?> ResolveAsync(
        VendorIdentity identity,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorUser> BootstrapAsync(
        VendorIdentity identity,
        VendorUserRole role,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<VendorUser>> ListAsync(
        CancellationToken cancellationToken = default);

    ValueTask<VendorUser> CreateAsync(
        CreateVendorUser request,
        string actorSubject,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorUser> UpdateAsync(
        Guid vendorUserId,
        UpdateVendorUser request,
        string actorSubject,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
