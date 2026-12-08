using System.Globalization;
using System.Text;

namespace CsvAnalyser.Core.Analysis;

/// <summary>How the points kept for a fit are thinned when there are too many.</summary>
public enum FitReduction
{
    /// <summary>Every point.</summary>
    None,

    /// <summary>
    /// Mean of the points of each of N equal X intervals: every part of the X range weighs the same, however long the
    /// recording stayed there (a cloud of points crowded at one value of X).
    /// </summary>
    XIntervals,

    /// <summary>Median of the points of each X interval (robust to spikes).</summary>
    XIntervalsMedian,

    /// <summary>Consecutive points averaged in groups (also smooths the noise).</summary>
    Average,

    /// <summary>Median of each group (robust to isolated spikes).</summary>
    Median,

    /// <summary>One point out of k.</summary>
    Decimate,
}

/// <summary>The points kept for a fit: an X window, optional Y bounds, and a reduction to at most a number of points.</summary>
public sealed record FitDataOptions
{
    public double XMin { get; init; } = double.NegativeInfinity;

    public double XMax { get; init; } = double.PositiveInfinity;

    public double YMin { get; init; } = double.NegativeInfinity;

    public double YMax { get; init; } = double.PositiveInfinity;

    /// <summary>At most this many points after reduction (0 = no limit).</summary>
    public int MaxPoints { get; init; }

    public FitReduction Reduction { get; init; } = FitReduction.XIntervals;

    /// <summary>Y is read this many rows after X (a sensor that answers late); may be negative.</summary>
    public int Lag { get; init; }

    /// <summary>X and Y each smoothed first by a centred moving average over this many rows (0 or 1 = none).</summary>
    public int Smooth { get; init; }
}

/// <summary>Points ready for a fit, sorted by X: missing values dropped, window and bounds applied, reduced.</summary>
public sealed class FitData
{
    private FitData(double[] x, double[] y, int inWindow)
    {
        X = x;
        Y = y;
        InWindow = inWindow;
    }

    public double[] X { get; }

    public double[] Y { get; }

    /// <summary>Number of valid points in the window and bounds, before reduction.</summary>
    public int InWindow { get; }

    public int Count => X.Length;

    /// <summary>
    /// Rows <paramref name="start"/> to <paramref name="end"/> (excluded) of two columns, cleaned; with
    /// <paramref name="rowFilter"/>, only the rows it accepts.
    /// </summary>
    public static FitData Prepare(double[] xs, double[] ys, int start, int end, FitDataOptions options, Func<int, bool>? rowFilter = null)
    {
        end = Math.Min(end, xs.Length);
        start = Math.Max(0, start);
        int lag = options.Lag;
        if (options.Smooth > 1)
        {
            xs = Smoothed(xs, start, end, options.Smooth);
            ys = Smoothed(ys, Math.Max(0, start + lag), Math.Min(ys.Length, end + lag), options.Smooth);
        }
        var px = new List<double>();
        var py = new List<double>();
        for (int i = Math.Max(0, start); i < end; i++)
        {
            int j = i + lag;
            if (j < 0 || j >= ys.Length || (rowFilter is not null && !rowFilter(i)))
                continue;
            double x = xs[i], y = ys[j];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                continue;
            if (x < options.XMin || x > options.XMax || y < options.YMin || y > options.YMax)
                continue;
            px.Add(x);
            py.Add(y);
        }
        var ax = px.ToArray();
        var ay = py.ToArray();
        bool sorted = true;
        for (int i = 1; i < ax.Length && sorted; i++)
            sorted = ax[i] >= ax[i - 1];
        if (!sorted)
            Array.Sort(ax, ay);
        int count = ax.Length;
        if (options.MaxPoints <= 0 || count <= options.MaxPoints || options.Reduction == FitReduction.None)
            return new FitData(ax, ay, count);

        int m = options.MaxPoints;
        if (options.Reduction is FitReduction.XIntervals or FitReduction.XIntervalsMedian)
            return ReduceByX(ax, ay, m, options.Reduction == FitReduction.XIntervalsMedian, count);
        var rx = new double[m];
        var ry = new double[m];
        for (int g = 0; g < m; g++)
        {
            int from = (int)((long)g * count / m), to = (int)((long)(g + 1) * count / m);
            switch (options.Reduction)
            {
                case FitReduction.Decimate:
                    rx[g] = ax[from];
                    ry[g] = ay[from];
                    break;
                case FitReduction.Median:
                    rx[g] = Mean(ax, from, to);
                    ry[g] = Median(ay.AsSpan(from, to - from).ToArray());
                    break;
                default:
                    rx[g] = Mean(ax, from, to);
                    ry[g] = Mean(ay, from, to);
                    break;
            }
        }
        return new FitData(rx, ry, count);
    }

