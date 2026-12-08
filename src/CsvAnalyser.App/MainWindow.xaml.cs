using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CsvAnalyser.App.Plotting;
using CsvAnalyser.App.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace CsvAnalyser.App;

public partial class MainWindow : FluentWindow
{
    /// <summary>The graphs window while it is open (not modal).</summary>
    private AxesWindow? _axesWindow;
    private FilesWindow? _filesWindow;

    private readonly MainViewModel _viewModel;
    private readonly PlotController _plotController;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        _plotController = new PlotController(PlotView, viewModel);
        ApplySplitMode();

        ApplyAppTheme();
        // Once the window is shown, so a slow network never delays the start.
        ContentRendered += async (_, _) => await viewModel.CheckUpdatesQuietlyAsync();
        viewModel.RestartRequested += () => Dispatcher.BeginInvoke(Restart);
        viewModel.EditAnnotationRequested += (_, annotation) =>
            new AnnotationSettingsWindow(annotation, viewModel) { Owner = this }.ShowDialog();
        viewModel.EditChannelRequested += (_, item) =>
        {
            new CurveSettingsWindow(item, GraphLayout.AxisChoices(item, viewModel.BuildLayout()), viewModel.IsXPointCloud) { Owner = this }.ShowDialog();
            viewModel.ApplyComputedRename(item);
        };
        PlaceCursorCard();
        SetupShortcuts();
        viewModel.AskReopenLayout = description => System.Windows.MessageBox.Show(this,
            L.F("Ce fichier a déjà été ouvert. Reprendre sa mise en page de la dernière fois ?\n\n{0}\n\nOui : la reprendre.\nNon : repartir de zéro (elle sera remplacée par la nouvelle).\n\nParamètres → Général → Fichiers : la reprendre toujours, ou jamais, sans demander.", description),
            L.T("Mise en page précédente"), System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes;
        viewModel.ShowImportAssistant = (path, initial, doubt, pattern) =>
        {
            var window = new ImportWindow(new ViewModels.ImportViewModel(path, initial, doubt, pattern)) { Owner = this };
            return window.ShowDialog() == true && window.Result is { } result ? (result, window.Profile) : null;
        };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CursorPanelPlacement))
                PlaceCursorCard();
            else if (e.PropertyName is nameof(MainViewModel.SplitMode) or nameof(MainViewModel.HasData))
                ApplySplitMode();
            else if (e.PropertyName == nameof(MainViewModel.UiScale))
                Controls.UiScaling.SetScale(viewModel.UiScale);
        };
        viewModel.EditAxesRequested += (_, graph) =>
        {
            // Not modal (it can sit beside the graphs, on a second screen), and only one at a time.
            if (_axesWindow is { } open)
            {
                if (open.WindowState == WindowState.Minimized)
                    open.WindowState = WindowState.Normal;
                open.Activate();
                open.ShowGraph(graph);
                return;
            }
            _axesWindow = new AxesWindow(viewModel, graph) { Owner = this };
            _axesWindow.Closed += (_, _) => _axesWindow = null;
            _axesWindow.Show();
        };
        viewModel.ManageFilesRequested += (_, _) =>
        {
            // Not modal, one at a time.
            if (_filesWindow is { } open)
            {
                if (open.WindowState == WindowState.Minimized)
                    open.WindowState = WindowState.Normal;
                open.Activate();
                return;
            }
            _filesWindow = new FilesWindow(viewModel) { Owner = this };
            _filesWindow.Closed += (_, _) => _filesWindow = null;
            _filesWindow.Show();
        };
        viewModel.PlotChanged += (_, change) =>
        {
            if (change == PlotChange.Theme)
                ApplyAppTheme();
        };
        viewModel.ExportRequested += async (_, _) =>
        {
            var export = new ExportViewModel(viewModel);
            var window = new ExportWindow(export, System.IO.Path.GetDirectoryName(viewModel.Dataset?.FilePath)) { Owner = this };
            if (window.ShowDialog() == true && window.ChosenPath is { } path)
                await viewModel.ExportAsync(path, export.Columns, export.Rows, export.Options);
        };
        viewModel.ComputedCurveRequested += (_, request) =>
            new ComputedCurveWindow(viewModel, new ComputedCurveViewModel(viewModel, request)) { Owner = this }.ShowDialog();
        viewModel.FitRequested += (_, curve) =>
        {
            if (viewModel.Channels.Count == 0)
                return;
            new FitWindow(viewModel, curve) { Owner = this }.Show();
        };
        viewModel.SpectrumRequested += (_, graph) =>
        {
            if (viewModel.PlottedChannels.Count == 0)
            {
                System.Windows.MessageBox.Show(L.T("Cochez d'abord les courbes à analyser."), L.T("Spectre"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }
            new SpectrumWindow(viewModel, graph) { Owner = this }.Show();
        };
        RestorePlacement();
        Closing += (_, e) =>
        {
            if (!viewModel.ConfirmSaveChanges(L.T("de fermer")))
            {
                e.Cancel = true;
                return;
            }
            _axesWindow?.Close(); // first: its empty graphs are removed and its placement saved
            _filesWindow?.Close();
            viewModel.SaveSession();
            SavePlacement();
        };
        LeftPanel.SizeChanged += (_, _) => LimitCursorCard();
        PlotColumn.SizeChanged += (_, _) => LimitCursorCard();
        BodyGrid.SizeChanged += (_, _) => LimitCurveList();
        CursorHostRight.SizeChanged += (_, _) => LimitCurveList();
    }

    // ---- Shift+click: tick or untick every curve between two clicks ----

    private ChannelItemViewModel? _lastCheckClick;

    private void OnCurveCheckClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ChannelItemViewModel item)
            return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _lastCheckClick is { } anchor)
        {
            var visible = _viewModel.ChannelsView.Cast<ChannelItemViewModel>().ToList();
            int a = visible.IndexOf(anchor), b = visible.IndexOf(item);
            if (a >= 0 && b >= 0)
            {
                var range = visible.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1);
                _viewModel.SetPlotted(range, item.IsPlotted);
                SelectCurves(range); // the range is also selected, ready to be dragged onto a graph
                return; // the anchor stays for the next Shift+click
            }
        }
        _lastCheckClick = item;
    }

    // ---- Curve list shown or hidden (Ctrl+L) ----

    private double _curveListWidth = 330;

    private void OnToggleCurveList(object sender, RoutedEventArgs e) => SetCurveListHidden(LeftPanel.Visibility == Visibility.Visible);

    private void SetCurveListHidden(bool hidden)
    {
        if (hidden == (LeftPanel.Visibility != Visibility.Visible))
            return;
        if (hidden)
        {
            _curveListWidth = CurveColumn.ActualWidth > 150 ? CurveColumn.ActualWidth : _curveListWidth;
            CurveColumn.MinWidth = 0;
            CurveColumn.Width = new GridLength(0);
        }
        else
        {
            CurveColumn.MinWidth = 200;
            CurveColumn.Width = new GridLength(_curveListWidth);
        }
        LeftPanel.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        CurveSplitter.Visibility = LeftPanel.Visibility;
        LimitCurveList();
        CurveListButton.Icon = new SymbolIcon(hidden ? SymbolRegular.PanelLeftExpand24 : SymbolRegular.PanelLeftContract24);
        _viewModel.Settings.CurveListHidden = hidden;
    }

    // ---- Window size and curve list width, kept between sessions ----

    private void RestorePlacement()
    {
        var s = _viewModel.Settings;
        if (s.WindowWidth is > 300 and var w && s.WindowHeight is > 200 and var h
            && s.WindowLeft is { } left && s.WindowTop is { } top)
        {
            // Only if the window would still be visible (a screen may have been unplugged).
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.IntersectsWith(new Rect(left + 40, top + 10, Math.Max(1, w - 80), 40)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
                Width = w;
                Height = h;
            }
        }
        if (s.WindowMaximized)
            WindowState = WindowState.Maximized;
        if (s.CurveListWidth is > 150 and < 2000 and var listWidth)
        {
            CurveColumn.Width = new GridLength(listWidth);
            _curveListWidth = listWidth;
        }
        if (s.CurveListHidden)
            SetCurveListHidden(true);
    }

    private void SavePlacement()
    {
        var s = _viewModel.Settings;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.CurveListWidth = LeftPanel.Visibility == Visibility.Visible ? CurveColumn.ActualWidth : _curveListWidth;
        s.Save();
    }

    /// <summary>Width always left to the graphs, so the list cannot cover them nor push the splitter out of reach.</summary>
    private const double MinPlotWidth = 320;

    /// <summary>Caps the curve list width to what the window leaves after the graphs and the right cursor card.</summary>
    private void LimitCurveList()
    {
        if (BodyGrid.ActualWidth <= 0)
            return;
        double max = Math.Max(CurveColumn.MinWidth,
            BodyGrid.ActualWidth - 8 - CursorRightColumn.ActualWidth - MinPlotWidth);
        CurveColumn.MaxWidth = max;
        if (LeftPanel.Visibility == Visibility.Visible && CurveColumn.Width.IsAbsolute && CurveColumn.Width.Value > max)
            CurveColumn.Width = new GridLength(max);
    }

    /// <summary>The cursor card scrolls instead of growing past part of its area (it used to hide the curve list).</summary>
    private void LimitCursorCard()
    {
        CursorHostLeft.MaxHeight = Math.Max(120, LeftPanel.ActualHeight * 0.45);
        double scale = Math.Max(0.1, _viewModel.UiScale);
        CursorHostRight.MaxHeight = Math.Max(120, PlotColumn.ActualHeight / scale - 8);
        CursorHostBottom.MaxHeight = Math.Max(100, PlotColumn.ActualHeight * 0.35 / scale);
    }

    /// <summary>
    /// The "Fichier" button: opening (a file or project, recent files, several files end to end or to compare),
    /// adding files to the open one, the project, the layout and the export. Entries that cannot apply are left out.
    /// </summary>
    private void OnFileMenu(object sender, RoutedEventArgs e) => ShowFileMenu(recentOnly: false);

    /// <summary>The recent files alone (shortcut "Fichiers récents"), under the Fichier button.</summary>
    private void ShowRecentMenu() => ShowFileMenu(recentOnly: true);

    private void ShowFileMenu(bool recentOnly)
    {
        var vm = _viewModel;
        bool hasData = vm.Dataset is not null;
        var menu = new ContextMenu
        {
            PlacementTarget = FileButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        string Gesture(string id) => CurrentShortcuts.TryGetValue(id, out var g) ? Services.ShortcutGesture.Display(g) : "";
        System.Windows.Controls.MenuItem Item(string header, SymbolRegular icon, System.Windows.Input.ICommand command,
            string? shortcut = null, string? tip = null) => new()
            {
                Header = L.T(header),
                Icon = new SymbolIcon(icon),
                Command = command,
                InputGestureText = shortcut is null ? "" : Gesture(shortcut),
                ToolTip = tip is null ? null : L.T(tip),
            };

        if (recentOnly)
        {
            AddRecentItems(menu.Items);
            menu.IsOpen = true;
            return;
        }

        menu.Items.Add(Item("Ouvrir un fichier CSV ou un projet…", SymbolRegular.FolderOpen24, vm.OpenCommand, "file.open"));
        var recent = new System.Windows.Controls.MenuItem
        {
            Header = L.T("Fichiers récents"),
            Icon = new SymbolIcon(SymbolRegular.History24),
            InputGestureText = Gesture("file.recent"),
        };
        AddRecentItems(recent.Items);
        menu.Items.Add(recent);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Ouvrir un fichier CSV…", SymbolRegular.DocumentTable24, vm.OpenCsvCommand, "file.openCsv"));
        menu.Items.Add(Item("Ouvrir avec l'assistant d'import…", SymbolRegular.TableSettings24, vm.OpenWithAssistantCommand, "file.openAssistant",
            "Choisir comment lire un fichier mal reconnu : séparateurs, lignes d'en-tête, type de chaque colonne, format des dates"));
        menu.Items.Add(Item("Ouvrir un projet…", SymbolRegular.DocumentData24, vm.OpenProjectCommand, "file.openProject"));
        menu.Items.Add(Item("Ouvrir des fichiers bout à bout…", SymbolRegular.DocumentMultiple24, vm.OpenEndToEndCommand, "file.openEndToEnd",
            "Plusieurs fichiers d'un même enregistrement ouverts comme un seul, dans l'ordre de leur date de début"));
        menu.Items.Add(Item("Ouvrir plusieurs fichiers ensemble…", SymbolRegular.DocumentCopy24, vm.OpenCompareCommand, "file.openCompare",
            "Des enregistrements à comparer, ou des mesures différentes d'un même essai (puissance, températures…) : le premier par ordre de nom sert de référence, chacun garde son propre axe X, recalable"));
        if (hasData)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Ajouter à la suite du fichier ouvert…", SymbolRegular.DocumentArrowRight24, vm.AppendFilesCommand, "file.append",
                "Un enregistrement arrêté puis repris : les fichiers sont mis bout à bout, dans l'ordre de leur date de début"));
            menu.Items.Add(Item("Ajouter d'autres fichiers…", SymbolRegular.DocumentAdd24, vm.AddCompareFileCommand, "file.compare",
                "Un ou plusieurs fichiers tracés avec celui ouvert, chacun sur son propre axe X, recalable : un autre enregistrement à comparer, ou d'autres mesures du même essai (puissance, températures…)"));
            menu.Items.Add(Item("Gérer les fichiers…", SymbolRegular.DocumentMultiple24, vm.ManageFilesCommand, "file.manage",
                "Les fichiers ouverts, ensemble (bout à bout) ou séparés : nom court, affichage, couleurs, décalage, ajout, retrait, déplacement"));
            if (vm.Sources.Count == 1 && vm.Dataset is { IsConcatenated: false })
                menu.Items.Add(Item("Réglages d'import du fichier ouvert…", SymbolRegular.TableSettings24, vm.EditImportSettingsCommand, "file.importSettings",
                    "Relire le fichier ouvert avec d'autres réglages, en gardant la mise en page"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Enregistrer le projet", SymbolRegular.Save24, vm.SaveProjectCommand, "file.save"));
            menu.Items.Add(Item("Enregistrer le projet sous…", SymbolRegular.SaveEdit24, vm.SaveProjectAsCommand, "file.saveAs"));
            menu.Items.Add(Item("Ouvrir l'emplacement du fichier", SymbolRegular.Folder24, vm.ShowFileInExplorerCommand, null,
                "Ouvre l'Explorateur sur le dossier du fichier CSV"));
            if (vm.HasProject)
                menu.Items.Add(Item("Ouvrir l'emplacement du projet", SymbolRegular.Folder24, vm.ShowProjectInExplorerCommand, null,
                    "Ouvre l'Explorateur sur le dossier du fichier projet"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Appliquer une mise en page au fichier ouvert…", SymbolRegular.DocumentArrowLeft24, vm.OpenConfigurationCommand));
            menu.Items.Add(Item("Exporter en CSV…", SymbolRegular.ArrowExportLtr24, vm.ExportCommand, "file.export"));
        }
        menu.IsOpen = true;
    }

    /// <summary>The recent files, most recent first, then "Vider la liste".</summary>
    private void AddRecentItems(ItemCollection items)
    {
        if (_viewModel.RecentFiles.Count == 0)
            items.Add(new System.Windows.Controls.MenuItem { Header = L.T("Aucun fichier récent"), IsEnabled = false });
        foreach (var recent in _viewModel.RecentFiles)
        {
            items.Add(new System.Windows.Controls.MenuItem
            {
                Header = recent.Name.Replace("_", "__"), // "_" would be an access key
                ToolTip = recent.Path,
                Icon = new SymbolIcon(recent.IsProject ? SymbolRegular.DocumentData24 : SymbolRegular.DocumentTable24),
                Command = _viewModel.OpenRecentCommand,
                CommandParameter = recent.Path,
            });
        }
        if (_viewModel.RecentFiles.Count > 0)
        {
            items.Add(new Separator());
            items.Add(new System.Windows.Controls.MenuItem { Header = L.T("Vider la liste"), Command = _viewModel.ClearRecentCommand });
        }
    }

    /// <summary>A toolbar button whose menu opens on a left click.</summary>
    private void OnOpenButtonMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button)
            return;
        menu.DataContext = button.DataContext; // not inherited when opened from code
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ApplyAppTheme()
    {
        bool dark = _viewModel.SelectedTheme.IsDarkApp;
        ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.None);

        // Opaque equivalents of the Fluent secondary/placeholder text: semi-transparent text renders far too
        // light here. Top-level resources override the theme dictionaries.
        SetBrush("AppSecondaryTextBrush", dark ? 0xC8 : 0x5C);
        SetBrush("AppDisabledTextBrush", dark ? 0x6A : 0x90);
        SetBrush("TextControlPlaceholderForeground", dark ? 0xA8 : 0x70);
        SetBrush("TextPlaceholderColorBrush", dark ? 0xA8 : 0x70);
        // Menus (curve list, plot right-click) were nearly transparent.
        SetBrush("AppMenuBackground", dark ? 0x2B : 0xFB);
        SetBrush("AppMenuBorder", dark ? 0x4A : 0xB8);
        SetBrush("AppMenuForeground", dark ? 0xF0 : 0x1A);
        // Tooltips: a little darker (lighter in dark theme) than the windows, and a clear border, so they stand out.
        SetBrush("AppToolTipBackground", dark ? 0x3A : 0xEE);
        SetBrush("AppToolTipBorder", dark ? 0x70 : 0x8A);
    }

    /// <summary>Moves the cursor card to the host chosen in the settings (left panel, right of the plot, under the plot).</summary>
    private void PlaceCursorCard()
    {
        var target = _viewModel.CursorPanelPlacement switch
        {
            CursorPanelPlacement.Right => CursorHostRight,
            CursorPanelPlacement.Bottom => CursorHostBottom,
            _ => CursorHostLeft,
        };
        foreach (var host in new[] { CursorHostLeft, CursorHostRight, CursorHostBottom })
        {
            if (host != target && host.Content == CursorCard)
                host.Content = null;
            host.Visibility = host == target ? Visibility.Visible : Visibility.Collapsed;
        }
        target.Content = CursorCard;
    }

    private void OnFileDropZoneClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.OpenCommand.CanExecute(null))
            _viewModel.OpenCommand.Execute(null);
    }

    private void HighlightFileDropZone(bool on) =>
        FileDropFrame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, on ? "SystemAccentColorPrimaryBrush" : "AppSecondaryTextBrush");

    private static void SetBrush(string key, int gray)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)gray, (byte)gray, (byte)gray));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(_viewModel) { Owner = this };
        settings.ShowDialog();
        if (settings.RestartRequested)
            Restart();
    }

    /// <summary>Closes (offering to save) and starts again on the same file: a new language or a new version applies.</summary>
    private void Restart()
    {
        string? reopen = _viewModel.ProjectPath is { } project && !_viewModel.IsDirty ? project : _viewModel.Dataset?.FilePath;
        Close();
        if (IsVisible)
            return; // the user cancelled
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (reopen is not null)
            start.ArgumentList.Add(reopen);
        System.Diagnostics.Process.Start(start);
    }

    // ---- Drag a curve (from the list or the cursor card) onto a graph ----

    private Point? _dragStart;
    private ChannelItemViewModel? _dragItem;

    /// <summary>The curves being dragged (the selection of the list when the dragged curve is part of it).</summary>
    private IReadOnlyList<ChannelItemViewModel> _draggedCurves = [];

    private void OnCurvePreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragItem = (e.OriginalSource as FrameworkElement ?? (e.OriginalSource as FrameworkContentElement)?.Parent as FrameworkElement)
            ?.DataContext as ChannelItemViewModel;
        if (_dragItem is not null)
            _lastClickedCurve = _dragItem; // the "active curve" of the keyboard shortcuts
        if (sender != CurveListBox || _dragItem is not { } item || IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Ctrl+click: add to or remove from the selection, without ticking.
            e.Handled = true;
            if (CurveListBox.SelectedItems.Contains(item))
                CurveListBox.SelectedItems.Remove(item);
            else
                CurveListBox.SelectedItems.Add(item);
            _lastCheckClick = item;
            CurveListBox.Focus(); // the click is swallowed: Suppr must still reach the list
            return;
        }
        // A plain click on a curve outside the selection selects that curve only (a click inside keeps it, to drag it).
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && !CurveListBox.SelectedItems.Contains(item))
            SelectCurves([item]);
    }

    /// <summary>The curves a menu of the list acts on: the selection when the clicked curve is part of it, else that curve.</summary>
    private IReadOnlyList<ChannelItemViewModel> CurvesFor(ChannelItemViewModel item) =>
        CurveListBox.SelectedItems.Count > 1 && CurveListBox.SelectedItems.Contains(item)
            ? _viewModel.ChannelsView.Cast<ChannelItemViewModel>().Where(CurveListBox.SelectedItems.Contains).ToList()
            : [item];

    /// <summary>Tick/untick the selection only with several curves selected; the entries say how many.</summary>
    private void OnCurveMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.DataContext is not ChannelItemViewModel item)
            return;
        var curves = CurvesFor(item);
        var several = curves.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in menu.Items.OfType<FrameworkElement>())
        {
            switch (entry.Tag as string)
            {
                case "tick":
                    entry.Visibility = several;
                    ((System.Windows.Controls.MenuItem)entry).Header = L.F("Cocher les {0} courbes sélectionnées", curves.Count);
                    break;
                case "untick":
                    entry.Visibility = several;
                    ((System.Windows.Controls.MenuItem)entry).Header = L.F("Décocher les {0} courbes sélectionnées", curves.Count);
                    break;
                case "selection":
                    entry.Visibility = several;
                    break;
                case "delete":
                    int computed = curves.Count(c => c.IsComputed);
                    entry.Visibility = computed > 0 ? Visibility.Visible : Visibility.Collapsed;
                    ((System.Windows.Controls.MenuItem)entry).Header = computed > 1
                        ? L.F("Supprimer les {0} courbes calculées", computed)
                        : L.T("Supprimer la courbe calculée");
                    break;
                case "allFiles":
                    entry.Visibility = _viewModel.HasSeveralFiles && !item.IsComputed ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "duplicate":
                    ((System.Windows.Controls.MenuItem)entry).Header = curves.Count > 1
                        ? L.F("Dupliquer les {0} courbes", curves.Count)
                        : L.T("Dupliquer");
                    break;
            }
        }
    }

    private void OnPlotForAllFiles(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item })
            _viewModel.PlotForAllFiles(item);
    }

    /// <summary>File header of the curve list: Entrée applies the typed X offset.</summary>
    /// <summary>Eye of a file header in the curve list.</summary>
    private void OnToggleSourceHidden(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is System.Windows.Data.CollectionViewGroup { Name: DataSource source })
            source.IsHidden = !source.IsHidden;
    }

    private void OnOffsetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox box)
        {
            box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            box.SelectAll();
            e.Handled = true;
        }
    }

    private void OnTickSelection(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item, Tag: string tag })
            _viewModel.SetPlotted(CurvesFor(item), tag == "tick");
    }

    private void OnDeleteCurves(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item })
            _viewModel.DeleteComputedCurves(CurvesFor(item));
    }

    /// <summary>Suppr in the list: deletes the selected computed curves.</summary>
    private void OnCurveListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None || CurveListBox.SelectedItems.Count == 0)
            return;
        e.Handled = true;
        _viewModel.DeleteComputedCurves(_viewModel.ChannelsView.Cast<ChannelItemViewModel>()
            .Where(CurveListBox.SelectedItems.Contains).ToList());
    }

    /// <summary>Cursor panel, right-click on a curve: it leaves its graph (unticked).</summary>
    private void OnRemoveFromGraph(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item })
            _viewModel.RemoveFromGraph(item);
    }

    private void OnCursorCurveSettings(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item })
            _viewModel.EditChannelCommand.Execute(item);
    }

    private void OnDuplicateCurves(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelItemViewModel item })
            _viewModel.DuplicateCurves(CurvesFor(item));
    }

    private void SelectCurves(IReadOnlyList<ChannelItemViewModel> items)
    {
        CurveListBox.SelectedItems.Clear();
        foreach (var item in items)
            CurveListBox.SelectedItems.Add(item);
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        for (var e = element; e is not null; e = e is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(e) : LogicalTreeHelper.GetParent(e))
        {
            if (e is System.Windows.Controls.Primitives.ButtonBase and not System.Windows.Controls.Primitives.ToggleButton)
                return true;
            if (e is ListBoxItem)
                return false;
        }
        return false;
    }

    private void OnCurvePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start || _dragItem is not { } item)
            return;
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * 2
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * 2)
            return;

        _dragStart = null;
        _dragItem = null;
        // From the list, a curve of a multiple selection takes the whole selection along (in list order).
        _draggedCurves = sender == CurveListBox && CurveListBox.SelectedItems.Count > 1 && CurveListBox.SelectedItems.Contains(item)
            ? _viewModel.ChannelsView.Cast<ChannelItemViewModel>().Where(CurveListBox.SelectedItems.Contains).ToList()
            : [item];
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(ChannelItemViewModel), item), DragDropEffects.Move);
        _draggedCurves = [];
        HideDropTargets();
    }

    /// <summary>The view under the mouse (the second view of a split, else the main one) and the mouse on it.</summary>
    private (PlotController Controller, FrameworkElement Plot, Point Position) DropView(DragEventArgs e)
    {
        if (_secondController is { } second && _secondPlot is { } plot)
        {
            var p = e.GetPosition(plot);
            if (p.X >= 0 && p.Y >= 0 && p.X <= plot.ActualWidth && p.Y <= plot.ActualHeight)
                return (second, plot, p);
        }
        return (_plotController, PlotView, e.GetPosition(PlotView));
    }

    /// <summary>A rectangle of a view, in the coordinates of the drop targets layer.</summary>
    private Rect ToOverlay(FrameworkElement plot, Rect r) =>
        new(plot.TranslatePoint(r.TopLeft, DropOverlay), r.Size);

    private void OnPlotDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ChannelItemViewModel)))
            return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        NewGraphZone.Visibility = Visibility.Visible;
        var (controller, plot, position) = DropView(e);
        bool overNewGraph = IsOverNewGraphZone(e);
        NewGraphZone.BorderThickness = new Thickness(overNewGraph ? 3 : 1);

        var insertion = overNewGraph ? null : InsertionAt(controller, position);
        if (insertion is { } at)
        {
            // A new graph between two graphs, or above the first one.
            var bar = ToOverlay(plot, new Rect(at.Left, at.Y, Math.Max(0, at.Width), 0));
            InsertBar.Width = Math.Max(0, bar.Width - 16);
            Canvas.SetLeft(InsertBar, bar.Left + 8);
            Canvas.SetTop(InsertBar, Math.Max(0, bar.Top - InsertBar.Height / 2));
            InsertBar.Visibility = Visibility.Visible;
            DropHighlight.Visibility = Visibility.Collapsed;
            return;
        }
        InsertBar.Visibility = Visibility.Collapsed;
        if (!overNewGraph && controller.GraphIndexAt(position) is { } index && controller.GraphBounds(index) is { } local)
        {
            var bounds = ToOverlay(plot, local);
            Canvas.SetLeft(DropHighlight, bounds.Left + 2);
            Canvas.SetTop(DropHighlight, bounds.Top + 2);
            DropHighlight.Width = Math.Max(0, bounds.Width - 4);
            DropHighlight.Height = Math.Max(0, bounds.Height - 4);
            DropHighlight.Visibility = Visibility.Visible;
        }
        else
        {
            DropHighlight.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPlotDragLeave(object sender, DragEventArgs e)
    {
        var position = e.GetPosition(SplitHost);
        if (position.X < 0 || position.Y < 0 || position.X > SplitHost.ActualWidth || position.Y > SplitHost.ActualHeight)
            HideDropTargets();
    }

    private void OnPlotDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ChannelItemViewModel)) is not ChannelItemViewModel item)
            return;
        e.Handled = true;
        var (controller, _, position) = DropView(e);
        var curves = _draggedCurves.Contains(item) ? _draggedCurves : [item];
        bool overNewGraph = IsOverNewGraphZone(e);
        var insertion = overNewGraph ? null : InsertionAt(controller, position);
        HideDropTargets();
        if (insertion is { } at)
        {
            _viewModel.MoveChannelsToNewGraph(curves, at.Index);
            return;
        }
        GraphViewModel? target = overNewGraph ? null : _viewModel.GraphAt(controller.GraphIndexAt(position) ?? 0);
        _viewModel.MoveChannelsToGraph(curves, target);
    }

    /// <summary>
    /// Near the top or bottom edge of a graph while a curve is dragged: a new graph goes there (index in the graph
    /// list, and where to draw the insertion bar, in the coordinates of that view). The bottom strip still adds one at the end.
    /// </summary>
    private (int Index, double Y, double Left, double Width)? InsertionAt(PlotController controller, Point position)
    {
        if (controller.GraphIndexAt(position) is not { } i || controller.GraphBounds(i) is not { } r
            || _viewModel.GraphAt(i) is not { } graph)
            return null;
        double band = Math.Min(26, r.Height * 0.22);
        int index = _viewModel.Graphs.IndexOf(graph);
        if (position.Y <= r.Top + band)
            return (index, r.Top, r.Left, r.Width);
        if (position.Y >= r.Bottom - band)
            return (index + 1, r.Bottom, r.Left, r.Width);
        return null;
    }

    private bool IsOverNewGraphZone(DragEventArgs e) =>
        e.GetPosition(SplitHost).Y >= SplitHost.ActualHeight - NewGraphZone.Height - NewGraphZone.Margin.Bottom - 4;

    private void HideDropTargets()
    {
        NewGraphZone.Visibility = Visibility.Collapsed;
        DropHighlight.Visibility = Visibility.Collapsed;
        InsertBar.Visibility = Visibility.Collapsed;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool file = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = file ? DragDropEffects.Copy : DragDropEffects.None;
        HighlightFileDropZone(file);
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e) => HighlightFileDropZone(false);

    private async void OnDrop(object sender, DragEventArgs e)
    {
        HighlightFileDropZone(false);
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files)
            return;
        // A CSV dropped while a file is open: replace it, or add it (them) to compare.
        var csvs = files.Where(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        if (_viewModel.Dataset is not null && csvs.Count == files.Length)
        {
            var answer = System.Windows.MessageBox.Show(this,
                csvs.Count == 1
                    ? L.F("Ajouter « {0} » au fichier ouvert, sur son propre axe X ?\n\nOui : l'ajouter.\nNon : l'ouvrir à la place du fichier actuel.", System.IO.Path.GetFileName(csvs[0]))
                    : L.F("Ajouter ces {0} fichiers au fichier ouvert, chacun sur son propre axe X ?\n\nOui : les ajouter.\nNon : ouvrir le premier à la place du fichier actuel.", csvs.Count),
                L.T("Fichier déposé"), System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
            if (answer == System.Windows.MessageBoxResult.Cancel)
                return;
            if (answer == System.Windows.MessageBoxResult.Yes)
            {
                foreach (var csv in csvs)
                    await _viewModel.AddCompareFileAsync(csv);
                return;
            }
        }
        if (_viewModel.Dataset is null && csvs.Count > 1 && csvs.Count == files.Length)
        {
            // Several CSV files and nothing open: one recording in several files?
            var together = System.Windows.MessageBox.Show(this,
                L.F("Mettre ces {0} fichiers bout à bout, comme un seul enregistrement ?\n\nOui : les ouvrir bout à bout, dans l'ordre de leur date de début.\nNon : ouvrir seulement le premier.", csvs.Count),
                L.T("Fichiers déposés"), System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
            if (together == System.Windows.MessageBoxResult.Cancel)
                return;
            if (together == System.Windows.MessageBoxResult.Yes)
            {
                await _viewModel.LoadFilesEndToEndAsync(csvs);
                return;
            }
        }
        await _viewModel.LoadFileAsync(files[0]); // a .json project opens with its CSV (or applies to the open one)
    }
}
