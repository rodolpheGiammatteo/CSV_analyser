using System.Windows;
using CsvAnalyser.App.ViewModels;
using CsvAnalyser.Core.Import;
using Wpf.Ui.Controls;

namespace CsvAnalyser.App;

/// <summary>The import assistant (see <see cref="ImportViewModel"/>): the chosen settings, and the profile to save.</summary>
public partial class ImportWindow : FluentWindow
{
    private readonly ImportViewModel _vm;

    public ImportWindow(ImportViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
    }

    /// <summary>The settings chosen ("Ouvrir"), or null when cancelled.</summary>
    public ImportSettings? Result { get; private set; }

    /// <summary>A profile to save for files of that kind ("Utiliser ces réglages pour les fichiers…"), or null.</summary>
    public ImportProfile? Profile { get; private set; }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        Result = _vm.ToSettings();
        if (_vm.SaveProfile && _vm.ProfilePattern.Trim().Length > 0)
            Profile = new ImportProfile { Pattern = _vm.ProfilePattern.Trim(), Settings = Result.Clone() };
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnReset(object sender, RoutedEventArgs e) => _vm.Reset();
}
