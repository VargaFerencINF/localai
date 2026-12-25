using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EfMailAgent.Processing;

namespace EfMailAgent.MasterData;

public sealed record ItemMatch(string? Code, IReadOnlyList<string> Candidates, string? Reason);

/// <summary>
/// Fills partner_kod and cikkszam from the master data. Only a clear winner is accepted; everything else leaves the code
/// empty, lists the candidates and marks the row for review. The model's own opinion about codes is never trusted.
/// </summary>
public sealed partial class OrderMatcher(MasterDataStore store)
{
    public const string NoItem = "Nincs megfelelő cikk a cikktörzsben.";
    public const string SeveralItems = "Több cikkre is illik.";
    public const string CodeUnknown = "A levélben szereplő cikkszám nincs a cikktörzsben.";
    public const string CodeContradicts = "A cikkszám és a leírás nem ugyanarra a cikkre illik.";
    public const string SeveralCodes = "A sorban több cikkszám is áll.";
    public const string NoPartner = "A partner nincs a partnertörzsben.";
    public const string SeveralPartners = "Több partnerre is illik.";
    public const string PartialPartner = "A partner neve csak részben egyezik a törzzsel.";
    public const string PartnerContradicts = "A partner neve és a levél többi adata nem ugyanarra a partnerre illik.";

    /// <summary>How good the best one must be, and how far ahead of the second.</summary>
    private const double AcceptScore = 0.72;
    private const double Lead = 0.04;
    private const int MaxCandidates = 5;

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+")]
    private static partial Regex Email();

    public MasterDataStore Store => store;

    /// <summary>Rows of an order with the codes filled in; without master data they come back unchanged.</summary>
    public IReadOnlyList<ExtractedRow> Apply(IReadOnlyList<ExtractedRow> rows, string? sender, string? originalSender)
    {
        var (items, partners) = (store.Items, store.Partners);
        if (rows.Count == 0 || !items.Exists && !partners.Exists)
            return rows;

        var partner = partners.Exists ? FindPartner(partners, Text(rows[0], "partner_nev"), Text(rows[0], "levelbeli_partnerkod"), 
            // A known partner who writes to us directly is the customer, whoever is quoted below.
            IsKnown(partners, sender) ? sender : originalSender ?? sender) : null;
        return [.. rows.Select(row => Apply(row, partner, items))];
    }

    private static bool IsKnown(MasterList<MasterPartner> partners, string? sender) =>
        sender is not null && Email().Matches(sender).LastOrDefault()?.Value is { } address && partners.Rows.Any(p => HasAddress(p, address));

    /// <summary>One cell can hold several addresses.</summary>
    private static bool HasAddress(MasterPartner partner, string address) =>
        partner.Email is { } own && Email().Matches(own).Any(m => string.Equals(m.Value, address, StringComparison.OrdinalIgnoreCase));

    private static ExtractedRow Apply(ExtractedRow row, ItemMatch? partner, MasterList<MasterItem> items)
    {
        var values = (JsonObject)row.Values.DeepClone();
        var reasons = new List<string>(row.ReviewReasons);
        var candidates = new List<string>();
        if (partner is not null)
        {
            values["partner_kod"] = partner.Code;
            if (partner.Reason is not null)
                reasons.Add(partner.Candidates.Count > 0 ? $"{partner.Reason} Lehetséges: {string.Join(" | ", partner.Candidates)}" : partner.Reason);
        }

        // A line that could not be read as an item has no description to look for.
        if (items.Exists && Text(row, "cikk_megnevezes") is { } description)
        {
            var match = items.Error is { } error ? new ItemMatch(null, [], $"A cikktörzs nem olvasható. {error}")
                : FindItem(items, description, Text(row, "levelbeli_cikkszam"), Text(row, "eredeti_szoveg"), Quantity(row));
            values["cikkszam"] = match.Code;
            if (match.Code is not null && Text(row, "mennyisegi_egyseg") is { } unit && items.IndexOfCode(match.Code) is { } found
                && items.Rows[found].Unit is { } own && OtherUnit(unit, own))
                reasons.Add($"Más egységben rendelték ({unit}), mint ahogy a cikk a törzsben szerepel ({own}).");
            // Without a unit in the letter the item is ordered in its own one.
            if (match.Code is not null && Text(row, "mennyisegi_egyseg") is null && Quantity(row) % 1 is not (null or 0)
                && items.IndexOfCode(match.Code) is { } ordered && IsWholeUnit(items.Rows[ordered].Unit))
                reasons.Add(OrderExtraction.FractionalQuantity);
            candidates.AddRange(match.Candidates);
            if (match.Reason is not null)
                reasons.Add(match.Reason);
        }

        values["jeloltek"] = candidates.Count > 0 ? string.Join(" | ", candidates) : null;
        values["ellenorzes_oka"] = reasons.Count > 0 ? string.Join(" ", reasons) : null;
        return new ExtractedRow(JsonNode.Parse(values.ToJsonString())!.AsObject(), reasons.Count == 0 ? row.Status : RowStatus.NeedsReview, reasons);
    }

