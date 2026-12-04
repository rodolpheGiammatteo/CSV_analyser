using System.Globalization;

namespace CsvAnalyser.Core.Import;

public sealed class NumberParser
{
    private readonly NumberFormatInfo _format;

    public NumberParser(char decimalSeparator, bool unpaddedMilliseconds = false)
    {
        DecimalSeparator = decimalSeparator;
        UnpaddedMilliseconds = unpaddedMilliseconds;
        _format = new NumberFormatInfo
        {
            NumberDecimalSeparator = decimalSeparator.ToString(),
            NumberGroupSeparator = " ",
            PositiveInfinitySymbol = "∞",
            NegativeInfinitySymbol = "-∞",
        };
    }

    public char DecimalSeparator { get; }

    /// <summary>
    /// Seconds then milliseconds written without their leading zeros, as some loggers do: "663.99" is 663.099 s and
    /// "663.5" is 663.005 s (see <see cref="CsvFormat.UnpaddedMilliseconds"/>).
    /// </summary>
    public bool UnpaddedMilliseconds { get; }

    /// <summary>Also reads thousands separated by spaces ("1 234,5", including non-breaking spaces).</summary>
    public bool TryParse(ReadOnlySpan<char> text, out double value)
    {
        if (UnpaddedMilliseconds && TryParseMilliseconds(text.Trim(), DecimalSeparator, out value))
            return true;
        if (text.IndexOfAny('\u00A0', '\u202F') >= 0)
        {
            Span<char> buffer = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
            text.CopyTo(buffer);
            buffer.Replace('\u00A0', ' ');
            buffer.Replace('\u202F', ' ');
            return double.TryParse(buffer, NumberStyles.Float | NumberStyles.AllowThousands, _format, out value);
        }
        return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, _format, out value);
    }

    /// <summary>"seconds.milliseconds" with 1 to 3 digits after the separator, read as a number of milliseconds.</summary>
    public static bool TryParseMilliseconds(ReadOnlySpan<char> text, char separator, out double value)
    {
        value = double.NaN;
        int dot = text.IndexOf(separator);
        if (dot <= 0 || text.Length - dot - 1 is < 1 or > 3)
            return false;
        var fraction = text[(dot + 1)..];
        foreach (char ch in fraction)
            if (!char.IsAsciiDigit(ch))
                return false;
        if (!long.TryParse(text[..dot], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seconds))
            return false;
        double ms = int.Parse(fraction, CultureInfo.InvariantCulture) / 1000.0;
        value = text[0] == '-' ? seconds - ms : seconds + ms;
        return true;
    }

    /// <summary>Returns NaN for empty, invalid or infinite values so they appear as gaps in plots.</summary>
    public double Parse(ReadOnlySpan<char> text) =>
        TryParse(text, out double v) && double.IsFinite(v) ? v : double.NaN;
}

/// <summary>Parses date/time text into seconds since <see cref="Reference"/> (kept small so a double keeps sub-microsecond precision).</summary>
public sealed class DateParser
{
    public static readonly DateTime Reference = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    private static readonly (CultureInfo Culture, bool CommaToDot)[] Candidates =
    [
        (CultureInfo.GetCultureInfo("fr-FR"), false),
        (CultureInfo.InvariantCulture, false),
        (CultureInfo.GetCultureInfo("fr-FR"), true),
        (CultureInfo.InvariantCulture, true),
        (CultureInfo.GetCultureInfo("en-US"), false),
    ];

    private readonly CultureInfo _culture;
    private readonly bool _commaToDot;
    private readonly bool _clock;

    private DateParser(CultureInfo culture, bool commaToDot, bool clock = false)
    {
        _culture = culture;
        _commaToDot = commaToDot;
        _clock = clock;
    }

    /// <summary>
    /// "h:mm", "h:mm:ss" or "h:mm:ss.fff" without a date: seconds from midnight of the reference day, hours beyond
    /// 23 allowed (an elapsed time "25:00:00").
    /// </summary>
    public static DateParser Clock { get; } = new(CultureInfo.InvariantCulture, false, clock: true);

    public bool IsClock => _clock;

    private readonly string? _exact;

