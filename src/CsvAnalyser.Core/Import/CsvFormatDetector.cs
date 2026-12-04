using System.Text;
using System.Text.RegularExpressions;

namespace CsvAnalyser.Core.Import;

public static partial class CsvFormatDetector
{
    private const int SampleLineCount = 400;
    private const int SampleByteLimit = 4 << 20;
    private static readonly char[] DelimiterCandidates = [';', '\t', ',', '|'];
    private static readonly string[] EmptyUnits = ["", "na", "n/a", "null", "-"];

    static CsvFormatDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static CsvFormat Detect(string path, ImportSettings? settings = null)
    {
        var encoding = settings?.Encoding is { Length: > 0 } name ? EncodingFromName(name) : DetectEncoding(path);
        var lines = ReadSample(path, encoding);
        return Detect(lines, encoding, settings);
    }

    /// <summary>"utf-8", "utf-16", "windows-1252"… (the import assistant's list).</summary>
    public static Encoding EncodingFromName(string name) => name.ToLowerInvariant() switch
    {
        "utf-8" => new UTF8Encoding(false),
        "utf-16" => Encoding.Unicode,
        "utf-16be" => Encoding.BigEndianUnicode,
        _ => Encoding.GetEncoding(name),
    };

    /// <summary>
    /// The format of a sample of lines; <paramref name="settings"/> (import assistant) overrides what it sets:
    /// separators, header, units and first data lines, and the type, name or unit of columns.
    /// </summary>
    public static CsvFormat Detect(IReadOnlyList<string> lines, Encoding encoding, ImportSettings? settings = null)
    {
        var nonEmpty = Enumerable.Range(0, lines.Count).Where(i => !string.IsNullOrWhiteSpace(lines[i])).ToList();
        if (nonEmpty.Count == 0)
            throw new InvalidDataException(L.T("Le fichier est vide."));

        var (delimiter, fieldCount) = settings?.Delimiter is char forced
            ? (forced, CommonFieldCount(lines, nonEmpty, forced))
            : DetectDelimiter(lines, nonEmpty);
        char decimalSeparator = settings?.DecimalSeparator ?? DetectDecimalSeparator(lines, nonEmpty, delimiter, fieldCount);
        var dot = new NumberParser('.');
        var comma = new NumberParser(',');
        var numbers = decimalSeparator == ',' ? comma : dot;

        int firstStructured = nonEmpty.FirstOrDefault(i => FieldSplitter.Count(lines[i], delimiter) == fieldCount, nonEmpty[0]);
        var firstFields = FieldSplitter.SplitToStrings(lines[firstStructured], delimiter);

        int headerLine = -1;
        int unitLine = -1;
        int firstDataLine = firstStructured;
        string[] headers;
        string[]? unitRow = null;

        if (LooksLikeTextRow(firstFields, numbers))
        {
            headerLine = firstStructured;
            headers = Pad(firstFields, fieldCount);
            firstDataLine = NextNonEmpty(nonEmpty, headerLine);

            if (firstDataLine >= 0)
            {
                var candidate = FieldSplitter.SplitToStrings(lines[firstDataLine], delimiter);
                if (candidate.Length == fieldCount && IsUnitRow(candidate, numbers))
                {
                    unitLine = firstDataLine;
                    unitRow = candidate;
                    firstDataLine = NextNonEmpty(nonEmpty, unitLine);
                }
            }
        }
        else
        {
            headers = Enumerable.Range(1, fieldCount).Select(i => $"Colonne {i}") /* not translated: the name is the column key in projects */.ToArray();
        }

        // Lines given in the import assistant (1-based, 0 = none).
        if (settings?.HeaderLine is int h)
        {
            headerLine = h > 0 && h <= lines.Count ? h - 1 : -1;
            headers = headerLine >= 0
                ? Pad(FieldSplitter.SplitToStrings(lines[headerLine], delimiter), fieldCount)
                : Enumerable.Range(1, fieldCount).Select(i => $"Colonne {i}").ToArray();
            unitLine = -1;
            unitRow = null;
            firstDataLine = NextNonEmpty(nonEmpty, headerLine);
        }
        if (settings?.UnitLine is int u)
        {
            unitLine = u > 0 && u <= lines.Count ? u - 1 : -1;
            unitRow = unitLine >= 0 ? Pad(FieldSplitter.SplitToStrings(lines[unitLine], delimiter), fieldCount) : null;
            firstDataLine = NextNonEmpty(nonEmpty, Math.Max(headerLine, unitLine));
        }
        if (settings?.FirstDataLine is int f && f > 0)
            firstDataLine = Math.Min(f - 1, lines.Count);

        if (firstDataLine < 0)
            firstDataLine = lines.Count;

        var samples = CollectSamples(lines, nonEmpty, firstDataLine, delimiter, fieldCount);
        var kinds = new ColumnKind[fieldCount];
        var dateParsers = new DateParser?[fieldCount];
        var columnDecimals = new char[fieldCount];
        var other = decimalSeparator == ',' ? dot : comma;
        for (int c = 0; c < fieldCount; c++)
        {
            (kinds[c], dateParsers[c]) = ClassifyColumn(headers[c], samples[c], numbers);
            columnDecimals[c] = decimalSeparator;
            // Not numbers with the file's separator, but numbers with the other one (quoted "0,037" in a
            // comma-separated file): that column is read with its own separator.
            if (kinds[c] is ColumnKind.Text or ColumnKind.Date && ClassifyColumn(headers[c], samples[c], other).Item1 == ColumnKind.Numeric)
            {
                kinds[c] = ColumnKind.Numeric;
                dateParsers[c] = null;
                columnDecimals[c] = other.DecimalSeparator;
            }
            if (settings?.Column(c) is { } cs)
                ApplyColumnType(cs, samples[c], decimalSeparator, ref kinds[c], ref dateParsers[c], ref columnDecimals[c]);
        }

        var unpadded = new bool[fieldCount];
        for (int c = 0; c < fieldCount; c++)
            // Also when the assistant says number or Unix seconds: the type is right, only the digits are short.
            unpadded[c] = kinds[c] == ColumnKind.Numeric
                && settings?.Column(c) is not { Type: not (ColumnType.Auto or ColumnType.Number or ColumnType.EpochSeconds) }
                && LooksLikeUnpaddedMilliseconds(samples[c], columnDecimals[c]);

        var displayNames = new string[fieldCount];
        var units = new string[fieldCount];
        for (int c = 0; c < fieldCount; c++)
        {
            var (name, headerUnit) = SplitNameAndUnit(headers[c]);
            displayNames[c] = string.IsNullOrWhiteSpace(name) ? $"Colonne {c + 1}" : name;
            units[c] = NormalizeUnit(unitRow is not null ? unitRow[c] : headerUnit);
            if (settings?.Column(c) is { } cs)
            {
                if (!string.IsNullOrWhiteSpace(cs.Name))
                    displayNames[c] = cs.Name.Trim();
                if (cs.Unit is not null)
                    units[c] = cs.Unit.Trim();
            }
            if (string.IsNullOrWhiteSpace(headers[c]))
                headers[c] = displayNames[c];
        }
        MakeUnique(headers);

        return new CsvFormat
        {
            Encoding = encoding,
            Delimiter = delimiter,
            DecimalSeparator = decimalSeparator,
            ColumnDecimals = columnDecimals.All(d => d == decimalSeparator) ? null : columnDecimals,
            UnpaddedMilliseconds = unpadded.Any(u => u) ? unpadded : null,
            HeaderLineIndex = headerLine,
            UnitLineIndex = unitLine,
            FirstDataLineIndex = firstDataLine,
            Headers = headers,
            Units = units,
            DisplayNames = displayNames,
            Kinds = kinds,
            DateParsers = dateParsers,
            TimeOfDay = dateParsers.Any(p => p is { IsClock: true }) ? dateParsers.Select(p => p is { IsClock: true }).ToArray() : null,
            ForcedTimeColumn = settings?.TimeColumn is int tc ? (tc >= 0 && tc < fieldCount ? headers[tc] : "") : null,
            ForcedTimeType = settings?.TimeColumn is int t && t >= 0 && settings.Column(t) is { } tcs ? tcs.Type : ColumnType.Auto,
        };
    }