    /// <summary>Centred moving average over <paramref name="width"/> rows of [from, to), missing values ignored; NaN outside.</summary>
    private static double[] Smoothed(double[] v, int from, int to, int width)
    {
        var result = new double[v.Length];
        Array.Fill(result, double.NaN);
        if (to <= from)
            return result;
        var sum = new double[to - from + 1];
        var count = new int[to - from + 1];
        for (int i = from; i < to; i++)
        {
            bool ok = double.IsFinite(v[i]);
            sum[i - from + 1] = sum[i - from] + (ok ? v[i] : 0);
            count[i - from + 1] = count[i - from] + (ok ? 1 : 0);
        }
        int half = width / 2;
        for (int i = from; i < to; i++)
        {
            if (!double.IsFinite(v[i]))
                continue;
            int a = Math.Max(from, i - half) - from, b = Math.Min(to, i - half + width) - from;
            int n = count[b] - count[a];
            if (n > 0)
                result[i] = (sum[b] - sum[a]) / n;
        }
        return result;
    }

    private static FitData ReduceByX(double[] ax, double[] ay, int m, bool median, int count)
    {
        double lo = ax[0], hi = ax[^1];
        if (!(hi > lo))
            return new FitData([Mean(ax, 0, ax.Length)], [median ? Median((double[])ay.Clone()) : Mean(ay, 0, ay.Length)], count);
        var rx = new List<double>();
        var ry = new List<double>();
        int from = 0;
        for (int g = 0; g < m && from < ax.Length; g++)
        {
            double edge = g == m - 1 ? double.PositiveInfinity : lo + (hi - lo) * (g + 1) / m;
            int to = from;
            while (to < ax.Length && ax[to] < edge)
                to++;
            if (to > from)
            {
                rx.Add(Mean(ax, from, to));
                ry.Add(median ? Median(ay.AsSpan(from, to - from).ToArray()) : Mean(ay, from, to));
            }
            from = to;
        }
        return new FitData(rx.ToArray(), ry.ToArray(), count);
    }

    /// <summary>
    /// The lag (rows, |lag| ≤ <paramref name="maxLag"/>) at which Y read after X is the most correlated with it, on rows
    /// <paramref name="start"/>–<paramref name="end"/>: the response time of a sensor compared with another one.
    /// </summary>
    public static int BestLag(double[] xs, double[] ys, int start, int end, int maxLag)
    {
        end = Math.Min(end, Math.Min(xs.Length, ys.Length));
        start = Math.Max(0, start);
        // Long ranges: searched first on one row in k, then row by row around the best.
        int step = Math.Max(1, (end - start) / 200_000);
        int best = 0;
        double bestCorrelation = double.NegativeInfinity;
        for (int lag = -maxLag / step * step; lag <= maxLag; lag += step)
            Consider(lag, step);
        if (step > 1)
        {
            int center = best;
            for (int lag = center - step + 1; lag < center + step; lag++)
                Consider(lag, 1);
        }
        return best;

        void Consider(int lag, int stride)
        {
            double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
            int n = 0;
            for (int i = start; i < end; i += stride)
            {
                int j = i + lag;
                if (j < start || j >= end)
                    continue;
                double x = xs[i], y = ys[j];
                if (!double.IsFinite(x) || !double.IsFinite(y))
                    continue;
                sx += x;
                sy += y;
                sxx += x * x;
                syy += y * y;
                sxy += x * y;
                n++;
            }
            if (n < 3)
                return;
            double cov = sxy - sx * sy / n, vx = sxx - sx * sx / n, vy = syy - sy * sy / n;
            if (!(vx > 0 && vy > 0))
                return;
            // |r|: a sensor may also fall when the other rises.
            double r = Math.Abs(cov / Math.Sqrt(vx * vy));
            if (r > bestCorrelation + 1e-12 || (Math.Abs(r - bestCorrelation) <= 1e-12 && Math.Abs(lag) < Math.Abs(best)))
            {
                bestCorrelation = r;
                best = lag;
            }
        }
    }

    private static double Mean(double[] v, int from, int to)
    {
        double sum = 0;
        for (int i = from; i < to; i++)
            sum += v[i];
        return sum / (to - from);
    }

