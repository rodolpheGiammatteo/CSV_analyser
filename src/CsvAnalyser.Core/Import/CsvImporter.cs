using System.Diagnostics;
using CsvAnalyser.Core.Data;

namespace CsvAnalyser.Core.Import;

public static class CsvImporter
{
    public const int DefaultBatchSize = 32_768;
    private const int ParallelChunk = 2_048;

    /// <summary>Reads a CSV file; <paramref name="settings"/> (import assistant, profile) overrides the detection.</summary>
    public static Dataset Load(string path, IProgress<double>? progress = null, CancellationToken ct = default,
        int batchSize = DefaultBatchSize, ImportSettings? settings = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var format = CsvFormatDetector.Detect(path, settings);
        var columns = Enumerable.Range(0, format.ColumnCount)
            .Where(c => format.Kinds[c] is ColumnKind.Numeric or ColumnKind.Date)
            .ToArray();

        var batches = new List<double[][]>();
        var batchLengths = new List<int>();
        // One parser per column: a column may use the other decimal separator (see CsvFormat.ColumnDecimals).
        var dot = new NumberParser('.');
        var comma = new NumberParser(',');
        var numbers = columns.Select(c => format.DecimalOf(c) == ',' ? comma : dot).ToArray();

        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan))
        using (var reader = new StreamReader(stream, format.Encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20))
        {
            for (int i = 0; i < format.FirstDataLineIndex; i++)
            {
                if (reader.ReadLine() is null)
                    break;
            }

            double length = Math.Max(1, stream.Length);
            Task<double[][]>? pending = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var lines = ReadBatch(reader, batchSize);
                if (pending is not null)
                {
                    batches.Add(pending.GetAwaiter().GetResult());
                    pending = null;
                }
                if (lines.Length == 0)
                    break;

                batchLengths.Add(lines.Length);
                pending = Task.Run(() => ParseBatch(lines, format, columns, numbers, ct), ct);
                progress?.Report(stream.Position / length);
            }
        }

        int rowCount = batchLengths.Sum();
        var channels = new List<Channel>(columns.Length);
        for (int k = 0; k < columns.Length; k++)
        {
            var values = new double[rowCount];
            int offset = 0;
            for (int b = 0; b < batches.Count; b++)
            {
                Array.Copy(batches[b][k], 0, values, offset, batchLengths[b]);
                offset += batchLengths[b];
                batches[b][k] = null!;
            }

            int c = columns[k];
            channels.Add(new Channel(format.Headers[c], values)
            {
                DisplayName = format.DisplayNames[c],
                Unit = format.Units[c],
            });
        }

        var kinds = columns.Select(c => format.Kinds[c]).ToList();
        CombineDateAndTimeOfDay(format, columns, channels, kinds);
        var time = TimeDetector.Detect(channels, kinds.ToArray(), format.ForcedTimeColumn, format.ForcedTimeType);
        progress?.Report(1);

        return new Dataset
        {
            FilePath = path,
            Format = format,
            Channels = channels,
            RowCount = rowCount,
            Time = time,
            IgnoredColumns = Enumerable.Range(0, format.ColumnCount)
                .Where(c => format.Kinds[c] == ColumnKind.Text)
                .Select(c => format.Headers[c])
                .ToList(),
            LoadDuration = stopwatch.Elapsed,
        };
    }

    /// <summary>
    /// A time-of-day column ("Heure": 0:00, 0:01…, read as seconds from midnight): when a column of whole dates comes
    /// before it ("Date": 30/10/2026), the two are combined into that date column (then the time axis) and the
    /// time-of-day column is dropped; alone, a time of day that goes back past midnight continues on the next day.
    /// </summary>
    private static void CombineDateAndTimeOfDay(CsvFormat format, int[] columns, List<Channel> channels, List<ColumnKind> kinds)
    {
        if (format.TimeOfDay is not { } timeOfDay)
            return;
        const double Day = 86400;
        for (int k = channels.Count - 1; k >= 0; k--)
        {
            if (!timeOfDay[columns[k]])
                continue;
            var seconds = channels[k].Values;
            channels[k].Unit = "s";

            int d = k - 1;
            while (d >= 0 && (kinds[d] != ColumnKind.Date || timeOfDay[columns[d]]))
                d--;
            if (d < 0)
            {
                UnwrapMidnight(seconds);
                channels[k].InvalidateCache();
                continue;
            }
            var dates = channels[d].Values;
            if (!dates.All(v => double.IsNaN(v) || v == Math.Floor(v / Day) * Day))
                continue; // not whole days: a date and time already
            for (int i = 0; i < dates.Length; i++)
                dates[i] += seconds[i];
            channels[d].DisplayName = $"{channels[d].DisplayName} {channels[k].DisplayName}";
            channels[d].InvalidateCache();
            channels.RemoveAt(k);
            kinds.RemoveAt(k);
        }
    }

    /// <summary>A time of day alone (no date) that goes back by more than 12 h has passed midnight: next day.</summary>
    private static void UnwrapMidnight(double[] seconds)
    {
        const double Day = 86400;
        double days = 0, previous = double.NaN;
        for (int i = 0; i < seconds.Length; i++)
        {
            double v = seconds[i];
            if (!double.IsFinite(v))
                continue;
            if (v < Day && previous - v > Day / 2)
                days += Day;
            previous = v;
            seconds[i] = v + days;
        }
    }

    private static string[] ReadBatch(StreamReader reader, int batchSize)
    {
        var lines = new List<string>(batchSize);
        while (lines.Count < batchSize && reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                lines.Add(line.TrimStart('\uFEFF')); // some exporters start every line with a byte order mark
        }
        return lines.ToArray();
    }

    private static double[][] ParseBatch(string[] lines, CsvFormat format, int[] columns, NumberParser[] numbers, CancellationToken ct)
    {
        int n = lines.Length;
        var result = new double[columns.Length][];
        for (int k = 0; k < columns.Length; k++)
            result[k] = new double[n];

        int lastColumn = columns.Length == 0 ? 0 : columns[^1] + 1;
        int chunks = (n + ParallelChunk - 1) / ParallelChunk;
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = ct }, chunk =>
        {
            var ranges = new Range[Math.Max(1, lastColumn)];
            int end = Math.Min(n, (chunk + 1) * ParallelChunk);
            for (int i = chunk * ParallelChunk; i < end; i++)
            {
                ReadOnlySpan<char> line = lines[i];
                int count = FieldSplitter.Split(line, format.Delimiter, ranges);
                for (int k = 0; k < columns.Length; k++)
                {
                    int c = columns[k];
                    if (c >= count)
                    {
                        result[k][i] = double.NaN;
                        continue;
                    }
                    var field = line[ranges[c]];
                    result[k][i] = format.DateParsers[c] is { } dates ? dates.Parse(field) : numbers[k].Parse(field);
                }
            }
        });
        return result;
    }
}
