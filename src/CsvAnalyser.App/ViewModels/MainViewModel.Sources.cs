using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.Core.Data;
using CsvAnalyser.Core.Import;
using Microsoft.Win32;

namespace CsvAnalyser.App.ViewModels;

/// <summary>
/// Several CSV files compared: the opened file is the first <see cref="DataSource"/>; files added with
/// "Ajouter d'autres fichiers" follow, each drawn on its own X shifted by its offset. With a single file
/// nothing of this is visible (no group in the curve list, no file name after the curves).
/// </summary>
public partial class MainViewModel
{
    /// <summary>The loaded files: the opened one first, then the files added to compare.</summary>
    public ObservableCollection<DataSource> Sources { get; } = [];

    public DataSource? PrimarySource => Sources.Count > 0 ? Sources[0] : null;

    public bool HasSeveralFiles => Sources.Count > 1;

    /// <summary>Compared files: a column plotted for a file takes the color of the same column of the opened file, and a line pattern per file.</summary>
    [ObservableProperty]
    private bool _compareSameColor;

    /// <summary>
    /// The default of the files added from now on, and a shortcut for those already there: every added file not in
    /// <see cref="FileColors.Single"/> takes the colors of the reference (on) or its own (off).
    /// </summary>
    partial void OnCompareSameColorChanged(bool value)
    {
        _settings.CompareSameColor = value;
        _settings.Save();
        foreach (var source in Sources.Skip(1).Where(s => s.Colors != FileColors.Single))
            source.Colors = value ? FileColors.Reference : FileColors.Own;
    }

    /// <summary>A short name, the hidden state, the colors or the line of a file changed (files window, curve list).</summary>
    private void OnSourceDisplayChanged(DataSource source, string property)
    {
        var items = Channels.Where(c => (c.Source ?? PrimarySource) == source).ToList();
        switch (property)
        {
            case nameof(DataSource.Alias):
                foreach (var item in items)
                    item.RefreshSourceLabel();
                RaisePlotChanged(PlotChange.Sources); // legends
                break;
            case nameof(DataSource.IsHidden):
                RefreshCursorGroups();
                RaisePlotChanged(PlotChange.Sources);
                if (IsMeasuring)
                    ScheduleMeasurements();
                break;
            case nameof(DataSource.Colors) or nameof(DataSource.SingleColor):
                // Its curves, and those of the files that follow its colors.
                var recolor = items.Concat(source.IsPrimary
                    ? Channels.Where(c => c.Source is { IsPrimary: false, Colors: FileColors.Reference })
                    : []).Where(c => c.IsPlotted && !c.IsColorCustom).ToList();
                foreach (var item in recolor)
                    item.Color = CompareColor(item) ?? NextColor(except: item);
                ApplyAutoLines(items);
                RaisePlotChanged(PlotChange.Appearance);
                break;
            case nameof(DataSource.Line):
                ApplyAutoLines(items);
                RaisePlotChanged(PlotChange.Appearance);
                break;
        }
    }

    /// <summary>Asks the window to open the files window (one at a time, not modal).</summary>
    public event EventHandler? ManageFilesRequested;

    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private void ManageFiles() => ManageFilesRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The curve is drawn: its file is not hidden.</summary>
    public static bool IsShown(ChannelItemViewModel item) => item.Source is not { IsHidden: true };

    /// <summary>The X values of a curve: its file's X for the chosen X axis, offset included.</summary>
    public double[] XValuesFor(ChannelItemViewModel item) =>
        (item.Source ?? PrimarySource) is { } source && SelectedXAxis is { } option ? source.XValues(option) : [];

    /// <summary>True when the X of that curve's file is ascending.</summary>
    public bool IsXSortedFor(ChannelItemViewModel item) =>
        (item.Source ?? PrimarySource) is not { } source || SelectedXAxis is not { } option || source.IsXSorted(option);