    internal static double Median(double[] v)
    {
        if (v.Length == 0)
            return double.NaN;
        Array.Sort(v);
        int h = v.Length / 2;
        return v.Length % 2 == 1 ? v[h] : (v[h - 1] + v[h]) / 2;
    }
}

/// <summary>Result of a fit: the parameters with their standard errors and the quality of the fit.</summary>
public sealed record FitResult(
    IReadOnlyList<string> Names,
    double[] Values,
    double[] StdErrors,
    double RSquared,
    double Rmse,
    int Points,
    int Iterations,
    bool Converged)
{
    public IReadOnlyDictionary<string, double> AsDictionary()
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < Names.Count; i++)
            d[Names[i]] = Values[i];
        return d;
    }
}

/// <summary>
/// Non-linear least squares (Levenberg–Marquardt) of a formula of <c>x</c>: every other name in the formula is a
/// parameter to find. The Jacobian is computed numerically, so any formula the parser accepts can be fitted.
/// </summary>
public static class CurveFit
{
    /// <summary>The name of the data variable in a model formula.</summary>
    public const string XName = "x";

    /// <summary>The parameters of a model: every name it uses except x.</summary>
    public static IReadOnlyList<string> ParametersOf(Formula model) =>
        model.Variables.Where(v => v != XName).ToList();

    /// <summary>The model at each x for these parameter values (NaN where it is not defined).</summary>
    public static double[] Evaluate(Formula model, double[] x, IReadOnlyDictionary<string, double> parameters) =>
        model.Evaluate(x.Length, name => name == XName ? x
            : parameters.TryGetValue(name, out double v) ? Filled(x.Length, v) : null);

    private static double[] Filled(int n, double v)
    {
        var a = new double[n];
        Array.Fill(a, v);
        return a;
    }

    /// <summary>
    /// Finds the parameters that minimize the sum of squared residuals, from <paramref name="initial"/>. The
    /// parameters marked in <paramref name="isFixed"/> keep their initial value.
    /// </summary>
    /// <exception cref="InvalidOperationException">Too few points, or the model undefined at the starting values.</exception>
    public static FitResult Fit(Formula model, double[] x, double[] y, IReadOnlyList<string> names, double[] initial,
        bool[]? isFixed = null, int maxIterations = 300, CancellationToken cancel = default)
    {
        int n = x.Length, k = names.Count;
        if (!model.Variables.Contains(XName))
            throw new InvalidOperationException(L.T("La formule du modèle doit utiliser x."));
        var free = Enumerable.Range(0, k).Where(j => isFixed is null || !isFixed[j]).ToArray();
        int m = free.Length;
        if (n <= m)
            throw new InvalidOperationException(L.F("Pas assez de points ({0}) pour {1} paramètres.", n, m));

        // Arrays reused for each evaluation: one filled per parameter.
        var arrays = names.ToDictionary(name => name, _ => new double[n], StringComparer.Ordinal);
        double[] Model(double[] p)
        {
            for (int j = 0; j < k; j++)
                Array.Fill(arrays[names[j]], p[j]);
            return model.Evaluate(n, name => name == XName ? x : arrays.TryGetValue(name, out var a) ? a : null);
        }
        double Cost(double[] f, double[]? r = null)
        {
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double d = y[i] - f[i];
                if (r is not null)
                    r[i] = d;
                sum += d * d;
            }
            return sum; // NaN when the model is undefined somewhere
        }

        var p = (double[])initial.Clone();
        var residuals = new double[n];
        double cost = Cost(Model(p), residuals);
        if (!double.IsFinite(cost))
            throw new InvalidOperationException(L.T("Le modèle n'est pas défini sur tous les points avec ces valeurs : changez-en une."));

