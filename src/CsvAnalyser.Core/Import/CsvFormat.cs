using System.Text;

namespace CsvAnalyser.Core.Import;

public enum ColumnKind
{
    Numeric,
    Date,
    Text,
    /// <summary>No header and no value (typically created by a trailing delimiter).</summary>
    Empty,
}

public sealed class CsvFormat
{
    public required Encoding Encoding { get; init; }

    public required char Delimiter { get; init; }

    public required char DecimalSeparator { get; init; }

    /// <summary>
    /// Decimal separator of each column when it differs from <see cref="DecimalSeparator"/> (null = the same for all):
    /// a logger may write its time with a dot and its measurements with a comma in quotes ("0,037").
    /// </summary>
    public char[]? ColumnDecimals { get; init; }

    public char DecimalOf(int column) => ColumnDecimals is { } d && column < d.Length ? d[column] : DecimalSeparator;

    /// <summary>
    /// Columns of seconds whose milliseconds are written without leading zeros ("663.99" = 663.099 s), found because
    /// read as decimals they go back while read as milliseconds they are ascending. Null when there is none.
    /// </summary>
    public bool[]? UnpaddedMilliseconds { get; init; }

    /// <summary>The number reader of a column (its decimal separator, its milliseconds).</summary>
    public NumberParser NumberParserOf(int column) =>
        new(DecimalOf(column), UnpaddedMilliseconds is { } m && column < m.Length && m[column]);

    /// <summary>Raw line index of the header, or -1 when the file has none.</summary>
    public required int HeaderLineIndex { get; init; }

    /// <summary>Raw line index of a units row placed under the header, or -1.</summary>
    public required int UnitLineIndex { get; init; }

    public required int FirstDataLineIndex { get; init; }

    public required string[] Headers { get; init; }

    /// <summary>Unit per column (from a units row or from "[unit]" in the header), empty when unknown.</summary>
    public required string[] Units { get; init; }

    public required string[] DisplayNames { get; init; }

    public required ColumnKind[] Kinds { get; init; }

    public required DateParser?[] DateParsers { get; init; }

    /// <summary>
    /// Date columns holding only a time of day ("0:00", "14:05:30"): combined with the date column before them
    /// ("Date" + "Heure" in two columns), else read as seconds since midnight. Null when there is none.
    /// </summary>
    public bool[]? TimeOfDay { get; init; }

    /// <summary>The X axis chosen in the import assistant: a header ("" = none, the row number); null = detected.</summary>
    public string? ForcedTimeColumn { get; init; }

    /// <summary>How the chosen time column is read (Unix seconds or milliseconds, date, number).</summary>
    public ColumnType ForcedTimeType { get; init; }

    public int ColumnCount => Headers.Length;
}
