using System.Globalization;
using CsvAnalyser.Core.Analysis;

namespace CsvAnalyser.Tests;

public class TimeTicksTests
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    [Fact]
    public void Minutes_RoundValuesInMinutes()
    {
        var ticks = TimeTicks.Generate(0, 6000, TimeAxisFormat.Minutes, null, 6, Fr);
        Assert.Equal(["0", "20", "40", "60", "80", "100"], ticks.Select(t => t.Label));
        Assert.Equal(1200, ticks[1].Position, 9);
    }

    [Fact]
    public void Hours_WithDecimalsWhenShort()
    {
        var ticks = TimeTicks.Generate(0, 1800, TimeAxisFormat.Hours, null, 5, Fr);
        Assert.Equal("0,1", ticks[1].Label);
        Assert.Equal(360, ticks[1].Position, 9);
    }

    [Fact]
    public void ClockTime_RoundTimesOfDayFromTheFirstSample()
    {
        // First sample at 14:32:20, 1 h 41 min of data: ticks on round quarters of an hour.
        var origin = new DateTime(2026, 11, 30, 14, 32, 20);
        var ticks = TimeTicks.Generate(0, 6073, TimeAxisFormat.ClockTime, origin, 8, Fr);
        Assert.Equal("14:45", ticks[0].Label);
        Assert.Equal(12 * 60 + 40, ticks[0].Position, 6); // 14:45 - 14:32:20
        Assert.Equal("15:00", ticks[1].Label);
        Assert.All(ticks, t => Assert.DoesNotContain("\n", t.Label));
    }

    [Fact]
    public void DateTime_ShowsTheDate_AndDaysForLongSpans()
    {
        var origin = new DateTime(2026, 10, 30, 0, 0, 0);
        var month = TimeTicks.Generate(0, 31 * 86400, TimeAxisFormat.DateTime, origin, 6, Fr);
        Assert.Equal("06/11/2026", month[1].Label); // weekly ticks
        var hours = TimeTicks.Generate(0, 6 * 3600, TimeAxisFormat.DateTime, origin, 6, Fr);
        Assert.Equal("30/10\n01:00", hours[1].Label);
    }

    [Fact]
    public void Format_WritesTheCursorValueInTheChosenUnit()
    {
        var origin = new DateTime(2026, 11, 30, 14, 32, 20);
        Assert.Equal("1,5 min", TimeTicks.Format(90, TimeAxisFormat.Minutes, origin, Fr));
        Assert.Equal("14:33:50.000", TimeTicks.Format(90, TimeAxisFormat.ClockTime, origin, Fr));
        Assert.Equal("90 s", TimeTicks.Format(90, TimeAxisFormat.Seconds, origin, Fr));
    }
}