        double lambda = 1e-3;
        int iterations = 0;
        bool converged = m == 0 || cost == 0;
        var jacobian = new double[m][];
        while (!converged && iterations < maxIterations)
        {
            cancel.ThrowIfCancellationRequested();
            iterations++;
            Jacobian(Model, p, free, jacobian);
            var (a, g) = Normal(jacobian, residuals);
            // Gradient almost orthogonal to every column: at a minimum already.
            double worst = 0;
            for (int j = 0; j < m; j++)
            {
                if (a[j, j] > 0)
                    worst = Math.Max(worst, Math.Abs(g[j]) / Math.Sqrt(a[j, j] * cost));
            }
            if (worst < 1e-10)
            {
                converged = true;
                break;
            }
            double maxDiag = 0;
            for (int j = 0; j < m; j++)
                maxDiag = Math.Max(maxDiag, a[j, j]);
            bool accepted = false;
            while (!accepted)
            {
                var damped = (double[,])a.Clone();
                for (int j = 0; j < m; j++)
                    damped[j, j] += lambda * Math.Max(a[j, j], 1e-12 * maxDiag + 1e-300);
                var step = Solve(damped, g);
                if (step is not null)
                {
                    var trial = (double[])p.Clone();
                    for (int j = 0; j < m; j++)
                        trial[free[j]] += step[j];
                    var trialResiduals = new double[n];
                    double trialCost = Cost(Model(trial), trialResiduals);
                    if (double.IsFinite(trialCost) && trialCost <= cost)
                    {
                        double relative = 0;
                        for (int j = 0; j < m; j++)
                            relative = Math.Max(relative, Math.Abs(step[j]) / (Math.Abs(p[free[j]]) + 1e-12));
                        bool small = cost - trialCost <= 1e-12 * cost || relative < 1e-10;
                        p = trial;
                        residuals = trialResiduals;
                        cost = trialCost;
                        lambda = Math.Max(lambda / 10, 1e-15);
                        accepted = true;
                        converged = small || cost == 0;
                        break;
                    }
                }
                lambda *= 10;
                if (lambda > 1e16)
                {
                    converged = true; // no step improves any more: a minimum (as far as numbers go)
                    break;
                }
            }
        }

