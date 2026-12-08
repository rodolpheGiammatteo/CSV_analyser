using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.App.Services;
using CsvAnalyser.App.Theming;
using CsvAnalyser.Core.Data;
using CsvAnalyser.Core.Import;
using Microsoft.Win32;

namespace CsvAnalyser.App.ViewModels;

public enum PlotChange
{
    Dataset,
    Curves,
    XAxis,
    Theme,
    PlotFont,
    /// <summary>Title or legend of a graph.</summary>
    GraphAppearance,
    AutoScaleX,
    AutoScaleY,
    /// <summary>Name, unit, color or style of a curve: updated in place, the view is kept.</summary>
    Appearance,
    /// <summary>Auto/manual range of an axis or zero alignment of a graph: Y ranges are recomputed.</summary>
    AxisSettings,
    AutoScale,
    UndoView,
    RedoView,
    /// <summary>Measurement cursors shown or hidden.</summary>
    Measure,
    /// <summary>Number of columns of graphs.</summary>
    Layout,
    /// <summary>Which mouse button zooms and which pans.</summary>
    MouseButtons,
    /// <summary>Background grid settings (applied in place).</summary>
    Grid,
    /// <summary>Annotations added, moved, edited, shown or hidden (redrawn in place).</summary>
    Annotations,
    /// <summary>The X offset of a compared file changed: redrawn with the same view.</summary>
    Sources,
}

