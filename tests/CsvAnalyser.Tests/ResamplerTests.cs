using CsvAnalyser.Core.Analysis;

namespace CsvAnalyser.Tests;

public class ResamplerTests
{
    private static readonly double[] Xs = [0, 10, 20, double.NaN, 30];
    private static readonly double[] Ys = [0, 100, 50, 999, 60];

    [Fact]
    public void Linear_InterpolatesBetweenNeighbours_AndIsNaNOutside()
    {
        var r = Resampler.Resample(Xs, Ys, [-1, 0, 5, 15, 20, 25, 30, 31], previous: false);
        Assert.Equal([double.NaN, 0, 50, 75, 50, 55, 60, double.NaN], r);
    }

    [Fact]
    public void Previous_KeepsLastValue()
    {
        var r = Resampler.Resample(Xs, Ys, [5, 10, 19.9, 29, 30], previous: true);
        Assert.Equal([0, 100, 100, 50, 60], r);
    }

    [Fact]
    public void Formula_Prev_ReadsItsCurvesAsSteps()
    {
        var f = Formula.Parse("[A] + prev([B] * 2)");
        Assert.Equal(["B"], f.StepVariables);
        var r = f.Evaluate(2, (name, step) => name == "A" ? [1, 1] : step ? [10, 10] : [0, 0]);
        Assert.Equal([21, 21], r);
    }
}