        // Standard errors from the covariance σ²·(JᵀJ)⁻¹ at the solution.
        var errors = new double[k];
        Array.Fill(errors, double.NaN);
        for (int j = 0; j < k; j++)
        {
            if (isFixed is not null && isFixed[j])
                errors[j] = 0;
        }
        if (m > 0 && n > m)
        {
            Jacobian(Model, p, free, jacobian);
            var (a, _) = Normal(jacobian, residuals);
            if (Invert(a) is { } inverse)
            {
                double variance = cost / (n - m);
                for (int j = 0; j < m; j++)
                    errors[free[j]] = Math.Sqrt(Math.Max(0, variance * inverse[j, j]));
            }
        }
        double mean = y.Average(), total = 0;
        foreach (double v in y)
            total += (v - mean) * (v - mean);
        double r2 = total > 0 ? 1 - cost / total : double.NaN;
        return new FitResult(names, p, errors, r2, Math.Sqrt(cost / n), n, iterations, converged);
    }

    /// <summary>
    /// Fits, then leaves out the points farther from the model than <paramref name="sigmas"/> standard deviations of
    /// the residuals (estimated robustly from their median) and fits again, a few rounds until nothing changes.
    /// </summary>
    public static (FitResult Result, bool[] Rejected) FitRejecting(Formula model, double[] x, double[] y, IReadOnlyList<string> names,
        double[] initial, bool[]? isFixed, double sigmas, int rounds = 5, CancellationToken cancel = default)
    {
        int n = x.Length;
        var rejected = new bool[n];
        var result = Fit(model, x, y, names, initial, isFixed, cancel: cancel);
        int free = isFixed is null ? names.Count : isFixed.Count(f => !f);
        for (int round = 0; round < rounds; round++)
        {
            var f = Evaluate(model, x, result.AsDictionary());
            var kept = Enumerable.Range(0, n).Where(i => !rejected[i]).Select(i => Math.Abs(y[i] - f[i])).ToArray();
            double sigma = 1.4826 * FitData.Median(kept);
            if (!(sigma > 0))
                sigma = Math.Sqrt(kept.Sum(r => r * r) / Math.Max(1, kept.Length));
            if (!(sigma > 0))
                break;
            var next = new bool[n];
            for (int i = 0; i < n; i++)
                next[i] = !(Math.Abs(y[i] - f[i]) <= sigmas * sigma);
            int count = next.Count(r => !r);
            if (next.SequenceEqual(rejected) || count <= free + 1)
                break;
            rejected = next;
            var keepX = new double[count];
            var keepY = new double[count];
            for (int i = 0, c = 0; i < n; i++)
            {
                if (!rejected[i])
                {
                    keepX[c] = x[i];
                    keepY[c++] = y[i];
                }
            }
            result = Fit(model, keepX, keepY, names, result.Values, isFixed, cancel: cancel);
        }
        return (result, rejected);
    }

    // Central differences (one-sided where the model is undefined on one side).
    private static void Jacobian(Func<double[], double[]> model, double[] p, int[] free, double[][] jacobian)
    {
        for (int j = 0; j < free.Length; j++)
        {
            int q = free[j];
            double h = 1e-6 * (p[q] != 0 ? Math.Abs(p[q]) : 1);
            var up = (double[])p.Clone();
            var down = (double[])p.Clone();
            up[q] += h;
            down[q] -= h;
            var fu = model(up);
            var fd = model(down);
            var f0 = fu.Any(double.IsNaN) || fd.Any(double.IsNaN) ? model(p) : null;
            var column = new double[fu.Length];
            for (int i = 0; i < column.Length; i++)
            {
                double d = (fu[i] - fd[i]) / (2 * h);
                if (double.IsNaN(d) && f0 is not null)
                    d = double.IsFinite(fu[i]) ? (fu[i] - f0[i]) / h : (f0[i] - fd[i]) / h;
                column[i] = double.IsFinite(d) ? d : 0;
            }
            jacobian[j] = column;
        }
    }

    // JᵀJ and Jᵀr, where r = y − model (so the step is +solution).
    private static (double[,] A, double[] G) Normal(double[][] jacobian, double[] residuals)
    {
        int m = jacobian.Length, n = residuals.Length;
        var a = new double[m, m];
        var g = new double[m];
        for (int j = 0; j < m; j++)
        {
            var cj = jacobian[j];
            double s = 0;
            for (int i = 0; i < n; i++)
                s += cj[i] * residuals[i];
            g[j] = s;
            for (int l = 0; l <= j; l++)
            {
                var cl = jacobian[l];
                double t = 0;
                for (int i = 0; i < n; i++)
                    t += cj[i] * cl[i];
                a[j, l] = a[l, j] = t;
            }
        }
        return (a, g);
    }

    /// <summary>Gaussian elimination with partial pivoting; null when singular.</summary>
    internal static double[]? Solve(double[,] a, double[] b)
    {
        int m = b.Length;
        var mat = (double[,])a.Clone();
        var rhs = (double[])b.Clone();
        for (int c = 0; c < m; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < m; r++)
            {
                if (Math.Abs(mat[r, c]) > Math.Abs(mat[pivot, c]))
                    pivot = r;
            }
            if (!(Math.Abs(mat[pivot, c]) > 1e-300))
                return null;
            if (pivot != c)
            {
                for (int l = 0; l < m; l++)
                    (mat[c, l], mat[pivot, l]) = (mat[pivot, l], mat[c, l]);
                (rhs[c], rhs[pivot]) = (rhs[pivot], rhs[c]);
            }
            for (int r = c + 1; r < m; r++)
            {
                double factor = mat[r, c] / mat[c, c];
                if (factor == 0)
                    continue;
                for (int l = c; l < m; l++)
                    mat[r, l] -= factor * mat[c, l];
                rhs[r] -= factor * rhs[c];
            }
        }
        var result = new double[m];
        for (int r = m - 1; r >= 0; r--)
        {
            double s = rhs[r];
            for (int l = r + 1; l < m; l++)
                s -= mat[r, l] * result[l];
            result[r] = s / mat[r, r];
        }
        return result.All(double.IsFinite) ? result : null;
    }

    private static double[,]? Invert(double[,] a)
    {
        int m = a.GetLength(0);
        // Scaled to unit diagonal first, so very different parameter scales stay solvable.
        var scale = new double[m];
        for (int j = 0; j < m; j++)
            scale[j] = a[j, j] > 0 ? 1 / Math.Sqrt(a[j, j]) : 1;
        var scaled = new double[m, m];
        for (int r = 0; r < m; r++)
        {
            for (int c = 0; c < m; c++)
                scaled[r, c] = a[r, c] * scale[r] * scale[c];
        }
        var inverse = new double[m, m];
        for (int c = 0; c < m; c++)
        {
            var unit = new double[m];
            unit[c] = 1;
            var column = Solve(scaled, unit);
            if (column is null)
                return null;
            for (int r = 0; r < m; r++)
                inverse[r, c] = column[r] * scale[r] * scale[c];
        }
        return inverse;
    }

    /// <summary>
    /// The formula with each name outside brackets (not a function, pi or e) replaced by <paramref name="replace"/>
    /// (null = kept): the parameter values and the X curve are put in to make a computed curve.
    /// </summary>
    public static string Substitute(string formula, Func<string, string?> replace)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < formula.Length)
        {
            char c = formula[i];
            if (c == '[')
            {
                int depth = 0, start = i;
                do
                {
                    if (formula[i] == '[')
                        depth++;
                    else if (formula[i] == ']')
                        depth--;
                    i++;
                }
                while (i < formula.Length && depth > 0);
                sb.Append(formula, start, i - start);
            }
            else if (char.IsDigit(c) || c == '.')
            {
                int start = i;
                while (i < formula.Length && (char.IsDigit(formula[i]) || formula[i] == '.'))
                    i++;
                if (i + 1 < formula.Length && formula[i] is 'e' or 'E' && (char.IsDigit(formula[i + 1]) || formula[i + 1] is '-' or '+'))
                {
                    i += 2;
                    while (i < formula.Length && char.IsDigit(formula[i]))
                        i++;
                }
                sb.Append(formula, start, i - start);
            }
            else if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < formula.Length && (char.IsLetterOrDigit(formula[i]) || formula[i] == '_'))
                    i++;
                string name = formula[start..i];
                int next = i;
                while (next < formula.Length && char.IsWhiteSpace(formula[next]))
                    next++;
                bool isFunction = next < formula.Length && formula[next] == '(';
                bool isConstant = name.ToLowerInvariant() is "pi" or "e";
                sb.Append(!isFunction && !isConstant && replace(name) is { } value ? value : name);
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    /// <summary>A number written for a formula: invariant, exact, negative values in parentheses.</summary>
    public static string Number(double v)
    {
        string s = v.ToString("R", CultureInfo.InvariantCulture);
        return v < 0 ? "(" + s + ")" : s;
    }
}

