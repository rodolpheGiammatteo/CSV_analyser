using CsvAnalyser.Core.Data;

namespace CsvAnalyser.Core.Import;

/// <summary>One cell of the decoded preview: the text in the file and the value read (NaN when unreadable).</summary>
/// <param name="IsRead">The column is read as numbers or dates (a text or ignored column is not).</param>
public readonly record struct PreviewCell(string Raw, double Value, bool IsRead = true)
{
    /// <summary>Text that should have been a value but could not be read.</summary>
    public bool IsError => IsRead && double.IsNaN(Value) && Raw.Trim().Length > 0;
}

/// <summary>
/// What the import assistant shows: the first raw lines of the file and the first data rows decoded with the
/// format (automatic, or with the settings chosen), so every choice can be checked before opening.
/// </summary>
public sealed class ImportPreview
{
    public required CsvFormat Format { get; init; }

    /// <summary>The first lines of the file as they are (byte order marks removed).</summary>
    public required IReadOnlyList<string> RawLines { get; init; }

    /// <summary>The first data rows, one cell per column.</summary>
    public required IReadOnlyList<PreviewCell[]> Rows { get; init; }

    public static ImportPreview Read(string path, ImportSettings? settings, int rawLineCount = 60, int rowCount = 15)
    {
        var format = CsvFormatDetector.Detect(path, settings);
        var lines = CsvFormatDetector.ReadSample(path, format.Encoding);
        var numbers = Enumerable.Range(0, format.ColumnCount)
            .Select(c => new NumberParser(format.DecimalOf(c)))
            .ToArray();

        var rows = new List<PreviewCell[]>();
        for (int i = format.FirstDataLineIndex; i < lines.Count && rows.Count < rowCount; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;
            var fields = FieldSplitter.SplitToStrings(lines[i], format.Delimiter, format.ColumnCount);
            var cells = new PreviewCell[format.ColumnCount];
            for (int c = 0; c < format.ColumnCount; c++)
            {
                string raw = c < fields.Length ? fields[c] : "";
                double value = format.Kinds[c] switch
                {
                    ColumnKind.Numeric => numbers[c].Parse(raw),
                    ColumnKind.Date => format.DateParsers[c]?.Parse(raw) ?? double.NaN,
                    _ => double.NaN,
                };
                cells[c] = new PreviewCell(raw, value, format.Kinds[c] is ColumnKind.Numeric or ColumnKind.Date);
            }
            rows.Add(cells);
        }
        return new ImportPreview
        {
            Format = format,
            RawLines = lines.Take(rawLineCount).ToList(),
            Rows = rows,
        };
    }
}

/// <summary>Signs that the automatic detection probably misread a file (the assistant is then offered).</summary>
public static class ImportCheck
{
    private static readonly string[] TimeWords = ["date", "time", "temps", "heure", "timestamp", "horodatage", "zeit"];

    /// <summary>Why the result looks wrong, or null when it looks fine.</summary>
    public static string? Doubt(Dataset ds)
    {
        if (ds.Channels.Count == 0)
            return L.T("aucune colonne n'a pu être lue comme des nombres ou des dates");
        if (ds.IgnoredColumns.FirstOrDefault(c => TimeWords.Any(w => c.Contains(w, StringComparison.OrdinalIgnoreCase))) is { } time)
            return L.F("la colonne « {0} » n'a pas pu être lue comme une date ou un temps", time);
        if (ds.IgnoredColumns.Count > ds.Channels.Count)
            return L.F("{0} colonnes sur {1} ont été ignorées comme du texte", ds.IgnoredColumns.Count, ds.IgnoredColumns.Count + ds.Channels.Count);
        if (ds.RowCount == 0)
            return L.T("aucune ligne de valeurs n'a été trouvée");
        return null;
    }
}
