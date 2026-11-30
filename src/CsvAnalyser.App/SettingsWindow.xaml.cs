using System.Windows;
using CsvAnalyser.App.ViewModels;
using Wpf.Ui.Controls;

namespace CsvAnalyser.App;

/// <summary>Display preferences. Bound directly to <see cref="MainViewModel"/>, so every change is applied live.</summary>
public partial class SettingsWindow : FluentWindow
{
    public SettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _sections = [GeneralSection, AppearanceSection, GraphsSection, InputSection, AboutSection];
        SectionList.SelectedIndex = _lastSection;
    }

    private readonly FrameworkElement[] _sections;

    /// <summary>The section shown last, shown again at the next opening (not saved between sessions).</summary>
    private static int _lastSection;

    private void OnSectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_sections is null)
            return;
        if (SectionList.SelectedIndex < 0)
        {
            SectionList.SelectedIndex = _lastSection; // a section is always shown
            return;
        }
        _lastSection = SectionList.SelectedIndex;
        for (int i = 0; i < _sections.Length; i++)
            _sections[i].Visibility = i == _lastSection ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The user asked to restart now to apply another language (done by the main window).</summary>
    public bool RestartRequested { get; private set; }

    private void OnRestart(object sender, RoutedEventArgs e)
    {
        RestartRequested = true;
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnShortcuts(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow main)
            new ShortcutsWindow(main) { Owner = this }.ShowDialog();
    }
}
