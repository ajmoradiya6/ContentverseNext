namespace Contentverse.Modules.Identity;

public sealed record ResolvedAccessProfile(
    Guid AccessProfileId,
    string ProfileCode,
    string DisplayName,
    Guid? SeatPoolId,
    string? SeatPoolCode,
    int Priority);
