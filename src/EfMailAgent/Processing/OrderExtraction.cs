using System.Text.Json.Nodes;
using EfMailAgent.Rules;

namespace EfMailAgent.Processing;

/// <summary>
/// Checks an answer in the common order schema and turns it into CSV rows. Lines the model could not interpret become
/// rows of their own, so nothing the customer wrote is lost silently.
/// </summary>
public static partial class OrderExtraction
{
    public const string UncertainPartner = "A partner nem egyértelmű.";
    public const string UncertainItem = "Az AI szerint a tétel bizonytalan.";
    public const string MissingQuantity = "A mennyiség hiányzik.";
    public const string InvalidQuantity = "A mennyiség nem pozitív szám.";
    public const string FractionalQuantity = "A mennyiség nem egész szám.";
    public const string AmbiguousNumber = "A levélben álló szám kétféleképpen olvasható (ezres pont vagy tizedesjel).";
    public const string UnreadLine = "Nem értelmezett sor a levélben.";

    public static ValidationOutcome Validate(JsonObject schema, JsonNode? answer)
    {
        var corrections = answer is JsonObject obj ? Normalize(obj) : [];
        var errors = ResponseValidator.SchemaErrors(schema, answer);
        if (errors.Count > 0)
            return new ValidationOutcome(false, errors, []);

        var root = answer!.AsObject();
        var items = root[OrderSchema.ItemsPath]!.AsArray();
        errors = ResponseValidator.DateErrors(OrderSchema.Items, items);
        if (errors.Count > 0)
            return new ValidationOutcome(false, errors, []);

        var partner = root[OrderSchema.Partner]!.AsObject();
        var rows = items.Select((item, i) => ItemRow(partner, item!.AsObject(), corrections.GetValueOrDefault(i) ?? [])).ToList();
        rows.AddRange(root[OrderSchema.UnreadLines]!.AsArray()
            .Select(line => line!.GetValue<string>().Trim())
            .Where(line => line.Length > 0)
            .Select(line => Row(partner, new JsonObject { ["eredeti_szoveg"] = line }, [UnreadLine])));
        return new ValidationOutcome(true, [], rows);
    }

    private static readonly RuleColumn[] PartnerColumns =
    [
        new("nev", ColumnType.String, false, "", []), new("azonosito_a_levelbol", ColumnType.String, false, "", []),
        new("bizonytalan", ColumnType.Boolean, true, "", []),
    ];

    /// <summary>Repairs the format slips of small models; returns the review reasons per item.</summary>
    private static Dictionary<int, List<string>> Normalize(JsonObject root)
    {
        string[] known = [OrderSchema.Partner, OrderSchema.ItemsPath, OrderSchema.UnreadLines];
        foreach (var key in root.Select(p => p.Key).Except(known).ToList())
            root.Remove(key);
        if (root[OrderSchema.UnreadLines] is null)
            root[OrderSchema.UnreadLines] = new JsonArray();
        if (root[OrderSchema.Partner] is JsonObject partner)
        {
            foreach (var extra in partner.Select(p => p.Key).Except(PartnerColumns.Select(c => c.Name)).ToList())
                partner.Remove(extra);
            foreach (var column in PartnerColumns)
            {
                if (partner.ContainsKey(column.Name))
                    ResponseNormalizer.NormalizeValue(column, partner);
                else if (!column.Required)
                    partner[column.Name] = null;
            }
        }

        var wrapper = new JsonObject { [OrderSchema.ItemsPath] = root[OrderSchema.ItemsPath]?.DeepClone() };
        var reasons = ResponseNormalizer.Normalize(OrderSchema.Items, wrapper);
        if (wrapper[OrderSchema.ItemsPath] is { } items)
            root[OrderSchema.ItemsPath] = items.DeepClone();
        return reasons;
    }

    private static double? Number(JsonNode value) => double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\d.,])[1-9]\d{0,2}(?:[.,]\d{3}|\s000)(?!\d|[.,]\d)")]
    private static partial System.Text.RegularExpressions.Regex ThousandsOrDecimal();

    private static ExtractedRow ItemRow(JsonObject partner, JsonObject item, IReadOnlyList<string> corrections)
    {
        var reasons = new List<string>(corrections);
        if (partner["bizonytalan"]!.GetValue<bool>() || string.IsNullOrWhiteSpace(partner["nev"]?.GetValue<string>()))
            reasons.Add(UncertainPartner);
        if (item["bizonytalan"]!.GetValue<bool>())
            reasons.Add(UncertainItem);
        if (item["mennyiseg"] is not { } quantity)
            reasons.Add(MissingQuantity);
        else if (Number(quantity) is var amount && amount <= 0)
            reasons.Add(InvalidQuantity);
        else if (amount % 1 != 0 && MasterData.OrderMatcher.IsWholeUnit(item["egyseg"]?.GetValue<string>()))
            reasons.Add(FractionalQuantity);
        // "1.000 db" read as 1: the model writes a number, so only the quoted line shows it.
        if (item["eredeti_szoveg"]?.GetValue<string>() is { } line && ThousandsOrDecimal().Matches(line).Select(m => double.Parse((char.IsWhiteSpace(m.Value[^4]) ? m.Value[..^4] : m.Value).Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture))
                .Any(n => n == (item["mennyiseg"] is { } q ? Number(q) : null) || n == (item["egysegar"] is { } p ? Number(p) : null)))
            reasons.Add(AmbiguousNumber);
        return Row(partner, item, reasons);
    }

    private static ExtractedRow Row(JsonObject partner, JsonObject item, IReadOnlyList<string> reasons)
    {
        var values = new JsonObject
        {
            ["partner_nev"] = Copy(partner, "nev"),
            ["partner_kod"] = null,
            ["cikk_megnevezes"] = Copy(item, "cikk_leiras"),
            ["cikkszam"] = null,
            ["mennyiseg"] = Copy(item, "mennyiseg"),
            ["mennyisegi_egyseg"] = Copy(item, "egyseg"),
            ["egysegar"] = Copy(item, "egysegar"),
            ["penznem"] = Copy(item, "penznem"),
            ["kert_szallitasi_datum"] = Copy(item, "szallitasi_datum"),
            ["megjegyzes"] = Copy(item, "megjegyzes"),
            ["eredeti_szoveg"] = Copy(item, "eredeti_szoveg"),
            ["levelbeli_partnerkod"] = Copy(partner, "azonosito_a_levelbol"),
            ["levelbeli_cikkszam"] = Copy(item, "cikkszam_a_levelbol"),
            ["jeloltek"] = null,
            ["ellenorzes_oka"] = reasons.Count > 0 ? string.Join(" ", reasons) : null,
        };
        // Re-parsed, so that every value is backed by a JsonElement (the CSV formatter relies on it).
        return new ExtractedRow(JsonNode.Parse(values.ToJsonString())!.AsObject(), reasons.Count == 0 ? RowStatus.Ok : RowStatus.NeedsReview, reasons);
    }

    private static JsonNode? Copy(JsonObject source, string name) => source[name]?.DeepClone();
}
