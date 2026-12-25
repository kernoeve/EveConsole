using System.Globalization;
using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class IskTextTests
{
    public IskTextTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0, "0")]
    [InlineData(612.4, "612")]
    [InlineData(840_500, "840.5K")]
    [InlineData(11_240_000, "11.24M")]
    [InlineData(1_270_000_000, "1.27B")]
    [InlineData(2_500_000_000_000, "2.50T")]
    public void An_amount_is_shortened(double isk, string text) => Assert.Equal(text, IskText.Short(isk));

    /// <summary>Several of the old ones tested the value and not its size, and wrote a loss out in full.</summary>
    [Theory]
    [InlineData(-1_270_000_000, "-1.27B")]
    [InlineData(-840_500, "-840.5K")]
    [InlineData(-12, "-12")]
    public void A_loss_is_shortened_as_a_gain_is(double isk, string text) => Assert.Equal(text, IskText.Short(isk));

    [Theory]
    [InlineData(5.23, "5.23")]
    [InlineData(2401.5, "2,401.5")]
    [InlineData(18_350, "18.35K")]
    [InlineData(3_710_000_000, "3.71B")]
    public void A_price_keeps_its_cents_while_they_matter(double isk, string text) => Assert.Equal(text, IskText.Price(isk));

    [Fact]
    public void Nothing_is_a_dash_where_a_table_asks_for_one()
    {
        Assert.Equal("—", IskText.ShortOrDash(0));
        Assert.Equal("—", IskText.PriceOrDash(0));
        Assert.Equal("1.0K", IskText.ShortOrDash(1000));
    }

    [Theory]
    [InlineData(123_456.789, "123,456.79")]
    [InlineData(-2_000_000, "-2.00M")]
    public void A_compared_column_is_exact_under_a_million(double isk, string text) => Assert.Equal(text, IskText.Exact(isk));

    [Theory]
    [InlineData(1_500, "1.5K")]
    [InlineData(-1_500_000_000, "-1.5B")]
    [InlineData(40, "40")]
    public void An_axis_is_brief(double isk, string text) => Assert.Equal(text, IskText.Axis(isk));

    [Fact]
    public void A_difference_says_which_way()
    {
        Assert.Equal("+1.20M", IskText.PriceDifference(1_200_000));
        Assert.Equal("-340", IskText.PriceDifference(-340));
    }
}
