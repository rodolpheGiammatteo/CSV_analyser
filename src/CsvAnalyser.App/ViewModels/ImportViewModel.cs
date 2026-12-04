using System.Collections.ObjectModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CsvAnalyser.Core.Import;

namespace CsvAnalyser.App.ViewModels;

/// <summary>One column of the file in the import assistant: what was detected and what is chosen.</summary>
public sealed partial class ImportColumnViewModel(int index, Action changed) : ObservableObject
{
    public int Index { get; } = index;

    public string Number => (Index + 1).ToString(CultureInfo.CurrentCulture);

    [ObservableProperty]
    private string _detectedName = "";

    [ObservableProperty]
    private string _detectedText = "";

    /// <summary>Empty = the detected name.</summary>
    [ObservableProperty]
    private string _name = "";

    /// <summary>Empty = the detected unit.</summary>
    [ObservableProperty]
    private string _unit = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsFormat))]
    private ColumnType _type;

    /// <summary>For a date: an exact format such as "dd/MM/yyyy HH:mm:ss" (empty = recognized automatically).</summary>
    [ObservableProperty]
    private string _dateFormat = "";

    public bool NeedsFormat => Type == ColumnType.DateTime;

    partial void OnNameChanged(string value) => changed();

    partial void OnUnitChanged(string value) => changed();

    partial void OnTypeChanged(ColumnType value) => changed();

    partial void OnDateFormatChanged(string value) => changed();

    public ColumnSetting? ToSetting()
    {
        bool any = Name.Trim().Length > 0 || Unit.Trim().Length > 0 || Type != ColumnType.Auto;
        return any
            ? new ColumnSetting
            {
                Index = Index,
                Name = Name.Trim().Length > 0 ? Name.Trim() : null,
                Unit = Unit.Trim().Length > 0 ? Unit.Trim() : null,
                Type = Type,
                DateFormat = Type == ColumnType.DateTime && DateFormat.Trim().Length > 0 ? DateFormat.Trim() : null,
            }
            : null;
    }
}

