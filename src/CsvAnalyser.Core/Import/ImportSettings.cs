using System.Text.RegularExpressions;

namespace CsvAnalyser.Core.Import;

/// <summary>How a column is read when the automatic detection is overridden (import assistant).</summary>
public enum ColumnType
{
    /// <summary>As detected.</summary>
    Auto,
    Number,
    /// <summary>A date and time, with <see cref="ColumnSetting.DateFormat"/> or recognized automatically.</summary>
    DateTime,
    /// <summary>"h:mm[:ss[.fff]]": a time of day or a duration.</summary>
    Clock,
    EpochSeconds,
    EpochMilliseconds,
    /// <summary>Not read.</summary>
    Ignore,
}

/// <summary>One column of the import assistant: what it overrides (null = as detected).</summary>
public sealed class ColumnSetting
{
    /// <summary>0-based position in the line.</summary>
    public int Index { get; set; }

    public string? Name { get; set; }

    public string? Unit { get; set; }

    public ColumnType Type { get; set; }

    /// <summary>For <see cref="ColumnType.DateTime"/>: an exact .NET format such as "dd/MM/yyyy HH:mm:ss.fff".</summary>
    public string? DateFormat { get; set; }

    /// <summary>For <see cref="ColumnType.Number"/>: its own decimal separator.</summary>
    public char? Decimal { get; set; }
}

/// <summary>
/// What the import assistant overrides in the automatic detection; every null value keeps what was detected.
/// Line numbers are 1-based, as shown in the assistant (0 = none).
/// </summary>
public sealed class ImportSettings
{
    /// <summary>"utf-8", "utf-16", "windows-1252"…; null = detected.</summary>
    public string? Encoding { get; set; }

    public char? Delimiter { get; set; }

    public char? DecimalSeparator { get; set; }

    /// <summary>Line of the column names (1-based), 0 = no header.</summary>
    public int? HeaderLine { get; set; }

    /// <summary>Line of the units (1-based), 0 = none.</summary>
    public int? UnitLine { get; set; }

    /// <summary>First line of values (1-based).</summary>
    public int? FirstDataLine { get; set; }

    /// <summary>The X axis by default: a column index, -1 = none (row number); null = detected.</summary>
    public int? TimeColumn { get; set; }

    public List<ColumnSetting> Columns { get; set; } = [];

    public ColumnSetting? Column(int index) => Columns.FirstOrDefault(c => c.Index == index);

    /// <summary>Nothing overridden.</summary>
    public bool IsEmpty => Encoding is null && Delimiter is null && DecimalSeparator is null && HeaderLine is null
        && UnitLine is null && FirstDataLine is null && TimeColumn is null
        && Columns.All(c => c.Type == ColumnType.Auto && c.Name is null && c.Unit is null);

    public ImportSettings Clone() => new()
    {
        Encoding = Encoding, Delimiter = Delimiter, DecimalSeparator = DecimalSeparator, HeaderLine = HeaderLine,
        UnitLine = UnitLine, FirstDataLine = FirstDataLine, TimeColumn = TimeColumn,
        Columns = Columns.Select(c => new ColumnSetting
        {
            Index = c.Index, Name = c.Name, Unit = c.Unit, Type = c.Type, DateFormat = c.DateFormat, Decimal = c.Decimal,
        }).ToList(),
    };
}

/// <summary>Import settings saved for a kind of file ("MeasurementLog*.csv"): used whenever such a file is opened.</summary>
public sealed class ImportProfile
{
    public string Pattern { get; set; } = "*.csv";

    public ImportSettings Settings { get; set; } = new();

    /// <summary>The file name matches the pattern ("*" any text, "?" one character, case ignored).</summary>
    public bool Matches(string path)
    {
        string name = Path.GetFileName(path);
        string regex = "^" + Regex.Escape(Pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(name, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>A pattern for files of the same kind: the digits of the name become "*" ("MeasurementLog20261130 (2).csv" → "MeasurementLog*.csv").</summary>
    public static string SuggestPattern(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        string generic = Regex.Replace(name, @"[\d\s()_\-.]*\d[\d\s()_\-.]*", "*");
        generic = Regex.Replace(generic, @"\*+", "*").Trim();
        return (generic.Length == 0 ? "*" : generic) + ext;
    }

    /// <summary>The first profile matching the file, or null.</summary>
    public static ImportProfile? Find(IEnumerable<ImportProfile> profiles, string path) =>
        profiles.FirstOrDefault(p => p.Matches(path));
}