/// <summary>A ready-made model: its formula (built for the data, some contain a fixed X origin) and starting values guessed from the data.</summary>
public sealed class FitModel(string id, string label, string pattern, Func<double[], double[], (string Formula, Dictionary<string, double> Guess)> build)
{
    public string Id { get; } = id;

    /// <summary>French name (a localization key).</summary>
    public string Label { get; } = label;

    /// <summary>The equation as shown to the user.</summary>
    public string Pattern { get; } = pattern;

    /// <summary>Formula and starting values for these points (sorted by X).</summary>
    public (string Formula, Dictionary<string, double> Guess) Build(double[] x, double[] y) => build(x, y);
}

/// <summary>The usual models, with starting values guessed from the data so the fit converges without help.</summary>
public static class FitModels
{
    public static IReadOnlyList<FitModel> All { get; } =
    [
        new("linear", "Droite", "a·x + b", (x, y) =>
        {
            var c = Polynomial(x, y, 1);
            return ("a*x + b", new() { ["a"] = c[1], ["b"] = c[0] });
        }),
        new("poly2", "Polynôme de degré 2", "a·x² + b·x + c", (x, y) =>
        {
            var c = Polynomial(x, y, 2);
            return ("a*x^2 + b*x + c", new() { ["a"] = c[2], ["b"] = c[1], ["c"] = c[0] });
        }),
        new("poly3", "Polynôme de degré 3", "a·x³ + b·x² + c·x + d", (x, y) =>
        {
            var c = Polynomial(x, y, 3);
            return ("a*x^3 + b*x^2 + c*x + d", new() { ["a"] = c[3], ["b"] = c[2], ["c"] = c[1], ["d"] = c[0] });
        }),
        new("poly4", "Polynôme de degré 4", "a·x⁴ + b·x³ + c·x² + d·x + e0", (x, y) =>
        {
            var c = Polynomial(x, y, 4);
            return ("a*x^4 + b*x^3 + c*x^2 + d*x + e0", new() { ["a"] = c[4], ["b"] = c[3], ["c"] = c[2], ["d"] = c[1], ["e0"] = c[0] });
        }),
        new("exp", "Exponentielle (décroissance ou montée vers une valeur)", "a·exp(−(x − x₀)/τ) + c", Exponential),
        new("power", "Puissance", "a·x^b", Power),
        new("log", "Logarithme", "a·ln(x) + b", (x, y) =>
        {
            var pts = Enumerable.Range(0, x.Length).Where(i => x[i] > 0).ToArray();
            double a = 1, b = 0;
            if (pts.Length >= 2)
            {
                var c = Polynomial(pts.Select(i => Math.Log(x[i])).ToArray(), pts.Select(i => y[i]).ToArray(), 1);
                (a, b) = (c[1], c[0]);
            }
            return ("a*ln(x) + b", new() { ["a"] = a, ["b"] = b });
        }),
        new("sine", "Sinusoïde", "a·sin(2π·f·(x − x₀) + φ) + c", Sine),
        new("gauss", "Gaussienne (pic)", "a·exp(−((x − μ)/σ)²/2) + c", Gaussian),
        new("logistic", "Logistique (marche en S)", "c + a/(1 + exp(−(x − x0)/w))", Logistic),
    ];

