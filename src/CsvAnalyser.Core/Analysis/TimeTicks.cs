using System.Globalization;

namespace CsvAnalyser.Core.Analysis;

/// <summary>How a time axis (values in seconds from the first sample) is labelled.</summary>
public enum TimeAxisFormat
{
    Seconds,
    Minutes,
    Hours,
    /// <summary>Time of day ("14:35"), from the date of the first sample.</summary>
    ClockTime,
    /// <summary>Date and time ("30/11 14:35"), from the date of the first sample.</summary>
    DateTime,
}

/// <summary>
/// Ticks of a time axis whose values are seconds from the first sample: round values in seconds, minutes or hours,
/// or round clock times (every 10 min, 1 h, 6 h, 1 day…) when the start date is known.
/// </summary>
public static class TimeTicks
{
    private static readonly double[] ClockSteps =
    [
        1, 2, 5, 10, 15, 30,
        60, 120, 300, 600, 900, 1800,
        3600, 7200, 10800, 21600, 43200,
        86400, 172800, 604800, 2592000,
    ];

    /// <summary>The unit written after "Temps" for that format ("s", "min", "h"), empty for clock and date.</summary>
    public static string Unit(TimeAxisFormat format) => format switch
    {
        TimeAxisFormat.Seconds => "s",
        TimeAxisFormat.Minutes => "min",
        TimeAxisFormat.Hours => "h",
        _ => "",
    };

    /// <summary>
    /// About <paramref name="maxTicks"/> ticks over [min, max] (seconds from <paramref name="origin"/>), as
    /// (position in seconds, label). Clock and date formats need the origin; without it they count from 0.
    /// </summary>
    public static IReadOnlyList<(double Position, string Label)> Generate(double min, double max, TimeAxisFormat format,
        DateTime? origin, int maxTicks, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var ticks = new List<(double, string)>();
        if (!double.IsFinite(min) || !double.IsFinite(max) || max <= min || maxTicks < 1)
            return ticks;

        if (format is TimeAxisFormat.Seconds or TimeAxisFormat.Minutes or TimeAxisFormat.Hours)
        {
            double scale = format switch { TimeAxisFormat.Minutes => 1 / 60.0, TimeAxisFormat.Hours => 1 / 3600.0, _ => 1 };
            double step = NiceStep((max - min) * scale / maxTicks);
            int decimals = Math.Max(0, (int)Math.Ceiling(-Math.Log10(step) - 1e-9));
            for (double u = Math.Ceiling(min * scale / step) * step; u <= max * scale + step * 1e-9; u += step)
            {
                double rounded = Math.Round(u, decimals);
                ticks.Add((rounded / scale, rounded.ToString("F" + decimals, culture)));
            }
            return ticks;
        }

        // Clock or date: round times of day, counted from the midnight before the first sample.
        double span = max - min;
        double clockStep = ClockSteps.FirstOrDefault(s => span / s <= maxTicks, ClockSteps[^1]);
        var start = origin ?? new System.DateTime(2000, 1, 1);
        double midnight = (start - start.Date).TotalSeconds; // seconds from that midnight to the first sample
        bool showDate = format == TimeAxisFormat.DateTime || origin is not null && (start.AddSeconds(max).Date != start.AddSeconds(min).Date);
        for (double abs = Math.Ceiling((min + midnight) / clockStep) * clockStep; abs <= max + midnight + 1e-6; abs += clockStep)
        {
            double position = abs - midnight;
            var time = start.Date.AddSeconds(Math.Round(abs, 3));
            string label = origin is null && format == TimeAxisFormat.ClockTime
                ? Elapsed(abs, clockStep)
                : Clock(time, clockStep, showDate, culture);
            ticks.Add((position, label));
        }
        return ticks;
    }

    /// <summary>The value at x as written on that axis (cursor, measurements).</summary>
    public static string Format(double seconds, TimeAxisFormat format, DateTime? origin, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return format switch
        {
            TimeAxisFormat.Minutes => (seconds / 60).ToString("0.######", culture) + " min",
            TimeAxisFormat.Hours => (seconds / 3600).ToString("0.######", culture) + " h",
            TimeAxisFormat.ClockTime when origin is { } o => o.AddSeconds(seconds).ToString("HH:mm:ss.fff", culture),
            TimeAxisFormat.DateTime when origin is { } o => o.AddSeconds(seconds).ToString("dd/MM/yyyy HH:mm:ss.fff", culture),
            _ => seconds.ToString("0.######", culture) + " s",
        };
    }

    private static string Clock(System.DateTime time, double step, bool showDate, CultureInfo culture)
    {
        if (step >= 86400)
            return time.ToString("dd/MM/yyyy", culture);
        string clock = time.ToString(step < 60 ? "HH:mm:ss" : "HH:mm", culture);
        return showDate ? time.ToString("dd/MM", culture) + "\n" + clock : clock;
    }

    private static string Elapsed(double seconds, double step)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return step < 60 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalHours}:{t.Minutes:00}";
    }

    /// <summary>1, 2 or 5 times a power of ten, at least <paramref name="rough"/>.</summary>
    private static double NiceStep(double rough)
    {
        if (!(rough > 0))
            return 1;
        double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        foreach (double m in new[] { 1.0, 2, 5, 10 })
        {
            if (m * power >= rough)
                return m * power;
        }
        return 10 * power;
    }
}
