using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CsvAnalyser.Core.Data;

namespace CsvAnalyser.App.ViewModels;

/// <summary>
/// One loaded CSV file. The first one (<see cref="IsPrimary"/>) is the file that was opened; the others were added to
/// compare with it. Each file keeps its own X (its own time column, its own rows) shifted by <see cref="Offset"/>.
/// With a single file nothing of this shows: no group in the curve list, no file name after the curves.
/// </summary>
public sealed partial class DataSource : ObservableObject
{
    private readonly Action<DataSource> _offsetChanged;
    private (double[] Raw, double Offset, double[] Shifted)? _shifted;
    private double[]? _rows;
    private IReadOnlyList<Channel> _computed = [];

    public DataSource(Dataset dataset, int index, Action<DataSource> offsetChanged)
    {
        Dataset = dataset;
        Index = index;
        _offsetChanged = offsetChanged;
    }

    public Dataset Dataset { get; }

    /// <summary>0 for the opened file, then 1, 2… in the order they were added.</summary>
    public int Index { get; set; }

    public bool IsPrimary => Index == 0;

    public string FilePath => Dataset.FilePath;

    /// <summary>How an added file was read when not automatically (import assistant); kept in projects and sessions.</summary>
    public CsvAnalyser.Core.Import.ImportSettings? ImportSettings { get; init; }

    public string Name => Path.GetFileNameWithoutExtension(Dataset.FilePath);

    /// <summary>Several files are loaded: the curves show their file name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Suffix))]
    private bool _showName;

    /// <summary>" — essai 2" after the curve names when several files are loaded, else nothing.</summary>
    public string Suffix => ShowName ? " — " + Name : "";

    /// <summary>Added to every X value of this file (in the unit of the X axis), to line it up with the others.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffsetText))]
    private double _offset;

    partial void OnOffsetChanged(double value) => _offsetChanged(this);

    /// <summary>
    /// Seconds between the start of the opened file and the start of this one, when both carry a real date or Unix
    /// time: with the time as X axis, a compared file then sits at its real time; <see cref="Offset"/> adds to it.
    /// </summary>
    public double TimeShift { get; init; }

    /// <summary>"Automatique" in the X column list of a compared file: follow the main X axis.</summary>
    public const string AutoX = "";

    /// <summary>"N° de ligne" in the X column list of a compared file.</summary>
    public const string RowsX = "#rows";

    /// <summary>
    /// X of a compared file: <see cref="AutoX"/> (its time for the time axis, its column of the same name, else its
    /// rows), <see cref="RowsX"/>, or the source name of one of its columns (when its time was not recognized).
    /// </summary>
    [ObservableProperty]
    private string _xColumn = AutoX;

    partial void OnXColumnChanged(string value) => _offsetChanged(this);

