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
    private readonly Action<DataSource, string>? _displayChanged;
    private bool _silent;
    private (double[] Raw, double Offset, double[] Shifted)? _shifted;
    private double[]? _rows;
    private IReadOnlyList<Channel> _computed = [];

    public DataSource(Dataset dataset, int index, Action<DataSource> offsetChanged, Action<DataSource, string>? displayChanged = null)
    {
        Dataset = dataset;
        Index = index;
        _offsetChanged = offsetChanged;
        _displayChanged = displayChanged;
    }

    public Dataset Dataset { get; }

    /// <summary>0 for the opened file, then 1, 2… in the order they were added.</summary>
    public int Index { get; set; }

    public bool IsPrimary => Index == 0;

    public string FilePath => Dataset.FilePath;

    /// <summary>How an added file was read when not automatically (import assistant); kept in projects and sessions.</summary>
    public CsvAnalyser.Core.Import.ImportSettings? ImportSettings { get; init; }

    /// <summary>The file name without extension: the key of "[column — file]" in formulas (never the short name).</summary>
    public string Name => Path.GetFileNameWithoutExtension(Dataset.FilePath);

    /// <summary>Short name typed in the files window (shown after its curves); empty = the file name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName), nameof(Suffix))]
    private string _alias = "";

    partial void OnAliasChanged(string value) => NotifyDisplay(nameof(Alias));

    /// <summary>The short name, else the file name.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias.Trim();

    /// <summary>Its curves are not drawn for the moment (they stay ticked, in their graphs).</summary>
    [ObservableProperty]
    private bool _isHidden;

    partial void OnIsHiddenChanged(bool value) => NotifyDisplay(nameof(IsHidden));

    /// <summary>Colors of its curves whose color was not chosen one by one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSingleColor))]
    private FileColors _colors;

    partial void OnColorsChanged(FileColors value) => NotifyDisplay(nameof(Colors));

    public bool IsSingleColor => Colors == FileColors.Single;

    /// <summary>The color of <see cref="FileColors.Single"/>, "#RRGGBB".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SingleBrush))]
    private string _singleColor = "#1F77B4";

    partial void OnSingleColorChanged(string value) => NotifyDisplay(nameof(SingleColor));

    public System.Windows.Media.Brush SingleBrush =>
        (System.Windows.Media.Brush?)new System.Windows.Media.BrushConverter().ConvertFromString(SingleColor) ?? System.Windows.Media.Brushes.Gray;

    /// <summary>Line of its curves whose line was not chosen one by one; null = automatic.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineSetting))]
    private CurveLine? _line;

    partial void OnLineChanged(CurveLine? value) => NotifyDisplay(nameof(Line));

    /// <summary><see cref="Line"/> for the list of the files window: <see cref="CurveLine.None"/> stands for automatic.</summary>
    public CurveLine LineSetting
    {
        get => Line ?? CurveLine.None;
        set => Line = value == CurveLine.None ? null : value;
    }

    /// <summary>The choices of <see cref="Colors"/> (the opened file has no reference to follow).</summary>
    public IReadOnlyList<StyleChoice<FileColors>> ColorChoices => IsPrimary
        ? [new(FileColors.Own, "Couleurs automatiques"), new(FileColors.Single, "Une seule couleur")]
        : [new(FileColors.Own, "Couleurs automatiques"), new(FileColors.Reference, "Mêmes couleurs que la référence"), new(FileColors.Single, "Une seule couleur")];

    /// <summary>The choices of <see cref="LineSetting"/>: automatic, then the line styles.</summary>
    public static IReadOnlyList<StyleChoice<CurveLine>> LineChoices { get; } =
    [
        new(CurveLine.None, "Trait automatique"),
        .. CurveStyleChoices.Lines.Where(l => l.Value != CurveLine.None),
    ];

    /// <summary>The files of this recording (several when put end to end), with their rows and start.</summary>
    public IReadOnlyList<(string File, int Rows, DateTime? Start)> Parts()
    {
        var ds = Dataset;
        var result = new List<(string, int, DateTime?)>();
        for (int i = 0; i < ds.SourceFiles.Count; i++)
        {
            int start = i < ds.PartStarts.Count ? ds.PartStarts[i] : 0;
            int end = i + 1 < ds.PartStarts.Count ? ds.PartStarts[i + 1] - 1 : ds.RowCount; // an empty row separates two files
            DateTime? at = ds.Time is { Origin: { } origin, Channel: var time } && start < time.Values.Length && double.IsFinite(time.Values[start])
                ? origin.AddSeconds(time.Values[start])
                : null;
            result.Add((ds.SourceFiles[i], end - start, at));
        }
        return result;
    }

    private void NotifyDisplay(string property)
    {
        if (!_silent)
            _displayChanged?.Invoke(this, property);
    }

    /// <summary>Restores how it is shown (project, session, undo) without asking for a redraw.</summary>
    public void SetDisplaySilently(string? alias, bool hidden, FileColors colors, string? color, CurveLine? line)
    {
        _silent = true;
        try
        {
            Alias = alias ?? "";
            IsHidden = hidden;
            Colors = IsPrimary && colors == FileColors.Reference ? FileColors.Own : colors;
            SingleColor = color is { Length: 7 } && color[0] == '#' ? color : "#1F77B4";
            Line = line;
        }
        finally
        {
            _silent = false;
        }
    }

    /// <summary>Several files are loaded: the curves show their file name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Suffix))]
    private bool _showName;

    /// <summary>" — essai 2" after the curve names when several files are loaded, else nothing.</summary>
    public string Suffix => ShowName ? " — " + DisplayName : "";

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

/// <summary>Colors of the curves of a file whose color was not chosen one by one.</summary>
public enum FileColors
{
    /// <summary>The next colors of the palette, like any curve.</summary>
    Own,

    /// <summary>The color of the same column of the opened file (each file then has its own line pattern).</summary>
    Reference,

    /// <summary>One color for every curve of the file.</summary>
    Single,
}