public partial class MainViewModel : ObservableObject, IChannelHost
{
    private readonly AppSettings _settings;
    private bool _suppressPlotEvents;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasData))]
    [NotifyPropertyChangedFor(nameof(ShowPlotHint))]
    [NotifyPropertyChangedFor(nameof(PlotHint))]
    [NotifyPropertyChangedFor(nameof(ShowFileDropZone))]
    private Dataset? _dataset;

    [ObservableProperty]
    private XAxisOption? _selectedXAxis;

    [ObservableProperty]
    private PlotTheme _selectedTheme;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private double _loadProgress;

    [ObservableProperty]
    private string _statusText = L.T("Ouvrez un fichier CSV ou glissez-le dans la fenêtre.");

    [ObservableProperty]
    private string _title = AppInfo.FullTitle;

    [ObservableProperty]
    private string _cursorXText = L.T("Survolez le graphe");

    /// <summary>Set by the plot controller from its zoom history. Only grays the buttons out (see HistoryButton style).</summary>
    [ObservableProperty]
    private bool _canUndoView;

    [ObservableProperty]
    private bool _canRedoView;

    /// <summary>Zoom factor of the toolbar, side panel and status bar (1 = 100 %).</summary>
    [ObservableProperty]
    private double _uiScale;

    /// <summary>Zoom factor of the plot texts (ticks, axis labels, legend).</summary>
    [ObservableProperty]
    private double _plotFontScale;

    /// <summary>Space between stacked graphs: 1 = automatic (room for the hidden X ticks), 0 = graphs almost touching.</summary>
    [ObservableProperty]
    private double _graphSpacing;

    public const double MinUiScale = 0.7, MaxUiScale = 1.5;
    public const double MinPlotFontScale = 0.6, MaxPlotFontScale = 2.0;

    public MainViewModel(AppSettings settings)
    {
        _settings = settings;
        _selectedTheme = PlotThemes.ByName(settings.ThemeName);
        _uiScale = ClampOrDefault(settings.UiScale, MinUiScale, MaxUiScale);
        _plotFontScale = ClampOrDefault(settings.PlotFontScale, MinPlotFontScale, MaxPlotFontScale);
        _graphSpacing = double.IsFinite(settings.GraphSpacing) ? Math.Clamp(settings.GraphSpacing, 0, 1) : 1;
        _cursorPanelPlacement = Enum.IsDefined(settings.CursorPanel) ? settings.CursorPanel : CursorPanelPlacement.Left;
        _showCursorLabels = settings.ShowCursorLabels;
        _splitMode = Enum.IsDefined(settings.SplitMode) ? settings.SplitMode : PlotSplit.None;
        _reopenLayout = settings.ReopenLayout is { } reopen && Enum.IsDefined(reopen) ? reopen
            : settings.RestoreLayout ? LayoutRestore.Ask : LayoutRestore.Never;
        _leftDragZooms = settings.LeftDragZooms;
        _xAxisPlacement = Enum.IsDefined(settings.XAxisPlacement) ? settings.XAxisPlacement : XAxisPlacement.Bottom;
        _checkUpdatesAtStartup = settings.CheckUpdatesAtStartup;
        _installUpdatesAutomatically = settings.InstallUpdatesAutomatically;
        _compareSameColor = settings.CompareSameColor;
        ChannelsView = CollectionViewSource.GetDefaultView(Channels);
        ChannelsView.Filter = o => MatchesSearch((ChannelItemViewModel)o);
        Channels.CollectionChanged += (_, _) => SyncComputedXAxisOptions();
        PlottedChannels.CollectionChanged += (_, _) =>
        {
            RefreshPlottedFilter();
            OnPropertyChanged(nameof(ShowPlotHint));
            OnPropertyChanged(nameof(PlotHint));
        };
    }

    public event EventHandler<PlotChange>? PlotChanged;

    /// <summary>The user preferences (window placement is saved by the main window).</summary>
    public AppSettings Settings => _settings;

    public ObservableCollection<ChannelItemViewModel> Channels { get; } = [];

    public ICollectionView ChannelsView { get; }

    public ObservableCollection<ChannelItemViewModel> PlottedChannels { get; } = [];

    public ObservableCollection<XAxisOption> XAxisOptions { get; } = [];

    public IReadOnlyList<PlotTheme> Themes => PlotThemes.All;

    public bool HasData => Dataset is not null;

    public bool ShowPlotHint => HasData && PlottedChannels.Count == 0;

    /// <summary>Before any file is open, the plot area is a drop zone.</summary>
    public bool ShowFileDropZone => !HasData;

    public string PlotHint => L.T("Cochez des courbes dans la liste pour les afficher, ou faites-les glisser sur le graphe");

    /// <summary>The X axis is the time column: its labels can be in s, min, h, time of day or date (<see cref="XTimeFormat"/>).</summary>
    public bool IsTimeAxis => SelectedXAxis?.Channel is { } ch && ch == Dataset?.Time?.Channel;

    /// <summary>How the time axis is labelled; the values stay in seconds (measurements, formulas, export).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(XAxisLabel))]
    private CsvAnalyser.Core.Analysis.TimeAxisFormat _xTimeFormat;

    /// <summary>The formats offered: time of day and date only when the start date is known.</summary>
    public IReadOnlyList<StyleChoice<CsvAnalyser.Core.Analysis.TimeAxisFormat>> XTimeFormatChoices =>
    [
        new(CsvAnalyser.Core.Analysis.TimeAxisFormat.Seconds, "Secondes"),
        new(CsvAnalyser.Core.Analysis.TimeAxisFormat.Minutes, "Minutes"),
        new(CsvAnalyser.Core.Analysis.TimeAxisFormat.Hours, "Heures"),
        .. Dataset?.Time?.Origin is not null
            ? new StyleChoice<CsvAnalyser.Core.Analysis.TimeAxisFormat>[] { new(CsvAnalyser.Core.Analysis.TimeAxisFormat.ClockTime, "Heure de la journée") }
            : [],
        .. Dataset is { } ds && HasRealDate(ds)
            ? new StyleChoice<CsvAnalyser.Core.Analysis.TimeAxisFormat>[] { new(CsvAnalyser.Core.Analysis.TimeAxisFormat.DateTime, "Date et heure") }
            : [],
    ];

    /// <summary>The start has a real date (a time of day alone is counted from the reference day, 01/01/2000).</summary>
    private static bool HasRealDate(Dataset ds) =>
        ds.Time?.Origin is { } o && o.Date != CsvAnalyser.Core.Import.DateParser.Reference.Date;

    partial void OnXTimeFormatChanged(CsvAnalyser.Core.Analysis.TimeAxisFormat value)
    {
        if (Dataset is not null)
            CursorXText = "";
        RaisePlotChanged(PlotChange.GraphAppearance); // the X axis labels, one undo step
    }

    public string XAxisLabel
    {
        get
        {
            var option = SelectedXAxis;
            if (option?.Channel is null)
                return L.T("N° de ligne");
            if (option.Channel == Dataset?.Time?.Channel)
                return XTimeFormat switch
                {
                    CsvAnalyser.Core.Analysis.TimeAxisFormat.Minutes => L.T("Temps (min)"),
                    CsvAnalyser.Core.Analysis.TimeAxisFormat.Hours => L.T("Temps (h)"),
                    CsvAnalyser.Core.Analysis.TimeAxisFormat.ClockTime => L.T("Heure"),
                    CsvAnalyser.Core.Analysis.TimeAxisFormat.DateTime => L.T("Date et heure"),
                    _ => string.IsNullOrEmpty(option.Channel.Unit) ? L.T("Temps") : L.F("Temps ({0})", option.Channel.Unit),
                };
            return string.IsNullOrEmpty(option.Channel.Unit) ? option.Channel.DisplayName : $"{option.Channel.DisplayName} ({option.Channel.Unit})";
        }
    }

    public string FormatX(double x)
    {
        string text = x.ToString("0.######", CultureInfo.CurrentCulture);
        var time = Dataset?.Time;
        if (SelectedXAxis?.Channel is { } ch && time is not null && ch == time.Channel)
        {
            if (XTimeFormat != CsvAnalyser.Core.Analysis.TimeAxisFormat.Seconds)
            {
                string shown = CsvAnalyser.Core.Analysis.TimeTicks.Format(x, XTimeFormat, time.Origin);
                return XTimeFormat is CsvAnalyser.Core.Analysis.TimeAxisFormat.Minutes or CsvAnalyser.Core.Analysis.TimeAxisFormat.Hours
                    ? $"t = {shown}" + (time.Origin is { } o ? $"   ({o.AddSeconds(x):dd/MM/yyyy HH:mm:ss.fff})" : "")
                    : shown;
            }
            text = $"t = {text} {ch.Unit}".TrimEnd();
            if (time.Origin is { } origin)
                text += $"   ({origin.AddSeconds(x):dd/MM/yyyy HH:mm:ss.fff})";
            return text;
        }
        return $"x = {text}";
    }

    public static string FormatValue(double value, string unit)
    {
        if (double.IsNaN(value))
            return "—";
        string text = value.ToString("G6", CultureInfo.CurrentCulture);
        return string.IsNullOrEmpty(unit) ? text : $"{text} {unit}";
    }

    private bool CanOpen() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Ouvrir un fichier CSV ou un projet"),
            Filter = L.T("Fichiers CSV ou projets (*.csv;*.txt;*.json)|*.csv;*.txt;*.json|Fichiers CSV (*.csv;*.txt)|*.csv;*.txt|Projets (*.json)|*.json|Tous les fichiers (*.*)|*.*"),
        };
        if (_settings.LastDirectory is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;

        if (dialog.ShowDialog() == true)
            await LoadFileAsync(dialog.FileName);
    }

    /// <summary>Opens a CSV file, or a project (.json) with its CSV file (dialog, drop, command line).</summary>
    public async Task LoadFileAsync(string path)
    {
        if (IsLoading)
            return;
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            await OpenProjectFileAsync(path);
            return;
        }
        if (Dataset is not null && !ConfirmSaveChanges(L.T("d'ouvrir un autre fichier")))
            return;
        if (await LoadCsvAsync([path], restoreSession: true))
        {
            ProjectPath = null;
            ResetHistory();
            AddRecent(path);
        }
    }

    /// <summary>
    /// Reads one CSV file, or several put end to end (ordered by their start when they carry a date);
    /// <paramref name="restoreSession"/> brings back the layout that file (or that set of files) had when last left.
    /// </summary>
    /// <param name="forced">Import settings for the (first) file: assistant, project; else its profile, else its session's.</param>
    private async Task<bool> LoadCsvAsync(IReadOnlyList<string> paths, bool restoreSession, ImportSettings? forced = null)
    {
        if (IsLoading || paths.Count == 0)
            return false;

        SaveSession();
        IsLoading = true;
        LoadProgress = 0;
        string current = paths[0];
        try
        {
            var parts = new List<Dataset>();
            ImportSettings? firstSettings = null;
            for (int i = 0; i < paths.Count; i++)
            {
                current = paths[i];
                StatusText = paths.Count == 1
                    ? L.F("Chargement de {0}…", Path.GetFileName(current))
                    : L.F("Chargement de {0} ({1}/{2})…", Path.GetFileName(current), i + 1, paths.Count);
                int done = i;
                var progress = new Progress<double>(p => LoadProgress = (done + p) * 100 / paths.Count);
                string file = current;
                var settings = (i == 0 ? forced : null) ?? ImportSettingsFor(file)
                    ?? (paths.Count == 1 && restoreSession ? SessionStore.TryLoad(paths)?.Import : null);
                Dataset part;
                try
                {
                    part = await Task.Run(() => CsvImporter.Load(file, progress, settings: settings));
                }
                catch (Exception ex) when (paths.Count == 1 && ex is IOException or InvalidDataException or FormatException
                    or ArgumentException or IndexOutOfRangeException or NotSupportedException)
                {
                    // Unreadable as detected: the assistant may find the right settings.
                    if (AskImportSettings(file, settings, L.F("La lecture automatique a échoué : {0}", ex.Message)) is not { } chosen)
                        throw;
                    settings = chosen;
                    part = await Task.Run(() => CsvImporter.Load(file, progress, settings: settings));
                }
                // Read automatically but probably wrong: offer the assistant (once).
                if (paths.Count == 1 && settings is null && ImportCheck.Doubt(part) is { } doubt
                    && MessageBox.Show(L.F("« {0} » semble mal lu : {1}.\n\nOuvrir l'assistant d'import pour choisir comment le lire ?", Path.GetFileName(file), doubt),
                        L.T("Lecture du fichier"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes
                    && AskImportSettings(file, null, L.F("Détection douteuse : {0}.", doubt)) is { } better)
                {
                    settings = better;
                    part = await Task.Run(() => CsvImporter.Load(file, progress, settings: settings));
                }
                if (i == 0)
                    firstSettings = settings;
                parts.Add(part);
            }
            var dataset = parts.Count == 1 ? parts[0] : DatasetConcat.Concatenate(DatasetConcat.OrderByStart(parts));
            _importSettings = parts.Count == 1 ? firstSettings : null;
            ApplyDataset(dataset);
            IsLoading = false; // the compared files of the session load next
            if (restoreSession)
                await RestoreSessionAsync(dataset.SourceFiles);
            _settings.LastDirectory = Path.GetDirectoryName(paths[0]);
            _settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            string path = current;
            StatusText = L.F("Impossible de lire {0} : {1}", Path.GetFileName(path), ex.Message);
            MessageBox.Show(ex.Message, L.T("Erreur de lecture"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyDataset(Dataset dataset)
    {
        _suppressPlotEvents = true;
        _xAxisSyncSuspended = true;
        try
        {
            PlottedChannels.Clear();
            Channels.Clear();
            XAxisOptions.Clear();
            Graphs.Clear();
            Graphs.Add(NewGraph());

            // A new file starts with its time in seconds (its session or project may choose another format).
#pragma warning disable MVVMTK0034
            _xTimeFormat = CsvAnalyser.Core.Analysis.TimeAxisFormat.Seconds;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(XTimeFormat));
            var primary = ResetSources(dataset);
            foreach (var channel in dataset.Channels)
                Channels.Add(new ChannelItemViewModel(channel, this) { Source = primary });

            XAxisOption? timeOption = null;
            if (dataset.Time is { } time)
            {
                timeOption = new XAxisOption(time.Channel, isTime: true);
                XAxisOptions.Add(timeOption);
            }
            var rowOption = new XAxisOption(null);
            XAxisOptions.Add(rowOption);
            foreach (var channel in dataset.Channels.Where(c => c != dataset.Time?.Channel))
                XAxisOptions.Add(new XAxisOption(channel));

            ForgetMeasureCursors();
            ForgetMeasureY();
            Annotations.Clear(); // they belong to the previous file (its session keeps them)
            Dataset = dataset;
            OnPropertyChanged(nameof(HasAnnotations));
            OnPropertyChanged(nameof(HasZones));
            SelectedXAxis = timeOption ?? rowOption;
            Title = (dataset.IsConcatenated
                ? L.F("{0} + {1} fichier(s)", Path.GetFileName(dataset.FilePath), dataset.SourceFiles.Count - 1)
                : Path.GetFileName(dataset.FilePath)) + $" — {AppInfo.FullTitle}";
            StatusText = BuildStatus(dataset);
        }
        finally
        {
            _suppressPlotEvents = false;
            _xAxisSyncSuspended = false;
        }
        RaisePlotChanged(PlotChange.Dataset);
    }

    private static string BuildStatus(Dataset ds)
    {
        var f = ds.Format;
        string delimiter = f.Delimiter switch { '\t' => L.T("tabulation"), ';' => "« ; »", ',' => "« , »", var c => $"« {c} »" };
        string status = L.F("{0:N0} lignes × {1} courbes — séparateur {2}, décimale « {3} » — chargé en {4:0.00} s", ds.RowCount, ds.Channels.Count, delimiter, f.DecimalSeparator, ds.LoadDuration.TotalSeconds);
        if (ds.Time?.Origin is { } origin)
            status += HasRealDate(ds) ? L.F(" — début {0:dd/MM/yyyy HH:mm:ss}", origin) : L.F(" — début {0:HH:mm:ss}", origin);
        if (ds.IgnoredColumns.Count > 0)
            status += L.F(" — {0} colonne(s) texte ignorée(s)", ds.IgnoredColumns.Count);
        if (ds.IsConcatenated)
            status += L.F(" — {0} fichiers mis bout à bout", ds.SourceFiles.Count);
        return status;
    }

    void IChannelHost.OnPlottedChanged(ChannelItemViewModel item)
    {
        if (item.IsPlotted)
        {
            if (PlottedChannels.Contains(item))
                return;
            if (item.Graph is null || !Graphs.Contains(item.Graph))
                item.Graph = Graphs[0];
            if (!item.IsColorCustom)
                item.Color = CompareColor(item) ?? NextColor(except: item);
            PlottedChannels.Add(item);
        }
        else
        {
            PlottedChannels.Remove(item);
            item.CursorText = "";
            RemoveEmptyGraphs();
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    // ---- Stacked graphs ----

    private int _nextGraphId;

    /// <summary>The stacked graphs, top to bottom. There is always at least one.</summary>
    public ObservableCollection<GraphViewModel> Graphs { get; } = [];

    /// <summary>Lets the axes window show the current range when switching an axis to manual. Set by the plot controller.</summary>
    public Func<GraphViewModel, string, (double Min, double Max)?>? CurrentAxisRange { get; set; }

    public IReadOnlyList<GraphSpec> BuildLayout() => GraphLayout.Build(Graphs, PlottedChannels);

    /// <summary>The graphs drawn: <see cref="BuildLayout"/> without the hidden ones.</summary>
    public IReadOnlyList<GraphSpec> BuildPlotLayout() => GraphLayout.Build(VisibleGraphs, PlottedChannels.Where(IsShown));

    /// <summary>
    /// The graphs not hidden, in order (the plot's graph indexes refer to this list); a graph whose curves all belong
    /// to hidden files is left out too.
    /// </summary>
    public IReadOnlyList<GraphViewModel> VisibleGraphs => Graphs
        .Where(g => !g.IsHidden && (PlottedChannels.All(c => c.Graph != g) || PlottedChannels.Any(c => c.Graph == g && IsShown(c))))
        .ToList();

    private GraphViewModel NewGraph() => new(
        ++_nextGraphId,
        onSettingsChanged: () => RaisePlotChanged(PlotChange.AxisSettings),
        onAppearanceChanged: () => RaisePlotChanged(PlotChange.GraphAppearance))
    {
        Number = Graphs.Count + 1,
        OnLayoutChangedHandler = () => RaisePlotChanged(PlotChange.Layout),
    };

    /// <summary>The plotted curves grouped by graph, for the cursor card.</summary>
    public ObservableCollection<CursorGroup> CursorGroups { get; } = [];

    private void RefreshCursorGroups()
    {
        CursorGroups.Clear();
        var visible = VisibleGraphs;
        foreach (var graph in visible)
        {
            var curves = PlottedChannels.Where(c => c.Graph == graph && IsShown(c)).ToList();
            if (curves.Count > 0)
                CursorGroups.Add(new CursorGroup(graph, curves, ShowTitle: visible.Count > 1));
        }
    }

    /// <summary>Puts a curve in a graph (null = a new graph at the bottom) and plots it if needed.</summary>
    public void MoveChannelToGraph(ChannelItemViewModel item, GraphViewModel? target)
    {
        if (target is null)
        {
            if (item.IsPlotted && item.Graph is { } current && Graphs.Contains(current)
                && PlottedChannels.All(c => c == item || c.Graph != current))
                return; // Already alone in its graph: a new graph would change nothing.
            target = NewGraph();
            Graphs.Add(target);
        }

        bool wasPlotted = item.IsPlotted;
        item.Graph = target;
        if (wasPlotted)
        {
            RemoveEmptyGraphs();
            RaisePlotChanged(PlotChange.Curves);
        }
        else
        {
            item.IsPlotted = true; // Raises the change itself.
        }
    }

    /// <summary>Puts several curves in one graph (null = one new graph for all of them) and plots them; one plot update.</summary>
    public void MoveChannelsToGraph(IReadOnlyList<ChannelItemViewModel> items, GraphViewModel? target)
    {
        if (items.Count <= 1)
        {
            if (items.Count == 1)
                MoveChannelToGraph(items[0], target);
            return;
        }
        _suppressPlotEvents = true;
        try
        {
            if (target is null)
            {
                target = NewGraph();
                Graphs.Add(target);
            }
            foreach (var item in items)
            {
                item.Graph = target;
                if (!item.IsPlotted)
                    item.IsPlotted = true;
            }
            RemoveEmptyGraphs();
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    /// <summary>Graph number <paramref name="index"/> (0-based), or null.</summary>
    public GraphViewModel? GraphAt(int index) => VisibleGraphs is var visible && index >= 0 && index < visible.Count ? visible[index] : null;

    private void RemoveEmptyGraphs()
    {
        for (int i = Graphs.Count - 1; i >= 0 && Graphs.Count > 1; i--)
        {
            var graph = Graphs[i];
            if (!graph.KeepWhenEmpty && !PlottedChannels.Any(c => c.Graph == graph))
                Graphs.RemoveAt(i);
        }
        for (int i = 0; i < Graphs.Count; i++)
            Graphs[i].Number = i + 1;
    }

    /// <summary>Opens the axes window, scrolled to a graph when one is given (context menu of a graph).</summary>
    public event EventHandler<GraphViewModel?>? EditAxesRequested;

    [RelayCommand]
    private void EditAxes(GraphViewModel? graph) => EditAxesRequested?.Invoke(this, graph);

    void IChannelHost.OnAppearanceChanged(ChannelItemViewModel item)
    {
        foreach (var option in XAxisOptions)
        {
            if (option.Channel == item.Channel)
                option.RefreshLabel();
        }
        if (SelectedXAxis?.Channel == item.Channel)
            OnPropertyChanged(nameof(XAxisLabel));
        RaisePlotChanged(PlotChange.Appearance);
    }

    ScottPlot.Color IChannelHost.PickAutoColor(ChannelItemViewModel item) => NextColor(except: item);

    CurveLine IChannelHost.DefaultLine(ChannelItemViewModel item) => DefaultLine(item);

    /// <summary>Opens the settings of a curve (pencil button or double-click in the list).</summary>
    public event EventHandler<ChannelItemViewModel>? EditChannelRequested;

    [RelayCommand]
    private void EditChannel(ChannelItemViewModel? item)
    {
        if (item is not null)
            EditChannelRequested?.Invoke(this, item);
    }

    private ScottPlot.Color NextColor(ChannelItemViewModel? except = null)
    {
        var palette = SelectedTheme.Palette;
        var used = PlottedChannels.Where(c => c != except).Select(c => c.Color).ToHashSet();
        foreach (var hex in palette)
        {
            var color = ScottPlot.Color.FromHex(hex);
            if (!used.Contains(color))
                return color;
        }
        return ScottPlot.Color.FromHex(palette[PlottedChannels.Count % palette.Length]);
    }

    private string _searchFilter = "";

    private bool MatchesSearch(ChannelItemViewModel item) =>
        (!ShowPlottedOnly || item.IsPlotted)
        && (_searchFilter.Length == 0
            || item.Name.Contains(_searchFilter, StringComparison.CurrentCultureIgnoreCase)
            || item.Channel.SourceName.Contains(_searchFilter, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// The list is filtered once the typing pauses (150 ms), not at each key: refreshing the view rebuilds its
    /// rows, and with several files its groups too, which made the typing lag. Clearing the box applies at once.
    /// </summary>
    private System.Windows.Threading.DispatcherTimer? _searchTimer;

    partial void OnSearchTextChanged(string value)
    {
        _searchTimer ??= CreateSearchTimer();
        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(value))
            ApplySearch();
        else
            _searchTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateSearchTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ApplySearch();
        };
        return timer;
    }

    private void ApplySearch()
    {
        string filter = (SearchText ?? "").Trim();
        if (filter == _searchFilter)
            return;
        _searchFilter = filter;
        ChannelsView.Refresh();
    }

    /// <summary>The curve list shows only the ticked curves (filter button beside the search box).</summary>
    [ObservableProperty]
    private bool _showPlottedOnly;

    partial void OnShowPlottedOnlyChanged(bool value) => ChannelsView.Refresh();

    private bool _plottedFilterRefreshPending;

    /// <summary>With the filter on, an unticked curve leaves the list (once per burst of changes, after the click).</summary>
    private void RefreshPlottedFilter()
    {
        if (!ShowPlottedOnly || _plottedFilterRefreshPending)
            return;
        _plottedFilterRefreshPending = true;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _plottedFilterRefreshPending = false;
            ChannelsView.Refresh();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>While the whole list is rebuilt (file opened, configuration or undo): synced once at the end.</summary>
    private bool _xAxisSyncSuspended;

    /// <summary>
    /// The computed curves are X axis choices too (after the file's columns). An edited curve is a new channel: the
    /// X axis follows it; a deleted one gives the X axis back to the default (time, else row number).
    /// </summary>
    private void SyncComputedXAxisOptions()
    {
        if (Dataset is null || _xAxisSyncSuspended)
            return;
        // Each added file offers its own computed curves in its X column list.
        foreach (var source in Sources.Skip(1))
            source.SetComputed(Channels.Where(c => c.IsComputed && c.Source == source).Select(c => c.Channel).ToList());
        var computed = Channels.Where(c => c.IsComputed && !c.IsCompared).Select(c => c.Channel).ToList(); // on the opened file's rows
        var selected = SelectedXAxis;
        foreach (var stale in XAxisOptions.Where(o => o.IsComputed && !computed.Contains(o.Channel!)).ToList())
            XAxisOptions.Remove(stale);
        XAxisOption? successor = null;
        foreach (var channel in computed)
        {
            if (XAxisOptions.Any(o => o.Channel == channel))
                continue;
            var option = new XAxisOption(channel, isComputed: true);
            XAxisOptions.Add(option);
            if (selected?.Channel is { } old && old.SourceName == channel.SourceName)
                successor = option;
        }
        if (selected is not null && !XAxisOptions.Contains(selected))
            SelectedXAxis = successor ?? XAxisOptions.FirstOrDefault();
    }

    /// <summary>
    /// The X axis is unordered (not a time that only goes back now and then): the curves are drawn as point clouds,
    /// without lines (same test as the plot, <see cref="CsvAnalyser.Core.Analysis.AscendingRuns.Find"/>).
    /// </summary>
    public bool IsXPointCloud => Dataset is { } ds && SelectedXAxis is { IsSorted: false } option
        && CsvAnalyser.Core.Analysis.AscendingRuns.Find(option.GetValues(ds)) is null;

    partial void OnSelectedXAxisChanged(XAxisOption? value)
    {
        ForgetMeasureCursors();
        RefreshAnnotationPositions();
        OnPropertyChanged(nameof(XAxisLabel));
        OnPropertyChanged(nameof(IsTimeAxis));
        OnPropertyChanged(nameof(XTimeFormatChoices));
        RaisePlotChanged(PlotChange.XAxis);
    }

    partial void OnSelectedThemeChanged(PlotTheme value)
    {
        // Curves whose color was picked by hand keep it; the others take the new palette.
        _suppressPlotEvents = true;
        try
        {
            for (int i = 0; i < PlottedChannels.Count; i++)
            {
                if (!PlottedChannels[i].IsColorCustom)
                    PlottedChannels[i].Color = ScottPlot.Color.FromHex(value.Palette[i % value.Palette.Length]);
            }
        }
        finally
        {
            _suppressPlotEvents = false;
        }

        _settings.ThemeName = value.Name;
        _settings.Save();
        RaisePlotChanged(PlotChange.Theme);
    }

    /// <summary>Ticks or unticks several curves at once (one plot update).</summary>
    public void SetPlotted(IEnumerable<ChannelItemViewModel> items, bool plotted)
    {
        var changed = items.Where(i => i.IsPlotted != plotted).ToList();
        if (changed.Count == 0)
            return;
        _suppressPlotEvents = true;
        try
        {
            foreach (var item in changed)
                item.IsPlotted = plotted;
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _suppressPlotEvents = true;
        try
        {
            foreach (var item in PlottedChannels.ToList())
                item.IsPlotted = false;
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    [RelayCommand]
    private void AutoScale() => RaisePlotChanged(PlotChange.AutoScale);

    [RelayCommand]
    private void AutoScaleX() => RaisePlotChanged(PlotChange.AutoScaleX);

    [RelayCommand]
    private void AutoScaleY() => RaisePlotChanged(PlotChange.AutoScaleY);

    [RelayCommand]
    private void UndoView() => Undo();

    [RelayCommand]
    private void RedoView() => Redo();

    partial void OnUiScaleChanged(double value)
    {
        _settings.UiScale = Math.Round(value, 2);
        _settings.Save();
    }

    partial void OnPlotFontScaleChanged(double value)
    {
        _settings.PlotFontScale = Math.Round(value, 2);
        _settings.Save();
        RaisePlotChanged(PlotChange.PlotFont);
    }

    partial void OnGraphSpacingChanged(double value)
    {
        _settings.GraphSpacing = Math.Round(value, 2);
        _settings.Save();
        RaisePlotChanged(PlotChange.PlotFont);
    }

    [RelayCommand]
    private void ResetDisplaySizes()
    {
        UiScale = 1;
        PlotFontScale = 1;
        GraphSpacing = 1;
    }

    private static double ClampOrDefault(double value, double min, double max) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, min, max) : 1;

    private void RaisePlotChanged(PlotChange change)
    {
        if (change is PlotChange.Curves or PlotChange.Dataset or PlotChange.Layout)
            RefreshCursorGroups();
        if (IsMeasuring && change is PlotChange.Curves or PlotChange.Dataset or PlotChange.Appearance or PlotChange.XAxis or PlotChange.Layout)
            ScheduleMeasurements();
        if (IsMeasuringY && change is PlotChange.Curves or PlotChange.Dataset or PlotChange.Appearance or PlotChange.Layout)
        {
            RefreshMeasureYChoices();
            UpdateMeasureYSummary();
        }
        if (!_suppressPlotEvents)
        {
            PlotChanged?.Invoke(this, change);
            if (change is PlotChange.Curves or PlotChange.Appearance or PlotChange.AxisSettings or PlotChange.GraphAppearance
                or PlotChange.Layout or PlotChange.XAxis or PlotChange.Measure or PlotChange.Annotations or PlotChange.Sources)
                ScheduleCommit();
        }
    }

    // ---- Cursor panel placement ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CursorGroupsOrientation))]
    [NotifyPropertyChangedFor(nameof(CursorGroupWidth))]
    private CursorPanelPlacement _cursorPanelPlacement;

    /// <summary>
    /// Fixed group width on the right and under the plot (so the panel never changes size while the values change);
    /// NaN on the left, where the column width decides.
    /// </summary>
    public double CursorGroupWidth => CursorPanelPlacement == CursorPanelPlacement.Left ? double.NaN : 280;

    /// <summary>Groups side by side when the panel is under the plot, stacked otherwise.</summary>
    public System.Windows.Controls.Orientation CursorGroupsOrientation =>
        CursorPanelPlacement == CursorPanelPlacement.Bottom
            ? System.Windows.Controls.Orientation.Horizontal
            : System.Windows.Controls.Orientation.Vertical;

    public static IReadOnlyList<StyleChoice<CursorPanelPlacement>> CursorPanelChoices { get; } =
    [
        new(CursorPanelPlacement.Left, "À gauche, sous la liste des courbes"),
        new(CursorPanelPlacement.Right, "À droite du graphe"),
        new(CursorPanelPlacement.Bottom, "Sous le graphe"),
    ];

    partial void OnCursorPanelPlacementChanged(CursorPanelPlacement value)
    {
        _settings.CursorPanel = value;
        _settings.Save();
    }

    /// <summary>Also write each curve's value in the graph, next to its point under the cursor.</summary>
    [ObservableProperty]
    private bool _showCursorLabels;

    /// <summary>Left-button drag = zoom rectangle and wheel-button drag = pan (true), or the reverse.</summary>
    [ObservableProperty]
    private bool _leftDragZooms;

    public static IReadOnlyList<StyleChoice<bool>> MouseChoices { get; } =
    [
        new(true, "Clic gauche : zoom sur un rectangle — molette : déplacer"),
        new(false, "Clic gauche : déplacer — molette : zoom sur un rectangle"),
    ];

    partial void OnLeftDragZoomsChanged(bool value)
    {
        _settings.LeftDragZooms = value;
        _settings.Save();
        RaisePlotChanged(PlotChange.MouseButtons);
    }

    /// <summary>Split view: one plot, two views side by side with their own zoom, or an overview with a magnifier.</summary>
    [ObservableProperty]
    private PlotSplit _splitMode;

    partial void OnSplitModeChanged(PlotSplit value)
    {
        _settings.SplitMode = value;
        _settings.Save();
        StatusText = value switch
        {
            PlotSplit.SideBySide => L.T("Vue scindée : deux vues côte à côte, chacune avec son zoom"),
            PlotSplit.Overview => L.T("Vue d'ensemble en haut : déplacer le cadre (ou la molette dessus) change la loupe en dessous"),
            _ => L.T("Vue normale"),
        };
    }

    [RelayCommand]
    private void SetSplitMode(string mode)
    {
        if (Enum.TryParse<PlotSplit>(mode, out var value))
            SplitMode = value;
    }

    /// <summary>Part of the second view (side by side) or of the overview, kept between sessions.</summary>
    public double SplitRatio
    {
        get => _settings.SplitRatio;
        set
        {
            _settings.SplitRatio = value;
            _settings.Save();
        }
    }

    /// <summary>Shortcut: normal → side by side → overview → normal.</summary>
    [RelayCommand]
    private void CycleSplitMode() => SplitMode = (PlotSplit)(((int)SplitMode + 1) % 3);

    partial void OnShowCursorLabelsChanged(bool value)
    {
        _settings.ShowCursorLabels = value;
        _settings.Save();
    }

    /// <summary>X axis under the bottom graph only, or under every graph (Paramètres).</summary>
    [ObservableProperty]
    private XAxisPlacement _xAxisPlacement;

    public static IReadOnlyList<StyleChoice<XAxisPlacement>> XAxisPlacementChoices { get; } =
    [
        new(XAxisPlacement.Bottom, "Sous le dernier graphe seulement"),
        new(XAxisPlacement.AllGraphs, "Sous chaque graphe, titre sous le dernier seulement"),
        new(XAxisPlacement.AllGraphsWithTitle, "Sous chaque graphe, avec son titre"),
    ];

    partial void OnXAxisPlacementChanged(XAxisPlacement value)
    {
        _settings.XAxisPlacement = value;
        _settings.Save();
        RaisePlotChanged(PlotChange.PlotFont); // rebuilt with the same view, no undo step
    }

    /// <summary>The curve leaves its graph (unticked): plot menu or cursor panel. Ctrl+Z brings it back.</summary>
    public void RemoveFromGraph(ChannelItemViewModel item) => item.IsPlotted = false;
}