    /// <summary>Restores the X column of a compared file (project, session, undo) without asking for a redraw.</summary>
    public void SetXColumnSilently(string? value)
    {
#pragma warning disable MVVMTK0034
        _xColumn = value is null || (value != RowsX && FindColumn(value) is null) ? AutoX : value;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(XColumn));
    }

    /// <summary>The choices of the X column list in the header of a compared file (its computed curves last, "ƒ").</summary>
    public IReadOnlyList<StyleChoice<string>> XChoices =>
    [
        new(AutoX, "Automatique"),
        new(RowsX, "N° de ligne"),
        .. Dataset.Channels.Select(c => new StyleChoice<string>(c.SourceName,
            string.IsNullOrEmpty(c.Unit) ? c.DisplayName : $"{c.DisplayName} [{c.Unit}]")),
        .. _computed.Select(c => new StyleChoice<string>(c.SourceName,
            "ƒ " + (string.IsNullOrEmpty(c.Unit) ? c.DisplayName : $"{c.DisplayName} [{c.Unit}]"))),
    ];

    /// <summary>The computed curves of this file (choices of its X column); kept in step by the main view model.</summary>
    public void SetComputed(IReadOnlyList<Channel> computed)
    {
        bool sameNames = computed.Select(c => c.SourceName).SequenceEqual(_computed.Select(c => c.SourceName));
        _computed = computed;
        if (!sameNames)
            OnPropertyChanged(nameof(XChoices));
    }

    /// <summary>Restores an offset (project, session, undo) without asking for a redraw.</summary>
    public void SetOffsetSilently(double value)
    {
#pragma warning disable MVVMTK0034
        _offset = value;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Offset));
        OnPropertyChanged(nameof(OffsetText));
    }

    /// <summary>The offset in the box of the file header ("+12,5"); a value that cannot be read is ignored.</summary>
    public string OffsetText
    {
        get => Offset == 0 ? "0" : Offset.ToString("+0.######;-0.######", CultureInfo.CurrentCulture);
        set
        {
            string text = (value ?? "").Trim().Replace(" ", "");
            if (text.Length == 0)
                Offset = 0;
            else if (double.TryParse(text.Replace('.', ',').Replace(',', CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0]),
                         NumberStyles.Float, CultureInfo.CurrentCulture, out double v) && double.IsFinite(v))
                Offset = v;
            OnPropertyChanged(); // the box shows the value kept
        }
    }

    /// <summary>
    /// The X values of this file for the chosen X axis, offset included: the opened file uses the option itself;
    /// another file uses its own time column for the time, its own rows for the row number, and its column of the
    /// same name for a column (else its time, else its rows).
    /// </summary>
    public double[] XValues(XAxisOption option)
    {
        double[] raw = RawX(option);
        // On the time axis, a dated file drawn on its own time sits at its real time.
        bool onRealTime = option.IsTime && (IsPrimary || SourceChannel(option) == Dataset.Time?.Channel);
        double shift = Offset + (onRealTime ? TimeShift : 0);
        if (shift == 0)
            return raw;
        if (_shifted is { } s && ReferenceEquals(s.Raw, raw) && s.Offset == shift)
            return s.Shifted;
        var shifted = new double[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            shifted[i] = raw[i] + shift;
        _shifted = (raw, shift, shifted);
        return shifted;
    }

    /// <summary>True when this file's X for that option is ascending (an offset does not change it).</summary>
    public bool IsXSorted(XAxisOption option) => SourceChannel(option)?.IsSortedAscending ?? true;

    /// <summary>This file has the X column chosen (else its curves are drawn on its time, or its rows).</summary>
    public bool HasXColumn(XAxisOption option) =>
        IsPrimary || option.Channel is null || option.IsTime || FindColumn(option.Channel.SourceName) is not null;

    private double[] RawX(XAxisOption option)
    {
        if (IsPrimary)
            return option.GetValues(Dataset);
        return SourceChannel(option)?.Values ?? Rows();
    }

    /// <summary>The column (or computed curve) used as this file's X for that option; null = its rows.</summary>
    public Channel? XChannel(XAxisOption option) => SourceChannel(option);

    private Channel? SourceChannel(XAxisOption option)
    {
        if (IsPrimary)
            return option.Channel;
        if (XColumn == RowsX)
            return null;
        if (XColumn != AutoX && FindColumn(XColumn) is { } chosen)
            return chosen;
        if (option.Channel is null)
            return null;
        if (!option.IsTime && !option.IsComputed && FindColumn(option.Channel.SourceName) is { } column)
            return column;
        return Dataset.Time?.Channel;
    }

    /// <summary>One of its columns, or one of its computed curves, by source name.</summary>
    public Channel? FindColumn(string sourceName) =>
        Dataset.Channels.FirstOrDefault(c => c.SourceName == sourceName)
        ?? _computed.FirstOrDefault(c => c.SourceName == sourceName);

    private double[] Rows()
    {
        if (_rows is null || _rows.Length != Dataset.RowCount)
        {
            _rows = new double[Dataset.RowCount];
            for (int i = 0; i < _rows.Length; i++)
                _rows[i] = i;
        }
        return _rows;
    }
}
