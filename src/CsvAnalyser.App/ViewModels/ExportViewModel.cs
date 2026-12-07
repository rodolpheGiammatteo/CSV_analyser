using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CsvAnalyser.Core.Export;

namespace CsvAnalyser.App.ViewModels;

public enum ExportRangeKind
{
    All,
    Visible,
    BetweenCursors,
}

/// <summary>Choices of the CSV export window.</summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private ExportRangeKind _range = ExportRangeKind.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _plottedOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private string _delimiter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    private string _decimal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _includeDate;

    /// <summary>
    /// Several files: the index of the file exported (its rows), or <see cref="MainViewModel.ExportAllFiles"/> (every
    /// curve on the rows of the opened file).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(CanIncludeDate), nameof(CanIncludeZones), nameof(FileHelp))]
    private int _file;

    /// <summary>A last column with the name of the annotation zone(s) containing each row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _includeZones;

    public ExportViewModel(MainViewModel main)
    {
        _main = main;
        var ranges = new List<StyleChoice<ExportRangeKind>> { new(ExportRangeKind.All, "Toutes les données") };
        if (main.PlotView?.XRange is { } x)
        {
            ranges.Add(new(ExportRangeKind.Visible,
                L.F("Plage visible ({0} → {1})", MainViewModel.FormatValue(x.Min, ""), MainViewModel.FormatValue(x.Max, ""))));
        }
        if (main.IsMeasuring && main.MeasureA is { } a && main.MeasureB is { } b)
        {
            ranges.Add(new(ExportRangeKind.BetweenCursors,
                L.F("Entre les curseurs X1 et X2 ({0} → {1})", MainViewModel.FormatValue(Math.Min(a, b), ""), MainViewModel.FormatValue(Math.Max(a, b), ""))));
            _range = ExportRangeKind.BetweenCursors;
        }
        RangeChoices = ranges;

        if (main.HasSeveralFiles)
        {
            FileChoices =
            [
                new(MainViewModel.ExportAllFiles, L.F("Tous les fichiers, sur les lignes de « {0} »", main.Sources[0].DisplayName)),
                .. main.Sources.Select(s => new StyleChoice<int>(s.Index, L.F("{0} seul", s.DisplayName))),
            ];
            _file = MainViewModel.ExportAllFiles;
        }
        int plotted = main.PlottedChannels.Count;
        ColumnChoices =
        [
            new(true, L.F("Courbes affichées ({0})", plotted)),
            new(false, L.F("Toutes les colonnes ({0})", main.Channels.Count)),
        ];
        _plottedOnly = plotted > 0;
        _delimiter = DelimiterChoices.Any(c => c.Value == main.ExportDelimiter) ? main.ExportDelimiter : ";";
        _decimal = DecimalChoices.Any(c => c.Value == main.ExportDecimal) ? main.ExportDecimal : ",";
        _includeDate = CanIncludeDate;
        _includeZones = CanIncludeZones;
    }

    /// <summary>The file chosen (the opened one for "all files").</summary>
    private DataSource Source => File > 0 && File < _main.Sources.Count ? _main.Sources[File] : _main.Sources[0];

    public bool HasSeveralFiles => FileChoices.Count > 0;

    public IReadOnlyList<StyleChoice<int>> FileChoices { get; } = [];

    public string FileHelp => File == MainViewModel.ExportAllFiles
        ? L.T("Les courbes des autres fichiers sont lues à l'heure de chaque ligne (interpolées, vides hors de leur plage) ; « — fichier » suit leur nom.")
        : L.T("Les lignes et les colonnes de ce fichier seulement, avec ses courbes calculées.");

    public IReadOnlyList<StyleChoice<ExportRangeKind>> RangeChoices { get; }

    public IReadOnlyList<StyleChoice<bool>> ColumnChoices { get; }

    public static IReadOnlyList<StyleChoice<string>> DelimiterChoices { get; } =
    [
        new(";", "Point-virgule  ;"),
        new(",", "Virgule  ,"),
        new("\t", "Tabulation"),
    ];

    public static IReadOnlyList<StyleChoice<string>> DecimalChoices { get; } =
    [
        new(",", "Virgule  (1,5)"),
        new(".", "Point  (1.5)"),
    ];

    public bool CanIncludeDate => Source.Dataset.Time?.Origin is not null;

    /// <summary>The zones are anchored to the rows of the opened file.</summary>
    public bool CanIncludeZones => _main.HasZones && Source.IsPrimary;

    public string? Error => Delimiter == Decimal ? L.T("Le séparateur de colonnes et la décimale doivent être différents.") : null;

    public bool CanExport => Error is null;

    public string Summary
    {
        get
        {
            int columns = _main.ExportColumnCount(PlottedOnly, File) + (IncludeDate && CanIncludeDate ? 1 : 0) + (IncludeZones && CanIncludeZones ? 1 : 0);
            return L.F("{0:N0} lignes × {1} colonnes (la colonne X en premier)", MainViewModel.CountRows(Rows), columns);
        }
    }

    public string SuggestedFileName =>
        Path.GetFileNameWithoutExtension(Source.FilePath) + " - export.csv";

    public ExportRows Rows => Range switch
    {
        ExportRangeKind.Visible when _main.PlotView?.XRange is { } x => _main.RowsInXRange(x.Min, x.Max, Source),
        ExportRangeKind.BetweenCursors when _main.MeasureA is { } a && _main.MeasureB is { } b && _main.SelectedXAxis is not null
            => _main.RowsInXRange(Math.Min(a, b), Math.Max(a, b), Source),
        _ => ExportRows.All(Source.Dataset.RowCount),
    };

    public IReadOnlyList<ExportColumn> Columns => _main.ExportColumnsFor(PlottedOnly, File);

    public CsvExportOptions Options => new()
    {
        Delimiter = Delimiter[0],
        DecimalSeparator = Decimal[0],
        DateColumn = IncludeDate && Source.Dataset.Time is { Origin: { } origin } time
            ? new ExportDateColumn(L.T("Date et heure"), origin, time.Channel.Values)
            : null,
        TextColumns = IncludeZones && CanIncludeZones ? [_main.ZoneExportColumn()] : [],
    };

    /// <summary>Remembers the separators for the next export.</summary>
    public void RememberChoices()
    {
        _main.ExportDelimiter = Delimiter;
        _main.ExportDecimal = Decimal;
    }
}
