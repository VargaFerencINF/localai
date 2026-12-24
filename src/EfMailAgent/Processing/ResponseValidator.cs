using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EfMailAgent.Rules;
using Json.Schema;

namespace EfMailAgent.Processing;

public static class RowStatus
{
    public const string Ok = "ok";
    public const string NeedsReview = "ellenorzendo";
}

public sealed record ExtractedRow(JsonObject Values, string Status, IReadOnlyList<string> ReviewReasons)
{
    /// <summary>The same row marked for review, with the reason also in the CSV column if the rule has one.</summary>
    public ExtractedRow WithReason(string reason)
    {
        var values = JsonNode.Parse(Values.ToJsonString())!.AsObject();
        string[] reasons = [.. ReviewReasons, reason];
        if (values.ContainsKey("ellenorzes_oka"))
            values["ellenorzes_oka"] = string.Join(" ", reasons);
        return new ExtractedRow(JsonNode.Parse(values.ToJsonString())!.AsObject(), RowStatus.NeedsReview, reasons);
    }
}

public sealed record ValidationOutcome(bool IsValid, IReadOnlyList<string> Errors, IReadOnlyList<ExtractedRow> Rows)
{
    public static ValidationOutcome Invalid(params string[] errors) => new(false, errors, []);
}

/// <summary>
/// Parses the model output, repairs format slips (<see cref="ResponseNormalizer"/>), validates it against the rule's JSON
/// Schema (JsonSchema.Net) plus checks the schema cannot express (real calendar dates), and assigns row statuses
/// (CLAUDE.md section 8).
/// </summary>
public static partial class ResponseValidator
{
    public const string ConfidenceColumn = "bizonyossag";
    public const string LowConfidence = "alacsony";

    private static readonly HashSet<string> AggregateKeywords = ["properties", "items", "prefixItems", "allOf", "anyOf", "oneOf", "$ref"];

