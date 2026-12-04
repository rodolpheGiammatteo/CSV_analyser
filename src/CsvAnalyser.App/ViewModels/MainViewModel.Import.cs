using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.Core.Import;
using Microsoft.Win32;

namespace CsvAnalyser.App.ViewModels;

/// <summary>
/// The import assistant: opening a file with chosen settings, reading the open file again with others, profiles
/// saved for kinds of files (applied to every file opened, compared or put end to end), offered when the automatic
/// reading fails or looks wrong (<see cref="ImportCheck.Doubt"/>).
/// </summary>
public partial class MainViewModel
{
    /// <summary>How the open file was read when not automatically (assistant, profile, project); saved in projects and sessions.</summary>
    private ImportSettings? _importSettings;

    /// <summary>Shows the assistant: (file, initial settings, why it opened, profile pattern) → settings and profile, or null. Set by the main window.</summary>
    public Func<string, ImportSettings?, string?, string?, (ImportSettings Settings, ImportProfile? Profile)?>? ShowImportAssistant { get; set; }

    /// <summary>The settings of the profile matching that file, or null.</summary>
    private ImportSettings? ImportSettingsFor(string path) => ImportProfile.Find(_settings.ImportProfiles, path)?.Settings;

    /// <summary>Runs the assistant; a profile asked for is saved (replacing one with the same pattern). Null when cancelled.</summary>
    private ImportSettings? AskImportSettings(string path, ImportSettings? initial, string? doubt)
    {
        var existing = ImportProfile.Find(_settings.ImportProfiles, path);
        if (ShowImportAssistant?.Invoke(path, initial ?? existing?.Settings, doubt, existing?.Pattern) is not { } answer)
            return null;
        if (answer.Profile is { } profile)
        {
            _settings.ImportProfiles.RemoveAll(p => string.Equals(p.Pattern, profile.Pattern, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && answer.Profile.Pattern != existing.Pattern)
                _settings.ImportProfiles.Remove(existing);
            _settings.ImportProfiles.Insert(0, profile);
            _settings.Save();
        }
        else if (existing is not null)
        {
            // Unticked: that kind of file goes back to the automatic reading.
            _settings.ImportProfiles.Remove(existing);
            _settings.Save();
        }
        return answer.Settings;
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenWithAssistantAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Ouvrir avec l'assistant d'import"),
            Filter = L.T("Fichiers CSV ou texte (*.csv;*.txt;*.dat;*.log)|*.csv;*.txt;*.dat;*.log|Tous les fichiers (*.*)|*.*"),
        };
        if (_settings.LastDirectory is { } dir && Directory.Exists(dir))
            dialog.InitialDirectory = dir;
        if (dialog.ShowDialog() != true)
            return;
        string path = dialog.FileName;
        if (AskImportSettings(path, null, null) is not { } settings)
            return;
        if (Dataset is not null && !ConfirmSaveChanges(L.T("d'ouvrir un autre fichier")))
            return;
        if (await LoadCsvAsync([path], restoreSession: true, forced: settings))
        {
            ProjectPath = null;
            ResetHistory();
            AddRecent(path);
        }
    }

    /// <summary>
    /// Reads a file again with other settings, keeping the layout (the undo history restarts): the opened file
    /// (null) or one of the files added beside it.
    /// </summary>
    [RelayCommand]
    private async Task EditImportSettingsAsync(DataSource? source)
    {
        if (Dataset is not { } ds || IsLoading)
            return;
        source ??= PrimarySource;
        if (source is null || (source.IsPrimary && ds.IsConcatenated))
            return;
        var initial = source.IsPrimary ? _importSettings : source.ImportSettings;
        if (AskImportSettings(source.FilePath, initial, null) is not { } settings)
            return;
        var config = CaptureConfiguration();
        if (source.IsPrimary)
            config.Import = settings;
        else if (config.Files is { } files && source.Index - 1 < files.Count)
            files[source.Index - 1].Import = settings;
        if (!await LoadCsvAsync([ds.FilePath], restoreSession: false, forced: config.Import))
            return;
        await LoadConfigFilesAsync(config);
        var missing = ApplyConfiguration(config, restoreView: true);
        ResetHistory();
        if (missing.Count > 0)
            StatusText += L.F(" — {0} élément(s) ignoré(s)", missing.Count);
    }
}
