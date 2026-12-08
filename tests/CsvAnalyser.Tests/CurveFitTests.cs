using CsvAnalyser.Core.Analysis;

namespace CsvAnalyser.Tests;

public class CurveFitTests
{
    private static (double[] X, double[] Y) Sample(Func<double, double> f, int n, double from, double to, double noise = 0)
    {
        var random = new Random(1);
        var x = Enumerable.Range(0, n).Select(i => from + (to - from) * i / (n - 1)).ToArray();
        var y = x.Select(v => f(v) + noise * (random.NextDouble() - 0.5)).ToArray();
        return (x, y);
    }

    private static FitResult FitPreset(string id, double[] x, double[] y)
    {
        var (text, guess) = FitModels.All.Single(m => m.Id == id).Build(x, y);
        var model = Formula.Parse(text);
        var names = CurveFit.ParametersOf(model);
        return CurveFit.Fit(model, x, y, names, names.Select(n => guess[n]).ToArray());
    }

    [Fact]
    public void Exponential_FarFromZero_RecoversParameters()
    {
        var (x, y) = Sample(t => 3 * Math.Exp(-(t - 500) / 2.5) + 1, 300, 500, 520, noise: 0.01);
        var r = FitPreset("exp", x, y).AsDictionary();
        Assert.Equal(3, r["a"], 0.02);
        Assert.Equal(2.5, r["tau"], 0.02);
        Assert.Equal(1, r["c"], 0.01);
    }

    [Fact]
    public void Sine_RecoversFrequencyAndAmplitude()
    {
        var (x, y) = Sample(t => 2 * Math.Sin(2 * Math.PI * 5 * t + 0.7) - 1, 2000, 0, 2, noise: 0.05);
        var result = FitPreset("sine", x, y);
        var r = result.AsDictionary();
        Assert.Equal(5, r["f"], 0.001);
        Assert.Equal(2, Math.Abs(r["a"]), 0.01);
        Assert.Equal(-1, r["c"], 0.01);
        Assert.True(result.RSquared > 0.999);
    }

    [Fact]
    public void Polynomial_CustomFormula_FixedParameter_AndStandardErrors()
    {
        var (x, y) = Sample(t => 0.5 * t * t - 3 * t + 2, 100, 1000, 1010);
        Assert.Equal(-3, FitPreset("poly2", x, y).AsDictionary()["b"], 1e-3);

        var model = Formula.Parse("k*(x - x0)^2");
        var (px, py) = Sample(t => 4 * (t - 2) * (t - 2), 50, 0, 4, noise: 0.01);
        var fit = CurveFit.Fit(model, px, py, ["k", "x0"], [1, 2], isFixed: [false, true]);
        Assert.Equal(4, fit.Values[0], 0.01);
        Assert.Equal(2, fit.Values[1]); // fixed
        Assert.True(fit.StdErrors[0] is > 0 and < 0.01);
    }

    [Fact]
    public void Rejection_IgnoresSpikes()
    {
        var (x, y) = Sample(t => 2 * t + 1, 200, 0, 10, noise: 0.02);
        y[50] += 30;
        y[120] -= 25;
        var model = Formula.Parse("a*x + b");
        var (result, rejected) = CurveFit.FitRejecting(model, x, y, ["a", "b"], [1, 0], null, sigmas: 4);
        Assert.True(rejected[50] && rejected[120]);
        Assert.Equal(2, result.Values[0], 0.01);
        Assert.Equal(1, result.Values[1], 0.02);
    }

    [Fact]
    public void Prepare_WindowsSortsAndReduces()
    {
        double[] x = [5, 1, 3, double.NaN, 2, 4, 6];
        double[] y = [50, 10, 30, 1, 20, 40, 60];
        var data = FitData.Prepare(x, y, 0, x.Length, new FitDataOptions { XMin = 1.5, XMax = 5.5, MaxPoints = 2, Reduction = FitReduction.Average });
        Assert.Equal(4, data.InWindow);
        Assert.Equal([2.5, 4.5], data.X);
        Assert.Equal([25.0, 45.0], data.Y);
    }

    [Fact]
    public void Prepare_XIntervalsWeighEveryPartOfX_AndLag()
    {
        // 90 points crowded at x = 1, then one point at each of 2..10: each X interval gives one point.
        var x = Enumerable.Repeat(1.0, 90).Concat(Enumerable.Range(2, 9).Select(i => (double)i)).ToArray();
        var y = x.Select(v => 2 * v).ToArray();
        var data = FitData.Prepare(x, y, 0, x.Length, new FitDataOptions { MaxPoints = 9, Reduction = FitReduction.XIntervals });
        Assert.Equal(9, data.Count);
        Assert.Equal(1, data.X[0]);

        // Y answers 3 rows after X.
        var s = Enumerable.Range(0, 400).Select(i => Math.Sin(i / 15.0) + (i % 7) * 0.1).ToArray();
        var late = Enumerable.Range(0, 400).Select(i => i >= 3 ? 5 * s[i - 3] : double.NaN).ToArray();
        Assert.Equal(3, FitData.BestLag(s, late, 0, 400, 20));
        var aligned = FitData.Prepare(s, late, 0, 400, new FitDataOptions { Lag = 3, Reduction = FitReduction.None });
        Assert.All(Enumerable.Range(0, aligned.Count), i => Assert.Equal(5 * aligned.X[i], aligned.Y[i], 9));
    }

    [Fact]
    public void Substitute_ReplacesParametersButNotFunctionsOrBrackets()
    {
        string s = CurveFit.Substitute("a*exp(-(x - 1e-3)/tau) + [c a] + pi",
            n => n switch { "a" => CurveFit.Number(-2), "tau" => "0.5", "x" => "[Temps]", _ => null });
        Assert.Equal("(-2)*exp(-([Temps] - 1e-3)/0.5) + [c a] + pi", s);
    }
}
