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
    public const string NoPartner = "A partner nincs a partnertörzsben.";
    public const string SeveralPartners = "Több partnerre is illik.";
    public const string PartnerContradicts = "A partner neve és a levél többi adata nem ugyanarra a partnerre illik.";

    /// <summary>How good the best one must be, and how far ahead of the second.</summary>
    private const double AcceptScore = 0.72;
    private const double Lead = 0.04;
    private const int MaxCandidates = 5;

    private static readonly string[] LegalForms = ["kft", "bt", "zrt", "nyrt", "rt", "kkt", "ev", "e.v.", "e.v", "egyeni vallalkozo"];

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+")]
    private static partial Regex Email();

    public MasterDataStore Store => store;

    /// <summary>Rows of an order with the codes filled in; without master data they come back unchanged.</summary>
    public IReadOnlyList<ExtractedRow> Apply(IReadOnlyList<ExtractedRow> rows, string? sender, string? originalSender)
    {
        var (items, partners) = (store.Items, store.Partners);
        if (rows.Count == 0 || !items.Exists && !partners.Exists)
            return rows;

        var partner = partners.Exists ? FindPartner(partners, Text(rows[0], "partner_nev"), Text(rows[0], "levelbeli_partnerkod"), originalSender ?? sender) : null;
        return [.. rows.Select(row => Apply(row, partner, items))];
    }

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
                : FindItem(items, description, Text(row, "levelbeli_cikkszam"), Text(row, "eredeti_szoveg"));
            values["cikkszam"] = match.Code;
            candidates.AddRange(match.Candidates);
            if (match.Reason is not null)
                reasons.Add(match.Reason);
        }

        values["jeloltek"] = candidates.Count > 0 ? string.Join(" | ", candidates) : null;
        values["ellenorzes_oka"] = reasons.Count > 0 ? string.Join(" ", reasons) : null;
        return new ExtractedRow(JsonNode.Parse(values.ToJsonString())!.AsObject(), reasons.Count == 0 ? row.Status : RowStatus.NeedsReview, reasons);
    }

    public static ItemMatch FindItem(MasterList<MasterItem> items, string description, string? code, string? originalText)
    {
        string Show(int i) => $"{items.Rows[i].Code} ({items.Rows[i].Name})";
        code ??= CodeInside(items, description) ?? CodeInside(items, originalText);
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
        if (hits.Count == 1 && hits[0] is { Complete: true, Score: >= AcceptScore })
            return new ItemMatch(items.Rows[hits[0].Index].Code, [], null);
        return new ItemMatch(null, [.. hits.Take(MaxCandidates).Select(h => Show(h.Index))], hits.Count == 1 ? "A leírás csak részben illik a cikkre." : SeveralItems);
    }

    public static ItemMatch FindPartner(MasterList<MasterPartner> partners, string? name, string? code, string? sender)
    {
        if (partners.Error is { } error)
            return new ItemMatch(null, [], $"A partnertörzs nem olvasható. {error}");
        string Show(int i) => $"{partners.Rows[i].Code} ({partners.Rows[i].Name})";

        var address = sender is null ? null : Email().Matches(sender).LastOrDefault()?.Value;
        var byEmail = address is null ? [] : partners.Rows.Select((p, i) => (p, i)).Where(p => string.Equals(p.p.Email, address, StringComparison.OrdinalIgnoreCase)).Select(p => p.i).ToList();
        var hits = name is null ? [] : Best(partners.Names.Find(WithoutLegalForm(name)));
        var byCode = partners.IndexOfCode(code);

        if (byCode is { } known)
        {
            // The code decides, unless the name clearly belongs to somebody else.
            return hits.Count > 0 && hits[0].Score >= AcceptScore && hits.All(h => h.Index != known)
                ? new ItemMatch(null, [Show(known), Show(hits[0].Index)], PartnerContradicts)
                : new ItemMatch(partners.Rows[known].Code, [], null);
        }
        if (hits.Count == 1 && hits[0] is { Complete: true, Score: >= AcceptScore })
        {
            return byEmail.Count > 0 && !byEmail.Contains(hits[0].Index)
                ? new ItemMatch(null, [Show(hits[0].Index), Show(byEmail[0])], PartnerContradicts)
                : new ItemMatch(partners.Rows[hits[0].Index].Code, [], null);
        }
        if (byEmail.Count == 1 && (hits.Count == 0 && name is null || hits.Any(h => h.Index == byEmail[0])))
            return new ItemMatch(partners.Rows[byEmail[0]].Code, [], null);
        var candidates = hits.Select(h => h.Index).Concat(byEmail).Distinct().Take(MaxCandidates).Select(Show).ToList();
        return new ItemMatch(null, candidates, candidates.Count > 1 ? SeveralPartners : NoPartner);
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

    /// <summary>A known item code written in the text although the model did not report one.</summary>
    private static string? CodeInside(MasterList<MasterItem> items, string? text)
    {
        if (text is null)
            return null;
        // Codes are also written with spaces: "NF 360 80".
        var words = Regex.Split(text, @"[\s,;()|]+").Where(w => w.Length > 0).ToArray();
        for (var length = Math.Min(4, words.Length); length > 0; length--)
        {
            for (var start = 0; start + length <= words.Length; start++)
            {
                var part = string.Join(' ', words, start, length);
                if (MasterText.Code(part) is { Length: >= 4 } code && code.Any(char.IsDigit) && char.IsLetter(code[0]) && items.IndexOfCode(part) is not null)
                    return part;
            }
        }
        return null;
    }

    private static string Without(string text, string code)
    {
        if (MasterText.Code(text) == MasterText.Code(code))
            return "";
        var pattern = string.Join(@"[\s\W_]*", MasterText.Code(code).Select(c => Regex.Escape(c.ToString())));
        return Regex.Replace(text, $@"(?<![\p{{L}}\d]){pattern}(?![\p{{L}}\d])", " ", RegexOptions.IgnoreCase);
    }

    private static string WithoutLegalForm(string name)
    {
        var folded = " " + MasterText.Fold(name).Trim() + " ";
        foreach (var form in LegalForms)
            folded = folded.Replace($" {form} ", " ").Replace($" {form}. ", " ");
        return folded.Trim();
    }

    private static string? Text(ExtractedRow row, string column) =>
        row.Values[column] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
