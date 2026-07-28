namespace Contentverse.Platform.Time;

public interface ISystemClock
{
    DateTimeOffset UtcNow { get; }
}
