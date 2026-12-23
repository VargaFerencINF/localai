using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EfMailAgent.MasterData;

/// <summary>A measure in a name, e.g. "3,6 m", "120 g", "5-25 g", "12-es". Lengths are kept in mm, weights in g.</summary>
public readonly record struct Measure(double From, double To, string Unit)
{
    /// <summary>Same value; a missing unit matches the plain number of any unit ("0,22" ~ "0,22 mm", "4000" ~ "4000").</summary>
    public bool Fits(Measure other) =>
        Unit == other.Unit ? Near(From, other.From) && Near(To, other.To)
        : (Unit.Length == 0 || other.Unit.Length == 0) && Near(Plain, other.Plain) && Near(PlainTo, other.PlainTo);

    public double Plain { get; init; }
    public double PlainTo { get; init; }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Abs(a));
}

/// <summary>A name split into what the matcher compares: words, measures, letter sizes (S, M, XL).</summary>
public sealed record NameParts(IReadOnlyList<string> Words, IReadOnlyList<Measure> Measures, IReadOnlyList<string> Sizes)
{
    public bool IsEmpty => Words.Count == 0 && Measures.Count == 0 && Sizes.Count == 0;
}

/// <summary>Text handling for names in letters and master data: accents, inflected units, "20as", "egykilós", letter sizes.</summary>
public static partial class MasterText
{
    private static readonly Dictionary<string, (string Unit, double Factor)> Units = new(StringComparer.Ordinal)
    {
        ["mm"] = ("mm", 1), ["cm"] = ("mm", 10), ["m"] = ("mm", 1000), ["g"] = ("g", 1), ["gr"] = ("g", 1), ["dkg"] = ("g", 10), ["kg"] = ("g", 1000),
        ["lb"] = ("lb", 1), ["lbs"] = ("lb", 1), ["lumen"] = ("lumen", 1), ["lm"] = ("lumen", 1),
    };