    public static ItemMatch FindItem(MasterList<MasterItem> items, string description, string? code, string? originalText, double? quantity = null)
    {
        string Show(int i) => $"{items.Rows[i].Code} ({items.Rows[i].Name})";
        if (code is null)
        {
            var written = CodesInside(items, description, quantity);
            if (written.Count == 0)
                written = CodesInside(items, originalText, quantity);
            var different = written.Select(c => items.IndexOfCode(c)!.Value).Distinct().ToList();
            if (different.Count > 1) // "MK-30 helyett MK-40"
                return new ItemMatch(null, [.. different.Take(MaxCandidates).Select(Show)], SeveralCodes);
            code = written.FirstOrDefault();
        }
        var text = code is null ? description : Without(description, code);
        var parts = MasterText.Split(text);
        var hits = Best(items.Names.Find(parts));

        if (code is not null)
        {
            if (items.IndexOfCode(code) is not { } byCode)
                return new ItemMatch(null, [.. hits.Take(MaxCandidates).Select(h => Show(h.Index))], CodeUnknown);
            if (!parts.IsEmpty && items.Names.Contradicts(byCode, parts))
                return new ItemMatch(null, [Show(byCode), .. hits.Where(h => h.Index != byCode).Take(MaxCandidates - 1).Select(h => Show(h.Index))], CodeContradicts);
            return new ItemMatch(items.Rows[byCode].Code, [], null);
        }

        if (hits.Count == 0)
            return new ItemMatch(null, [], NoItem);
        // Only another item that fits every word makes it ambiguous; the item named exactly beats one with a longer name.
        // "horog 12-es" does not say whether barbless is meant, so that one counts as well; "karfás szék" does say it.
        var fitting = hits.Where(h => h.Complete || h.Score > hits[0].Score - 0.0001).ToList();
        if (fitting.Count > 1 && fitting.Count(h => h.Whole) == 1)
            fitting = [fitting.Single(h => h.Whole)];
        if (fitting.Count == 1 && fitting[0].Complete && fitting[0].Score >= AcceptScore)
            return new ItemMatch(items.Rows[fitting[0].Index].Code, [], null);
        return new ItemMatch(null, [.. hits.Take(MaxCandidates).Select(h => Show(h.Index))], hits.Count == 1 ? "A leírás csak részben illik a cikkre." : SeveralItems);
    }

    public static ItemMatch FindPartner(MasterList<MasterPartner> partners, string? name, string? code, string? sender)
    {
        if (partners.Error is { } error)
            return new ItemMatch(null, [], $"A partnertörzs nem olvasható. {error}");
        string Show(int i) => $"{partners.Rows[i].Code} ({partners.Rows[i].Name})";

        var address = sender is null ? null : Email().Matches(sender).LastOrDefault()?.Value;
        var byEmail = address is null ? [] : partners.Rows.Select((p, i) => (p, i)).Where(p => HasAddress(p.p, address)).Select(p => p.i).ToList();
        var hits = name is null ? [] : Best(partners.Names.Find(MasterText.WithoutLegalForm(name)));
        var byCode = partners.IndexOfCode(code);

        if (byCode is { } known)
        {
            // The code decides, but the name or the address has to belong to the same partner.
            return name is null || hits.Any(h => h.Index == known) || byEmail.Contains(known)
                ? new ItemMatch(partners.Rows[known].Code, [], null)
                : new ItemMatch(null, [Show(known), .. hits.Take(1).Select(h => Show(h.Index))], PartnerContradicts);
        }
        // "Balin Kft." is not "Bálint Kft.": without the partner's own address the name has to be the same, letter by letter.
        var key = name is null ? "" : MasterText.PartnerKey(name);
        var same = key.Length == 0 ? [] : partners.Rows.Select((p, i) => (p, i)).Where(p => MasterText.PartnerKey(p.p.Name) == key && SameLegalForm(name!, p.p.Name)).Select(p => p.i).ToList();
        if (same.Count == 1)
        {
            return byEmail.Count > 0 && !byEmail.Contains(same[0])
                ? new ItemMatch(null, [Show(same[0]), Show(byEmail[0])], PartnerContradicts)
                : new ItemMatch(partners.Rows[same[0]].Code, [], null);
        }
        if (byEmail.Count == 1 && (hits.Count == 0 && name is null || hits.Any(h => h.Index == byEmail[0])))
            return new ItemMatch(partners.Rows[byEmail[0]].Code, [], null);
        var candidates = hits.Select(h => h.Index).Concat(byEmail).Distinct().Take(MaxCandidates).Select(Show).ToList();
        return new ItemMatch(null, candidates, candidates.Count > 1 ? SeveralPartners : candidates.Count == 1 ? PartialPartner : NoPartner);
    }