    [GeneratedRegex(@"^\s*```(?:json)?\s*\n(?<json>.*)\n\s*```\s*$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeFence();

    public static ValidationOutcome Validate(Rule rule, string content) => Validate(rule.Output, RuleSchemaBuilder.Build(rule), content);

    public static ValidationOutcome Validate(RuleOutput output, JsonObject schemaNode, string content)
    {
        JsonNode? parsed;
        try
        {
            parsed = Parse(content);
        }
        catch (JsonException ex)
        {
            return ValidationOutcome.Invalid($"A válasz nem érvényes JSON (hiba a(z) {ex.LineNumber + 1}. sorban).");
        }

        try
        {
            // The parser reads objects lazily; a field given twice only shows up when the object is opened.
            Open(parsed);
        }
        catch (ArgumentException ex)
        {
            return ValidationOutcome.Invalid($"A válasz egy mezőt kétszer tartalmaz: {ex.Message}");
        }

        if (output.Kind == OutputKind.Order)
            return OrderExtraction.Validate(schemaNode, parsed);

        // Repairable format slips (numbers as text, Hungarian dates, missing optional fields...) are fixed first;
        // an unreadable optional value is emptied and its row marked for review instead of failing the whole email.
        var corrections = ResponseNormalizer.Normalize(output, parsed);
        var errors = SchemaErrors(schemaNode, parsed);
        if (errors.Count > 0)
            return new ValidationOutcome(false, errors, []);

        // Re-parsed, so that every value is backed by a JsonElement (the CSV formatter relies on it).
        var rowsNode = JsonNode.Parse(parsed!.ToJsonString())!.AsObject()[output.RowsPath]!.AsArray();
        errors = DateErrors(output, rowsNode);
        if (errors.Count > 0)
            return new ValidationOutcome(false, errors, []);

        var rows = rowsNode.Select((r, i) => ClassifyRow(output, r!.AsObject(), corrections.GetValueOrDefault(i))).ToArray();
        return new ValidationOutcome(true, [], rows);
    }

    private static void Open(JsonNode? node)
    {
        foreach (var child in node is JsonObject o ? o.Select(p => p.Value) : node is JsonArray a ? a : Enumerable.Empty<JsonNode?>())
            Open(child);
    }

    /// <summary>Some models wrap JSON in a Markdown code fence despite the instructions; that is harmless to unwrap.</summary>
    private static JsonNode? Parse(string content)
    {
        var text = content.Trim();
        var fence = CodeFence().Match(text);
        return JsonNode.Parse(fence.Success ? fence.Groups["json"].Value : text);
    }

    internal static IReadOnlyList<string> SchemaErrors(JsonObject schemaNode, JsonNode? value)
    {
        using var document = JsonDocument.Parse(value?.ToJsonString() ?? "null");
        var schema = JsonSchema.FromText(schemaNode.ToJsonString(), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        var result = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (result.IsValid)
            return [];

        var all = (result.Details ?? [])
            .Where(d => d.Errors is not null)
            .SelectMany(d => d.Errors!.Select(e => (Location: Location(d.InstanceLocation.ToString()), Keyword: e.Key, Message: e.Value)))
            .ToList();
        // "properties"/"items" only say that something below failed; the specific errors are more useful for the repair call.
        var specific = all.Where(e => !AggregateKeywords.Contains(e.Keyword)).ToList();
        var errors = (specific.Count > 0 ? specific : all).Select(e => $"{e.Location}: {InHungarian(e.Keyword, e.Message)}").Distinct().ToArray();
        return errors.Length > 0 ? errors : ["A válasz nem felel meg a sémának."];
    }

    private static string InHungarian(string keyword, string message)
    {
        var quoted = string.Join(", ", Regex.Matches(message, "\"([^\"]+)\"").Select(m => m.Groups[1].Value));
        return keyword switch
        {
            "required" => $"hiányzó mező: {quoted}",
            "type" => $"nem megfelelő típusú érték ({quoted})",
            "enum" or "const" => "nem megengedett érték",
            "additionalProperties" or "" => "ismeretlen mező",
            _ => $"nem felel meg a szabálynak ({keyword})",
        };
    }

    /// <summary>Checks beyond JSON Schema: dates must be real calendar dates in yyyy-MM-dd form.</summary>
    internal static IReadOnlyList<string> DateErrors(RuleOutput output, JsonArray rows)
    {
        var errors = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            foreach (var column in output.Columns.Where(c => c.Type == ColumnType.Date))
            {
                if (rows[i]!.AsObject()[column.Name] is JsonValue value && value.TryGetValue<string>(out var date)
                    && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    errors.Add($"/{output.RowsPath}/{i}/{column.Name}: \"{date}\" nem érvényes ÉÉÉÉ-HH-NN dátum");
                }
            }
        }
        return errors;
    }

    /// <summary>ellenorzendo if an enum column named "bizonyossag" says "alacsony" or a required column is empty.</summary>
    public static ExtractedRow ClassifyRow(RuleOutput output, JsonObject row, IReadOnlyList<string>? corrections = null)
    {
        var reasons = new List<string>(corrections ?? []);
        foreach (var column in output.Columns)
        {
            var value = row[column.Name];
            if (column.Required && IsEmpty(value))
                reasons.Add($"A kötelező '{column.Name}' mező üres.");

            if (column.Type == ColumnType.Enum
                && string.Equals(column.Name, ConfidenceColumn, StringComparison.Ordinal)
                && value is JsonValue v && v.TryGetValue<string>(out var confidence)
                && string.Equals(confidence, LowConfidence, StringComparison.Ordinal))
            {
                reasons.Add("Alacsony bizonyosság.");
            }
        }
        return new ExtractedRow((JsonObject)row.DeepClone(), reasons.Count == 0 ? RowStatus.Ok : RowStatus.NeedsReview, reasons);
    }

    private static bool IsEmpty(JsonNode? value) =>
        value is null || (value is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s));

    private static string Location(string pointer) => string.IsNullOrEmpty(pointer) ? "(gyökér)" : pointer;
}
