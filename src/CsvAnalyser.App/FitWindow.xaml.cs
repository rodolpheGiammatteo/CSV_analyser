using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CsvAnalyser.App.Plotting;
using CsvAnalyser.App.ViewModels;
using CsvAnalyser.Core.Analysis;
using CsvAnalyser.Core.Configuration;
using CsvAnalyser.Core.Export;
using ScottPlot;
using Wpf.Ui.Controls;

namespace CsvAnalyser.App;

/// <summary>
/// Fitting a model to a curve: Y and X chosen among the curves of one file, the points cleaned (part of the recording,
/// lag of Y, X and Y bounds, reduction, outliers), a ready-made model (illustrated tiles) or a formula, and the
/// parameters found by least squares (<see cref="CurveFit"/>). The model can be added as a computed curve.
/// </summary>
public partial class FitWindow : FluentWindow
{
    /// <summary>An X choice: the time (<c>t</c> in formulas, the row number without time) or a curve of the Y file.</summary>
    private sealed record XChoice(string Label, ChannelItemViewModel? Item);

    private enum RowScope
    {
        All,
        Cursors,
        View,
    }

    /// <summary>
    /// One parameter: a single box holds the value found; a value typed there is where the next fit starts from, and
    /// "Fixe" keeps it as it is (only the others are searched).
    /// </summary>
    private sealed class ParameterRow
    {
        public required string Name { get; init; }

        public required System.Windows.Controls.TextBox Value { get; init; }

        public required System.Windows.Controls.CheckBox Fixed { get; init; }

        public required System.Windows.Controls.TextBlock Error { get; init; }

        /// <summary>Last value found, put back in the box when it loses the focus.</summary>
        public double? Found { get; set; }

        /// <summary>Last fit started when the box was typed in (its result must not overwrite the typing).</summary>
        public int TypedAt { get; set; } = -1;

        /// <summary>Fit that gave <see cref="Found"/>.</summary>
        public int FoundAt { get; set; } = -1;
    }

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _timer;
    private readonly List<ParameterRow> _rows = [];
    private readonly List<(Border Tile, FitModel? Model)> _tiles = [];
    private FitModel? _model; // null = free formula
    private ChannelItemViewModel? _y;
    private XChoice? _x;
    private bool _ready;
    private bool _updating; // texts set by the code, not typed
    private bool _userInitial; // a value typed by the user: the fits start from the boxes, not from the guesses
    private bool _fitAxes = true;
    private int _runId;
    private float _scale = 1;

    // Last result, for the computed curve.
    private FitResult? _result;
    private string? _resultFormula;
    private (double Min, double Max) _resultWindow;
    private ExportRows? _resultRows;

    public FitWindow(MainViewModel vm, ChannelItemViewModel? curve)
    {
        InitializeComponent();
        _vm = vm;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width * Controls.UiScaling.Scale, area.Width - 20);
        Height = Math.Min(Height * Controls.UiScaling.Scale, area.Height - 20);
        LeftPanel.Width *= Controls.UiScaling.Scale;
        RightPanel.Width *= Controls.UiScaling.Scale;

        var scopes = new List<StyleChoice<RowScope>> { new(RowScope.All, "Tout l'enregistrement") };
        if (vm.IsMeasuring && vm.MeasureA is not null && vm.MeasureB is not null)
            scopes.Add(new(RowScope.Cursors, "Entre les curseurs X1 et X2 du graphe"));
        if (vm.PlotView?.XRange is not null)
            scopes.Add(new(RowScope.View, "La partie visible du graphe"));
        RowsCombo.ItemsSource = scopes;
        RowsCombo.SelectedIndex = 0;

        ReductionCombo.ItemsSource = new List<StyleChoice<FitReduction>>
        {
            new(FitReduction.XIntervals, "Moyenne par intervalles de X"),
            new(FitReduction.XIntervalsMedian, "Médiane par intervalles de X"),
            new(FitReduction.Average, "Moyenne de paquets de points voisins"),
            new(FitReduction.Decimate, "Un point sur k"),
            new(FitReduction.None, "Aucune (tous les points)"),
        };
        ReductionCombo.SelectedIndex = 0;
        BuildTiles();