    /// <summary>The hits that are practically as good as the best one.</summary>
    private static List<NameHit> Best(IReadOnlyList<NameHit> hits)
    {
        if (hits.Count == 0)
            return [];
        // Word for word the same beats a similar word ("karfás" / "karfa nélküli").
        var least = hits[0].Score > 0.9999 ? 0.9999 : hits[0].Score - Lead;
        return [.. hits.Where(h => h.Score > least)];
    }

    /// <summary>The known item codes written in the text although the model did not report one, the longest reading first.</summary>
    private static List<string> CodesInside(MasterList<MasterItem> items, string? text, double? quantity)
    {
        var found = new List<string>();
        if (text is null)
            return found;
        // Codes are also written with spaces: "NF 360 80".
        var words = Regex.Split(text, @"[\s,;()|]+").Where(w => w.Length > 0).ToArray();
        var used = new bool[words.Length];
        for (var length = Math.Min(4, words.Length); length > 0; length--)
        {
            for (var start = 0; start + length <= words.Length; start++)
            {
                if (used.AsSpan(start, length).Contains(true))
                    continue;
                var part = string.Join(' ', words, start, length);
                // "KM-025 150 tekercs" is 150 rolls, not the item KM-025-150.
                // The same number once more ("HF 12, 12 csomag") is the quantity, so the first one belongs to the code.
                if (length > 1 && double.TryParse(words[start + length - 1], out var last)
                    && (last == quantity && words.Count(w => w == words[start + length - 1]) == 1 || start + length < words.Length && CanonicalUnit(words[start + length]) is not null))
                    continue;
                if (MasterText.Code(part) is { Length: >= 4 } code && code.Any(char.IsDigit) && char.IsLetter(code[0]) && items.IndexOfCode(part) is not null)
                {
                    found.Add(part);
                    used.AsSpan(start, length).Fill(true);
                }
            }
        }
        return found;
    }

    private static string Without(string text, string code)
    {
        if (MasterText.Code(text) == MasterText.Code(code))
            return "";
        var pattern = string.Join(@"[\s\W_]*", MasterText.Code(code).Select(c => Regex.Escape(c.ToString())));
        return Regex.Replace(text, $@"(?<![\p{{L}}\d]){pattern}(?![\p{{L}}\d])", " ", RegexOptions.IgnoreCase);
    }

    private static bool SameLegalForm(string a, string b)
    {
        static string? Form(string name) => MasterText.Fold(name).Split([' ', '.', ','], StringSplitOptions.RemoveEmptyEntries).LastOrDefault(w => MasterText.LegalForms.Contains(w));
        return Form(a) is not { } x || Form(b) is not { } y || x == y;
    }

    private static readonly Dictionary<string, string[]> UnitNames = new()
    {
        ["db"] = ["db", "darab", "szal", "rud"], ["csomag"] = ["csomag", "csom", "cs", "csg", "zacsko", "tasak"], ["doboz"] = ["doboz", "dob"], ["tekercs"] = ["tekercs", "tek"],
        ["karton"] = ["karton", "krt", "kart"], ["kg"] = ["kg", "kilo", "kilogramm"], ["par"] = ["par"], ["keszlet"] = ["keszlet", "szett", "klt"], ["zsak"] = ["zsak"], ["raklap"] = ["raklap"],
    };

    /// <summary>The common name of a unit; endings are ignored ("tekercset"). Null: not a known unit.</summary>
    private static string? CanonicalUnit(string text)
    {
        var word = Regex.Replace(MasterText.Fold(text).Trim().TrimEnd('.'), @"-\p{L}{1,3}$", ""); // "db-ot"
        return UnitNames.FirstOrDefault(u => u.Value.Contains(word) || u.Key.Length >= 4 && word.StartsWith(u.Key, StringComparison.Ordinal) || u.Key == "db" && Regex.IsMatch(word, "^(?:darab|szal(?:at)?$|rud(?:at)?$)")).Key;
    }

    /// <summary>Unknown units are compared as written, so a new word is asked about instead of being let through.</summary>
    private static bool OtherUnit(string ordered, string own)
    {
        var (a, b) = (CanonicalUnit(ordered) ?? MasterText.Fold(ordered).Trim(), CanonicalUnit(own) ?? MasterText.Fold(own).Trim());
        return a != b && !(a == "db" && b == "tekercs"); // one piece of line is one roll; a piece of a pack or box is not
    }

    /// <summary>Half a piece of these is not sold: a fraction is a misread number.</summary>
    internal static bool IsWholeUnit(string? unit) => unit is not null && CanonicalUnit(unit) is ("db" or "csomag" or "doboz" or "tekercs" or "karton" or "par" or "keszlet");

    private static double? Quantity(ExtractedRow row) => row.Values["mennyiseg"] is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;

    private static string? Text(ExtractedRow row, string column) =>
        row.Values[column] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
