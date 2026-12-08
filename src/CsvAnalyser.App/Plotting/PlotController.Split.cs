using System.Windows.Input;
using CsvAnalyser.App.ViewModels;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace CsvAnalyser.App.Plotting;

/// <summary>What a plot is in the split view (<see cref="PlotSplit"/>).</summary>
public enum PlotRole
{
    /// <summary>The main plot: undo history, measurements placed in its view, export of the visible range…</summary>
    Main,

    /// <summary>The second view beside the main one, with its own zoom.</summary>
    Second,

    /// <summary>The whole recording above the main plot, with a frame showing (and moving) the main plot's X range.</summary>
    Overview,
}

// The split view: a second PlotController on its own WpfPlot, fed by the same view model.
public sealed partial class PlotController
{
    private readonly PlotRole _role = PlotRole.Main;
    private readonly PlotController? _partner;
    private readonly List<HorizontalSpan> _loupeSpans = [];
    private (double Min, double Max)? _lastNotifiedX;

    /// <summary>Overview: its X range, always the whole recording (put back before each render if moved).</summary>
    private (double Min, double Max)? _overviewX;

    /// <summary>Overview: each Y axis fitted to all its data, put back before each render like X.</summary>
    private readonly Dictionary<IYAxis, (double Min, double Max)> _overviewY = [];

    /// <summary>Loupe frame grabbed in the overview: X of the mouse minus the left edge, and the width kept.</summary>
    private (double Offset, double Width)? _loupeDrag;

    /// <summary>The X range of this plot changed (checked before each render).</summary>
    public event Action<(double Min, double Max)>? XRangeChanged;

    /// <summary>A second view (beside the main one, or its overview) following the same view model.</summary>
    public PlotController(WpfPlot view, MainViewModel vm, PlotRole role, PlotController partner) : this(view, vm, role)
    {
        _partner = partner;
        if (role == PlotRole.Overview)
            partner.XRangeChanged += OnPartnerXRangeChanged;
        Rebuild(resetView: true);
        if (role == PlotRole.Second && partner.XRange is { } x)
        {
            // Starts on the same view as the main plot.
            SetX(x.Min, x.Max);
            foreach (var g in _graphs)
                FitGraphY(g);
            _view.Refresh();
        }
    }

    private bool IsMain => _role == PlotRole.Main;

    /// <summary>
    /// The overview is kept bare: no measurement cursors, no titles, legends, axis titles, Y numbers or value labels
    /// (its graphs are small); only the curves, the X ticks at the bottom and the loupe frame.
    /// </summary>
    private bool IsBare => _role == PlotRole.Overview;

    /// <summary>Stops following the view model (the split view is closed or changed).</summary>
    public void Detach()
    {
        _vm.PlotChanged -= OnPlotChanged;
        if (_partner is not null)
            _partner.XRangeChanged -= OnPartnerXRangeChanged;
        _wheelTimer.Stop();
    }

    /// <summary>Before each render of the main plot: tells the overview where the view is.</summary>
    private void NotifyXRange()
    {
        if (XRangeChanged is null || XRange is not { } x || _lastNotifiedX == x)
            return;
        _lastNotifiedX = x;
        XRangeChanged(x);
    }

    private void OnPartnerXRangeChanged((double Min, double Max) x)
    {
        ShowLoupe(x);
        _view.Refresh();
    }

    /// <summary>Overview: always the whole recording, with the frame of the main plot's range.</summary>
    private void AfterOverviewRebuild()
    {
        _loupeSpans.Clear();
        _overviewY.Clear();
        if (_role != PlotRole.Overview)
            return;
        SetFullX();
        _overviewX = _graphs.Count > 0 ? (_graphs[0].Plot.Axes.Bottom.Min, _graphs[0].Plot.Axes.Bottom.Max) : null;
        foreach (var g in _graphs)
        {
            FitGraphY(g, fitManual: true);
            foreach (var a in g.Axes)
                _overviewY[a.Axis] = (a.Axis.Range.Min, a.Axis.Range.Max);
            var accent = ScottPlot.Color.FromHex("#0C8599");
            var span = g.Plot.Add.HorizontalSpan(0, 1);
            span.FillColor = accent.WithAlpha(0.18);
            span.LineColor = accent;
            span.LineWidth = 1.5f * _scale;
            span.EnableAutoscale = false;
            span.LegendText = "";
            _loupeSpans.Add(span);
        }
        if (_partner?.XRange is { } x)
            ShowLoupe(x);
    }

