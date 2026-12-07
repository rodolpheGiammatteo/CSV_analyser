using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CsvAnalyser.App.ViewModels;
using Wpf.Ui.Controls;

namespace CsvAnalyser.App;

/// <summary>One recording in the files window: a loaded file, made of one or several files put end to end.</summary>
public sealed class FileCard(DataSource source, IReadOnlyList<FilePart> parts)
{
    public DataSource Source { get; } = source;

    public IReadOnlyList<FilePart> Parts { get; } = parts;

    public string Role => Source.IsPrimary
        ? L.T("Référence : le fichier ouvert (annotations, export, axe X principal)")
        : L.F("Ajouté, sur son propre axe X ({0:N0} lignes)", Source.Dataset.RowCount);

    public string PartsTitle => Parts.Count == 1 ? L.T("Fichier") : L.F("{0} fichiers bout à bout", Parts.Count);

    public bool CanRemove => !Source.IsPrimary;

    /// <summary>A recording made of several files is read with the automatic settings or the profiles.</summary>
    public bool CanEditImport => !Source.Dataset.IsConcatenated;
}

/// <summary>One file of a recording.</summary>
public sealed class FilePart(DataSource source, string path, int rows, DateTime? start, bool canMove)
{
    public DataSource Source { get; } = source;

    public string Path { get; } = path;

    public string Name => System.IO.Path.GetFileName(Path);

    public string Info => start is { } at
        ? L.F("{0:N0} lignes, début {1:g}", rows, at)
        : L.F("{0:N0} lignes", rows);

    /// <summary>It can go to another recording (the opened file alone stays: it is the reference).</summary>
    public bool CanMove { get; } = canMove;

    /// <summary>It can leave its recording (one file of several).</summary>
    public bool CanRemove => Source.Dataset.IsConcatenated;

    public Cursor DragCursor => CanMove ? Cursors.SizeAll : Cursors.Arrow;

    public MainViewModel.ChainPart ChainPart => new(Source, Path);
}

/// <summary>
/// Files window: the recordings (the opened file first, then the added ones), each made of one or several files put
/// end to end; short name, hidden state, colors, line, X offset and X column, import settings; files added, removed,
/// or moved from one recording to another (drag and drop, or the "…" menu). Not modal, one at a time.
/// </summary>
public partial class FilesWindow : FluentWindow
{
    private const string PartFormat = "CsvAnalyser.FilePart";
    private readonly MainViewModel _vm;
    private bool _refreshPending;
    private Point? _dragStart;

