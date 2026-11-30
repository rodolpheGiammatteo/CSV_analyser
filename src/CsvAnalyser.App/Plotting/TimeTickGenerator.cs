using CsvAnalyser.Core.Analysis;
using ScottPlot;

namespace CsvAnalyser.App.Plotting;

/// <summary>
/// Ticks of the X axis when it is the time (seconds from the first sample), labelled in minutes, hours, time of day
/// or date and time (Core <see cref="TimeTicks"/>). Regenerated at each render, so they follow the zoom.
/// </summary>
public sealed class TimeTickGenerator(TimeAxisFormat format, DateTime? origin, float scale) : ITickGenerator
{
    public Tick[] Ticks { get; set; } = [];

    public int MaxTickCount { get; set; } = 1000;

    public void Regenerate(CoordinateRange range, Edge edge, PixelLength size, Paint paint, LabelStyle labelStyle)
    {
        // About one label every 90 px (130 px for a time of day or a date, wider).
        float perTick = (format is TimeAxisFormat.ClockTime or TimeAxisFormat.DateTime ? 130 : 90) * scale;
        int count = Math.Clamp((int)(size.Length / Math.Max(1, perTick)), 2, 20);
        Ticks = TimeTicks.Generate(range.Min, range.Max, format, origin, count)
            .Select(t => new Tick(t.Position, t.Label, true))
            .ToArray();
    }
}