/// <summary>
/// The import assistant: the raw lines of the file, its reading settings (separators, lines, column types, time
/// column) and the first rows decoded with them, refreshed a moment after each change. Nothing is opened until "Ouvrir".
/// </summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _loading;

    public ImportViewModel(string path, ImportSettings? initial, string? doubt, string? profilePattern)
    {
        Path = path;
        Doubt = doubt;
        _refresh.Tick += (_, _) =>
        {
            _refresh.Stop();
            Refresh();
        };
        _loading = true;
        Load(initial ?? new ImportSettings());
        SaveProfile = profilePattern is not null;
        ProfilePattern = profilePattern ?? ImportProfile.SuggestPattern(path);
        _loading = false;
        Refresh();
    }

    public string Path { get; }

    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Why the assistant opened by itself (detection doubtful or failed), else null.</summary>
    public string? Doubt { get; }

    public bool HasDoubt => Doubt is not null;

    // ---- choices

    public static IReadOnlyList<StyleChoice<string>> Encodings { get; } =
    [
        new("", "Automatique"), new("utf-8", "UTF-8"), new("utf-16", "UTF-16"), new("windows-1252", "Windows-1252 (ANSI)"),
    ];

    public static IReadOnlyList<StyleChoice<string>> Delimiters { get; } =
    [
        new("", "Automatique"), new(";", "« ; »"), new(",", "« , »"), new("\t", "Tabulation"), new("|", "« | »"), new(" ", "Espace"),
    ];

    public static IReadOnlyList<StyleChoice<string>> Decimals { get; } =
    [
        new("", "Automatique"), new(",", "Virgule « , »"), new(".", "Point « . »"),
    ];

    public static IReadOnlyList<StyleChoice<ColumnType>> Types { get; } =
    [
        new(ColumnType.Auto, "Automatique"),
        new(ColumnType.Number, "Nombre"),
        new(ColumnType.DateTime, "Date et heure"),
        new(ColumnType.Clock, "Heure ou durée (h:mm:ss)"),
        new(ColumnType.EpochSeconds, "Temps Unix (s)"),
        new(ColumnType.EpochMilliseconds, "Temps Unix (ms)"),
        new(ColumnType.Ignore, "Ignorer"),
    ];

    /// <summary>"Automatique", "Aucun (n° de ligne)", then the columns.</summary>
    [ObservableProperty]
    private IReadOnlyList<StyleChoice<int>> _timeChoices = [];

    // ---- settings

    [ObservableProperty]
    private string _encoding = "";

    [ObservableProperty]
    private string _delimiter = "";

    [ObservableProperty]
    private string _decimal = "";

    /// <summary>Empty = automatic; "0" = no header.</summary>
    [ObservableProperty]
    private string _headerLine = "";

    [ObservableProperty]
    private string _unitLine = "";

    [ObservableProperty]
    private string _firstDataLine = "";

    /// <summary>int.MinValue = automatic, -1 = none, else a column.</summary>
    [ObservableProperty]
    private int _timeColumn = int.MinValue;

    public ObservableCollection<ImportColumnViewModel> Columns { get; } = [];

    // ---- profile

    [ObservableProperty]
    private bool _saveProfile;

    [ObservableProperty]
    private string _profilePattern = "";

    // ---- preview

    [ObservableProperty]
    private string _rawText = "";

    [ObservableProperty]
    private DataView? _decoded;

    [ObservableProperty]
    private string _detectedSummary = "";

    [ObservableProperty]
    private string _error = "";

    partial void OnEncodingChanged(string value) => Changed();

    partial void OnDelimiterChanged(string value) => Changed();

    partial void OnDecimalChanged(string value) => Changed();

    partial void OnHeaderLineChanged(string value) => Changed();

    partial void OnUnitLineChanged(string value) => Changed();

    partial void OnFirstDataLineChanged(string value) => Changed();

    partial void OnTimeColumnChanged(int value) => Changed();

    private void Changed()
    {
        if (_loading)
            return;
        _refresh.Stop();
        _refresh.Start();
    }

    private void Load(ImportSettings s)
    {
        Encoding = s.Encoding ?? "";
        Delimiter = s.Delimiter?.ToString() ?? "";
        Decimal = s.DecimalSeparator?.ToString() ?? "";
        HeaderLine = s.HeaderLine?.ToString(CultureInfo.CurrentCulture) ?? "";
        UnitLine = s.UnitLine?.ToString(CultureInfo.CurrentCulture) ?? "";
        FirstDataLine = s.FirstDataLine?.ToString(CultureInfo.CurrentCulture) ?? "";
        TimeColumn = s.TimeColumn ?? int.MinValue;
        Columns.Clear();
        foreach (var c in s.Columns.OrderBy(c => c.Index))
        {
            while (Columns.Count < c.Index)
                Columns.Add(new ImportColumnViewModel(Columns.Count, Changed));
            Columns.Add(new ImportColumnViewModel(c.Index, Changed)
            {
                Name = c.Name ?? "", Unit = c.Unit ?? "", Type = c.Type, DateFormat = c.DateFormat ?? "",
            });
        }
    }

    /// <summary>Back to the automatic detection.</summary>
    public void Reset()
    {
        _loading = true;
        Load(new ImportSettings());
        _loading = false;
        Refresh();
    }

    /// <summary>The settings as chosen (null values keep the detection).</summary>
    public ImportSettings ToSettings()
    {
        static int? Line(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int n) ? n : null;
        return new ImportSettings
        {
            Encoding = Encoding.Length > 0 ? Encoding : null,
            Delimiter = Delimiter.Length > 0 ? Delimiter[0] : null,
            DecimalSeparator = Decimal.Length > 0 ? Decimal[0] : null,
            HeaderLine = Line(HeaderLine),
            UnitLine = Line(UnitLine),
            FirstDataLine = Line(FirstDataLine),
            TimeColumn = TimeColumn == int.MinValue ? null : TimeColumn,
            Columns = Columns.Select(c => c.ToSetting()).OfType<ColumnSetting>().ToList(),
        };
    }

    /// <summary>Reads the file again with the current settings: raw lines, detected columns, decoded rows.</summary>
    public void Refresh()
    {
        ImportPreview preview;
        try
        {
            preview = ImportPreview.Read(Path, ToSettings());
            Error = "";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            return;
        }
        var format = preview.Format;

        RawText = string.Join("\n", preview.RawLines.Select((l, i) => $"{i + 1,4} │ {Mark(i, format)} {l}"));
        DetectedSummary = L.F("Séparateur {0}, décimale « {1} », {2} colonne(s), en-tête ligne {3}, valeurs à partir de la ligne {4}",
            format.Delimiter switch { '\t' => L.T("tabulation"), ' ' => L.T("espace"), var d => $"« {d} »" },
            format.DecimalSeparator, format.ColumnCount,
            format.HeaderLineIndex >= 0 ? (format.HeaderLineIndex + 1).ToString(CultureInfo.CurrentCulture) : L.T("aucune"),
            format.FirstDataLineIndex + 1);

        _loading = true;
        while (Columns.Count < format.ColumnCount)
            Columns.Add(new ImportColumnViewModel(Columns.Count, Changed));
        while (Columns.Count > format.ColumnCount)
            Columns.RemoveAt(Columns.Count - 1);
        for (int c = 0; c < format.ColumnCount; c++)
        {
            Columns[c].DetectedName = format.Units[c].Length > 0 ? $"{format.DisplayNames[c]} [{format.Units[c]}]" : format.DisplayNames[c];
            Columns[c].DetectedText = KindText(format, c);
        }
        var timeChoices = new List<StyleChoice<int>> { new(int.MinValue, "Automatique"), new(-1, "Aucun (n° de ligne)") };
        timeChoices.AddRange(Enumerable.Range(0, format.ColumnCount).Select(c => new StyleChoice<int>(c, format.DisplayNames[c])));
        TimeChoices = timeChoices;
        if (TimeColumn >= format.ColumnCount)
            TimeColumn = int.MinValue;
        _loading = false;

        Decoded = BuildTable(preview);
    }

    /// <summary>"▶" before the header line, "u" before the units, "·" before the first values.</summary>
    private static string Mark(int line, CsvFormat f) =>
        line == f.HeaderLineIndex ? "▶" : line == f.UnitLineIndex ? "u" : line == f.FirstDataLineIndex ? "·" : " ";

    private static string KindText(CsvFormat f, int c) => f.Kinds[c] switch
    {
        ColumnKind.Numeric when f.UnpaddedMilliseconds is { } m && m[c] => L.T("Secondes et millisecondes sans zéros (663.99 = 663,099 s)"),
        ColumnKind.Numeric => L.F("Nombre (décimale « {0} »)", f.DecimalOf(c)),
        ColumnKind.Date when f.DateParsers[c] is { IsClock: true } => L.T("Heure ou durée"),
        ColumnKind.Date => L.T("Date et heure"),
        ColumnKind.Text => L.T("Texte (ignoré)"),
        _ => L.T("Ignorée"),
    };

    /// <summary>The first rows as they will be read; an unreadable value shows "⚠ text".</summary>
    private DataView BuildTable(ImportPreview preview)
    {
        var f = preview.Format;
        var table = new DataTable();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        for (int c = 0; c < f.ColumnCount; c++)
        {
            string name = Columns[c].Name.Trim().Length > 0 ? Columns[c].Name.Trim() : f.DisplayNames[c];
            string unique = name;
            for (int n = 2; !used.Add(unique); n++)
                unique = $"{name} ({n})";
            names.Add(unique);
            table.Columns.Add(unique.Replace(".", "·").Replace("/", "∕").Replace("[", "(").Replace("]", ")"), typeof(string));
        }
        foreach (var row in preview.Rows)
        {
            var values = new object[f.ColumnCount];
            for (int c = 0; c < f.ColumnCount; c++)
                values[c] = CellText(f, c, row[c], Columns[c].Type);
            table.Rows.Add(values);
        }
        return table.DefaultView;
    }

    private static string CellText(CsvFormat f, int c, PreviewCell cell, ColumnType chosen)
    {
        if (cell.IsError)
            return "⚠ " + cell.Raw;
        if (double.IsNaN(cell.Value))
            return f.Kinds[c] is ColumnKind.Text or ColumnKind.Empty ? cell.Raw : "";
        double v = cell.Value;
        return f.Kinds[c] switch
        {
            ColumnKind.Date when f.DateParsers[c] is { IsClock: true } => TimeSpan.FromSeconds(v).ToString(v >= 86400 ? @"d\.hh\:mm\:ss\.fff" : @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture),
            ColumnKind.Date => DateParser.Reference.AddSeconds(v).ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.CurrentCulture),
            _ when chosen == ColumnType.EpochSeconds => DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(v * 1000)).LocalDateTime.ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.CurrentCulture),
            _ when chosen == ColumnType.EpochMilliseconds => DateTimeOffset.FromUnixTimeMilliseconds((long)v).LocalDateTime.ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.CurrentCulture),
            _ => v.ToString("G10", CultureInfo.CurrentCulture),
        };
    }
}