    /// <summary>Dates as written in French, ISO or English (when the samples did not say which).</summary>
    public static DateParser Default { get; } = new(CultureInfo.GetCultureInfo("fr-FR"), false);

    /// <summary>An exact .NET format chosen in the import assistant ("dd/MM/yyyy HH:mm:ss.fff").</summary>
    public static DateParser WithFormat(string format) => new(CultureInfo.InvariantCulture, false, exact: format);

    private DateParser(CultureInfo culture, bool commaToDot, string exact) : this(culture, commaToDot)
    {
        _exact = exact;
    }

    /// <summary>Numbers ("1,5", "1796036275") are not dates: a date has a ":" or two "/", "-" or "." or letters.</summary>
    public static bool LooksLikeDate(string text)
    {
        int slashes = 0, dashes = 0, dots = 0;
        bool letter = false, digit = false;
        foreach (char ch in text.Trim().TrimStart('-'))
        {
            switch (ch)
            {
                case ':':
                    return true;
                case '/': slashes++; break;
                case '-': dashes++; break;
                case '.': dots++; break;
            }
            letter |= char.IsLetter(ch) && ch is not ('e' or 'E');
            digit |= char.IsDigit(ch);
        }
        return digit && (slashes >= 2 || dashes >= 2 || dots >= 2 || letter);
    }

    /// <summary>Returns a parser able to read every non-empty sample, or null if the samples are not dates.</summary>
    public static DateParser? TryCreate(IReadOnlyCollection<string> samples)
    {
        var nonEmpty = samples.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (nonEmpty.Count == 0 || !nonEmpty.All(LooksLikeDate))
            return null;
        if (nonEmpty.All(s => TryClock(s, out _)))
            return Clock;

        foreach (var (culture, commaToDot) in Candidates)
        {
            var parser = new DateParser(culture, commaToDot);
            if (nonEmpty.All(s => !double.IsNaN(parser.Parse(s))))
                return parser;
        }
        return null;
    }

    public double Parse(ReadOnlySpan<char> text)
    {
        if (text.IsWhiteSpace())
            return double.NaN;
        if (_clock)
            return TryClock(text, out double clock) ? clock : double.NaN;
        if (_exact is not null)
            return DateTime.TryParseExact(text.Trim(), _exact, _culture, DateTimeStyles.AllowWhiteSpaces, out var exact)
                ? (exact - Reference).TotalSeconds
                : double.NaN;

        DateTime dt;
        bool ok;
        if (_commaToDot && text.Contains(','))
        {
            Span<char> buffer = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
            text.CopyTo(buffer);
            buffer.Replace(',', '.');
            ok = DateTime.TryParse(buffer, _culture, DateTimeStyles.AllowWhiteSpaces, out dt);
        }
        else
        {
            ok = DateTime.TryParse(text, _culture, DateTimeStyles.AllowWhiteSpaces, out dt);
        }

        return ok ? (dt - Reference).TotalSeconds : double.NaN;
    }

    /// <summary>"h:mm[:ss[.fff]]" (comma or dot before the fraction) as seconds; false for anything else.</summary>
    public static bool TryClock(ReadOnlySpan<char> text, out double seconds)
    {
        seconds = 0;
        text = text.Trim();
        int first = text.IndexOf(':');
        if (first < 1 || first > 4)
            return false;
        var rest = text[(first + 1)..];
        int second = rest.IndexOf(':');
        var minutes = second < 0 ? rest : rest[..second];
        var secs = second < 0 ? ReadOnlySpan<char>.Empty : rest[(second + 1)..];
        if (!int.TryParse(text[..first], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            || minutes.Length != 2 || !int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out int m) || m > 59)
            return false;
        double s = 0;
        if (second >= 0)
        {
            if (secs.Length < 2 || !char.IsDigit(secs[0]) || !char.IsDigit(secs[1]))
                return false;
            Span<char> buffer = stackalloc char[Math.Min(secs.Length, 32)];
            secs[..buffer.Length].CopyTo(buffer);
            buffer.Replace(',', '.');
            if (!double.TryParse(buffer, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out s) || s >= 60)
                return false;
        }
        seconds = h * 3600 + m * 60 + s;
        return true;
    }
}