    /// <summary>
    /// Automatic line style: a pattern per compared file when <see cref="CompareSameColor"/> is on (its curves keep the
    /// colors of the opened file), else a solid line. Set on the curve itself, so its settings show what is drawn.
    /// </summary>
    public CurveLine DefaultLine(ChannelItemViewModel item) =>
        (item.Source ?? PrimarySource)?.Line is { } chosen ? chosen
        : item.Source is { IsPrimary: false, Colors: FileColors.Reference } source
            ? (source.Index % 3) switch { 1 => CurveLine.Dashed, 2 => CurveLine.Dotted, _ => CurveLine.DenselyDashed }
            : CurveLine.Solid;

    /// <summary>The curves whose line style nobody chose follow the automatic one again.</summary>
    private void ApplyAutoLines(IEnumerable<ChannelItemViewModel> items)
    {
        foreach (var item in items.Where(c => !c.IsLineCustom))
        {
            var line = DefaultLine(item);
            if (item.Line != line)
                item.SetAutoLine(line);
        }
    }

    /// <summary>
    /// The color its file gives to a curve: the single color of the file, or the color of the same column of the
    /// opened file (<see cref="FileColors.Reference"/>); null = the next color of the palette.
    /// </summary>
    private ScottPlot.Color? CompareColor(ChannelItemViewModel item)
    {
        var source = item.Source ?? PrimarySource;
        if (source is { Colors: FileColors.Single })
            return ScottPlot.Color.FromHex(source.SingleColor);
        if (source is not { Colors: FileColors.Reference, IsPrimary: false })
            return null;
        var twin = Channels.FirstOrDefault(c => c.Source == PrimarySource && !c.IsComputed && c.Channel.SourceName == item.Channel.SourceName);
        return twin is { IsPlotted: true } || twin is { IsColorCustom: true } ? twin.Color : null;
    }

