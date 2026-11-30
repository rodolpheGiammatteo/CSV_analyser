using System.IO;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.Core.Configuration;
using CsvAnalyser.Core.Data;
using Microsoft.Win32;

namespace CsvAnalyser.App.ViewModels;

/// <summary>
/// Several CSV files put end to end in one dataset (a log stopped then started again): opened together, or added
/// after the open file. Ordered by their start when they carry a date (see <see cref="DatasetConcat"/>).
/// </summary>
public partial class MainViewModel
{
    private string[]? AskCsvFiles(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = L.T("Fichiers CSV (*.csv;*.txt)|*.csv;*.txt|Tous les fichiers (*.*)|*.*"),
            Multiselect = true,
        };
        if (_settings.LastDirectory is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;
        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenEndToEndAsync()
    {
        if (AskCsvFiles(L.T("Ouvrir des fichiers bout à bout")) is { } files)
            await LoadFilesEndToEndAsync(files);
    }

    /// <summary>Opens several CSV files as one recording (a single file opens normally).</summary>
    public async Task LoadFilesEndToEndAsync(IReadOnlyList<string> files)
    {
        if (IsLoading || files.Count == 0)
            return;
        if (files.Count == 1)
        {
            await LoadFileAsync(files[0]);
            return;
        }
        if (Dataset is not null && !ConfirmSaveChanges(L.T("d'ouvrir d'autres fichiers")))
            return;
        if (await LoadCsvAsync(files, restoreSession: true))
        {
            ProjectPath = null;
            ResetHistory();
        }
    }

    /// <summary>Just a CSV file (the dialog lists no project).</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenCsvAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Ouvrir un fichier CSV"),
            Filter = L.T("Fichiers CSV (*.csv;*.txt)|*.csv;*.txt|Tous les fichiers (*.*)|*.*"),
        };
        if (_settings.LastDirectory is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;
        if (dialog.ShowDialog() == true)
            await LoadFileAsync(dialog.FileName);
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenCompareAsync()
    {
        if (AskCsvFiles(L.T("Ouvrir des fichiers pour les comparer")) is { } files)
            await LoadFilesToCompareAsync(files);
    }

    /// <summary>
    /// Opens the first file (by name) and adds the others to compare with it, each on its own X axis.
    /// A single file opens normally.
    /// </summary>
    public async Task LoadFilesToCompareAsync(IReadOnlyList<string> files)
    {
        if (IsLoading || files.Count == 0)
            return;
        var ordered = files.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();
        await LoadFileAsync(ordered[0]);
        if (Dataset is null || !string.Equals(Path.GetFullPath(Dataset.FilePath), Path.GetFullPath(ordered[0]), StringComparison.OrdinalIgnoreCase))
            return; // not opened (cancelled, unreadable)
        foreach (var file in ordered.Skip(1))
            await AddCompareFileAsync(file);
    }

    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private async Task AppendFilesAsync()
    {
        if (AskCsvFiles(L.T("Ajouter à la suite du fichier ouvert")) is { } files)
            await AppendFilesAsync(files);
    }

    /// <summary>
    /// Puts more files end to end with the open one(s), keeping the layout: curves, graphs, compared files and
    /// annotations (moved with their samples when a new file comes first). The undo history restarts.
    /// </summary>
    public async Task AppendFilesAsync(IReadOnlyList<string> files)
    {
        if (Dataset is not { } old || IsLoading)
            return;
        var known = old.SourceFiles.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = files.Where(f => !known.Contains(Path.GetFullPath(f))).ToList();
        if (added.Count == 0)
            return;

        var config = CaptureConfiguration();
        var oldParts = Parts(old);
        if (!await LoadCsvAsync(old.SourceFiles.Concat(added).ToList(), restoreSession: false) || Dataset is not { } merged)
            return;

        // Annotations are anchored to rows: follow their samples into the new order of the files.
        var newStarts = Parts(merged).ToDictionary(p => Path.GetFullPath(p.File), p => p.Start, StringComparer.OrdinalIgnoreCase);
        int MapRow(int row)
        {
            foreach (var (file, start, length) in oldParts)
            {
                if (row >= start && row < start + length && newStarts.TryGetValue(Path.GetFullPath(file), out int now))
                    return now + row - start;
            }
            return row;
        }
        foreach (var a in config.Annotations ?? [])
        {
            if (a.CurveFile is > 0)
                continue; // a note on a compared file counts that file's rows
            a.Row = MapRow(a.Row);
            if (a.EndRow is { } end)
                a.EndRow = MapRow(end);
        }

        await LoadConfigFilesAsync(config);
        ApplyConfiguration(config, restoreView: true);
        ResetHistory();
        StatusText = BuildStatus(merged);
    }

    /// <summary>Each file of a dataset with its first row and its number of rows.</summary>
    private static List<(string File, int Start, int Length)> Parts(Dataset ds)
    {
        var parts = new List<(string, int, int)>();
        for (int i = 0; i < ds.SourceFiles.Count; i++)
        {
            int start = i < ds.PartStarts.Count ? ds.PartStarts[i] : 0;
            int end = i + 1 < ds.PartStarts.Count ? ds.PartStarts[i + 1] - 1 : ds.RowCount; // an empty row separates two files
            parts.Add((ds.SourceFiles[i], start, end - start));
        }
        return parts;
    }
}
