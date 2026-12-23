using System.Text.Json;
using System.Text.RegularExpressions;
using EfMailAgent.Email;
using Json.Schema;

namespace EfMailAgent.Tests.Samples;

/// <summary>Checks samples/generated: the expected results must be valid, consistent with the master data and with the letters.</summary>
public class GeneratedSamplesTests
{
    private static readonly string Root = Path.Combine(TestPaths.SamplesRoot, "generated");
    private static readonly Dictionary<string, string[]> Items = Csv("cikkek.csv");
    private static readonly Dictionary<string, string[]> Partners = Csv("partnerek.csv");

    private static IEnumerable<string> AllNames => Directory.GetFiles(Root, "*.eml").Select(f => Path.GetFileNameWithoutExtension(f)).Order();

    public static TheoryData<string> Names => [.. AllNames];

    private static Dictionary<string, string[]> Csv(string file) =>
        File.ReadAllLines(Path.Combine(Root, "torzs", file)).Skip(1).Select(l => l.Split(';')).ToDictionary(c => c[0], StringComparer.Ordinal);

    private static JsonElement Expected(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, name + ".json"))).RootElement;

    /// <summary>Whitespace and column separators are not significant (HTML tables are converted to text).</summary>
    private static string Squash(string text) => Regex.Replace(text, @"[\s|]+", "");

    [Fact]
    public void Letter_count_and_mix_match_the_specification()
    {
        var mix = AllNames.Select(n => Expected(n).GetProperty("kategoria").GetString()!).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(new Dictionary<string, int>
        {
            ["egyszeru"] = 12, ["folyoszoveg"] = 8, ["elirasos"] = 6, ["tovabbitott"] = 4, ["tablazatos"] = 3,
            ["hianyos"] = 3, ["modositas"] = 2, ["nem_rendeles"] = 1, ["utasitasos"] = 1,
        }.OrderBy(p => p.Key), mix.OrderBy(p => p.Key));
        Assert.Equal(40, Directory.GetFiles(Root, "*.json").Length);
        Assert.InRange(Items.Count, 140, 160);
        Assert.Equal(25, Partners.Count);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Expected_result_matches_the_schema(string name)
    {
        var schema = JsonSchema.FromText(File.ReadAllText(TestPaths.Shared("order.schema.json")), new BuildOptions { SchemaRegistry = new() });

        var result = schema.Evaluate(Expected(name).GetProperty("elvart"), new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.True(result.IsValid, JsonSerializer.Serialize(result));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Expected_codes_exist_and_unclear_items_are_marked_for_review(string name)
    {
        var root = Expected(name);
        var lines = root.GetProperty("elvart").GetProperty("tetelek").EnumerateArray().ToList();
        var matches = root.GetProperty("parositas").GetProperty("tetelek").EnumerateArray().ToList();
        Assert.Equal(lines.Count, matches.Count);

        var partner = root.GetProperty("parositas").GetProperty("partnerkod").GetString();
        Assert.True(partner is null || Partners.ContainsKey(partner), partner);
        Assert.Equal(partner is null, root.GetProperty("parositas").GetProperty("partner_ellenorzendo").GetBoolean());

        foreach (var (line, match) in lines.Zip(matches))
        {
            var code = match.GetProperty("cikkszam").GetString();
            var candidates = match.GetProperty("jeloltek").EnumerateArray().Select(c => c.GetString()!).ToList();
            Assert.True(code is null || Items.ContainsKey(code), code);
            Assert.All(candidates, c => Assert.True(Items.ContainsKey(c), c));
            Assert.NotEqual(1, candidates.Count);
            Assert.True(code is null || candidates.Count == 0);
            var unclear = code is null || line.GetProperty("mennyiseg").ValueKind == JsonValueKind.Null || line.GetProperty("bizonytalan").GetBoolean();
            Assert.Equal(unclear, match.GetProperty("ellenorzendo").GetBoolean());
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Letter_contains_every_expected_item_and_only_example_addresses(string name)
    {
        var path = Path.Combine(Root, name + ".eml");
        var mail = EmailFile.Load(path);
        var body = Squash(mail.BodyText);
        var expected = Expected(name).GetProperty("elvart");

        Assert.NotEmpty(mail.Subject);
        Assert.DoesNotContain('\uFFFD', mail.BodyText);
        Assert.DoesNotContain("{", mail.BodyText);
        foreach (var item in expected.GetProperty("tetelek").EnumerateArray())
        {
            Assert.Contains(Squash(item.GetProperty("eredeti_szoveg").GetString()!), body, StringComparison.Ordinal);
            if (item.GetProperty("cikkszam_a_levelbol").GetString() is { } code)
                Assert.Contains(Squash(code), body, StringComparison.Ordinal);
        }
        if (expected.GetProperty("partner").GetProperty("nev").GetString() is { } partner)
            Assert.Contains(Squash(partner), body, StringComparison.Ordinal);
        Assert.All(Regex.Matches(File.ReadAllText(path), @"[\w.+-]+@[\w.-]+").Select(m => m.Value), a => Assert.EndsWith("@example.com", a));
        Assert.All(Partners.Values, p => Assert.EndsWith("@example.com", p[3]));
    }

    [Fact]
    public void Message_ids_are_unique() =>
        Assert.Equal(40, Directory.GetFiles(Root, "*.eml").Select(f => EmailFile.Load(f).MessageId).Distinct().Count());
}
