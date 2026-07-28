namespace Contentverse.Modules.Licensing;

public sealed record ConcurrentSeatAcquisition(
    bool Acquired,
    string ReasonCode,
    Guid? LeaseId,
    DateTimeOffset? ExpiresAt);
