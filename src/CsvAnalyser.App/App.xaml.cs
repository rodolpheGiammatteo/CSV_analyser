using System.IO;
using System.Windows;
using System.Windows.Threading;
using CsvAnalyser.App.Services;
using CsvAnalyser.App.ViewModels;

namespace CsvAnalyser.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        UpdateInstaller.DeleteOldCopyLater(); // the exe replaced by the last update
        var settings = AppSettings.Load();
        // Before any window or list is created: their texts are translated as they are built.
        Localization.Languages.Apply(settings.Language);
        var viewModel = new MainViewModel(settings);
        Controls.UiScaling.Register(viewModel.UiScale);
        var window = new MainWindow(viewModel);
        window.Show();

        // Absolute: a relative path would be remembered as such (last folder, recent files).
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            _ = viewModel.LoadFileAsync(Path.GetFullPath(e.Args[0]));
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, L.T("Erreur inattendue"), MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
