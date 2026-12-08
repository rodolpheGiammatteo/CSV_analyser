using System.IO;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CsvAnalyser.App.Services;

namespace CsvAnalyser.App.ViewModels;

/// <summary>Version shown in Paramètres and the search for a newer version on GitHub (see <see cref="UpdateChecker"/>).</summary>
public partial class MainViewModel
{
    public string AppVersionText => L.F("Version {0}", AppInfo.Version);

    /// <summary>Tag of a newer version found on GitHub ("v5.4.30"): shows the toolbar button until the program closes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate), nameof(AvailableUpdateText))]
    private string? _availableUpdate;

    private UpdateCheckResult? _availableUpdateResult;

    /// <summary>Download in progress (0–1), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateText))]
    private double? _updateProgress;

    /// <summary>The new exe is in place: it runs at the next start (the button restarts).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateText))]
    private bool _updateInstalled;

    /// <summary>Asks the window to close and start again (the new version once installed).</summary>
    public event Action? RestartRequested;

    public bool HasAvailableUpdate => AvailableUpdate is not null;

    private static string ShortVersion(string? tag) => tag?.TrimStart('v', 'V') ?? "";

    /// <summary>Can the newer version replace this copy by itself (published exe and an exe attached to the release)?</summary>
    private bool CanInstallUpdate => _availableUpdateResult?.Download is not null && UpdateInstaller.ReplaceableExe is not null;

    public string AvailableUpdateText =>
        AvailableUpdate is null ? ""
        : UpdateInstalled ? L.F("Redémarrer en version {0}", ShortVersion(AvailableUpdate))
        : UpdateProgress is { } p ? L.F("Téléchargement… {0:P0}", p)
        : CanInstallUpdate ? L.F("Mettre à jour vers la version {0}", ShortVersion(AvailableUpdate))
        : L.F("Version {0} disponible", ShortVersion(AvailableUpdate));

    /// <summary>
    /// The toolbar button: installs the newer version (then offers to restart), restarts once it is installed, or
    /// opens its download page when this copy cannot replace itself.
    /// </summary>
    [RelayCommand]
    private async Task OpenAvailableUpdate()
    {
        if (UpdateInstalled)
            RestartRequested?.Invoke();
        else if (UpdateProgress is null)
            await InstallUpdateAsync(quiet: false);
    }

    private void NoteUpdate(UpdateCheckResult result)
    {
        if (result.Status == UpdateStatus.Available)
        {
            _availableUpdateResult = result;
            AvailableUpdate = result.LatestVersion;
            OnPropertyChanged(nameof(AvailableUpdateText));
        }
        else if (result.Status == UpdateStatus.UpToDate && !UpdateInstalled)
            AvailableUpdate = null;
    }

