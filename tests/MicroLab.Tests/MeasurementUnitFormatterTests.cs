using System.Globalization;
using MicroLab.App;

namespace MicroLab.Tests;

public sealed class MeasurementUnitFormatterTests
{
    [Theory]
    [InlineData(999.96, 4, "1,000 мм")]
    [InlineData(999.4, 4, "999,4 мкм")]
    [InlineData(1000, 4, "1,000 мм")]
    public void LengthSwitchesUnitsAfterSignificantDigitRounding(double value, int digits, string expected)
    {
        Assert.Equal(expected, MeasurementUnitFormatter.Length(value, digits, CultureInfo.GetCultureInfo("ru-RU")));
    }

    [Fact]
    public void AreaSwitchesUnitsAfterSignificantDigitRounding()
    {
        Assert.Equal("1,000 мм²", MeasurementUnitFormatter.Area(999_996, 4, CultureInfo.GetCultureInfo("ru-RU")));
    }
}
