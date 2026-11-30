using CsvAnalyser.Core.Import;

namespace CsvAnalyser.Core.Data;

public enum TimeKind
{
    /// <summary>Numeric column used as is (usually seconds).</summary>
    Numeric,
    EpochSeconds,
    EpochMilliseconds,
    DateTime,
}

/// <summary>Describes the column used as default X axis. For epoch/date columns the values were converted to seconds relative to <see cref="Origin"/>.</summary>
public sealed record TimeInfo(Channel Channel, TimeKind Kind, DateTime? Origin);

public sealed class Dataset
{
    public required string FilePath { get; init; }

    public required CsvFormat Format { get; init; }

    public required IReadOnlyList<Channel> Channels { get; init; }

    public required int RowCount { get; init; }

    public TimeInfo? Time { get; init; }

    /// <summary>Text columns that cannot be plotted.</summary>
    public IReadOnlyList<string> IgnoredColumns { get; init; } = [];

    public TimeSpan LoadDuration { get; init; }

    /// <summary>The files put end to end in this dataset (just <see cref="FilePath"/> for a single file).</summary>
    public IReadOnlyList<string> SourceFiles { get => _sourceFiles ?? [FilePath]; init => _sourceFiles = value; }

    private readonly IReadOnlyList<string>? _sourceFiles;

    /// <summary>First row of each file in <see cref="SourceFiles"/> (an empty row separates two files).</summary>
    public IReadOnlyList<int> PartStarts { get; init; } = [0];

    public bool IsConcatenated => SourceFiles.Count > 1;
}
