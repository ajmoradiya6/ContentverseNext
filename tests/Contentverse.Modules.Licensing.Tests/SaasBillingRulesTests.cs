using Contentverse.Modules.Licensing;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class SaasBillingRulesTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_001)]
    public void ValidateSeatIncrease_RejectsOutOfRangeQuantity(int requestedSeats)
    {
        var result = SaasBillingRules.ValidateSeatIncrease(5, requestedSeats);

        Assert.False(result.IsValid);
        Assert.Equal("InvalidSeatQuantity", result.ErrorCode);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public void ValidateSeatIncrease_RejectsNonIncrease(int requestedSeats)
    {
        var result = SaasBillingRules.ValidateSeatIncrease(5, requestedSeats);

        Assert.False(result.IsValid);
        Assert.Equal("SeatIncreaseRequired", result.ErrorCode);
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(9_999, 10_000)]
    public void ValidateSeatIncrease_AllowsIncrease(int currentSeats, int requestedSeats)
    {
        var result = SaasBillingRules.ValidateSeatIncrease(currentSeats, requestedSeats);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
    }
}