    /// <summary>The opened file becomes the only source (a new file is opened).</summary>
    private DataSource ResetSources(Dataset dataset)
    {
        Sources.Clear();
        var primary = new DataSource(dataset, 0, OnSourceOffsetChanged, OnSourceDisplayChanged);
        Sources.Add(primary);
        UpdateSourceDisplay();
        return primary;
    }

    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private async Task AddCompareFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Ajouter d'autres fichiers"),
            Filter = L.T("Fichiers CSV (*.csv;*.txt)|*.csv;*.txt|Tous les fichiers (*.*)|*.*"),
            Multiselect = true,
        };
        if (_settings.LastDirectory is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;
        if (dialog.ShowDialog() != true)
            return;
        foreach (var path in dialog.FileNames)
            await AddCompareFileAsync(path);
    }

    private bool CanAddCompareFile() => Dataset is not null && !IsLoading;

    /// <summary>That file is already loaded: opened, added, or put end to end with one of them.</summary>
    private bool IsOpen(string path) =>
        Sources.SelectMany(s => s.Dataset.SourceFiles).Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Loads a CSV file and adds it beside the opened one (another recording, or other measurements of the same test:
    /// power, temperatures…), each on its own X. Not an undo step: the history restarts.
    /// </summary>
    /// <param name="appended">Files put end to end after it (the same recording, in several files).</param>
    public async Task<bool> AddCompareFileAsync(string path, double offset = 0, bool resetHistory = true, ImportSettings? import = null,
        IReadOnlyList<string>? appended = null)
    {
        if (Dataset is null || IsLoading)
            return false;
        if (IsOpen(path))
        {
            StatusText = L.F("{0} est déjà ouvert.", Path.GetFileName(path));
            return false;
        }
        IsLoading = true;
        LoadProgress = 0;
        StatusText = L.F("Chargement de {0}…", Path.GetFileName(path));
        var progress = new Progress<double>(p => LoadProgress = p * 100);
        try
        {
            var importSettings = import ?? ImportSettingsFor(path); // the assistant's settings, else its profile
            var dataset = await Task.Run(() => CsvImporter.Load(path, progress, settings: importSettings));
            if (appended is { Count: > 0 })
            {
                var parts = new List<Dataset> { dataset };
                foreach (var next in appended)
                {
                    StatusText = L.F("Chargement de {0}…", Path.GetFileName(next));
                    var settings = ImportSettingsFor(next);
                    parts.Add(await Task.Run(() => CsvImporter.Load(next, progress, settings: settings)));
                }
                dataset = DatasetConcat.Concatenate(DatasetConcat.OrderByStart(parts));
            }
            // Both files dated: the compared one sits at its real time on the time axis.
            double timeShift = PrimarySource?.Dataset.Time?.Origin is { } p && dataset.Time?.Origin is { } o ? (o - p).TotalSeconds : 0;
            var source = new DataSource(dataset, Sources.Count, OnSourceOffsetChanged, OnSourceDisplayChanged) { TimeShift = timeShift, ImportSettings = import };
            source.SetOffsetSilently(offset);
            source.SetDisplaySilently(null, false, CompareSameColor ? FileColors.Reference : FileColors.Own, null, null);
            Sources.Add(source);
            var added = dataset.Channels.Select(channel => new ChannelItemViewModel(channel, this) { Source = source }).ToList();
            foreach (var item in added)
                Channels.Add(item);
            ApplyAutoLines(added);
            UpdateSourceDisplay();
            if (resetHistory)
                ResetHistory();
            StatusText = L.F("{0} ajouté ({1:N0} lignes).", Path.GetFileName(path), dataset.RowCount);
            _settings.LastDirectory = Path.GetDirectoryName(path);
            _settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            StatusText = L.F("Impossible de lire {0} : {1}", Path.GetFileName(path), ex.Message);
            MessageBox.Show(ex.Message, L.T("Erreur de lecture"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>A compared file leaves (its curves too). Not an undo step: the history restarts.</summary>
    [RelayCommand]
    private void RemoveSource(DataSource? source)
    {
        if (source is null || source.IsPrimary || !Sources.Contains(source))
            return;
        _suppressPlotEvents = true;
        try
        {
            foreach (var item in Channels.Where(c => c.Source == source).ToList())
            {
                if (item.IsPlotted)
                    item.IsPlotted = false;
                Channels.Remove(item);
            }
            Annotations.Where(a => a.Curve?.Source == source).ToList().ForEach(a => Annotations.Remove(a));
            Sources.Remove(source);
            for (int i = 0; i < Sources.Count; i++)
                Sources[i].Index = i;
            foreach (var item in ComputedChannels)
                item.Definition!.File = item.IsCompared ? item.Source!.Index : null;
            RemoveEmptyGraphs();
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        UpdateSourceDisplay();
        ResetHistory();
        RaisePlotChanged(PlotChange.Curves);
        RaisePlotChanged(PlotChange.Annotations);
    }

    /// <summary>Plots the same column of every file, in the graph of the clicked curve.</summary>
    public void PlotForAllFiles(ChannelItemViewModel item)
    {
        var graph = item.IsPlotted ? item.Graph : null;
        var twins = Channels.Where(c => !c.IsComputed && c.Channel.SourceName == item.Channel.SourceName).ToList();
        _suppressPlotEvents = true;
        try
        {
            foreach (var twin in twins.OrderBy(c => c.Source?.Index ?? 0))
            {
                if (graph is not null)
                    twin.Graph = graph;
                if (!twin.IsPlotted)
                    twin.IsPlotted = true;
                graph ??= twin.Graph;
            }
        }
        finally
        {
            _suppressPlotEvents = false;
        }
        RaisePlotChanged(PlotChange.Curves);
    }

    /// <summary>Several files: the curve names show their file, and the list groups the curves by file.</summary>
    private void UpdateSourceDisplay()
    {
        bool several = Sources.Count > 1;
        foreach (var source in Sources)
            source.ShowName = several;
        foreach (var item in Channels)
            item.RefreshSourceLabel();
        if (several && ChannelsView.GroupDescriptions.Count == 0)
            ChannelsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ChannelItemViewModel.Source)));
        else if (!several && ChannelsView.GroupDescriptions.Count > 0)
            ChannelsView.GroupDescriptions.Clear();
        OnPropertyChanged(nameof(HasSeveralFiles));
        AddCompareFileCommand.NotifyCanExecuteChanged();
        ManageFilesCommand.NotifyCanExecuteChanged();
        RefreshCursorGroups();
    }

    /// <summary>The offset of a file was typed: redrawn with the same view, one undo step.</summary>
    private void OnSourceOffsetChanged(DataSource source)
    {
        RecomputeCrossFile(); // formulas reading another file follow its new position
        RaisePlotChanged(PlotChange.Sources);
    }
}