    /// <summary>
    /// Downloads and puts in place the version found (progress on the toolbar button). <paramref name="quiet"/> (at
    /// startup, automatic installation): no message, the new version runs at the next start.
    /// </summary>
    private async Task InstallUpdateAsync(bool quiet)
    {
        if (_availableUpdateResult is not { } found || UpdateInstalled || UpdateProgress is not null)
            return;
        string title = L.T("Mise à jour");
        if (!CanInstallUpdate)
        {
            if (!quiet)
                OpenReleasePage(found.PageUrl);
            return;
        }
        string version = ShortVersion(found.LatestVersion);
        UpdateProgress = 0;
        bool downloading = true; // a report posted late must not show the progress again once finished
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (downloading)
                    UpdateProgress = p;
            });
            var outcome = await UpdateInstaller.InstallAsync(found.Download!, AppInfo.Version, progress);
            downloading = false;
            UpdateProgress = null;
            if (outcome == InstallOutcome.NoWriteAccess)
            {
                if (quiet)
                    return;
                if (MessageBox.Show(L.T("Le dossier du programme est protégé en écriture : il ne peut pas se remplacer lui-même.\n\nOuvrir la page de téléchargement ?"),
                        title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenReleasePage(found.PageUrl);
                return;
            }
            UpdateInstalled = true;
            StatusText = L.F("Version {0} installée : elle démarrera au prochain lancement.", version);
            if (!quiet && MessageBox.Show(L.F("La version {0} est installée.\n\nRedémarrer maintenant ?", version),
                    title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                RestartRequested?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            downloading = false;
            UpdateProgress = null;
            if (quiet)
                return;
            if (MessageBox.Show(L.F("La mise à jour a échoué : {0}\n\nLe programme actuel reste en place. Ouvrir la page de téléchargement ?", ex.Message),
                    title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                OpenReleasePage(found.PageUrl);
        }
    }

    /// <summary>At startup, a newer version found is downloaded and installed without asking (off by default).</summary>
    [ObservableProperty]
    private bool _installUpdatesAutomatically;

    partial void OnInstallUpdatesAutomaticallyChanged(bool value)
    {
        _settings.InstallUpdatesAutomatically = value;
        _settings.Save();
    }

    /// <summary>Look for a newer version when the program starts (quietly: only a newer version is reported).</summary>
    [ObservableProperty]
    private bool _checkUpdatesAtStartup;

    partial void OnCheckUpdatesAtStartupChanged(bool value)
    {
        _settings.CheckUpdatesAtStartup = value;
        _settings.Save();
    }

    /// <summary>Paramètres button: the result in a message (not supported yet, up to date, newer version, error).</summary>
    [RelayCommand]
    private async Task CheckForUpdates()
    {
        var result = await UpdateChecker.CheckAsync(AppInfo.Version);
        NoteUpdate(result);
        string title = L.T("Mise à jour");
        switch (result.Status)
        {
            case UpdateStatus.NotSupported:
                MessageBox.Show(L.T("La recherche de mise à jour n'est pas encore prise en charge.\n\nElle consultera bientôt les versions publiées sur GitHub ; en attendant, une nouvelle version s'installe en remplaçant simplement le fichier .exe."),
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
                break;
            case UpdateStatus.UpToDate:
                MessageBox.Show(L.F("Vous avez la dernière version ({0}).", AppInfo.Version), title, MessageBoxButton.OK, MessageBoxImage.Information);
                break;
            case UpdateStatus.Available when UpdateInstalled:
                RestartRequested?.Invoke();
                break;
            case UpdateStatus.Available when CanInstallUpdate:
                if (MessageBox.Show(L.F("La version {0} est disponible (vous avez la {1}).\n\nL'installer maintenant ?", ShortVersion(result.LatestVersion), AppInfo.Version),
                        title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    await InstallUpdateAsync(quiet: false);
                break;
            case UpdateStatus.Available:
                if (MessageBox.Show(L.F("La version {0} est disponible (vous avez la {1}).\n\nOuvrir sa page de téléchargement ?", result.LatestVersion, AppInfo.Version),
                        title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenReleasePage(result.PageUrl);
                break;
            default:
                MessageBox.Show(L.F("La recherche de mise à jour a échoué : {0}", result.Error), title, MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }

    /// <summary>
    /// At startup, when the option is on: a newer version shows a button in the toolbar (and a line in the status bar,
    /// which the next message replaces); nothing is shown when up to date or offline.
    /// </summary>
    public async Task CheckUpdatesQuietlyAsync()
    {
        if (!CheckUpdatesAtStartup)
            return;
        UpdateCheckResult result;
        try
        {
            result = await UpdateChecker.CheckAsync(AppInfo.Version);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return; // quiet at startup: the button reports errors
        }
        NoteUpdate(result);
        if (result.Status != UpdateStatus.Available)
            return;
        StatusText = L.F("Nouvelle version disponible : {0} (bouton vert de la barre d'outils)", ShortVersion(result.LatestVersion));
        if (InstallUpdatesAutomatically)
            await InstallUpdateAsync(quiet: true);
    }

    private static void OpenReleasePage(string? url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url ?? UpdateChecker.ReleasesPage) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(ex.Message, L.T("Mise à jour"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