    public FilesWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;
        Rebuild();
        viewModel.Sources.CollectionChanged += OnSourcesChanged;
        Closed += (_, _) => viewModel.Sources.CollectionChanged -= OnSourcesChanged;
        RestorePlacement();
        Closing += (_, _) => SavePlacement();
    }

    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshPending)
            return;
        _refreshPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshPending = false;
            double offset = Scroller.VerticalOffset;
            Rebuild();
            Dispatcher.BeginInvoke(() => Scroller.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        }, DispatcherPriority.Background);
    }

    private void Rebuild()
    {
        CardList.ItemsSource = _vm.Sources.Select(source =>
        {
            bool alone = !source.Dataset.IsConcatenated;
            bool others = _vm.Sources.Count > 1;
            var parts = source.Parts()
                .Select(p => new FilePart(source, p.File, p.Rows, p.Start,
                    canMove: !alone || (!source.IsPrimary && others)))
                .ToList();
            return new FileCard(source, parts);
        }).ToList();
    }

    // ---- Position and size, kept between openings ----

    private void RestorePlacement()
    {
        var s = _vm.Settings;
        if (s.FilesWindowWidth is > 300 and var w && s.FilesWindowHeight is > 200 and var h
            && s.FilesWindowLeft is { } left && s.FilesWindowTop is { } top)
        {
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screens.IntersectsWith(new Rect(left + 40, top + 10, Math.Max(1, w - 80), 40)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
                Width = w;
                Height = h;
            }
        }
        if (s.FilesWindowMaximized)
            Loaded += (_, _) => WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        var s = _vm.Settings;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            s.FilesWindowLeft = bounds.Left;
            s.FilesWindowTop = bounds.Top;
            s.FilesWindowWidth = bounds.Width;
            s.FilesWindowHeight = bounds.Height;
        }
        s.FilesWindowMaximized = WindowState == WindowState.Maximized;
        s.Save();
    }

    // ---- Recordings ----

    private static FileCard? CardOf(object sender) => (sender as FrameworkElement)?.DataContext as FileCard;

    private static FilePart? PartOf(object sender) => (sender as FrameworkElement)?.DataContext as FilePart;

    private void OnAddSeparate(object sender, RoutedEventArgs e) => _vm.AddCompareFileCommand.Execute(null);

    private void OnAppendTo(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
            _vm.AppendFilesCommand.Execute(card.Source);
    }

    private void OnToggleHidden(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
            card.Source.IsHidden = !card.Source.IsHidden;
    }

    private void OnRemoveRecording(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card)
            return;
        if (System.Windows.MessageBox.Show(this, L.F("Retirer « {0} » et ses courbes ?", card.Source.DisplayName), L.T("Retirer un enregistrement"),
                System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.OK)
            _vm.RemoveSourceCommand.Execute(card.Source);
    }

    private void OnImportSettings(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
            _vm.EditImportSettingsCommand.Execute(card.Source);
    }

    private void OnBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox box)
        {
            box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            box.SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>A small palette under the color square of "Une seule couleur".</summary>
    private void OnSingleColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || CardOf(sender) is not { } card)
            return;
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
        };
        var swatches = new System.Windows.Controls.WrapPanel { Width = 10 * 28 };
        foreach (var hex in CurveStyleChoices.Swatches)
        {
            var swatch = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("ColorButton"),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 6, 6),
                Background = new System.Windows.Media.BrushConverter().ConvertFromString(hex) as System.Windows.Media.Brush,
                ToolTip = hex,
            };
            swatch.Click += (_, _) =>
            {
                popup.IsOpen = false;
                card.Source.SingleColor = hex;
            };
            swatches.Children.Add(swatch);
        }
        var border = new System.Windows.Controls.Border
        {
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(10, 10, 4, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = swatches,
        };
        border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AppMenuBackground");
        border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "AppMenuBorder");
        popup.Child = border;
        Controls.UiScaling.Apply(popup);
        popup.IsOpen = true;
    }

    // ---- Files of a recording ----

    private void OnRemovePart(object sender, RoutedEventArgs e)
    {
        if (PartOf(sender) is { } part)
            _vm.RemoveFromChainCommand.Execute(part.ChainPart);
    }

    /// <summary>"…" of a file: to the end of another recording, or on its own.</summary>
    private void OnPartMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || PartOf(sender) is not { } part)
            return;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = anchor };
        foreach (var target in _vm.Sources.Where(s => s != part.Source))
        {
            var t = target;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = L.F("À la suite de « {0} »", t.DisplayName).Replace("_", "__"), // "_" would be an access key
                Icon = new SymbolIcon(SymbolRegular.DocumentArrowRight24),
            };
            item.Click += (_, _) => Move(part, t.Index);
            menu.Items.Add(item);
        }
        if (part.Source.Dataset.IsConcatenated)
        {
            var separate = new System.Windows.Controls.MenuItem
            {
                Header = L.T("En faire un enregistrement séparé"),
                Icon = new SymbolIcon(SymbolRegular.DocumentSplitHint24),
            };
            separate.Click += (_, _) => Move(part, -1);
            menu.Items.Add(separate);
        }
        if (menu.Items.Count > 0)
            menu.IsOpen = true;
    }

    /// <summary>Moves a file (-1 = a separate recording); a file alone joining another one leaves with its curves.</summary>
    private void Move(FilePart part, int target)
    {
        if (!part.CanMove || target == part.Source.Index || (target < 0 && !part.Source.Dataset.IsConcatenated))
            return;
        if (!part.Source.Dataset.IsConcatenated && target >= 0 && target < _vm.Sources.Count
            && System.Windows.MessageBox.Show(this,
                L.F("« {0} » rejoint « {1} » : ses données continuent les courbes de « {1} », ses propres courbes, courbes calculées et notes sont retirées.",
                    part.Source.DisplayName, _vm.Sources[target].DisplayName),
                L.T("Mettre à la suite"), System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.OK)
            return;
        _vm.MovePartCommand.Execute(new MainViewModel.PartMove(part.ChainPart, target));
    }

    private void OnPartMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Not from its buttons ("…", ✕).
        _dragStart = PartOf(sender) is { CanMove: true } && !IsInButton(e.OriginalSource as DependencyObject)
            ? e.GetPosition(this)
            : null;
    }

    private static bool IsInButton(DependencyObject? element)
    {
        for (; element is not null; element = element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase)
                return true;
        }
        return false;
    }

    private void OnPartMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || PartOf(sender) is not { } part)
            return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragStart = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(PartFormat, part), DragDropEffects.Move);
        HighlightAll(false);
    }

    // ---- Drag and drop: a file of a recording, or CSV files from the Explorer ----

    private static string[]? DroppedCsvs(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } csvs ? csvs : null
            : null;

    private static FilePart? DraggedPart(DragEventArgs e) => e.Data.GetData(PartFormat) as FilePart;

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        var card = CardOf(sender);
        bool ok = card is not null && (DroppedCsvs(e) is not null || DraggedPart(e) is { } part && part.Source != card.Source);
        e.Effects = ok ? (DraggedPart(e) is not null ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        Highlight(sender as System.Windows.Controls.Border, ok);
        e.Handled = true;
    }

    private void OnCardDragLeave(object sender, DragEventArgs e) => Highlight(sender as System.Windows.Controls.Border, false);

    private async void OnCardDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HighlightAll(false);
        if (CardOf(sender) is not { } card)
            return;
        if (DraggedPart(e) is { } part)
            Move(part, card.Source.Index);
        else if (DroppedCsvs(e) is { } files)
            await _vm.AppendFilesAsync(files, card.Source);
    }

    private void OnSeparateDragOver(object sender, DragEventArgs e)
    {
        bool ok = DroppedCsvs(e) is not null || DraggedPart(e) is { } part && part.Source.Dataset.IsConcatenated;
        e.Effects = ok ? (DraggedPart(e) is not null ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        Highlight(SeparateZone, ok);
        e.Handled = true;
    }

    private void OnSeparateDragLeave(object sender, DragEventArgs e) => Highlight(SeparateZone, false);

    private async void OnSeparateDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HighlightAll(false);
        await DropSeparateAsync(e);
    }

    /// <summary>Outside the cards: like the bottom zone.</summary>
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        bool ok = DroppedCsvs(e) is not null || DraggedPart(e) is { } part && part.Source.Dataset.IsConcatenated;
        e.Effects = ok ? (DraggedPart(e) is not null ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
        HighlightAll(false);
        await DropSeparateAsync(e);
    }

    private async Task DropSeparateAsync(DragEventArgs e)
    {
        if (DraggedPart(e) is { } part)
            Move(part, -1);
        else if (DroppedCsvs(e) is { } files)
            foreach (var file in files)
                await _vm.AddCompareFileAsync(file);
    }

    private static void Highlight(System.Windows.Controls.Border? border, bool on)
    {
        if (border is null)
            return;
        if (on)
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "SystemAccentColorPrimaryBrush");
        else
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "AppDisabledTextBrush");
        border.BorderThickness = new Thickness(on ? 2 : 1);
    }

    private void HighlightAll(bool on)
    {
        Highlight(SeparateZone, on);
        foreach (var card in FindCards(CardList))
            Highlight(card, on);
    }

    private static IEnumerable<System.Windows.Controls.Border> FindCards(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.Border { Name: "Card" } card)
                yield return card;
            else
                foreach (var nested in FindCards(child))
                    yield return nested;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
