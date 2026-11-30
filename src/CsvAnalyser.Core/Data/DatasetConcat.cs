namespace CsvAnalyser.Core.Data;

/// <summary>
/// Puts several recordings end to end (a log stopped then started again): one dataset with the rows of each file
/// in turn, so every tool (calculations, measurements, export…) works on the whole.
/// </summary>
public static class DatasetConcat
{
    /// <summary>
    /// The files in the order of their start when every one has an absolute time (date or Unix time), else in the
    /// given order.
    /// </summary>
    public static IReadOnlyList<Dataset> OrderByStart(IReadOnlyList<Dataset> parts) =>
        parts.All(p => p.Time?.Origin is not null)
            ? parts.OrderBy(p => p.Time!.Origin!.Value).ToList()
            : parts;

    /// <summary>
    /// The rows of <paramref name="parts"/> one after the other. Columns are matched by name (a column missing from a
    /// file is empty there; new columns are added after the others). The time column of the first file continues:
    /// with an absolute time every file keeps its real time (the gap between two recordings shows), else each file
    /// starts one sampling step after the end of the previous one. An empty row separates two files, so the curves
    /// break at the join.
    /// </summary>
    public static Dataset Concatenate(IReadOnlyList<Dataset> parts)
    {
        if (parts.Count == 0)
            throw new ArgumentException("No dataset to concatenate.", nameof(parts));
        if (parts.Count == 1)
            return parts[0];

        var first = parts[0];
        string? timeName = first.Time?.Channel.SourceName;
        bool absolute = parts.All(p => p.Time?.Origin is not null);
        bool everyTime = parts.All(p => p.Time is not null);

        // Columns: those of the first file, then the new ones in order of appearance.
        var columns = new List<Channel>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            foreach (var channel in part.Channels)
            {
                // Another file's own time column goes into the merged time column, not beside it.
                if (part != first && everyTime && part.Time!.Channel == channel)
                    continue;
                if (!index.ContainsKey(channel.SourceName))
                {
                    index[channel.SourceName] = columns.Count;
                    columns.Add(channel);
                }
            }
        }

        int rows = parts.Sum(p => p.RowCount) + parts.Count - 1;
        var values = columns.Select(_ => new double[rows]).ToArray();
        foreach (var column in values)
            Array.Fill(column, double.NaN);

        var starts = new List<int>();
        int row = 0;
        double previousEnd = double.NaN, previousStep = double.NaN;
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            double shift = 0;
            double[]? partTime = everyTime ? part.Time!.Channel.Values : null;
            if (partTime is not null && timeName is not null)
            {
                double start = FirstFinite(partTime);
                if (absolute)
                    shift = (part.Time!.Origin!.Value - first.Time!.Origin!.Value).TotalSeconds;
                else if (p > 0 && double.IsFinite(previousEnd))
                    shift = previousEnd + (double.IsFinite(previousStep) ? previousStep : 1) - start;
            }

            if (p > 0)
            {
                // The empty row between two files: its time sits between them (kept ascending when they do not overlap).
                if (partTime is not null && timeName is not null && index.TryGetValue(timeName, out int t))
                {
                    double next = FirstFinite(partTime) + shift;
                    values[t][row] = next > previousEnd ? (previousEnd + next) / 2 : previousEnd;
                }
                row++;
            }

            starts.Add(row);
            foreach (var channel in part.Channels)
            {
                bool isTime = partTime is not null && channel == part.Time!.Channel;
                int c = isTime && timeName is not null ? index[timeName] : index.GetValueOrDefault(channel.SourceName, -1);
                if (c < 0)
                    continue;
                var source = channel.Values;
                var target = values[c];
                if (isTime && shift != 0)
                {
                    for (int i = 0; i < source.Length; i++)
                        target[row + i] = source[i] + shift;
                }
                else
                {
                    Array.Copy(source, 0, target, row, source.Length);
                }
            }

            if (partTime is not null)
            {
                previousEnd = LastFinite(partTime) + shift;
                previousStep = MedianStep(partTime);
            }
            row += part.RowCount;
        }

        var merged = columns.Select((c, i) => new Channel(c.SourceName, values[i]) { DisplayName = c.DisplayName, Unit = c.Unit }).ToList();
        TimeInfo? time = first.Time is { } ft && timeName is not null && everyTime
            ? new TimeInfo(merged[index[timeName]], ft.Kind, ft.Origin)
            : null;
        return new Dataset
        {
            FilePath = first.FilePath,
            Format = first.Format,
            Channels = merged,
            RowCount = rows,
            Time = time,
            IgnoredColumns = parts.SelectMany(p => p.IgnoredColumns).Distinct().ToList(),
            LoadDuration = TimeSpan.FromTicks(parts.Sum(p => p.LoadDuration.Ticks)),
            SourceFiles = parts.Select(p => p.FilePath).ToList(),
            PartStarts = starts,
        };
    }

    private static double FirstFinite(double[] values)
    {
        foreach (double v in values)
            if (double.IsFinite(v))
                return v;
        return 0;
    }

    private static double LastFinite(double[] values)
    {
        for (int i = values.Length - 1; i >= 0; i--)
            if (double.IsFinite(values[i]))
                return values[i];
        return 0;
    }

    /// <summary>Median of the forward steps of a time column (its sampling period).</summary>
    private static double MedianStep(double[] t)
    {
        var steps = new List<double>();
        for (int i = 1; i < t.Length && steps.Count < 10_000; i++)
        {
            double d = t[i] - t[i - 1];
            if (double.IsFinite(d) && d > 0)
                steps.Add(d);
        }
        if (steps.Count == 0)
            return double.NaN;
        steps.Sort();
        return steps[steps.Count / 2];
    }
}
