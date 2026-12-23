using System.Text;
using System.Text.Json.Nodes;

namespace EfMailAgent.Rules;

/// <summary>
/// The common order schema (shared/order.schema.json) used by rules with "output.kind: order" with every provider. The
/// structure is fixed because the code builds the CSV from it; the field descriptions can be changed in rule.yaml.
/// </summary>
public static class OrderSchema
{
    public const string Partner = "partner";
    public const string ItemsPath = "tetelek";
    public const string UnreadLines = "nem_ertelmezett_sorok";
    public const string EmptyAnswer = """{"partner": {"nev": null, "azonosito_a_levelbol": null, "bizonytalan": true}, "tetelek": [], "nem_ertelmezett_sorok": []}""";

    private const string ItemPrefix = "tetel";
    private static readonly string Text = ReadResource();

    /// <summary>One item as the model returns it (types for the normalizer and the date check).</summary>
    public static readonly RuleOutput Items = new(OutputMode.Append, "", ItemsPath,
    [
        new("eredeti_szoveg", ColumnType.String, true, "", []),
        new("cikk_leiras", ColumnType.String, true, "", []),
        new("cikkszam_a_levelbol", ColumnType.String, false, "", []),
        new("mennyiseg", ColumnType.Number, false, "", []),
        new("egyseg", ColumnType.String, false, "", []),
        new("egysegar", ColumnType.Number, false, "", []),
        new("penznem", ColumnType.String, false, "", []),
        new("szallitasi_datum", ColumnType.Date, false, "", []),
        new("bizonytalan", ColumnType.Boolean, true, "", []),
        new("megjegyzes", ColumnType.String, false, "", []),
    ]);

    /// <summary>The CSV columns. partner_kod and cikkszam are filled by the code from the master data, never by the model.</summary>
    public static readonly IReadOnlyList<RuleColumn> CsvColumns =
    [
        new("partner_nev", ColumnType.String, false, "A partner neve, ahogy a levélben szerepel", []),
        new("partner_kod", ColumnType.String, false, "Partnerkód a partnertörzsből", []),
        new("cikk_megnevezes", ColumnType.String, false, "A termék leírása a levélből", []),
        new("cikkszam", ColumnType.String, false, "Cikkszám a cikktörzsből", []),
        new("mennyiseg", ColumnType.Number, false, "Rendelt mennyiség", []),
        new("mennyisegi_egyseg", ColumnType.String, false, "Mennyiségi egység", []),
        new("egysegar", ColumnType.Number, false, "Egységár, ha a levélben szerepel", []),
        new("penznem", ColumnType.String, false, "Pénznem", []),
        new("kert_szallitasi_datum", ColumnType.Date, false, "Kért szállítási dátum", []),
        new("megjegyzes", ColumnType.String, false, "Megjegyzés", []),
        new("eredeti_szoveg", ColumnType.String, false, "A tétel szövege a levélből", []),
        new("levelbeli_partnerkod", ColumnType.String, false, "A levélben megadott partnerkód", []),
        new("levelbeli_cikkszam", ColumnType.String, false, "A levélben megadott cikkszám", []),
        new("jeloltek", ColumnType.String, false, "Lehetséges cikkszámok, ha a párosítás nem egyértelmű", []),
        new("ellenorzes_oka", ColumnType.String, false, "Miért kell ellenőrizni a sort", []),
    ];

    /// <summary>Keys accepted under output.field_descriptions, e.g. "partner.nev", "tetel.mennyiseg".</summary>
    public static readonly IReadOnlyList<string> FieldKeys = [.. Fields(Load()).Select(f => f.Key)];

    public static JsonObject Build(IReadOnlyDictionary<string, string>? descriptions)
    {
        var schema = Load();
        foreach (var (key, field) in Fields(schema))
        {
            if (descriptions?.GetValueOrDefault(key) is { } text)
                field["description"] = text;
        }
        return schema;
    }

    public static bool IsOrderSchema(JsonObject schema) => schema["properties"]?[ItemsPath] is not null;

    /// <summary>The generated field list of the prompt, from the same descriptions as the schema.</summary>
    public static string BuildFieldList(IReadOnlyDictionary<string, string>? descriptions)
    {
        var fields = Fields(Build(descriptions)).ToList();
        var sb = new StringBuilder();
        sb.Append("## A kinyerendő mezők\n\nA válasz egy JSON objektum, pontosan a következő mezőkkel:\n\n");
        sb.Append($"\"{Partner}\" (a megrendelő):\n");
        Append(Partner + ".");
        sb.Append($"\n\"{ItemsPath}\" (tömb, minden rendelt tétel egy elem; ha nincs tétel, üres tömb):\n");
        Append(ItemPrefix + ".");
        sb.Append('\n');
        Append(UnreadLines);
        return sb.ToString().TrimEnd();

        void Append(string prefix)
        {
            foreach (var (key, field) in fields.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                sb.Append($"- {key[(key.IndexOf('.') + 1)..]} ({TypeName(field["type"])})");
                if (field["description"]?.GetValue<string>() is { Length: > 0 } text)
                    sb.Append($": {text}");
                sb.Append('\n');
            }
        }
    }

    private static IEnumerable<(string Key, JsonObject Field)> Fields(JsonObject schema)
    {
        var root = schema["properties"]!;
        foreach (var (name, field) in root[Partner]!["properties"]!.AsObject())
            yield return ($"{Partner}.{name}", field!.AsObject());
        foreach (var (name, field) in root[ItemsPath]!["items"]!["properties"]!.AsObject())
            yield return ($"{ItemPrefix}.{name}", field!.AsObject());
        yield return (UnreadLines, root[UnreadLines]!.AsObject());
    }

    private static string TypeName(JsonNode? type)
    {
        var names = type is JsonArray list ? list.Select(t => t!.GetValue<string>()).ToList() : [type!.GetValue<string>()];
        var text = names[0] switch
        {
            "number" => "szám",
            "boolean" => "true vagy false",
            "array" => "szövegek tömbje",
            _ => "szöveg",
        };
        return names.Contains("null") ? text + ", ha nincs adat: null" : text;
    }

    private static JsonObject Load() => JsonNode.Parse(Text)!.AsObject();

    private static string ReadResource()
    {
        using var stream = typeof(OrderSchema).Assembly.GetManifestResourceStream("order.schema.json")
            ?? throw new InvalidOperationException("Hiányzik a beépített order.schema.json.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