        YPicker.ItemsSource = vm.Channels.ToList();
        _y = curve ?? vm.PlottedChannels.FirstOrDefault() ?? vm.Channels.FirstOrDefault();
        YPicker.SelectedItem = _y;
        UpdateXChoices();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Refresh();
        };

        foreach (var view in new[] { PlotView, ResidualView })
        {
            PlotTools.ApplyMouseButtons(view, vm.LeftDragZooms);
            view.UserInputProcessor.DoubleLeftClickBenchmark(false);
            SetupMenu(view);
        }
        PlotView.Plot.Axes.Link(ResidualView, x: true, y: false);
        ResidualView.Plot.Axes.Link(PlotView, x: true, y: false);
        PlotView.MouseMove += OnPlotMouseMove;

        Loaded += (_, _) =>
        {
            _scale = (float)VisualTreeHelper.GetDpi(PlotView).DpiScaleX;
            _ready = true;
            SelectModel(FitModels.All[0]); // a straight line to start with: always converges
        };
    }

    // ---------------------------------------------------------------- model tiles

    /// <summary>Short name and shape (on 0–1) drawn on the tile of each model.</summary>
    private static readonly Dictionary<string, (string Name, Func<double, double> Shape)> TileShapes = new()
    {
        ["linear"] = ("Droite", x => 0.15 + 0.7 * x),
        ["poly2"] = ("Degré 2", x => 4 * (x - 0.5) * (x - 0.5)),
        ["poly3"] = ("Degré 3", x => Math.Pow(2 * x - 1, 3) - 0.8 * (2 * x - 1)),
        ["poly4"] = ("Degré 4", x => Math.Pow(2 * x - 1, 4) - 0.9 * Math.Pow(2 * x - 1, 2)),
        ["exp"] = ("Exponentielle", x => Math.Exp(-x / 0.25)),
        ["power"] = ("Puissance", x => Math.Pow(x, 2.6)),
        ["log"] = ("Logarithme", x => Math.Log(0.03 + x)),
        ["sine"] = ("Sinusoïde", x => Math.Sin(2 * Math.PI * 1.6 * x)),
        ["gauss"] = ("Gaussienne", x => Math.Exp(-Math.Pow((x - 0.5) / 0.13, 2) / 2)),
        ["logistic"] = ("Logistique", x => 1 / (1 + Math.Exp(-(x - 0.5) / 0.07))),
    };

    private void BuildTiles()
    {
        foreach (var model in FitModels.All)
            AddTile(model);
        AddTile(null);
    }

    private void AddTile(FitModel? model)
    {
        const double w = 72, h = 34;
        var picture = new Canvas { Width = w, Height = h, Margin = new Thickness(0, 2, 0, 4), ClipToBounds = true };
        string name;
        if (model is not null && TileShapes.TryGetValue(model.Id, out var tile))
        {
            name = tile.Name;
            var ys = Enumerable.Range(0, 60).Select(i => tile.Shape(i / 59.0)).ToArray();
            double lo = ys.Min(), hi = ys.Max();
            var line = new System.Windows.Shapes.Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SystemAccentColorPrimaryBrush");
            for (int i = 0; i < ys.Length; i++)
                line.Points.Add(new Point(3 + (w - 6) * i / 59.0, h - 3 - (h - 6) * (ys[i] - lo) / (hi - lo)));
            picture.Children.Add(line);
        }
        else
        {
            name = model?.Label ?? "Formule libre";
            var text = new System.Windows.Controls.TextBlock { Text = "ƒ(x)", FontSize = 20, FontStyle = FontStyles.Italic, Width = w, TextAlignment = TextAlignment.Center };
            text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "SystemAccentColorPrimaryBrush");
            picture.Children.Add(text);
        }
        var label = new System.Windows.Controls.TextBlock { Text = L.T(name), FontSize = 11.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var border = new Border
        {
            Width = 84,
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(4, 4, 4, 5),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1.5),
            Cursor = Cursors.Hand,
            Child = new StackPanel { Children = { picture, label } },
            ToolTip = model is null
                ? L.T("Une formule de x écrite à la main")
                : L.T(model.Label) + "\n" + model.Pattern,
        };
        border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        border.MouseLeftButtonUp += (_, _) => SelectModel(model);
        _tiles.Add((border, model));
        ModelTiles.Children.Add(border);
    }

    private void HighlightTile()
    {
        foreach (var (tile, model) in _tiles)
        {
            if (model == _model)
                tile.SetResourceReference(Border.BorderBrushProperty, "SystemAccentColorPrimaryBrush");
            else
                tile.SetResourceReference(Border.BorderBrushProperty, "AppDisabledTextBrush");
            tile.BorderThickness = new Thickness(model == _model ? 2.5 : 1);
        }
    }

    private void SelectModel(FitModel? model)
    {
        _model = model;
        _userInitial = false;
        // Another model: its parameters mean something else, even with the same names (nothing stays imposed).
        _rows.Clear();
        HighlightTile();
        if (model is not null && PrepareData() is { Count: > 0 } data)
            SetFormula(model.Build(data.X, data.Y).Formula);
        Schedule();
    }

    private void OnFormulaChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating)
            return;
        // Typed by the user: it is now a free formula.
        _model = null;
        HighlightTile();
        Schedule();
    }

    private void SetFormula(string text)
    {
        _updating = true;
        FormulaBox.Text = text;
        _updating = false;
    }

    // ---------------------------------------------------------------- data choices

    private DataSource File => _y?.Source ?? _vm.PrimarySource!;

    private void UpdateXChoices()
    {
        var file = _y?.Source ?? _vm.PrimarySource;
        var choices = new List<XChoice>();
        if (file is not null)
        {
            bool time = MainViewModel.HasTimeBaseFor(file);
            choices.Add(new XChoice(time ? L.T("Temps (t)") : L.T("N° de ligne"), null));
            choices.AddRange(_vm.Channels.Where(c => (c.Source ?? _vm.PrimarySource) == file && c != _y)
                .Select(c => new XChoice(c.LegendText, c)));
            LagUnitText.Text = time ? "s" : L.T("lignes");
            SmoothUnitText.Text = LagUnitText.Text;
        }
        // Keep the X curve chosen when it belongs to the same file; else the X of the graph when it is a curve, else the time.
        var keep = _x?.Item is { } current ? choices.FirstOrDefault(c => c.Item == current) : null;
        var graphX = _vm.SelectedXAxis?.Channel is { } xc && xc != _vm.Dataset?.Time?.Channel
            ? choices.FirstOrDefault(c => c.Item?.Channel == xc || (c.Item is { } it && it.Channel.SourceName == xc.SourceName))
            : null;
        _x = keep ?? graphX ?? choices.FirstOrDefault();
        XPicker.ItemsSource = choices;
        XPicker.SelectedItem = _x;
    }

    private void OnYPicked(object? sender, object item)
    {
        _y = item as ChannelItemViewModel;
        UpdateXChoices();
        DataChanged();
    }

    private void OnXPicked(object? sender, object item)
    {
        _x = item as XChoice;
        DataChanged();
    }

    /// <summary>Other points: the view is fitted again and the starting values guessed again (unless typed).</summary>
    private void DataChanged()
    {
        _fitAxes = true;
        Schedule();
    }

    private void Schedule()
    {
        if (!_ready)
            return;
        _timer.Stop();
        _timer.Start();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e) => DataChanged();

    private void OnOptionTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updating)
            DataChanged();
    }

    /// <summary>"Valeurs automatiques": the starting values guessed from the points again, nothing fixed.</summary>
    private void OnGuess(object sender, RoutedEventArgs e)
    {
        _userInitial = false;
        foreach (var row in _rows)
            row.Fixed.IsChecked = false;
        Schedule();
    }

    // ---------------------------------------------------------------- rows and lag

    /// <summary>The rows of the part of the recording chosen (all, X1–X2 or the view of the main graph).</summary>
    private ExportRows RowsOfScope()
    {
        var file = File;
        return (RowScope)(RowsCombo.SelectedValue ?? RowScope.All) switch
        {
            RowScope.Cursors when _vm.MeasureA is { } a && _vm.MeasureB is { } b => _vm.RowsInXRange(Math.Min(a, b), Math.Max(a, b), file),
            RowScope.View when _vm.PlotView?.XRange is { } x => _vm.RowsInXRange(x.Min, x.Max, file),
            _ => ExportRows.All(file.Dataset.RowCount),
        };
    }

    /// <summary>Median time between two rows (s), when the file has a time; else null (the lag is in rows).</summary>
    private double? RowStep()
    {
        var file = File;
        if (!MainViewModel.HasTimeBaseFor(file))
            return null;
        var t = _vm.FormulaTimeOf(file);
        int stride = Math.Max(1, t.Length / 5000);
        var steps = new List<double>();
        for (int i = stride; i < t.Length; i += stride)
        {
            double d = t[i] - t[i - 1];
            if (double.IsFinite(d) && d > 0)
                steps.Add(d);
        }
        if (steps.Count == 0)
            return null;
        steps.Sort();
        return steps[steps.Count / 2];
    }

    private int? LagRows(out string? error)
    {
        error = null;
        if (ParseOptional(LagBox.Text) is not { } lag)
            return 0;
        if (double.IsNaN(lag))
        {
            error = L.T("Le retard n'est pas un nombre.");
            return null;
        }
        return RowStep() is { } step ? (int)Math.Round(lag / step) : (int)Math.Round(lag);
    }

    private void OnEstimateLag(object sender, RoutedEventArgs e)
    {
        if (_y is null || XValues() is not { } xs)
            return;
        var rows = RowsOfScope();
        int maxLag = Math.Clamp((rows.End - rows.Start) / 10, 1, 20_000);
        int lag = FitData.BestLag(xs, _y.Channel.Values, rows.Start, rows.End, maxLag);
        _updating = true;
        LagBox.Text = RowStep() is { } step ? Format(lag * step, "G4") : lag.ToString(CultureInfo.CurrentCulture);
        _updating = false;
        StatusText.Text = RowStep() is { } s
            ? L.F("Retard estimé : {0} s ({1} lignes).", Format(lag * s, "G4"), lag)
            : L.F("Retard estimé : {0} lignes.", lag);
        DataChanged();
    }

    // ---------------------------------------------------------------- data

    private double[]? XValues()
    {
        if (_y is null || _x is null)
            return null;
        return _x.Item is { } item ? item.Channel.Values : _vm.FormulaTimeOf(File);
    }

    private static double? ParseOptional(string text) =>
        text.Trim().Length == 0 ? null
        : double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v
        : double.NaN;

    private FitDataOptions? Options(out string? error)
    {
        error = null;
        double? xMin = ParseOptional(XMinBox.Text), xMax = ParseOptional(XMaxBox.Text);
        double? yMin = ParseOptional(YMinBox.Text), yMax = ParseOptional(YMaxBox.Text);
        if (new[] { xMin, xMax, yMin, yMax }.Any(v => v is double d && double.IsNaN(d)))
        {
            error = L.T("Une borne n'est pas un nombre.");
            return null;
        }
        if (!int.TryParse(MaxPointsBox.Text.Trim(), out int maxPoints) || maxPoints < 3)
        {
            error = L.T("Le nombre maximal de points doit être un entier d'au moins 3.");
            return null;
        }
        if (LagRows(out error) is not { } lag)
            return null;
        if (ParseOptional(SmoothBox.Text) is double smooth && (double.IsNaN(smooth) || smooth < 0))
        {
            error = L.T("Le lissage doit être un nombre positif.");
            return null;
        }
        int smoothRows = ParseOptional(SmoothBox.Text) is { } sm && sm > 0
            ? (RowStep() is { } rowStep ? (int)Math.Round(sm / rowStep) : (int)Math.Round(sm))
            : 0;
        return new FitDataOptions
        {
            XMin = xMin ?? double.NegativeInfinity,
            XMax = xMax ?? double.PositiveInfinity,
            YMin = yMin ?? double.NegativeInfinity,
            YMax = yMax ?? double.PositiveInfinity,
            MaxPoints = maxPoints,
            Reduction = (FitReduction)(ReductionCombo.SelectedValue ?? FitReduction.XIntervals),
            Lag = lag,
            Smooth = smoothRows,
        };
    }

    private FitData? PrepareData()
    {
        if (_y is null || XValues() is not { } xs || Options(out _) is not { } options)
            return null;
        var rows = RowsOfScope();
        return FitData.Prepare(xs, _y.Channel.Values, rows.Start, rows.End, options, rows.Filter);
    }

    private void DescribeRows(ExportRows rows)
    {
        int count = rows.End - rows.Start;
        if (MainViewModel.HasTimeBaseFor(File) && count > 0)
        {
            var t = _vm.FormulaTimeOf(File);
            RowsText.Text = L.F("{0:N0} lignes, t = {1} à {2} s", count, Format(t[rows.Start], "G6"), Format(t[rows.End - 1], "G6"));
        }
        else
        {
            RowsText.Text = L.F("{0:N0} lignes", count);
        }
    }

    private void DescribeReduction(FitReduction reduction)
    {
        ReductionHint.Text = reduction switch
        {
            FitReduction.XIntervals => L.T("Chaque valeur de X pèse autant, même là où les points s'accumulent."),
            FitReduction.XIntervalsMedian => L.T("Idem avec la médiane : insensible aux pics."),
            FitReduction.Average => L.T("Les zones riches en points pèsent plus."),
            FitReduction.Decimate => L.T("Sans moyenne."),
            _ => L.T("Peut être lent sur un gros fichier."),
        };
    }

    // ---------------------------------------------------------------- fit

    private async void Refresh()
    {
        int id = ++_runId;
        _result = null;
        if (_y is null || XValues() is not { } xs)
        {
            ShowError(L.T("Choisissez la courbe Y à modéliser."));
            return;
        }
        var options = Options(out string? optionError);
        if (options is null)
        {
            ShowError(optionError!);
            return;
        }
        var ys = _y.Channel.Values;
        var rows = RowsOfScope();
        DescribeRows(rows);
        DescribeReduction(options.Reduction);
        var data = FitData.Prepare(xs, ys, rows.Start, rows.End, options, rows.Filter);
        DataText.Text = data.InWindow == data.Count
            ? L.F("{0:N0} points utilisés.", data.Count)
            : L.F("{0:N0} points gardés, réduits à {1:N0}.", data.InWindow, data.Count);
        if (data.Count < 2)
        {
            ShowError(L.T("Pas assez de points dans la fenêtre."), data);
            return;
        }

        // A ready-made model is built again for these points (its X origin and its starting values follow them).
        Dictionary<string, double> guess = [];
        if (_model is { } preset)
        {
            var built = preset.Build(data.X, data.Y);
            SetFormula(built.Formula);
            guess = built.Guess;
        }
        string formulaText = FormulaBox.Text.Trim();
        Formula model;
        IReadOnlyList<string> names;
        try
        {
            if (formulaText.Contains('['))
                throw new FormulaException(L.T("Le modèle ne lit pas de courbe : écrivez x et des noms de paramètres, sans [ ]."), formulaText.IndexOf('['));
            model = Formula.Parse(formulaText);
            if (!model.Variables.Contains(CurveFit.XName))
                throw new FormulaException(L.T("La formule du modèle doit utiliser x."), 0);
            names = CurveFit.ParametersOf(model);
        }
        catch (FormulaException ex)
        {
            SyncRows([], guess);
            ShowError(ex.Message, data);
            return;
        }
        SyncRows(names, guess);
        var initial = new double[names.Count];
        var isFixed = new bool[names.Count];
        for (int j = 0; j < names.Count; j++)
        {
            var row = _rows[j];
            isFixed[j] = row.Fixed.IsChecked == true;
            // Automatic start (nothing typed): the guess of the model; else the box (a value typed, or the last result).
            if (!_userInitial && !isFixed[j] && guess.TryGetValue(row.Name, out double g))
            {
                initial[j] = g;
                continue;
            }
            if (ParseOptional(row.Value.Text) is not { } v || double.IsNaN(v))
            {
                if (row.Value.Text.Trim().Length == 0 && !isFixed[j])
                {
                    initial[j] = 1;
                    continue;
                }
                ShowError(L.F("« {0} » : un nombre est attendu.", row.Name), data);
                return;
            }
            initial[j] = v;
        }
        bool reject = RejectBox.IsChecked == true;
        double sigmas = ParseOptional(SigmaBox.Text) is { } s && s > 0 ? s : 3;

        StatusText.Text = L.T("Ajustement…");
        FitResult result;
        bool[] rejected;
        try
        {
            (result, rejected) = await Task.Run(() => reject
                ? CurveFit.FitRejecting(model, data.X, data.Y, names, initial, isFixed, sigmas)
                : (CurveFit.Fit(model, data.X, data.Y, names, initial, isFixed), new bool[data.Count]));
        }
        catch (InvalidOperationException ex)
        {
            if (id != _runId)
                return;
            ShowError(ex.Message, data);
            return;
        }
        if (id != _runId)
            return; // a newer request is running

        _result = result;
        _resultFormula = formulaText;
        _resultWindow = (options.XMin, options.XMax); // the bounds typed: the reduced points may sit a little inside them
        _resultRows = rows;
        ShowResult(id, model, data, result, rejected, xs, ys);
    }

    /// <summary>One row per parameter: name, value (found, or typed), ± error, fixed. Values typed for a name are kept.</summary>
    private void SyncRows(IReadOnlyList<string> names, Dictionary<string, double> guess)
    {
        if (_rows.Select(r => r.Name).SequenceEqual(names))
            return;
        _updating = true;
        var old = _rows.ToDictionary(r => r.Name);
        _rows.Clear();
        ResetGrid(ParameterGrid, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        if (names.Count > 0)
        {
            AddRow(ParameterGrid);
            AddHeader(ParameterGrid, L.T("Nom"), 0);
            AddHeader(ParameterGrid, L.T("Valeur"), 1);
            AddHeader(ParameterGrid, L.T("Écart-type"), 2);
            AddHeader(ParameterGrid, L.T("Fixe"), 3);
        }
        var mono = new FontFamily("Consolas");
        foreach (var name in names)
        {
            int r = AddRow(ParameterGrid);
            var value = new System.Windows.Controls.TextBox { Margin = new Thickness(0, 2, 8, 2), FontFamily = mono };
            var error = new System.Windows.Controls.TextBlock { VerticalAlignment = System.Windows.VerticalAlignment.Center, FontFamily = mono, FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
            error.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AppSecondaryTextBrush");
            var isFixed = new System.Windows.Controls.CheckBox { Margin = new Thickness(0, 2, 0, 2), MinWidth = 0, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center, ToolTip = L.T("Garder cette valeur") };
            var row = new ParameterRow { Name = name, Value = value, Fixed = isFixed, Error = error };
            if (old.TryGetValue(name, out var previous))
            {
                value.Text = previous.Value.Text;
                isFixed.IsChecked = previous.Fixed.IsChecked;
                row.Found = previous.Found;
            }
            else if (guess.TryGetValue(name, out double g))
            {
                value.Text = Format(g, "G6");
            }
            value.TextChanged += (_, _) =>
            {
                if (_updating)
                    return;
                _userInitial = true; // the next fits start from the boxes
                row.TypedAt = _runId;
                Schedule();
            };
            // The value found comes back in the box when it is left (it is not changed while being typed).
            value.LostKeyboardFocus += (_, _) =>
            {
                if (row.Found is { } found && isFixed.IsChecked != true && row.FoundAt > row.TypedAt)
                {
                    _updating = true;
                    value.Text = Format(found, "G6");
                    _updating = false;
                }
            };
            isFixed.Checked += (_, _) => Schedule();
            isFixed.Unchecked += (_, _) => Schedule();
            AddCell(ParameterGrid, NameText(name, mono), r, 0);
            AddCell(ParameterGrid, value, r, 1);
            AddCell(ParameterGrid, error, r, 2);
            AddCell(ParameterGrid, isFixed, r, 3);
            _rows.Add(row);
        }
        _updating = false;
    }

    private static System.Windows.Controls.TextBlock NameText(string name, FontFamily mono) =>
        new() { Text = name, VerticalAlignment = System.Windows.VerticalAlignment.Center, FontFamily = mono, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) };

    private static void ResetGrid(Grid grid, params GridLength[] widths)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
    }

    private static int AddRow(Grid grid)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        return grid.RowDefinitions.Count - 1;
    }

    private static void AddHeader(Grid grid, string text, int column)
    {
        var header = new System.Windows.Controls.TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 0, 6, 2), TextWrapping = TextWrapping.Wrap };
        header.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AppSecondaryTextBrush");
        AddCell(grid, header, 0, column);
    }

    private static void AddCell(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    // ---------------------------------------------------------------- display

    private void ShowError(string message, FitData? data = null)
    {
        _result = null;
        R2Text.Text = "—";
        RmseText.Text = "—";
        ResultText.Text = "";
        EquationBox.Text = "";
        CreateButton.IsEnabled = false;
        StatusText.Text = message;
        Draw(data, null, null, null);
    }

    private void ShowResult(int id, Formula model, FitData data, FitResult result, bool[] rejected, double[] xs, double[] ys)
    {
        var values = result.AsDictionary();
        _updating = true;
        for (int j = 0; j < _rows.Count && j < result.Values.Length; j++)
        {
            var row = _rows[j];
            bool isFixed = row.Fixed.IsChecked == true;
            row.Found = result.Values[j];
            row.FoundAt = id;
            row.Error.Text = !isFixed && double.IsFinite(result.StdErrors[j]) ? "± " + Format(result.StdErrors[j], "G2") : "";
            // Not over a value typed since this fit started: the next fit starts from it.
            if (!isFixed && !row.Value.IsKeyboardFocusWithin && row.TypedAt < id)
                row.Value.Text = Format(result.Values[j], "G6");
        }
        _updating = false;
        int rejectedCount = rejected.Count(r => r);
        R2Text.Text = Format(result.RSquared, "F4");
        RmseText.Text = (Format(result.Rmse, "G3") + " " + (_y?.Unit ?? "")).TrimEnd();
        string points = rejectedCount > 0
            ? L.F("{0:N0} points ajustés, {1:N0} écartés", result.Points, rejectedCount)
            : L.F("{0:N0} points ajustés", result.Points);
        string convergence = result.Converged
            ? L.F("convergé en {0} itérations", result.Iterations)
            : L.T("non convergé : tapez une valeur proche de la solution attendue pour aider le calcul");
        ResultText.Text = points + " — " + convergence;
        EquationBox.Text = "y = " + CurveFit.Substitute(_resultFormula ?? "", n => n == CurveFit.XName ? null
            : values.TryGetValue(n, out double v) ? CurveFit.Number(double.Parse(v.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)) : null);
        CreateButton.IsEnabled = true;
        if (CurveNameBox.Text.Trim().Length == 0 || CurveNameBox.Tag is string auto && auto == CurveNameBox.Text)
        {
            string name = L.F("Modèle de {0}", _y?.Name ?? "");
            CurveNameBox.Text = name;
            CurveNameBox.Tag = name; // still the automatic name: follows the Y curve
        }
        StatusText.Text = result.Converged ? L.T("Ajustement terminé.") : L.T("L'ajustement n'a pas convergé.");
        Draw(data, model, result, rejected, (xs, ys));
    }

    private void Draw(FitData? data, Formula? model, FitResult? result, bool[]? rejected, (double[] X, double[] Y)? raw = null)
    {
        var plot = PlotView.Plot;
        var residualPlot = ResidualView.Plot;
        plot.Clear();
        residualPlot.Clear();
        ApplyTheme(plot);
        ApplyTheme(residualPlot);
        var axisColor = ScottPlot.Color.FromHex(_vm.SelectedTheme.AxisColor);
        // The curve's colour when it is plotted (else it has none of its own yet).
        var color = _y is { IsPlotted: true } plotted ? plotted.Color : ScottPlot.Color.FromHex("#1C7ED6");
        var modelColor = ScottPlot.Color.FromHex("#E8590C");
        var rejectColor = ScottPlot.Color.FromHex("#E03131");

        if (_y is not null && XValues() is { } xs && Options(out _) is { } options)
        {
            // Every point of the part chosen, pale (one in k when there are many): what the cleaning left out shows.
            var rows = RowsOfScope();
            var all = FitData.Prepare(xs, _y.Channel.Values, rows.Start, rows.End,
                new FitDataOptions { MaxPoints = 20000, Reduction = FitReduction.Decimate, Lag = options.Lag, Smooth = options.Smooth }, rows.Filter);
            if (all.Count > 0)
            {
                var background = plot.Add.ScatterPoints(all.X, all.Y, axisColor.WithAlpha(0.22));
                background.MarkerSize = 3 * _scale;
                background.LegendText = L.T("Points bruts");
            }
        }
        if (data is { Count: > 0 })
        {
            var keepX = new List<double>();
            var keepY = new List<double>();
            var outX = new List<double>();
            var outY = new List<double>();
            for (int i = 0; i < data.Count; i++)
            {
                bool isOut = rejected is not null && rejected[i];
                (isOut ? outX : keepX).Add(data.X[i]);
                (isOut ? outY : keepY).Add(data.Y[i]);
            }
            var kept = plot.Add.ScatterPoints(keepX.ToArray(), keepY.ToArray(), color);
            kept.MarkerSize = 5 * _scale;
            kept.LegendText = L.T("Points ajustés");
            if (outX.Count > 0)
            {
                var outliers = plot.Add.ScatterPoints(outX.ToArray(), outY.ToArray(), rejectColor);
                outliers.MarkerShape = MarkerShape.Eks;
                outliers.MarkerSize = 7 * _scale;
                outliers.LegendText = L.T("Points écartés");
            }

            if (model is not null && result is not null)
            {
                var values = result.AsDictionary();
                double lo = data.X[0], hi = data.X[^1];
                // The model over the points fitted, and dashed over the rest of the X range.
                if (raw is { } r)
                {
                    double min = double.PositiveInfinity, max = double.NegativeInfinity;
                    foreach (double v in r.X)
                    {
                        if (double.IsFinite(v))
                        {
                            min = Math.Min(min, v);
                            max = Math.Max(max, v);
                        }
                    }
                    if (min < lo)
                        AddModelLine(plot, model, values, min, lo, modelColor, dashed: true);
                    if (max > hi)
                        AddModelLine(plot, model, values, hi, max, modelColor, dashed: true);
                }
                AddModelLine(plot, model, values, lo, hi, modelColor, dashed: false).LegendText = L.T("Modèle");

                var fitted = CurveFit.Evaluate(model, data.X, values);
                var residuals = data.Y.Select((y, i) => y - fitted[i]).ToArray();
                var keptRes = Enumerable.Range(0, data.Count).Where(i => rejected is null || !rejected[i]).ToArray();
                var res = residualPlot.Add.ScatterPoints(keptRes.Select(i => data.X[i]).ToArray(), keptRes.Select(i => residuals[i]).ToArray(), color);
                res.MarkerSize = 4.5f * _scale;
                var outRes = Enumerable.Range(0, data.Count).Where(i => rejected is not null && rejected[i]).ToArray();
                if (outRes.Length > 0)
                {
                    var o = residualPlot.Add.ScatterPoints(outRes.Select(i => data.X[i]).ToArray(), outRes.Select(i => residuals[i]).ToArray(), rejectColor);
                    o.MarkerShape = MarkerShape.Eks;
                    o.MarkerSize = 7 * _scale;
                }
                var zero = residualPlot.Add.HorizontalLine(0, 1 * _scale, modelColor);
                zero.LinePattern = LinePattern.Dashed;
            }
        }
        plot.Legend.IsVisible = data is { Count: > 0 };
        plot.Legend.Alignment = Alignment.UpperLeft;
        plot.Axes.Left.Label.Text = _y?.LegendText ?? "";
        plot.Axes.Bottom.Label.Text = _x?.Label ?? "";
        residualPlot.Axes.Left.Label.Text = L.T("Résidus");

        if (_fitAxes && data is { Count: > 0 })
        {
            FitAxes(data);
            _fitAxes = false;
        }
        else if (data is not { Count: > 0 })
        {
            plot.Axes.AutoScale();
        }
        ResidualView.Plot.Axes.AutoScaleY();
        PlotView.Refresh();
        ResidualView.Refresh();
    }

    private ScottPlot.Plottables.Scatter AddModelLine(Plot plot, Formula model, IReadOnlyDictionary<string, double> values,
        double from, double to, ScottPlot.Color color, bool dashed)
    {
        const int count = 800;
        var x = Enumerable.Range(0, count).Select(i => from + (to - from) * i / (count - 1)).ToArray();
        var y = CurveFit.Evaluate(model, x, values);
        var line = plot.Add.ScatterLine(x, y, color);
        line.LineWidth = (dashed ? 1.2f : 2.4f) * _scale;
        line.LinePattern = dashed ? LinePattern.Dashed : LinePattern.Solid;
        line.LegendText = "";
        return line;
    }

    /// <summary>X on the points kept, Y on them too (with a margin).</summary>
    private void FitAxes(FitData data)
    {
        double lo = data.X[0], hi = data.X[^1];
        double margin = hi > lo ? (hi - lo) * 0.03 : Math.Max(Math.Abs(lo) * 0.1, 1);
        double ymin = data.Y.Min(), ymax = data.Y.Max();
        double ym = ymax > ymin ? (ymax - ymin) * 0.08 : Math.Max(Math.Abs(ymax) * 0.1, 1);
        PlotView.Plot.Axes.SetLimits(lo - margin, hi + margin, ymin - ym, ymax + ym);
        ResidualView.Plot.Axes.SetLimitsX(lo - margin, hi + margin); // linked, but its own X would be pushed back at its render
    }

    private void ApplyTheme(Plot plot)
    {
        var t = _vm.SelectedTheme;
        var axis = ScottPlot.Color.FromHex(t.AxisColor);
        var figure = ScottPlot.Color.FromHex(t.FigureBackground);
        plot.FigureBackground.Color = figure;
        plot.DataBackground.Color = ScottPlot.Color.FromHex(t.DataBackground);
        plot.Axes.Color(axis);
        PlotTools.ApplyGrid(plot, t.DataBackground, t.AxisColor, _vm.Grid, _scale);
        plot.Legend.BackgroundColor = figure.WithAlpha(0.85);
        plot.Legend.FontColor = axis;
        plot.Legend.OutlineColor = ScottPlot.Color.FromHex(t.MajorGrid);
        float font = _scale * (float)_vm.PlotFontScale;
        plot.Legend.FontSize = 12 * font;
        foreach (var a in plot.Axes.GetAxes())
        {
            a.TickLabelStyle.FontSize = 12 * font;
            a.Label.FontSize = 14 * font;
        }
    }

    private void SetupMenu(ScottPlot.WPF.WpfPlot view)
    {
        if (view.Menu is not ScottPlot.WPF.WpfPlotMenu menu)
            return;
        menu.Clear();
        menu.Add(L.T("Tout ajuster (X et Y)"), _ =>
        {
            if (PrepareData() is { Count: > 0 } data)
                FitAxes(data);
            ResidualView.Plot.Axes.AutoScaleY();
            PlotView.Refresh();
            ResidualView.Refresh();
        });
        menu.AddSeparator();
        menu.Add(L.T("Copier l'image"), _ => PlotTools.CopyToClipboard(RenderImage(view, SkiaSharp.SKEncodedImageFormat.Png)));
        menu.Add(L.T("Enregistrer l'image…"), _ => PlotTools.SaveWithDialog(f => RenderImage(view, f),
            System.IO.Path.GetFileNameWithoutExtension(_vm.Dataset?.FilePath ?? "modele") + " - " + L.T("modèle") + ".png"));
    }

    private byte[] RenderImage(ScottPlot.WPF.WpfPlot view, SkiaSharp.SKEncodedImageFormat format)
    {
        var size = new PixelSize((float)(view.ActualWidth * view.DisplayScale), (float)(view.ActualHeight * view.DisplayScale));
        var bytes = PlotTools.RenderPlot(view.Plot, size, _vm.ImageScale, format);
        view.Refresh();
        return bytes;
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(PlotView);
        var pixel = new Pixel((float)(p.X * PlotView.DisplayScale), (float)(p.Y * PlotView.DisplayScale));
        var c = PlotView.Plot.GetCoordinates(pixel);
        MouseText.Text = L.F("x = {0}   y = {1}", Format(c.X, "G5"), Format(c.Y, "G5"));
    }

    private static string Format(double v, string format) =>
        double.IsFinite(v) ? v.ToString(format, CultureInfo.CurrentCulture) : "—";

    // ---------------------------------------------------------------- computed curve

    private void OnCreateCurve(object sender, RoutedEventArgs e)
    {
        if (_result is null || _resultFormula is null || _y is null || _x is null)
            return;
        var file = File;
        var values = _result.AsDictionary();
        string xReference = _x.Item is { } item ? _vm.ReferenceFrom(item, file) : "t";
        var def = new ComputedCurveConfig
        {
            Name = CurveNameBox.Text.Trim(),
            Unit = _y.Unit,
            Kind = ComputedCurveConfig.Formula,
            Expression = CurveFit.Substitute(_resultFormula, n => n == CurveFit.XName ? xReference
                : values.TryGetValue(n, out double v) ? CurveFit.Number(v) : null),
            File = file.IsPrimary ? null : file.Index,
        };
        if (OnlyWindowBox.IsChecked == true && _resultRows is { } rows && XValues() is { } xs)
        {
            // The rows of the part chosen whose X is in the bounds (from the first to the last).
            var w = _resultWindow;
            int first = -1, last = -1;
            for (int i = Math.Max(0, rows.Start); i < Math.Min(rows.End, xs.Length); i++)
            {
                if (xs[i] >= w.Min && xs[i] <= w.Max && (rows.Filter is null || rows.Filter(i)))
                {
                    if (first < 0)
                        first = i;
                    last = i;
                }
            }
            if (first >= 0)
            {
                def.FromRow = first;
                def.ToRow = last + 1;
            }
        }
        if (_vm.AddOrReplaceComputed(def, null) is { } error)
        {
            StatusText.Text = error;
            return;
        }
        // In the graph of the curve modelled, so they can be compared at once.
        if (_y.Graph is { } graph && _vm.FindCurve(def.Name, file) is { } created && created.Graph != graph)
            _vm.MoveChannelToGraph(created, graph);
        StatusText.Text = L.F("Courbe calculée ajoutée : {0}", def.Name);
        YPicker.ItemsSource = _vm.Channels.ToList();
        UpdateXChoices();
    }
}