    /// <summary>"x", or "(x - x0)" with x0 written as a number (rounded: any origin will do, the parameters follow it).</summary>
    private static string Shifted(double x0)
    {
        x0 = double.Parse(x0.ToString("G8", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return x0 == 0 ? "x" : x0 > 0 ? "(x - " + CurveFit.Number(x0) + ")" : "(x + " + CurveFit.Number(-x0) + ")";
    }

    private static double MeanOf(double[] v, int from, int to)
    {
        double s = 0;
        int n = 0;
        for (int i = Math.Max(0, from); i < Math.Min(v.Length, to); i++, n++)
            s += v[i];
        return n > 0 ? s / n : double.NaN;
    }

    private static (string, Dictionary<string, double>) Exponential(double[] x, double[] y)
    {
        int n = x.Length;
        double x0 = double.Parse(x[0].ToString("G8", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        double span = x[^1] - x[0];
        if (!(span > 0))
            return ($"a*exp(-{Shifted(x0)}/tau) + c", new() { ["a"] = 1, ["tau"] = 1, ["c"] = y.Average() });
        // For a given τ the model is linear in a and c: τ is scanned (decay and growth, short to long) and the best
        // one kept, so the curvature is right whichever way the curve bends.
        var ones = Enumerable.Repeat(1.0, n).ToArray();
        double bestCost = double.PositiveInfinity, bestTau = span / 3, bestA = 0, bestC = y.Average();
        foreach (int sign in new[] { 1, -1 })
        {
            for (int k = 0; k <= 40; k++)
            {
                double tau = sign * span * Math.Pow(10, -1.3 + 2.3 * k / 40); // span/20 … 10·span
                var e = x.Select(v => Math.Exp(-(v - x0) / tau)).ToArray();
                if (LeastSquares([e, ones], y) is not { } c)
                    continue;
                double cost = 0;
                for (int i = 0; i < n; i++)
                {
                    double d = y[i] - c[0] * e[i] - c[1];
                    cost += d * d;
                }
                if (cost < bestCost)
                    (bestCost, bestTau, bestA, bestC) = (cost, tau, c[0], c[1]);
            }
        }
        return ($"a*exp(-{Shifted(x0)}/tau) + c", new() { ["a"] = bestA, ["tau"] = bestTau, ["c"] = bestC });
    }

    private static (string, Dictionary<string, double>) Power(double[] x, double[] y)
    {
        int sign = y.Count(v => v < 0) > y.Length / 2 ? -1 : 1;
        var pts = Enumerable.Range(0, x.Length).Where(i => x[i] > 0 && sign * y[i] > 0).ToArray();
        double a = 1, b = 1;
        if (pts.Length >= 2)
        {
            var c = Polynomial(pts.Select(i => Math.Log(x[i])).ToArray(), pts.Select(i => Math.Log(sign * y[i])).ToArray(), 1);
            (a, b) = (sign * Math.Exp(c[0]), c[1]);
        }
        return ("a*x^b", new() { ["a"] = a, ["b"] = b });
    }

    private static (string, Dictionary<string, double>) Sine(double[] x, double[] y)
    {
        int n = x.Length;
        double x0 = x[0], span = x[^1] - x[0];
        double mean = y.Average();
        double frequency = double.NaN;
        try
        {
            if (n >= 8 && span > 0)
            {
                var peaks = Spectrum.Compute(x, y, 0, n, FftWindow.Hann, removeMean: true).Peaks(1);
                if (peaks.Count > 0)
                    frequency = peaks[0].Frequency;
            }
        }
        catch (InvalidOperationException)
        {
        }
        if (!(frequency > 0))
        {
            int crossings = 0;
            for (int i = 1; i < n; i++)
            {
                if ((y[i - 1] - mean) * (y[i] - mean) < 0)
                    crossings++;
            }
            frequency = span > 0 ? Math.Max(1, crossings) / (2 * span) : 1;
        }
        // At that frequency the model is linear in sin and cos: their weights give the amplitude and phase.
        double w = 2 * Math.PI * frequency;
        var s = new double[n];
        var co = new double[n];
        for (int i = 0; i < n; i++)
        {
            s[i] = Math.Sin(w * (x[i] - x0));
            co[i] = Math.Cos(w * (x[i] - x0));
        }
        var coef = LeastSquares([s, co, Enumerable.Repeat(1.0, n).ToArray()], y);
        double amplitude, phase, offset;
        if (coef is null)
            (amplitude, phase, offset) = (Math.Sqrt(2) * StdDev(y, mean), 0, mean);
        else
            (amplitude, phase, offset) = (Math.Sqrt(coef[0] * coef[0] + coef[1] * coef[1]), Math.Atan2(coef[1], coef[0]), coef[2]);
        return ($"a*sin(2*pi*f*{Shifted(x0)} + phi) + c",
            new() { ["a"] = amplitude, ["f"] = frequency, ["phi"] = phase, ["c"] = offset });
    }

    private static (string, Dictionary<string, double>) Gaussian(double[] x, double[] y)
    {
        int n = x.Length, tail = Math.Max(1, n / 10);
        double c = (MeanOf(y, 0, tail) + MeanOf(y, n - tail, n)) / 2;
        int peak = 0;
        for (int i = 1; i < n; i++)
        {
            if (Math.Abs(y[i] - c) > Math.Abs(y[peak] - c))
                peak = i;
        }
        double a = y[peak] - c;
        int left = peak, right = peak;
        while (left > 0 && Math.Abs(y[left] - c) > Math.Abs(a) / 2)
            left--;
        while (right < n - 1 && Math.Abs(y[right] - c) > Math.Abs(a) / 2)
            right++;
        double sigma = (x[right] - x[left]) / 2.3548;
        if (!(sigma > 0))
            sigma = (x[^1] - x[0]) / 10;
        if (!(sigma > 0))
            sigma = 1;
        return ("a*exp(-((x - mu)/sigma)^2/2) + c", new() { ["a"] = a, ["mu"] = x[peak], ["sigma"] = sigma, ["c"] = c });
    }

    private static (string, Dictionary<string, double>) Logistic(double[] x, double[] y)
    {
        int n = x.Length, tail = Math.Max(1, n / 10);
        double c = MeanOf(y, 0, tail), a = MeanOf(y, n - tail, n) - c;
        double middle = x[n / 2];
        for (int i = 0; i < n; i++)
        {
            if (a != 0 && (y[i] - c) / a >= 0.5)
            {
                middle = x[i];
                break;
            }
        }
        double w = (x[^1] - x[0]) / 20;
        return ("c + a/(1 + exp(-(x - x0)/w))", new() { ["c"] = c, ["a"] = a, ["x0"] = middle, ["w"] = w > 0 ? w : 1 });
    }

    private static double StdDev(double[] v, double mean) => Math.Sqrt(v.Sum(a => (a - mean) * (a - mean)) / Math.Max(1, v.Length));

    /// <summary>Least squares polynomial, coefficients of x⁰…x^degree, computed on centred and scaled X (well conditioned) then expanded.</summary>
    public static double[] Polynomial(double[] x, double[] y, int degree)
    {
        int n = x.Length;
        var result = new double[degree + 1];
        if (n == 0)
            return result;
        double center = x.Average();
        double scale = x.Max(v => Math.Abs(v - center));
        if (!(scale > 0))
            scale = 1;
        var columns = new double[degree + 1][];
        for (int k = 0; k <= degree; k++)
            columns[k] = x.Select(v => Math.Pow((v - center) / scale, k)).ToArray();
        var c = LeastSquares(columns, y);
        if (c is null)
        {
            result[0] = y.Average();
            return result;
        }
        // p(x) = Σ c_k ((x − center)/scale)^k, expanded in powers of x.
        for (int k = 0; k <= degree; k++)
        {
            double ck = c[k] / Math.Pow(scale, k);
            for (int j = 0; j <= k; j++)
                result[j] += ck * Binomial(k, j) * Math.Pow(-center, k - j);
        }
        return result;
    }

    private static double Binomial(int n, int k)
    {
        double r = 1;
        for (int i = 1; i <= k; i++)
            r = r * (n - k + i) / i;
        return r;
    }

    /// <summary>Linear least squares on the given columns (normal equations); null when singular.</summary>
    private static double[]? LeastSquares(double[][] columns, double[] y)
    {
        int m = columns.Length;
        var a = new double[m, m];
        var b = new double[m];
        for (int j = 0; j < m; j++)
        {
            for (int l = 0; l < m; l++)
            {
                double s = 0;
                for (int i = 0; i < y.Length; i++)
                    s += columns[j][i] * columns[l][i];
                a[j, l] = s;
            }
            double t = 0;
            for (int i = 0; i < y.Length; i++)
                t += columns[j][i] * y[i];
            b[j] = t;
        }
        return CurveFit.Solve(a, b);
    }
}
