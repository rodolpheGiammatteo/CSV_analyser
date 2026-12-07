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
        if (AskCsvFiles(L.T("Ouvrir plusieurs fichiers ensemble")) is { } files)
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

    /// <param name="target">The file the new ones follow (null = the opened file).</param>
    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private async Task AppendFilesAsync(DataSource? target)
    {
        string title = target is null or { IsPrimary: true }
            ? L.T("Ajouter à la suite du fichier ouvert")
            : L.F("Ajouter à la suite de « {0} »", target.Name);
        if (AskCsvFiles(title) is { } files)
            await AppendFilesAsync(files, target);
    }

    /// <summary>
    /// Puts more files end to end with the opened file, or with an added one (<paramref name="target"/>), keeping the
    /// layout: curves, graphs, other files and annotations (moved with their samples when a new file comes first).
    /// Everything is read again. The undo history restarts.
    /// </summary>
    public async Task AppendFilesAsync(IReadOnlyList<string> files, DataSource? target = null)
    {
        if (Dataset is not { } old || IsLoading)
            return;
        target ??= PrimarySource;
        if (target is null || !Sources.Contains(target))
            return;
        var added = files.Where(f => !IsOpen(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (added.Count == 0)
        {
            StatusText = L.T("Ces fichiers sont déjà ouverts.");
            return;
        }

        var config = CaptureConfiguration();
        int index = target.Index;
        var oldParts = Parts(target.Dataset);
        if (index > 0)
        {
            // An added file: noted in its entry, then everything is read again.
            var entry = config.Files![index - 1];
            entry.Appended = [.. entry.Appended ?? [], .. added];
            if (!await LoadCsvAsync(old.SourceFiles, restoreSession: false, forced: config.Import) || Dataset is null)
                return;
        }
        else if (!await LoadCsvAsync(old.SourceFiles.Concat(added).ToList(), restoreSession: false) || Dataset is null)
            return;
        await LoadConfigFilesAsync(config);
        if (index < Sources.Count)
            MoveAnnotations(config, index, oldParts, Sources[index].Dataset);
        ApplyConfiguration(config, restoreView: true);
        ResetHistory();
        StatusText = index == 0 || index >= Sources.Count
            ? BuildStatus(Dataset!)
            : L.F("{0} : {1} fichiers bout à bout ({2:N0} lignes).", Sources[index].Name, Sources[index].Dataset.SourceFiles.Count, Sources[index].Dataset.RowCount);
    }

    /// <summary>One file of the files put end to end in <see cref="Source"/> (a menu entry of the Fichier button).</summary>
    public sealed record ChainPart(DataSource Source, string File);

    /// <summary>
    /// Takes one file out of the files put end to end (the opened file or an added one), keeping the layout. Its
    /// annotations go, those of the following files stay on their samples. The last file cannot be removed.
    /// Everything is read again; the undo history restarts.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private async Task RemoveFromChainAsync(ChainPart? part)
    {
        if (part is null || Dataset is not { } old || IsLoading || !Sources.Contains(part.Source))
            return;
        var source = part.Source;
        var remaining = source.Dataset.SourceFiles
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(part.File), StringComparison.OrdinalIgnoreCase)).ToList();
        if (remaining.Count == 0 || remaining.Count == source.Dataset.SourceFiles.Count)
            return;

        var config = CaptureConfiguration();
        int index = source.Index;
        var oldParts = Parts(source.Dataset);
        if (index > 0)
        {
            var entry = config.Files![index - 1];
            entry.Path = remaining[0];
            entry.Appended = remaining.Count > 1 ? remaining.Skip(1).ToList() : null;
            if (!await LoadCsvAsync(old.SourceFiles, restoreSession: false, forced: config.Import) || Dataset is null)
                return;
        }
        else if (!await LoadCsvAsync(remaining, restoreSession: false) || Dataset is null)
            return;
        await LoadConfigFilesAsync(config);
        if (index < Sources.Count)
            MoveAnnotations(config, index, oldParts, Sources[index].Dataset);
        ApplyConfiguration(config, restoreView: true);
        ResetHistory();
        StatusText = L.F("{0} retiré de la suite.", Path.GetFileName(part.File));
    }

    /// <summary>A file of a recording moved to another one (<see cref="Target"/>: its index), or on its own (-1).</summary>
    public sealed record PartMove(ChainPart Part, int Target);

    /// <summary>
    /// Moves one file: to the end of another recording (put end to end with it, in the order of their start), or out
    /// of its recording as a separate one. A file alone joining another recording leaves with its curves; the opened
    /// file alone stays (it is the reference). Everything is read again; the undo history restarts.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddCompareFile))]
    private async Task MovePartAsync(PartMove? move)
    {
        if (move is null || Dataset is null || IsLoading || !Sources.Contains(move.Part.Source))
            return;
        var source = move.Part.Source;
        int from = source.Index, target = move.Target;
        bool alone = !source.Dataset.IsConcatenated;
        if (target == from || target >= Sources.Count || (alone && (source.IsPrimary || target < 0)))
            return;
        string file = move.Part.File;
        if (alone)
        {
            RemoveSource(source);
            if (target > from)
                target--;
        }
        else
        {
            await RemoveFromChainAsync(move.Part);
            if (Sources.Count <= Math.Max(from, target))
                return; // a file could not be read again
        }
        if (target < 0)
            await AddCompareFileAsync(file);
        else
            await AppendFilesAsync([file], Sources[target]);
    }

    /// <summary>
    /// Annotations are anchored to rows (notes on an added file to its rows): those of file <paramref name="index"/>
    /// follow their samples into its new parts; one on a file that left is dropped.
    /// </summary>
    private static void MoveAnnotations(ViewConfiguration config, int index, List<(string File, int Start, int Length)> oldParts, Dataset now)
    {
        if (config.Annotations is not { } annotations)
            return;
        var newStarts = Parts(now).ToDictionary(p => Path.GetFullPath(p.File), p => p.Start, StringComparer.OrdinalIgnoreCase);
        int? MapRow(int row)
        {
            foreach (var (file, start, length) in oldParts)
            {
                if (row >= start && row < start + length)
                    return newStarts.TryGetValue(Path.GetFullPath(file), out int at) ? at + row - start : null;
            }
            return row; // the empty row between two files
        }
        foreach (var a in annotations.ToList())
        {
            if ((a.CurveFile ?? 0) != index)
                continue;
            if (MapRow(a.Row) is not { } row || (a.EndRow is { } end && MapRow(end) is null))
            {
                annotations.Remove(a);
                continue;
            }
            a.Row = row;
            if (a.EndRow is { } e)
                a.EndRow = MapRow(e);
        }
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
