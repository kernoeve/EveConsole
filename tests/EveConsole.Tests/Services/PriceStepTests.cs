using System.Globalization;
using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class PriceStepTests
{
    [Theory]
    [InlineData("4.52", "4.53", "4.51")]
    [InlineData("99.99", "100", "99.98")]
    [InlineData("100", "100.1", "99.99")]
    [InlineData("1000", "1001", "999.9")]
    [InlineData("9999", "10000", "9998")]
    [InlineData("1234000", "1235000", "1233000")]
    [InlineData("1234500", "1235000", "1234000")]   // one from before the game rounded prices
    [InlineData("28760000000", "28770000000", "28750000000")]
    public void The_nearest_price_that_beats_another(string price, string toBuy, string toSell)
    {
        var other = decimal.Parse(price, CultureInfo.InvariantCulture);

        Assert.Equal(decimal.Parse(toBuy, CultureInfo.InvariantCulture), PriceStep.Beating(other, buying: true));
        Assert.Equal(decimal.Parse(toSell, CultureInfo.InvariantCulture), PriceStep.Beating(other, buying: false));
    }

    [Fact]
    public void Nothing_sells_for_less_than_a_hundredth() => Assert.Null(PriceStep.Beating(0.01m, buying: false));
}