    /// <summary>A column type chosen in the import assistant.</summary>
    private static void ApplyColumnType(ColumnSetting cs, List<string> samples, char fileDecimal,
        ref ColumnKind kind, ref DateParser? parser, ref char decimalSeparator)
    {
        switch (cs.Type)
        {
            case ColumnType.Number or ColumnType.EpochSeconds or ColumnType.EpochMilliseconds:
                kind = ColumnKind.Numeric;
                parser = null;
                decimalSeparator = cs.Decimal ?? (kind == ColumnKind.Numeric && decimalSeparator != fileDecimal ? decimalSeparator : fileDecimal);
                break;
            case ColumnType.DateTime:
                kind = ColumnKind.Date;
                parser = !string.IsNullOrWhiteSpace(cs.DateFormat)
                    ? DateParser.WithFormat(cs.DateFormat.Trim())
                    : DateParser.TryCreate(samples) is { IsClock: false } detected ? detected : DateParser.Default;
                break;
            case ColumnType.Clock:
                kind = ColumnKind.Date;
                parser = DateParser.Clock;
                break;
            case ColumnType.Ignore:
                kind = ColumnKind.Empty;
                parser = null;
                break;
        }
    }

    /// <summary>The most frequent number of fields per line for a given separator.</summary>
    private static int CommonFieldCount(IReadOnlyList<string> lines, List<int> nonEmpty, char delimiter) =>
        nonEmpty.Skip(nonEmpty.Count / 3).Select(i => FieldSplitter.Count(lines[i], delimiter))
            .GroupBy(n => n).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => g.Key).DefaultIfEmpty(1).First();

    public static Encoding DetectEncoding(string path)
    {
        var buffer = new byte[64 * 1024];
        int read;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            read = fs.Read(buffer, 0, buffer.Length);

        var span = buffer.AsSpan(0, read);
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        if (span.StartsWith(new byte[] { 0xFF, 0xFE }))
            return Encoding.Unicode;
        if (span.StartsWith(new byte[] { 0xFE, 0xFF }))
            return Encoding.BigEndianUnicode;

        // A multi-byte UTF-8 sequence may be cut at the end of the buffer: ignore the last few bytes.
        var probe = span[..Math.Max(0, read - 4)];
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(probe);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252);
        }
    }

    internal static List<string> ReadSample(string path, Encoding encoding)
    {
        var lines = new List<string>(SampleLineCount);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: true);
        long chars = 0;
        while (lines.Count < SampleLineCount && chars < SampleByteLimit && reader.ReadLine() is { } raw)
        {
            string line = raw.TrimStart('\uFEFF'); // some exporters start every line with a byte order mark
            lines.Add(line);
            chars += line.Length;
        }
        return lines;
    }

    private static (char Delimiter, int FieldCount) DetectDelimiter(IReadOnlyList<string> lines, List<int> nonEmpty)
    {
        // The end of the sample is the most reliable part: files may start with a free-form preamble.
        var dataRegion = nonEmpty.Skip(nonEmpty.Count / 3).ToList();
        if (dataRegion.Count == 0)
            dataRegion = nonEmpty;

        var dot = new NumberParser('.');
        var comma = new NumberParser(',');
        char best = ';';
        int bestCount = 1;
        double bestScore = double.MinValue;

        foreach (char d in DelimiterCandidates)
        {
            var counts = dataRegion.Select(i => FieldSplitter.Count(lines[i], d)).ToList();
            int mode = counts.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
            if (mode < 2)
                continue;

            double consistency = counts.Count(c => c == mode) / (double)counts.Count;
            int numericFields = 0, totalFields = 0;
            foreach (int i in dataRegion.Take(50))
            {
                foreach (var field in FieldSplitter.SplitToStrings(lines[i], d))
                {
                    if (field.Length == 0)
                        continue;
                    totalFields++;
                    bool isNumber = dot.TryParse(field, out _) || (d != ',' && comma.TryParse(field, out _));
                    if (isNumber)
                        numericFields++;
                }
            }
            double numericRatio = totalFields == 0 ? 0 : numericFields / (double)totalFields;
            double score = consistency * (0.5 + numericRatio);
            if (score > bestScore + 1e-9)
            {
                bestScore = score;
                best = d;
                bestCount = mode;
            }
        }
        return (best, bestCount);
    }

    private static char DetectDecimalSeparator(IReadOnlyList<string> lines, List<int> nonEmpty, char delimiter, int fieldCount)
    {
        if (delimiter == ',')
            return '.';

        int commaVotes = 0, dotVotes = 0;
        foreach (int i in nonEmpty.TakeLast(100))
        {
            foreach (var field in FieldSplitter.SplitToStrings(lines[i], delimiter, fieldCount))
            {
                if (CommaDecimal().IsMatch(field)) commaVotes++;
                else if (DotDecimal().IsMatch(field)) dotVotes++;
            }
        }
        return commaVotes > dotVotes ? ',' : '.';
    }

    private static bool LooksLikeTextRow(string[] fields, NumberParser numbers)
    {
        int nonEmpty = fields.Count(f => f.Length > 0);
        if (nonEmpty == 0)
            return false;
        int text = fields.Count(f => f.Length > 0 && !numbers.TryParse(f, out _));
        return text * 2 >= nonEmpty;
    }

    private static bool IsUnitRow(string[] fields, NumberParser numbers)
    {
        if (fields.Any(f => f.Length > 0 && numbers.TryParse(f, out _)))
            return false;
        var nonEmpty = fields.Where(f => f.Length > 0).ToList();
        return nonEmpty.Count > 0 && DateParser.TryCreate(nonEmpty) is null;
    }

    /// <summary>
    /// A time in seconds whose milliseconds lost their leading zeros ("662.899", "663.99", "663.291"): every value has
    /// 1 to 3 digits after the separator, some fewer than 3, and the column goes back when read as decimals but not
    /// when read as milliseconds.
    /// </summary>
    private static bool LooksLikeUnpaddedMilliseconds(List<string> samples, char separator)
    {
        var decimals = new List<double>();
        var millis = new List<double>();
        bool shortFraction = false;
        var numbers = new NumberParser(separator);
        foreach (var raw in samples)
        {
            var s = raw.Trim();
            if (s.Length == 0)
                continue;
            if (!NumberParser.TryParseMilliseconds(s, separator, out double ms) || !numbers.TryParse(s, out double d))
                return false;
            shortFraction |= s.Length - s.IndexOf(separator) - 1 < 3;
            millis.Add(ms);
            decimals.Add(d);
        }
        static int Backs(List<double> v) => v.Zip(v.Skip(1)).Count(p => p.Second < p.First);
        return shortFraction && millis.Count >= 5 && Backs(millis) == 0 && Backs(decimals) > 0;
    }

    private static List<string>[] CollectSamples(IReadOnlyList<string> lines, List<int> nonEmpty, int firstDataLine, char delimiter, int fieldCount)
    {
        var samples = Enumerable.Range(0, fieldCount).Select(_ => new List<string>()).ToArray();
        foreach (int i in nonEmpty.Where(i => i >= firstDataLine).Take(200))
        {
            var fields = FieldSplitter.SplitToStrings(lines[i], delimiter, fieldCount);
            for (int c = 0; c < fieldCount; c++)
                samples[c].Add(c < fields.Length ? fields[c] : "");
        }
        return samples;
    }

    private static (ColumnKind, DateParser?) ClassifyColumn(string header, List<string> samples, NumberParser numbers)
    {
        var nonEmpty = samples.Where(s => s.Length > 0).ToList();
        if (nonEmpty.Count == 0)
            return (string.IsNullOrWhiteSpace(header) ? ColumnKind.Empty : ColumnKind.Numeric, null);

        int numeric = nonEmpty.Count(s => numbers.TryParse(s, out _));
        if (numeric * 2 >= nonEmpty.Count)
            return (ColumnKind.Numeric, null);

        var dateParser = DateParser.TryCreate(nonEmpty);
        return dateParser is not null ? (ColumnKind.Date, dateParser) : (ColumnKind.Text, null);
    }

    /// <summary>
    /// "Vitesse [km/h]" → ("Vitesse", "km/h"); also "Courant (A)" → ("Courant", "A") when the parentheses end the
    /// name and hold a short unit (a letter, % or °, no space): "Capteur (1)" or "Pression (avant filtre)" stay whole.
    /// </summary>
    public static (string Name, string Unit) SplitNameAndUnit(string header)
    {
        var match = UnitInBrackets().Match(header);
        if (match.Success)
            return (match.Groups["name"].Value.Trim(), match.Groups["unit"].Value.Trim());
        match = UnitInParentheses().Match(header);
        if (match.Success && match.Groups["name"].Value.Trim().Length > 0)
            return (match.Groups["name"].Value.Trim(), match.Groups["unit"].Value.Trim());
        return (header.Trim(), "");
    }

    private static string NormalizeUnit(string unit)
    {
        unit = unit.Trim();
        return EmptyUnits.Contains(unit.ToLowerInvariant()) ? "" : unit;
    }

    private static string[] Pad(string[] fields, int count)
    {
        var result = new string[count];
        for (int i = 0; i < count; i++)
            result[i] = i < fields.Length ? fields[i] : "";
        return result;
    }

    private static int NextNonEmpty(List<int> nonEmpty, int after)
    {
        foreach (int i in nonEmpty)
            if (i > after)
                return i;
        return -1;
    }

    private static void MakeUnique(string[] names)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
        {
            if (seen.TryGetValue(names[i], out int n))
            {
                seen[names[i]] = n + 1;
                names[i] = $"{names[i]} ({n + 1})";
            }
            else
            {
                seen[names[i]] = 1;
            }
        }
    }

    [GeneratedRegex(@"^[+-]?\d+,\d+([eE][+-]?\d+)?$")]
    private static partial Regex CommaDecimal();


    [GeneratedRegex(@"^[+-]?\d+\.\d+([eE][+-]?\d+)?$")]
    private static partial Regex DotDecimal();

    [GeneratedRegex(@"^(?<name>.*?)\s*\[(?<unit>[^\[\]]*)\]\s*$")]
    private static partial Regex UnitInBrackets();

    [GeneratedRegex(@"^(?<name>.*?)\s*\((?<unit>(?=[^()\s]*[\p{L}%°µ])[^()\s]{1,12})\)\s*$")]
    private static partial Regex UnitInParentheses();
}
