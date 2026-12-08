using System.Windows;
using System.Windows.Controls;

namespace CsvAnalyser.App.Controls;

/// <summary>
/// A horizontal wrap panel for the toolbar: an item that starts a new row loses its left margin (the gap that
/// separates it from the previous group on the same row), so every row is aligned on the left edge.
/// </summary>
public sealed class ToolbarWrapPanel : Panel
{
    private static double LeftMargin(UIElement child) => child is FrameworkElement f ? Math.Max(0, f.Margin.Left) : 0;

    /// <summary>Rows of children: (first index, end index, height).</summary>
    private List<(int Start, int End, double Height)> Rows(double width)
    {
        var rows = new List<(int, int, double)>();
        int start = 0;
        double x = 0, height = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var size = child.DesiredSize;
            if (child.Visibility == Visibility.Collapsed)
                continue;
            double w = x == 0 ? size.Width - LeftMargin(child) : size.Width;
            if (x > 0 && x + w > width + 0.5)
            {
                rows.Add((start, i, height));
                start = i;
                x = 0;
                height = 0;
                w = size.Width - LeftMargin(child);
            }
            x += w;
            height = Math.Max(height, size.Height);
        }
        rows.Add((start, InternalChildren.Count, height));
        return rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var free = new Size(availableSize.Width, double.PositiveInfinity);
        foreach (UIElement child in InternalChildren)
            child.Measure(free);
        double widest = 0, total = 0;
        foreach (var (start, end, height) in Rows(availableSize.Width))
        {
            double x = 0;
            for (int i = start; i < end; i++)
            {
                var child = InternalChildren[i];
                if (child.Visibility != Visibility.Collapsed)
                    x += x == 0 ? child.DesiredSize.Width - LeftMargin(child) : child.DesiredSize.Width;
            }
            widest = Math.Max(widest, x);
            total += height;
        }
        return new Size(double.IsInfinity(availableSize.Width) ? widest : Math.Min(widest, availableSize.Width), total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var (start, end, height) in Rows(finalSize.Width))
        {
            double x = 0;
            bool first = true;
            for (int i = start; i < end; i++)
            {
                var child = InternalChildren[i];
                if (child.Visibility == Visibility.Collapsed)
                    continue;
                var size = child.DesiredSize;
                // The first item of a row is moved left by its margin: its gap falls outside the panel.
                double shift = first ? LeftMargin(child) : 0;
                child.Arrange(new Rect(x - shift, y, size.Width, height));
                x += size.Width - shift;
                first = false;
            }
            y += height;
        }
        return finalSize;
    }
}
