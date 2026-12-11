namespace Contentverse.Modules.Configuration.Tests;

public sealed class IntegrationRetryPolicyTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(20, 60)]
    public void DelayForAttempt_UsesBoundedExponentialBackoff(int attempt, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), IntegrationRetryPolicy.DelayForAttempt(attempt));
    }
}
