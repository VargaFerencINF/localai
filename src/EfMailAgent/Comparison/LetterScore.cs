using System.Text.Json.Nodes;
using EfMailAgent.MasterData;
using EfMailAgent.Processing;

namespace EfMailAgent.Comparison;

public enum ItemResult { Right, LeftForReview, Wrong, Missing, Extra }

/// <summary>One item of a letter: what was expected and what came out. Silent: something is wrong although the row says "ok".</summary>
public sealed record ItemScore(string Text, ItemResult Item, bool QuantityRight, string? ExpectedCode, string? ActualCode, double? ExpectedQuantity,
    double? ActualQuantity, bool Silent, bool NeedlessReview);

public sealed record LetterScore(IReadOnlyList<ItemScore> Items, ItemResult? Partner, string? ExpectedPartner, string? ActualPartner)
{
    /// <summary>Partner, every code and every quantity as expected, nothing missing, nothing extra.</summary>
    public bool Perfect => Partner is null or ItemResult.Right && Items.All(i => i.Item == ItemResult.Right && i.QuantityRight);

    /// <summary>Expected answer next to the letter (samples/generated/*.json) against the rows that would get into the CSV.</summary>
    public static LetterScore Compare(JsonNode expected, IReadOnlyList<ExtractedRow> rows)
    {
        var items = expected["elvart"]!["tetelek"]!.AsArray();
        var codes = expected["parositas"]!["tetelek"]!.AsArray();
        var wantedPartner = Text(expected["parositas"]!["partnerkod"]);
        var partnerReview = expected["parositas"]!["partner_ellenorzendo"]?.GetValue<bool>() ?? false;

        // Lines the model could not read have no item description; they are neither right nor wrong items.
        var actual = rows.Where(r => Text(r.Values["cikk_megnevezes"]) is not null).ToList();
        var actualPartner = rows.Count == 0 ? null : Text(rows[0].Values["partner_kod"]);
        ItemResult? partner = rows.Count == 0 ? null : Judge(wantedPartner, actualPartner);

        var scores = new List<ItemScore>();
        var pairs = Pair(items, codes, actual);
        for (var i = 0; i < items.Count; i++)
        {
            var (text, code, quantity) = (Text(items[i]!["eredeti_szoveg"]) ?? "", Text(codes[i]!["cikkszam"]), Number(items[i]!["mennyiseg"]));
            if (!pairs.TryGetValue(i, out var index))
            {
                scores.Add(new ItemScore(text, ItemResult.Missing, false, code, null, quantity, null, true, false));
                continue;
            }
            var row = actual[index];
            var (gotCode, gotQuantity) = (Text(row.Values["cikkszam"]), Number(row.Values["mennyiseg"]));
            var result = Judge(code, gotCode);
            var quantityRight = quantity == gotQuantity;
            var review = row.Status == RowStatus.NeedsReview;
            var expectReview = partnerReview || (codes[i]!["ellenorzendo"]?.GetValue<bool>() ?? false) || quantity is null || (items[i]!["bizonytalan"]?.GetValue<bool>() ?? false);
            var right = result == ItemResult.Right && quantityRight && partner == ItemResult.Right;
            scores.Add(new ItemScore(text, result, quantityRight, code, gotCode, quantity, gotQuantity, !right && !review, right && review && !expectReview));
        }
        for (var i = 0; i < actual.Count; i++)
        {
            if (pairs.ContainsValue(i))
                continue;
            var row = actual[i];
            scores.Add(new ItemScore(Text(row.Values["eredeti_szoveg"]) ?? Text(row.Values["cikk_megnevezes"])!, ItemResult.Extra, false, null, Text(row.Values["cikkszam"]), null,
                Number(row.Values["mennyiseg"]), row.Status == RowStatus.Ok, false));
        }
        return new LetterScore(scores, partner, wantedPartner, actualPartner);
    }

    private static ItemResult Judge(string? wanted, string? actual) =>
        wanted == actual ? ItemResult.Right : actual is null ? ItemResult.LeftForReview : ItemResult.Wrong;

    /// <summary>
    /// Which row belongs to which expected item: mostly by the wording, so that a wrong code or quantity still meets its
    /// own item and counts as an error there. Best pairs first.
    /// </summary>
    private static Dictionary<int, int> Pair(JsonArray items, JsonArray codes, List<ExtractedRow> rows)
    {
        var candidates = new List<(double Score, int Item, int Row)>();
        for (var i = 0; i < items.Count; i++)
        {
            for (var r = 0; r < rows.Count; r++)
            {
                var values = rows[r].Values;
                var wording = Similarity(Text(items[i]!["eredeti_szoveg"]), Text(values["eredeti_szoveg"])) + Similarity(Text(items[i]!["cikk_leiras"]), Text(values["cikk_megnevezes"]));
                var sameCode = Text(codes[i]!["cikkszam"]) is { } code && code == Text(values["cikkszam"]);
                if (wording < 0.4 && !sameCode)
                    continue;
                var sameQuantity = Number(items[i]!["mennyiseg"]) == Number(values["mennyiseg"]);
                candidates.Add((3 * wording + (sameCode ? 2 : 0) + (sameQuantity ? 0.5 : 0) - 0.01 * Math.Abs(i - r), i, r));
            }
        }
        var pairs = new Dictionary<int, int>();
        foreach (var (_, item, row) in candidates.OrderByDescending(c => c.Score))
        {
            if (!pairs.ContainsKey(item) && !pairs.ContainsValue(row))
                pairs[item] = row;
        }
        return pairs;
    }

    /// <summary>Share of common words and numbers, 0..1.</summary>
    private static double Similarity(string? a, string? b)
    {
        var (x, y) = (Words(a), Words(b));
        return x.Count == 0 || y.Count == 0 ? 0 : 2.0 * x.Intersect(y).Count() / (x.Count + y.Count);
    }

    private static HashSet<string> Words(string? text) =>
        [.. System.Text.RegularExpressions.Regex.Matches(MasterText.Fold(text ?? ""), @"\d+|\p{L}+").Select(m => m.Value)];

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static double? Number(JsonNode? node) => node is JsonValue value ? value.TryGetValue<double>(out var d) ? d : value.TryGetValue<int>(out var i) ? i : null : null;
}
