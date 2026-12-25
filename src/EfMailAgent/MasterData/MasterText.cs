using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EfMailAgent.MasterData;

/// <summary>A measure in a name, e.g. "3,6 m", "120 g", "5-25 g", "12-es". Lengths are kept in mm, weights in g.</summary>
public readonly record struct Measure(double From, double To, string Unit)
{
    /// <summary>Same value; a missing unit matches the plain number of any unit ("0,22" ~ "0,22 mm", "4000" ~ "4000").</summary>
    public bool Fits(Measure other) =>
        IsCount || other.IsCount ? Unit == other.Unit && Near(From, other.From)
        : Unit == other.Unit ? Near(From, other.From) && Near(To, other.To)
        : (Unit.Length == 0 || other.Unit.Length == 0) && (Near(Plain, other.Plain) && Near(PlainTo, other.PlainTo) || IsHundredths(other));

    /// <summary>"360-as bot" is 3,6 m long and "25-ös zsinór" is 0,25 mm thick.</summary>
    private bool IsHundredths(Measure other) =>
        Unit.Length == 0 && other.Unit == "mm" && Plain == PlainTo && Plain % 1 == 0 && Near(Plain / 100, other.Plain) && Near(other.Plain, other.PlainTo)
        && (other.From > other.Plain * 999 ? Plain >= 100 : other.From == other.Plain && Plain < 100);

    /// <summary>Unit of a pack count ("10 db/csomag"), which must never pass for a size.</summary>
    public const string Pack = "db";
    public const string Parts = "reszes";

    /// <summary>Counts something ("10 db", "2 részes"), so it only matters when the other name counts the same thing.</summary>
    public bool IsCount => Unit is Pack or Parts;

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
        ["lb"] = ("lb", 1), ["lbs"] = ("lb", 1), ["l"] = ("l", 1), ["dl"] = ("l", 0.1), ["ml"] = ("l", 0.001), ["lumen"] = ("lumen", 1), ["lm"] = ("lumen", 1),
        ["db"] = (Measure.Pack, 1), ["darab"] = (Measure.Pack, 1), ["darabos"] = (Measure.Pack, 1), ["reszes"] = (Measure.Parts, 1), ["reszbol"] = (Measure.Parts, 1),
    };

    private static readonly (string Stem, string Unit)[] UnitWords =
        [("millimeter", "mm"), ("centimeter", "cm"), ("centi", "cm"), ("meter", "m"), ("kilogramm", "kg"), ("kilo", "kg"), ("gramm", "g"), ("libra", "lb"), ("font", "lb"), ("lumen", "lumen"), ("liter", "l"), ("deka", "dkg")];

    private static readonly Dictionary<string, double> NumberWords = new(StringComparer.Ordinal)
    {
        ["fel"] = 0.5, ["egy"] = 1, ["ket"] = 2, ["kett"] = 2, ["harm"] = 3, ["ketto"] = 2, ["harom"] = 3, ["negy"] = 4, ["ot"] = 5, ["hat"] = 6, ["het"] = 7, ["nyolc"] = 8, ["kilenc"] = 9, ["tiz"] = 10,
        ["tizenketto"] = 12, ["tizenket"] = 12, ["tizenkett"] = 12, ["tizenegy"] = 11, ["tizenharom"] = 13, ["tizenharm"] = 13, ["tizennegy"] = 14, ["tizenot"] = 15, ["tizenhat"] = 16,
        ["tizenhet"] = 17, ["tizennyolc"] = 18, ["tizenkilenc"] = 19, ["husz"] = 20, ["huszonot"] = 25, ["harminc"] = 30, ["negyven"] = 40, ["otven"] = 50, ["hatvan"] = 60,
    };

    private static readonly HashSet<string> LetterSizes = ["xs", "s", "m", "l", "xl", "xxl", "xxxl"];

    /// <summary>Words without meaning for the choice, and spellings that differ too much for the similarity check.</summary>
    private static readonly HashSet<string> Ignored = ["a", "az", "es", "db", "darab", "meret", "meretu", "meretben", "meretes", "tipusu", "fajta", "kerek", "is", "atmero", "atmeroju", "vastag", "vastagsagu", "hossz", "hosszu", "hosszusagu", "suly", "sulyu", "szin", "szinu", "szinben", "kiszereles", "kiszerelesu"];
    private static readonly Dictionary<string, string> Spellings = new(StringComparer.Ordinal) { ["fider"] = "feeder", ["fidder"] = "feeder", ["metod"] = "method", ["horgot"] = "horog", ["horgok"] = "horog", ["horgokat"] = "horog", ["horgos"] = "horog", ["nelkul"] = "nelkuli", ["epres"] = "eper",
        ["monof"] = "monofil", ["fluoro"] = "fluorocarbon", ["fluor"] = "fluorocarbon", ["gyorskap"] = "gyorskapocs", ["forgokap"] = "forgokapocs", ["gumiutk"] = "gumiutkozo", ["teleszkop"] = "teleszkopos" };

    [GeneratedRegex(@"(?<![\p{L}\d.,])(?<f>\d{1,2}/\d)(?!\d|[.,]\d)|(?<![\p{L}\d])(?<a>\d+(?:[.,]\d+)?)\s*(?:-|–)\s*(?<b>\d+(?:[.,]\d+)?)(?![\d])|(?<a>\d+(?:[.,]\d+)?)|(?<w>\p{L}+)")]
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

    internal static readonly string[] LegalForms = ["kft", "bt", "zrt", "nyrt", "rt", "kkt", "ev", "e.v.", "e.v", "egyeni vallalkozo"];

    public static string WithoutLegalForm(string name)
    {
        var folded = " " + Fold(name).Trim() + " ";
        foreach (var form in LegalForms)
            folded = folded.Replace($" {form} ", " ").Replace($" {form}. ", " ");
        return folded.Trim();
    }

    /// <summary>
    /// The name of a partner as a key: case, accents, spaces, hyphens, "és" and the legal form do not matter, every other letter
    /// and number does. Names differ by one letter ("Balin" / "Bálint"), so a partner is never accepted on similarity alone.
    /// </summary>
    public static string PartnerKey(string name) =>
        string.Concat(PartnerWord().Matches(WithoutLegalForm(name.Replace(',', ' '))).Select(m => m.Value).Where(w => w != "es"));

    [GeneratedRegex(@"[\p{L}\d]+")]
    private static partial Regex PartnerWord();

    /// <summary>A code without spacing and case: "km 025 300", "KM-025-300" and "km025300" are the same.</summary>
    public static string Code(string text) => string.Concat(Fold(text).Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    /// <summary>A code as written, only case and outer or repeated spaces ignored.</summary>
    public static string ExactCode(string text) => string.Join(' ', Fold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>
    /// True when the letter's code may stand for the master code although the punctuation differs: separators may be left out
    /// ("KM025300") or written differently ("km 025 300"), but not put elsewhere ("A-1/12" is not "A-112").
    /// </summary>
    public static bool SameDigitGroups(string written, string master)
    {
        static string[] Groups(string text) => [.. DigitGroup().Matches(text).Select(m => m.Value)];
        var (w, m) = (Groups(written), Groups(master));
        return w.Length <= 1 || w.SequenceEqual(m);
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitGroup();

    /// <summary>"1 000 m" and "1.000 m" are a thousand; other groups could be two numbers ("0,25 300 m").</summary>
    [GeneratedRegex(@"(?<![\d.,/]|\d\s)(?<a>[1-9])[ \u00A0\u202F](?<b>[05]00)(?=\s*(?:m|g|gr|gramm\w*|meter\w*)\b)|(?<![\d.,/])(?<a>[1-9]\d{0,2})\.(?<b>000)(?=\s*(?:m|g|gr|gramm\w*|meter\w*)\b)")]
    private static partial Regex Thousands();

    public static NameParts Split(string text)
    {
        var words = new List<string>();
        var measures = new List<Measure>();
        var sizes = new List<string>();
        var folded = Thousands().Replace(Fold(text), "${a}${b}");
        var tokens = Token().Matches(folded).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Groups["f"].Success)
            {
                sizes.Add(token.Value); // hook size 1/0 is one size, not a 1 and a 0
                continue;
            }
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
                {
                    i++;
                    // "80 g-os", "3 lb-s": the ending belongs to the unit.
                    if (i + 1 < tokens.Count && folded[tokens[i].Index + tokens[i].Length] is '-' && tokens[i + 1].Groups["w"].Success
                        && tokens[i + 1].Index == tokens[i].Index + tokens[i].Length + 1 && (tokens[i + 1].Value == "s" || NumberEnding().IsMatch(tokens[i + 1].Value)))
                        i++;
                }
                else
                    unit = "";
                measures.Add(Create(from, to, unit));
                continue;
            }

            var word = token.Value;
            if (LetterSizes.Contains(word))
                sizes.Add(word);
            else if (NumberWords.TryGetValue(word, out var count))
            {
                // "fél kilós" is a measure, "két orsó" is a quantity.
                if (i + 1 < tokens.Count && tokens[i + 1].Groups["w"].Success && UnitOf(tokens[i + 1].Value, wordsOnly: true) is { } spokenUnit)
                {
                    measures.Add(Create(count, count, spokenUnit));
                    i++;
                }
            }
            else if (FromWords(word) is { } spoken)
                measures.Add(spoken);
            else if (word.Length > 1 && !Ignored.Contains(word))
            {
                var end = token.Index + token.Length;
                var cut = i + 1 < tokens.Count && end < folded.Length && folded[end] == '.' && word.Length is >= 3 and <= 9;
                words.Add(Spellings.GetValueOrDefault(word, word) + (cut ? "." : ""));
            }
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
            if (NumberEnding().IsMatch(rest) && rest is "as" or "es" or "os" && value >= 1)
                return Create(value, value, "");
        }
        return null;
    }

    /// <summary>Endings that do not change what a Hungarian noun or adjective means ("botot", "kosarakat", "sárgából", "bottal").</summary>
    [GeneratedRegex("^(?=.)(?:[aeo]?k)?(?:[aeo]?s)?(?:[aeo]?t|[aeo]?n|[bnr][ae]|b[ae]n|[bt][oe]l|r[oe]l|n[ae]k|h[oe]z|[a-z][ae]l|[iu])?$")]
    private static partial Regex Ending();

    [GeneratedRegex(@"(\p{L})\1")]
    private static partial Regex Doubled();

    /// <summary>From here on two words count as the same one; below it only as a hint for the list of candidates.</summary>
    public const double SameWord = 0.8;
    public const double Hint = 0.6;

    /// <summary>
    /// How much a word of a letter (a) is like a word of a name (b). The same word are only: endings ("kosarat"), an abbreviation
    /// marked with a dot, the head of a compound ("ernyo" for "horgaszernyo") and a typo in a long word. Everything else that
    /// looks alike is a hint: "merítő" is not "merítőnyél", "zöld" is not "gold", "harcsahorog" is not just any "horog".
    /// </summary>
    public static double Similarity(string a, string b)
    {
        // "hor." in the middle of a text is marked as an abbreviation by its writer.
        if (a.EndsWith('.') || b.EndsWith('.'))
        {
            var (full, cut) = a.EndsWith('.') ? (b.TrimEnd('.'), a.TrimEnd('.')) : (a, b.TrimEnd('.'));
            return full == cut ? 1 : full.StartsWith(cut, StringComparison.Ordinal) ? 0.92 : Similarity(full, cut);
        }
        if (a == b)
            return 1;
        // "hulám" / "hullám": one letter of a pair is the usual slip and does not lead to another word.
        if (a.Length >= 5 && Doubled().Replace(a, "$1") == Doubled().Replace(b, "$1"))
            return 0.95;
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        var prefix = 0;
        while (prefix < shorter.Length && shorter[prefix] == longer[prefix])
            prefix++;
        if (prefix == shorter.Length && prefix >= 3)
            return Ending().IsMatch(longer[prefix..]) ? 0.92 : Hint;
        // Same stem with different endings: "kosarat" / "kosarak".
        if (prefix >= 4 && Ending().IsMatch(shorter[prefix..]) && Ending().IsMatch(longer[prefix..]))
            return 0.85;
        if (shorter.Length >= 4 && longer.EndsWith(shorter, StringComparison.Ordinal))
            return b.Length > a.Length ? 0.85 : Hint;
        var allowed = shorter.Length >= 10 ? 2 : shorter.Length >= 4 ? 1 : 0;
        if (allowed > 0 && longer.Length - shorter.Length <= allowed && Distance(shorter, longer) <= allowed)
            return shorter.Length >= 7 && prefix > 0 ? 0.85 : Hint;
        return prefix >= 5 && prefix >= shorter.Length - 1 ? Hint : 0;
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
