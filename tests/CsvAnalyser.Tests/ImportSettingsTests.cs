using System.Text;
using CsvAnalyser.Core.Data;
using CsvAnalyser.Core.Import;

namespace CsvAnalyser.Tests;

public sealed class ImportSettingsTests : IDisposable
{
    private readonly List<string> _files = [];

    public void Dispose()
    {
        foreach (var f in _files)
            File.Delete(f);
    }

    private string Write(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"csvanalyser-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        _files.Add(path);
        return path;
    }

    [Fact]
    public void ExactDateFormat_AndForcedTimeColumn()
    {
        // A compact date the detection cannot read: "20261130-143220".
        var path = Write("Stamp;Index;V\n20261130-143220;7;1\n20261130-143222;8;2\n");
        var settings = new ImportSettings
        {
            TimeColumn = 0,
            Columns = [new ColumnSetting { Index = 0, Type = ColumnType.DateTime, DateFormat = "yyyyMMdd-HHmmss" }],
        };

        var ds = CsvImporter.Load(path, settings: settings);

        Assert.Equal(TimeKind.DateTime, ds.Time!.Kind);
        Assert.Equal("Stamp", ds.Time.Channel.SourceName);
        Assert.Equal(new DateTime(2026, 11, 30, 14, 32, 20), ds.Time.Origin);
        Assert.Equal(2, ds.Time.Channel.Values[1], 9);
    }

    [Fact]
    public void ForcedLines_Separators_NameUnitAndIgnore()
    {
        var path = Write("rapport\nA B C\nx y z\n1 2,5 3\n2 3,5 4\n");
        var settings = new ImportSettings
        {
            Delimiter = ' ',
            DecimalSeparator = ',',
            HeaderLine = 2,
            UnitLine = 3,
            TimeColumn = -1,
            Columns =
            [
                new ColumnSetting { Index = 1, Name = "Pression", Unit = "bar" },
                new ColumnSetting { Index = 2, Type = ColumnType.Ignore },
            ],
        };

        var ds = CsvImporter.Load(path, settings: settings);

        Assert.Null(ds.Time);
        Assert.Equal(2, ds.RowCount);
        Assert.Equal(["A", "B"], ds.Channels.Select(c => c.SourceName));
        var b = ds.Channels.Single(c => c.SourceName == "B");
        Assert.Equal(("Pression", "bar"), (b.DisplayName, b.Unit));
        Assert.Equal([2.5, 3.5], b.Values);
        Assert.Empty(ds.IgnoredColumns); // ignored on purpose, not listed as unreadable text
    }

    [Fact]
    public void EpochMilliseconds_ForcedOnAColumnWithAnyName()
    {
        var path = Write("Compteur;V\n1796036275000;1\n1796036275500;2\n");
        var settings = new ImportSettings
        {
            TimeColumn = 0,
            Columns = [new ColumnSetting { Index = 0, Type = ColumnType.EpochMilliseconds }],
        };

        var ds = CsvImporter.Load(path, settings: settings);

        Assert.Equal(TimeKind.EpochMilliseconds, ds.Time!.Kind);
        Assert.Equal(0.5, ds.Time.Channel.Values[1], 9);
    }

    [Fact]
    public void Preview_FlagsUnreadableCells()
    {
        var path = Write("Time;V\n0;1,5\n1;abc\n2;\n");
        var preview = ImportPreview.Read(path, null);

        Assert.Equal(3, preview.Rows.Count);
        Assert.Equal(1.5, preview.Rows[0][1].Value);
        Assert.True(preview.Rows[1][1].IsError);
        Assert.False(preview.Rows[2][1].IsError); // empty: a gap, not an error
        Assert.Equal("Time;V", preview.RawLines[0]);
    }

    [Theory]
    [InlineData("MeasurementLog*.csv", "MeasurementLog20261130 (2).csv", true)]
    [InlineData("MeasurementLog*.csv", "measurementlog.csv", true)]
    [InlineData("MeasurementLog*.csv", "TempProSensor.csv", false)]
    [InlineData("essai_??.csv", "essai_12.csv", true)]
    public void Profile_MatchesByPattern(string pattern, string file, bool expected) =>
        Assert.Equal(expected, new ImportProfile { Pattern = pattern }.Matches(@"C:\logs\" + file));

    [Theory]
    [InlineData("MeasurementLog20261130 (2).csv", "MeasurementLog*.csv")]
    [InlineData("TempProSensor_Export_hydroxide_30112026.csv", "TempProSensor_Export_hydroxide*.csv")]
    [InlineData("essai.csv", "essai.csv")]
    public void Profile_SuggestedPattern(string file, string expected) =>
        Assert.Equal(expected, ImportProfile.SuggestPattern(@"C:\logs\" + file));

    [Fact]
    public void Doubt_WhenADateColumnIsIgnored()
    {
        var path = Write("Horodatage;V\n2026/30/11 14h32;1\n2026/30/11 14h33;2\n");
        var ds = CsvImporter.Load(path);
        Assert.NotNull(ImportCheck.Doubt(ds));
        Assert.Null(ImportCheck.Doubt(CsvImporter.Load(Write("t;V\n0;1\n1;2\n"))));
    }
}
