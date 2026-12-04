namespace CsvAnalyser.Core.Analysis;

/// <summary>
/// Values of a curve read at other instants (a curve of another file brought onto the time of this one): linear
/// interpolation between the two neighbouring samples, or the last value known (signals in steps, set points).
/// Outside the curve's range, or next to a missing value, the result is NaN.
/// </summary>
public static class Resampler
{
    /// <param name="xs">X of the curve: ascending, NaN allowed (rows without time are skipped).</param>
    /// <param name="ys">Its values, same length.</param>
    /// <param name="at">The instants wanted, in any order.</param>
    /// <param name="previous">True: the last value at or before each instant; false: linear interpolation.</param>
    public static double[] Resample(double[] xs, double[] ys, double[] at, bool previous)
    {
        if (xs.Length != ys.Length)
            throw new ArgumentException("xs and ys differ in length.");
        // Rows with a time only (an empty row between two files has none).
        var keep = new List<int>(xs.Length);
        for (int i = 0; i < xs.Length; i++)
            if (double.IsFinite(xs[i]))
                keep.Add(i);
        var x = keep.Select(i => xs[i]).ToArray();
        var y = keep.Select(i => ys[i]).ToArray();
        for (int i = 1; i < x.Length; i++)
            if (x[i] < x[i - 1])
                throw new ArgumentException("xs must be ascending.");

        var result = new double[at.Length];
        Parallel.For(0, at.Length, k =>
        {
            double t = at[k];
            if (!double.IsFinite(t) || x.Length == 0 || t < x[0] || t > x[^1])
            {
                result[k] = double.NaN;
                return;
            }
            // Last sample at or before t.
            int hi = SortedSearch.UpperBound(x, t);
            int i = hi - 1;
            if (previous || x[i] == t || i + 1 >= x.Length)
            {
                result[k] = y[i];
                return;
            }
            double x0 = x[i], x1 = x[i + 1];
            result[k] = x1 > x0 ? y[i] + (y[i + 1] - y[i]) * (t - x0) / (x1 - x0) : y[i];
        });
        return result;
    }
}
