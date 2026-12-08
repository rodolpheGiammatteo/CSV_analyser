using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CsvAnalyser.App.Plotting;
using CsvAnalyser.App.ViewModels;
using ScottPlot.WPF;

namespace CsvAnalyser.App;

// The split view: a second WpfPlot beside the main one (its own zoom) or above it (the overview with the loupe frame).
public partial class MainWindow
{
    private PlotController? _secondController;
    private WpfPlot? _secondPlot;
    private GridSplitter? _splitter;
    private PlotSplit _appliedSplit;

    private void ApplySplitMode()
    {
        var mode = _viewModel.HasData ? _viewModel.SplitMode : PlotSplit.None;
        if (mode == _appliedSplit)
            return;
        CloseSplit();
        _appliedSplit = mode;
        if (mode == PlotSplit.None)
            return;

        double ratio = _viewModel.SplitRatio is > 0.1 and < 0.9 ? _viewModel.SplitRatio : mode == PlotSplit.Overview ? 0.3 : 0.5;
        _secondPlot = new WpfPlot();
        _splitter = new GridSplitter
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ToolTip = L.T("Glisser pour changer la part de chaque vue"),
        };
        _splitter.DragCompleted += (_, _) => SaveSplitRatio();
        if (mode == PlotSplit.SideBySide)
        {
            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            SplitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            _splitter.ResizeDirection = GridResizeDirection.Columns;
            Grid.SetColumn(_splitter, 1);
            Grid.SetColumn(_secondPlot, 2);
        }
        else
        {
            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ratio, GridUnitType.Star) });
            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            SplitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - ratio, GridUnitType.Star) });
            _splitter.ResizeDirection = GridResizeDirection.Rows;
            Grid.SetRow(_splitter, 1);
            Grid.SetRow(_secondPlot, 0);
            Grid.SetRow(MainPlotHost, 2);
        }
        SplitHost.Children.Add(_secondPlot);
        SplitHost.Children.Add(_splitter);
        _secondController = new PlotController(_secondPlot, _viewModel,
            mode == PlotSplit.SideBySide ? PlotRole.Second : PlotRole.Overview, _plotController);
        if (mode == PlotSplit.SideBySide)
            _viewModel.SecondPlotView = _secondController;
        // Curves can be dropped on either view: the drop targets cover both.
        Grid.SetRowSpan(DropOverlay, 3);
        Grid.SetColumnSpan(DropOverlay, 3);
    }

    private void CloseSplit()
    {
        _secondController?.Detach();
        _secondController = null;
        _viewModel.SecondPlotView = null;
        if (_secondPlot is not null)
            SplitHost.Children.Remove(_secondPlot);
        if (_splitter is not null)
            SplitHost.Children.Remove(_splitter);
        _secondPlot = null;
        _splitter = null;
        SplitHost.ColumnDefinitions.Clear();
        SplitHost.RowDefinitions.Clear();
        Grid.SetRow(MainPlotHost, 0);
        Grid.SetColumn(MainPlotHost, 0);
    }

    /// <summary>The part of the second view (or of the overview) after the splitter was moved.</summary>
    private void SaveSplitRatio()
    {
        if (_secondPlot is null)
            return;
        double main = _appliedSplit == PlotSplit.SideBySide ? MainPlotHost.ActualWidth : MainPlotHost.ActualHeight;
        double second = _appliedSplit == PlotSplit.SideBySide ? _secondPlot.ActualWidth : _secondPlot.ActualHeight;
        if (main + second > 0)
            _viewModel.SplitRatio = Math.Round(second / (main + second), 3);
    }
}
