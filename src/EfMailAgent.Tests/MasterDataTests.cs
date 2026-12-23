using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.MasterData;
using EfMailAgent.Email;
using EfMailAgent.Tests.Fakes;

namespace EfMailAgent.Tests;

public class MasterDataTests
{
    private static readonly string Generated = Path.Combine(TestPaths.SamplesRoot, "generated");
    private static readonly MasterDataStore Store = new(Path.Combine(Generated, "torzs"));

    private static ItemMatch Find(string description, string? code = null) => OrderMatcher.FindItem(Store.Items, description, code, description);

    public static TheoryData<string> Names => [.. Directory.GetFiles(Generated, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    /// <summary>With a perfect reading of the letter every code must be the expected one, or empty where the letter is ambiguous.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void Sample_letters_get_the_expected_codes(string name)
    {
        var sample = JsonNode.Parse(File.ReadAllText(Path.Combine(Generated, name + ".json")))!;
        var mail = EmailFile.Load(Path.Combine(Generated, name + ".eml"));
        var partner = sample["elvart"]!["partner"]!;
        var foundPartner = OrderMatcher.FindPartner(Store.Partners, partner["nev"]?.GetValue<string>(), partner["azonosito_a_levelbol"]?.GetValue<string>(), mail.From);
        Assert.Equal(sample["parositas"]!["partnerkod"]?.GetValue<string>(), foundPartner.Code);

        foreach (var (item, wanted) in sample["elvart"]!["tetelek"]!.AsArray().Zip(sample["parositas"]!["tetelek"]!.AsArray()))
        {
            var match = OrderMatcher.FindItem(Store.Items, item!["cikk_leiras"]!.GetValue<string>(), item["cikkszam_a_levelbol"]?.GetValue<string>(), item["eredeti_szoveg"]!.GetValue<string>());
            Assert.Equal(wanted!["cikkszam"]?.GetValue<string>(), match.Code);
            Assert.Equal(match.Code is null, match.Reason is not null);
            foreach (var candidate in wanted["jeloltek"]?.AsArray() ?? [])
                Assert.Contains(match.Candidates, c => c.StartsWith(candidate!.GetValue<string>() + " ", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("karfa nélküli zöld horgászszék", "SZ-N-Z")]
    [InlineData("feeder bot 360 cm 80 grammos", "NF-360-80")]
    [InlineData("NF 360 80", "NF-360-80")]
    [InlineData("Monofil zsinór, 0,22 átmérő, 150 m", "KM-022-150")]
    [InlineData("method kosár 30g", "MK-30")]
    [InlineData("karfa zöld szék", null)] // "nélküli" is not said
    [InlineData("Shimano method feeder bot 3,6 m 60 g", null)] // a brand we do not have
    [InlineData("szakállas horog 12", null)]
    [InlineData("feeder horog 13-as", null)]
    [InlineData("fonott zsinór 0,18 300 m", null)]
    [InlineData("zsinór 300 m", null)]
    public void Only_a_clear_match_gets_a_code(string text, string? code) => Assert.Equal(code, Find(text).Code);

    [Fact]
    public void Code_that_does_not_fit_the_description_or_is_unknown_needs_review()
    {
        Assert.Equal(OrderMatcher.CodeContradicts, Find("karfás szék", "HF-12").Reason);
        Assert.Equal(OrderMatcher.CodeUnknown, Find("feeder horog 12-es", "HF-99").Reason);
        Assert.Equal("HF-12", Find("feeder horog 12-es", "hf 12").Code);
    }

    [Fact]
    public void Partner_with_a_foreign_address_or_unknown_name_needs_review()
    {
        Assert.Equal("P-001", OrderMatcher.FindPartner(Store.Partners, "Három Kárász Horgászbolt", null, null).Code);
        Assert.Equal(OrderMatcher.PartnerContradicts, OrderMatcher.FindPartner(Store.Partners, "Három Kárász Horgászbolt Kft.", null, "X <partner02@example.com>").Reason);
        Assert.Null(OrderMatcher.FindPartner(Store.Partners, "Vörös Pikkely Kft.", null, null).Code);
        Assert.Null(OrderMatcher.FindPartner(Store.Partners, "Teljesen Más Bt.", null, "partner01@example.com").Code);
    }

    [Theory]
    [InlineData("cikkszám;megnevezés\nA-1;Cső\n", null)]
    [InlineData("Cikkszám,Név\r\n\"A-1\",\"Cső, \"\"nagy\"\"\"\r\n", null)]
    [InlineData("valami;más\n1;2\n", "nincs kód")]
    [InlineData("cikkszam;megnevezes\nA-1;x\na1;y\n", "már szerepel")]
    [InlineData("cikkszam;megnevezes\nA-1;\n", "hiányzik")]
    [InlineData("cikkszam;megnevezes\n", "csak fejléc")]
    public void File_is_checked_before_it_replaces_the_old_one(string content, string? error)
    {
        using var temp = new TempDir();
        var store = new MasterDataStore(temp.Path);
        Assert.False(store.Items.Exists);
        var latin2 = CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes(content);

        var result = store.Replace(MasterDataStore.ItemsFile, latin2);

        if (error is null)
        {
            Assert.Null(result);
            Assert.StartsWith("Cső", Assert.Single(store.Items.Rows).Name);
        }
        else
        {
            Assert.Contains(error, result);
            Assert.False(store.Items.Exists);
        }
        Assert.NotNull(store.Replace("../x.csv", latin2));
    }

    [Fact]
    public void Broken_file_is_reported_in_the_rows()
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Path, "cikkek.csv"), "semmi");
        Assert.NotNull(new MasterDataStore(temp.Path).Items.Error);
    }

    [Fact]
    public void Twenty_thousand_items_are_searched_quickly()
    {
        var index = new NameIndex(Enumerable.Range(0, 20_000).Select(i => $"{Store.Items.Rows[i % Store.Items.Rows.Count].Name} sorozat{i}"));
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            index.Find("feeder bot 3,6 m 80 g");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), stopwatch.Elapsed.ToString());
    }
}
