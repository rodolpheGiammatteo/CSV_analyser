using System.Text;
using CsvAnalyser.Core.Data;
using CsvAnalyser.Core.Import;

namespace CsvAnalyser.Tests;

public sealed class DatasetConcatTests : IDisposable
{
    private readonly List<string> _files = [];

    public void Dispose()
    {
        foreach (var f in _files)
            File.Delete(f);
    }

    private Dataset Load(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"csvanalyser-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content, new UTF8Encoding(true));
        _files.Add(path);
        return CsvImporter.Load(path);
    }

    private static Channel Get(Dataset ds, string name) => ds.Channels.Single(c => c.SourceName == name);

    [Fact]
    public void AbsoluteTime_KeepsTheRealGap_AndMatchesColumnsByName()
    {
        // A log stopped at 10:00:00.2, started again at 10:00:10 with one more column.
        var a = Load("Date;Vitesse\n01/12/2026 10:00:00.000;1\n01/12/2026 10:00:00.100;2\n01/12/2026 10:00:00.200;3\n");
        var b = Load("Date;Vitesse;Courant\n01/12/2026 10:00:10.000;4;7\n01/12/2026 10:00:10.100;5;8\n");

        var ds = DatasetConcat.Concatenate([a, b]);

        Assert.Equal(6, ds.RowCount); // 3 + empty row + 2
        Assert.Equal([0, 4], ds.PartStarts);
        Assert.Equal(2, ds.SourceFiles.Count);
        var time = ds.Time!.Channel.Values;
        Assert.Equal(0.2, time[2], 6);
        Assert.Equal(10.0, time[4], 6);
        Assert.Equal(10.1, time[5], 6);
        Assert.True(time[3] > time[2] && time[3] < time[4]); // the separator keeps the time ascending
        Assert.True(ds.Time.Channel.IsSortedAscending);
        Assert.Equal([1, 2, 3, double.NaN, 4, 5], Get(ds, "Vitesse").Values);
        Assert.Equal([double.NaN, double.NaN, double.NaN, double.NaN, 7, 8], Get(ds, "Courant").Values);
    }

    [Fact]
    public void RelativeTime_NextFileStartsOneStepAfterThePreviousEnd()
    {
        var a = Load("temps;v\n0;1\n0,5;2\n1;3\n");
        var b = Load("temps;v\n0;4\n0,5;5\n");

        var ds = DatasetConcat.Concatenate([a, b]);

        var time = ds.Time!.Channel.Values;
        Assert.Equal(1.0, time[2], 9);
        Assert.Equal(1.5, time[4], 9);
        Assert.Equal(2.0, time[5], 9);
        Assert.Equal(double.NaN, Get(ds, "v").Values[3]);
    }

    [Fact]
    public void OrderByStart_SortsFilesByTheirFirstDate()
    {
        var later = Load("Date;v\n01/12/2026 11:00:00;1\n01/12/2026 11:00:01;2\n");
        var earlier = Load("Date;v\n01/12/2026 10:00:00;3\n01/12/2026 10:00:01;4\n");

        var ordered = DatasetConcat.OrderByStart([later, earlier]);

        Assert.Same(earlier, ordered[0]);
        var ds = DatasetConcat.Concatenate(ordered);
        Assert.Equal(3600, ds.Time!.Channel.Values[3], 6);
    }

    [Fact]
    public void SingleFile_IsReturnedAsIs()
    {
        var a = Load("temps;v\n0;1\n1;2\n");
        Assert.Same(a, DatasetConcat.Concatenate([a]));
        Assert.False(a.IsConcatenated);
    }
}
