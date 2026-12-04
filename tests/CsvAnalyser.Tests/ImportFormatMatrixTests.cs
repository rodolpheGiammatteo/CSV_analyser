using System.Text;
using CsvAnalyser.Core.Data;
using CsvAnalyser.Core.Import;

namespace CsvAnalyser.Tests;

/// <summary>
/// Common measurement file layouts and time formats: each one must give the expected time axis, start and values.
/// Add a case here when a new kind of file shows up.
/// </summary>
public sealed class ImportFormatMatrixTests : IDisposable
{
    private readonly List<string> _files = [];

    // Before the cases (static fields initialize in order): one of them is written in Windows-1252.
    private static readonly bool EncodingsReady = RegisterEncodings();

    private static bool RegisterEncodings()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    }

    public void Dispose()
    {
        foreach (var f in _files)
            File.Delete(f);
    }

    public static TheoryData<string> Names => new(Cases.Select(c => c.Name));

    private static readonly (string Name, string Content, Encoding? Enc, TimeKind? Kind, double? T1, string? Start, string Col, double V1)[] Cases =
    [
    ("iso T", "Time;V\n2026-11-30T14:32:20;1,5\n2026-11-30T14:32:21;2,5\n", null, TimeKind.DateTime, 1, "30/11/2026 14:32:20", "V", 2.5),
    ("iso space ms", "Time,V\n2026-11-30 14:32:20.100,1.5\n2026-11-30 14:32:20.350,2.5\n", null, TimeKind.DateTime, 0.25, "30/11/2026 14:32:20", "V", 2.5),
    ("iso Z", "timestamp;V\n2026-11-30T13:32:20Z;1\n2026-11-30T13:32:22Z;2\n", null, TimeKind.DateTime, 2, null, "V", 2),
    ("iso offset", "timestamp;V\n2026-11-30T14:32:20+01:00;1\n2026-11-30T14:32:22+01:00;2\n", null, TimeKind.DateTime, 2, null, "V", 2),
    ("fr seconds", "Date;V\n30/11/2026 14:32:20;1\n30/11/2026 14:32:21;2\n", null, TimeKind.DateTime, 1, "30/11/2026 14:32:20", "V", 2),
    ("fr ms comma", "Date;V\n30/11/2026 14:32:20,100;1\n30/11/2026 14:32:20,600;2\n", null, TimeKind.DateTime, 0.5, "30/11/2026 14:32:20", "V", 2),
    ("fr no seconds", "Date;V\n30/11/2026 14:32;1\n30/11/2026 14:33;2\n", null, TimeKind.DateTime, 60, "30/11/2026 14:32:00", "V", 2),
    ("de dots", "Zeit;V\n30.11.2026 14:32:20;1\n30.11.2026 14:32:21;2\n", null, TimeKind.DateTime, 1, "30/11/2026 14:32:20", "V", 2),
    ("us AM/PM", "Time,V\n11/30/2026 2:32:20 PM,1\n11/30/2026 2:32:21 PM,2\n", null, TimeKind.DateTime, 1, "30/11/2026 14:32:20", "V", 2),
    ("date + time cols", "Date;Heure;V\n30/11/2026;14:32:20;1\n30/11/2026;14:32:21;2\n", null, TimeKind.DateTime, 1, "30/11/2026 14:32:20", "V", 2),
    ("date + time ms", "Date;Time;V\n2026-11-30;14:32:20.100;1\n2026-11-30;14:32:20.600;2\n", null, TimeKind.DateTime, 0.5, "30/11/2026 14:32:20", "V", 2),
    ("time only", "Heure;V\n14:32:20;1\n14:32:21;2\n", null, TimeKind.DateTime, 1, null, "V", 2),
    ("time only ms", "Time;V\n14:32:20.100;1\n14:32:20.300;2\n", null, TimeKind.DateTime, 0.2, null, "V", 2),
    ("across midnight", "Heure;V\n23:59:59;1\n00:00:01;2\n", null, TimeKind.DateTime, 2, null, "V", 2),
    ("duration > 24h", "Duree;V\n23:00:00;1\n25:00:00;2\n", null, TimeKind.DateTime, 7200, null, "V", 2),
    ("epoch s", "time;V\n1796036275;1\n1796036276;2\n", null, TimeKind.EpochSeconds, 1, null, "V", 2),
    ("epoch s dec", "Unix time;V\n1796036275,25;1\n1796036275,75;2\n", null, TimeKind.EpochSeconds, 0.5, null, "V", 2),
    ("epoch unpadded ms", "timestamp;V\n1796396662.701;1\n1796396662.899;2\n1796396663.99;3\n1796396663.291;4\n1796396663.500;5\n1796396664.5;6\n", null, TimeKind.EpochSeconds, 0.198, null, "V", 2),
    ("epoch ms", "timestamp_ms;V\n1796036275000;1\n1796036275250;2\n", null, TimeKind.EpochMilliseconds, 0.25, null, "V", 2),
    ("relative s", "t [s];V\n0;1\n0,01;2\n", null, TimeKind.Numeric, 0.01, null, "V", 2),
    ("relative ms name", "Time (ms);V\n0;1\n10;2\n", null, TimeKind.Numeric, 10, null, "V", 2),
    ("index first", "N;V\n1;1\n2;2\n", null, TimeKind.Numeric, 2, null, "V", 2),
    ("excel serial", "Date;V\n46356,6057;1\n46356,6058;2\n", null, TimeKind.DateTime, 8.64, "30/11/2026 14:32:12", "V", 2),
    ("tab", "Time\tV\n0.0\t1.5\n0.1\t2.5\n", null, TimeKind.Numeric, 0.1, null, "V", 2.5),
    ("pipe", "Time|V\n0|1\n1|2\n", null, TimeKind.Numeric, 1, null, "V", 2),
    ("units row", "Time;Pression\ns;bar\n0;1,5\n1;2,5\n", null, TimeKind.Numeric, 1, null, "Pression", 2.5),
    ("preamble", "Essai 12\nOperateur: X\n\nTime;V\n0;1\n1;2\n", null, TimeKind.Numeric, 1, null, "V", 2),
    ("quoted all", "\"Time\",\"V\"\n\"0\",\"1,5\"\n\"1\",\"2,5\"\n", null, TimeKind.Numeric, 1, null, "V", 2.5),
    ("trailing delim", "Time;V;\n0;1;\n1;2;\n", null, TimeKind.Numeric, 1, null, "V", 2),
    ("sci notation", "Time;V\n0;1,5E-03\n1;-2,5e+02\n", null, TimeKind.Numeric, 1, null, "V", -250),
    ("thousands space", "Time;V\n0;1 234,5\n1;2 345,5\n", null, TimeKind.Numeric, 1, null, "V", 2345.5),
    ("missing marks", "Time;V\n0;1\n1;NaN\n2;-\n3;#N/A\n4;5\n", null, TimeKind.Numeric, 1, null, "V", double.NaN),
    ("cp1252", "Temps;Température\n0;1,5\n1;2,5\n", Encoding.GetEncoding(1252), TimeKind.Numeric, 1, null, "Température", 2.5),
    ("utf16", "Time;V\n0;1\n1;2\n", Encoding.Unicode, TimeKind.Numeric, 1, null, "V", 2),
    ("no header", "0;1,5\n1;2,5\n2;3,5\n", null, TimeKind.Numeric, 1, null, "Colonne 2", 2.5),
    ("bom each line", "\uFEFFTime;V\n\uFEFF0;1\n\uFEFF1;2\n", null, TimeKind.Numeric, 1, null, "V", 2),
    ("crlf", "Time;V\r\n0;1\r\n1;2\r\n", null, TimeKind.Numeric, 1, null, "V", 2),
    ("date ISO only", "Date;V\n2026-11-30;1\n2026-12-01;2\n", null, TimeKind.DateTime, 86400, "30/11/2026 00:00:00", "V", 2),
    ];

    [Theory]
    [MemberData(nameof(Names))]
    public void FileIsReadAsExpected(string name)
    {
        var c = Cases.Single(x => x.Name == name);
        var path = Path.Combine(Path.GetTempPath(), $"csvanalyser-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, c.Content, c.Enc ?? new UTF8Encoding(false));
        _files.Add(path);

        var ds = CsvImporter.Load(path);

        Assert.Equal(c.Kind, ds.Time?.Kind);
        if (c.T1 is { } t1)
            Assert.Equal(t1, ds.Time!.Channel.Values[1], 6);
        if (c.Start is { } start)
            Assert.Equal(start, ds.Time?.Origin?.ToString("dd/MM/yyyy HH:mm:ss"));
        var column = ds.Channels.FirstOrDefault(ch => ch.DisplayName == c.Col || ch.SourceName == c.Col);
        Assert.NotNull(column);
        if (double.IsNaN(c.V1))
            Assert.True(double.IsNaN(column.Values[1]));
        else
            Assert.Equal(c.V1, column.Values[1], 9);
    }
}