    /// <summary>
    /// Before each render of the overview: everything stays fitted — X the whole recording, each Y axis all its
    /// data — whatever the mouse did (pan, zoom rectangle, axis drag, fit menus).
    /// </summary>
    private void KeepOverviewX()
    {
        if (_role != PlotRole.Overview || _overviewX is not { } x)
            return;
        foreach (var g in _graphs)
        {
            var range = g.Plot.Axes.Bottom.Range;
            if (range.Min != x.Min || range.Max != x.Max)
                g.Plot.Axes.SetLimitsX(x.Min, x.Max);
            foreach (var a in g.Axes)
            {
                if (_overviewY.TryGetValue(a.Axis, out var y) && (a.Axis.Range.Min != y.Min || a.Axis.Range.Max != y.Max))
                    g.Plot.Axes.SetLimitsY(y.Min, y.Max, a.Axis);
            }
        }
    }

    private void ShowLoupe((double Min, double Max) x)
    {
        foreach (var span in _loupeSpans)
        {
            span.X1 = x.Min;
            span.X2 = x.Max;
        }
    }

    /// <summary>Overview: a left press in a graph grabs the frame (or centres it on the mouse) and moves the main plot.</summary>
    private bool TryStartLoupeDrag(MouseButtonEventArgs e)
    {
        if (_role != PlotRole.Overview || e.ChangedButton != MouseButton.Left || _partner?.XRange is not { } loupe)
            return false;
        var pixel = ToPixel(e);
        var plot = _graphs.Select(g => g.Plot).FirstOrDefault(p => p.LastRender.DataRect.Contains(pixel));
        if (plot is null)
            return false;
        double x = plot.GetCoordinates(pixel, plot.Axes.Bottom, plot.Axes.Left).X;
        double width = loupe.Max - loupe.Min;
        double offset = x >= loupe.Min && x <= loupe.Max ? x - loupe.Min : width / 2;
        _loupeDrag = (offset, width);
        _partner.BeginExternalGesture();
        _partner.ShowXRange(x - offset, x - offset + width);
        _view.CaptureMouse();
        e.Handled = true;
        return true;
    }

    private void DragLoupe(MouseEventArgs e)
    {
        if (_loupeDrag is not { } drag || _partner is null || _graphs.Count == 0)
            return;
        var plot = _graphs[0].Plot;
        double x = plot.GetCoordinates(ToPixel(e), plot.Axes.Bottom, plot.Axes.Left).X;
        _partner.ShowXRange(x - drag.Offset, x - drag.Offset + drag.Width);
    }

    private void EndLoupeDrag()
    {
        _loupeDrag = null;
        _view.ReleaseMouseCapture();
        _partner?.EndExternalGesture();
    }

    /// <summary>Overview: the wheel widens or narrows the frame around the mouse (the overview itself stays whole).</summary>
    private bool TryLoupeWheel(MouseWheelEventArgs e)
    {
        if (_role != PlotRole.Overview || _partner?.XRange is not { } loupe || _graphs.Count == 0)
            return false;
        var plot = _graphs[0].Plot;
        double x = plot.GetCoordinates(ToPixel(e), plot.Axes.Bottom, plot.Axes.Left).X;
        x = Math.Clamp(x, loupe.Min, loupe.Max);
        double factor = e.Delta > 0 ? 0.8 : 1.25;
        _partner.BeginExternalGesture();
        _partner.ShowXRange(x - (x - loupe.Min) * factor, x + (loupe.Max - x) * factor);
        _partner.EndExternalGesture(delayed: true);
        e.Handled = true;
        return true;
    }

    /// <summary>The X range set from the overview.</summary>
    private void ShowXRange(double min, double max)
    {
        SetX(min, max);
        _view.Refresh();
    }

    private void BeginExternalGesture() => _gestureStart ??= Capture();

    /// <summary>End of a move from the overview: an undo step (after a pause for the wheel, like the wheel here).</summary>
    private void EndExternalGesture(bool delayed = false)
    {
        if (delayed)
        {
            _wheelTimer.Stop();
            _wheelTimer.Start();
            return;
        }
        _view.Dispatcher.BeginInvoke(CommitGesture, System.Windows.Threading.DispatcherPriority.Background);
    }
}
