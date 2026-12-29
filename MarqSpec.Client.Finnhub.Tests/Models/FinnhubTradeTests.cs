using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;

namespace MarqSpec.Client.Finnhub.Tests.Models;

/// <summary>
/// <see cref="FinnhubTrade"/> keeps value equality now that it carries a list (gh#34). A record compares a list by
/// reference, so without this two identical prints would compare unequal, and a consumer's dedup would let both
/// through.
/// </summary>
public class FinnhubTradeTests
{
    private static readonly DateTimeOffset _at = DateTimeOffset.FromUnixTimeMilliseconds(1767225600000);

    [Fact]
    public void Equals_ShouldCompareConditionsByContent()
    {
        FinnhubTrade left = new("SPY", 501m, 10m, _at, ["1", "12"]);
        FinnhubTrade right = new("SPY", 501m, 10m, _at, ["1", "12"]);

        left.Should().Be(right);
        left.GetHashCode().Should().Be(right.GetHashCode());
    }

    [Fact]
    public void Equals_ShouldTellTradesApart_WhenTheirConditionsDiffer()
    {
        FinnhubTrade left = new("SPY", 501m, 10m, _at, ["1", "12"]);

        left.Should().NotBe(left with { Conditions = ["1"] });
        left.Should().NotBe(left with { Conditions = ["12", "1"] });
    }

    [Fact]
    public void Constructor_ShouldDefaultToNoConditions()
    {
        FinnhubTrade trade = new("SPY", 501m, 10m, _at);

        trade.Conditions.Should().BeEmpty();
        trade.Should().Be(new FinnhubTrade("SPY", 501m, 10m, _at, []));
    }
}