    private static readonly (string Stem, string Unit)[] UnitWords =
        [("millimeter", "mm"), ("centimeter", "cm"), ("centi", "cm"), ("meter", "m"), ("kilogramm", "kg"), ("kilo", "kg"), ("gramm", "g"), ("libra", "lb"), ("font", "lb"), ("lumen", "lumen")];

    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.Ordinal)
    {
        ["egy"] = 1, ["ket"] = 2, ["ketto"] = 2, ["harom"] = 3, ["negy"] = 4, ["ot"] = 5, ["hat"] = 6, ["het"] = 7, ["nyolc"] = 8, ["kilenc"] = 9, ["tiz"] = 10,
        ["tizenketto"] = 12, ["tizenket"] = 12, ["husz"] = 20, ["harminc"] = 30, ["negyven"] = 40, ["otven"] = 50, ["hatvan"] = 60,
    };

    private static readonly HashSet<string> LetterSizes = ["xs", "s", "m", "l", "xl", "xxl", "xxxl"];

    /// <summary>Words without meaning for the choice, and spellings that differ too much for the similarity check.</summary>
    private static readonly HashSet<string> Ignored = ["a", "az", "es", "db", "darab", "meret", "meretu", "meretben", "meretes", "tipusu", "fajta", "kerek", "is", "atmero", "atmeroju", "vastag", "vastagsagu", "hossz", "hosszu", "hosszusagu", "suly", "sulyu", "szin", "szinu", "szinben", "kiszereles", "kiszerelesu"];
    private static readonly Dictionary<string, string> Spellings = new(StringComparer.Ordinal) { ["fider"] = "feeder", ["fidder"] = "feeder", ["metod"] = "method" };

    [GeneratedRegex(@"(?<![\p{L}\d])(?<a>\d+(?:[.,]\d+)?)\s*(?:-|–)\s*(?<b>\d+(?:[.,]\d+)?)(?![\d])|(?<a>\d+(?:[.,]\d+)?)|(?<w>\p{L}+)")]
    private static partial Regex Token();

    [GeneratedRegex("^(?:as|es|os|asbol|esbol|osbol|asat|eset|osat|et|ot|at)$")]
    private static partial Regex NumberEnding();

    public static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }

    /// <summary>A code without spacing and case: "km 025 300", "KM-025-300" and "km025300" are the same.</summary>
    public static string Code(string text) => string.Concat(Fold(text).Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    public static NameParts Split(string text)
    {
        var words = new List<string>();
        var measures = new List<Measure>();
        var sizes = new List<string>();
        var tokens = Token().Matches(Fold(text)).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Groups["a"].Success)
            {
                var from = Number(token.Groups["a"].Value);
                var to = token.Groups["b"].Success ? Number(token.Groups["b"].Value) : from;
                var next = i + 1 < tokens.Count && tokens[i + 1].Groups["w"].Success ? tokens[i + 1].Value : "";
                if (NumberEnding().IsMatch(next))
                {
                    i++; // "12-es", "20as"
                    next = i + 1 < tokens.Count && tokens[i + 1].Groups["w"].Success ? tokens[i + 1].Value : "";
                    // "a 60 grammosat" is written without an ending, "3000-es 5 db" must not take the next word as unit.
                    if (UnitOf(next, wordsOnly: true) is null)
                        next = "";
                }
                if (UnitOf(next) is { } unit)
                    i++;
                else
                    unit = "";
                measures.Add(Create(from, to, unit));
                continue;
            }

            var word = token.Value;
            if (LetterSizes.Contains(word))
                sizes.Add(word);
            else if (FromWords(word) is { } spoken)
                measures.Add(spoken);
            else if (word.Length > 1 && !Ignored.Contains(word))
                words.Add(Spellings.GetValueOrDefault(word, word));
        }
        return new NameParts(words, measures, sizes);
    }

    private static double Number(string text) => double.Parse(text.Replace(',', '.'), CultureInfo.InvariantCulture);

    private static Measure Create(double from, double to, string unit)
    {
        var (name, factor) = unit.Length == 0 ? ("", 1d) : Units[unit];
        return new Measure(from * factor, to * factor, name) { Plain = from, PlainTo = to };
    }

    private static string? UnitOf(string word, bool wordsOnly = false)
    {
        if (!wordsOnly && Units.ContainsKey(word))
            return word;
        foreach (var (stem, unit) in UnitWords)
        {
            if (word.StartsWith(stem, StringComparison.Ordinal))
                return unit;
        }
        return null;
    }

    /// <summary>"nyolcas", "egykilosat", "negymeteres" → a measure; a bare number word is a quantity, not a measure.</summary>
    private static Measure? FromWords(string word)
    {
        foreach (var (name, value) in NumberWords.OrderByDescending(n => n.Key.Length))
        {
            if (!word.StartsWith(name, StringComparison.Ordinal) || word.Length == name.Length)
                continue;
            var rest = word[name.Length..];
            if (UnitOf(rest, wordsOnly: true) is { } unit)
                return Create(value, value, unit);
            if (NumberEnding().IsMatch(rest) && rest is "as" or "es" or "os")
                return Create(value, value, "");
        }
        return null;
    }

    /// <summary>0..1; tolerates endings ("kosarat"), abbreviations ("monof", "gyorskap"), compounds ("ernyo") and typos.</summary>
    public static double Similarity(string a, string b)
    {
        if (a == b)
            return 1;
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (shorter.Length >= 3 && longer.StartsWith(shorter, StringComparison.Ordinal))
            return 0.92;
        if (shorter.Length >= 4 && longer.EndsWith(shorter, StringComparison.Ordinal))
            return 0.85;
        var prefix = 0;
        while (prefix < shorter.Length && shorter[prefix] == longer[prefix])
            prefix++;
        // Same stem with different endings: "karfas" / "karfa", "kosarat" / "kosarak".
        if (prefix >= 4 && shorter.Length - prefix <= 2 && longer.Length - prefix <= 4)
            return 0.85;
        var allowed = shorter.Length >= 8 ? 2 : shorter.Length >= 4 ? 1 : 0;
        if (allowed > 0 && longer.Length - shorter.Length <= allowed && Distance(shorter, longer) is var distance && distance <= allowed)
            return 0.95 - 0.1 * distance;
        // Abbreviation without vowels in the middle: "gumiutk" / "gumiutkozo".
        return prefix >= 5 && prefix >= shorter.Length - 1 ? 0.8 : 0;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = row[j];
                row[j] = cost;
            }
        }
        return row[b.Length];
    }
}
