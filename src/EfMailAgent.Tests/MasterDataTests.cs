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

    [Theory]
    [InlineData("Balázs Kft.", "Balaton Kft.")]
    [InlineData("Szabó Kft.", "Szabados Kft.")]
    [InlineData("Balin Kft.", "Bálint Kft.")]
    [InlineData("Azur Kft.", "Amur Kft.")]
    [InlineData("Nagyné Kft.", "Nagy Kft.")]
    [InlineData("B-Hal Kft.", "A-Hal Kft.")]
    [InlineData("Horgász Kft.", "Horgász 2000 Kft.")]
    [InlineData("Halker Kft.", "Halker M Kft.")]
    [InlineData("Marton Horgász Kft.", "Martin Horgász Kft.")]
    public void Similar_partner_name_from_an_unknown_address_needs_review(string written, string known)
    {
        var partners = new MasterList<MasterPartner>([new("Q1", known, "q1@example.com")], p => p.Code, p => MasterText.WithoutLegalForm(p.Name), null, DateTimeOffset.UnixEpoch);
        Assert.Null(OrderMatcher.FindPartner(partners, written, null, "X <idegen@example.com>").Code);
        Assert.Equal("Q1", OrderMatcher.FindPartner(partners, known.ToUpperInvariant().Replace("-", " "), null, null).Code);
    }

    [Theory]
    [InlineData("harcsahorog 4-es")]
    [InlineData("süllőhorog 4-es")]
    [InlineData("pelletkosár 60 g")]
    [InlineData("gumizsinór 0,16 mm 300 m")]
    [InlineData("multiorsó 6000")]
    [InlineData("harcsaorsó 8000")]
    public void Compound_with_an_unknown_first_half_is_another_item(string text) => Assert.Null(Find(text, null).Code);

    [Theory]
    [InlineData("feeder bot 3,6 m 80 g-os", "NF-360-80")]
    [InlineData("feeder bot 3,6 m 80 g 2 részes", "NF-360-80")]
    [InlineData("gömbólom 20 g-os", "OG-20")]
    [InlineData("gömb ólom 20 g", "OG-20")]
    [InlineData("etetőanyag eper 1 kg-os", "EA-EPR-1")]
    [InlineData("epres etetőanyag 1 kg", "EA-EPR-1")]
    [InlineData("bojlis bot 3,6 m 3 lb-s", "BB-360-30")]
    [InlineData("horog szakáll nélkül 12-es", "HS-12")]
    [InlineData("horgászszék karfa nélkül zöld", "SZ-N-Z")]
    [InlineData("gyors kapocs M", "GK-M")]
    [InlineData("fej lámpa 200 lumen", "FL-200")]
    [InlineData("merítő fej 50 cm", "ME-50")]
    [InlineData("teleszkópos horgászbot 4 m", "TB-400")]
    [InlineData("hátsó fékes orsó 4000", "TO-4000")]
    [InlineData("első fékes orsó 2500", "VO-2500")]
    [InlineData("gumi ütköző M", "GU-M")]
    [InlineData("feederhorog 12-es", "HF-12")]
    public void Usual_spellings_find_the_item(string text, string code) => Assert.Equal(code, Find(text, null).Code);

    [Theory]
    [InlineData("feeder orsó 4000", "NO-4000")]
    [InlineData("bojlis orsó 6000", "NO-6000")]
    [InlineData("pergető zsinór 0,10 zöld", "VF-010-Z")]
    [InlineData("bojlis horog 4-es", "HP-04")]
    [InlineData("feeder zsinór 0,22 300 m", "KM-022-300")]
    [InlineData("horgász lámpa", "FL-200")]
    [InlineData("zsinór 0,22", "FE-022")]
    [InlineData("előke 0,22", "FE-022")]
    [InlineData("etető", "EA-EPR-1")]
    [InlineData("feeder bot 3,6 m 80 g 2 részes", "NF-360-80")]
    public void Loose_description_does_not_contradict_the_code(string text, string code) => Assert.Equal(code, Find(text, code).Code);

    [Theory]
    [InlineData("horog", "HF 12, 12 csomag", 12, "HF 12")]
    [InlineData("bot", "NF 360 80, 80 db", 80, "NF 360 80")]
    public void Number_written_twice_is_code_and_quantity(string text, string line, double quantity, string code) =>
        Assert.Equal(Store.Items.Rows[Store.Items.IndexOfCode(code)!.Value].Code, OrderMatcher.FindItem(Store.Items, text, null, line, quantity).Code);

    [Theory]
    [InlineData("merítő 2 m", null, "X1;Merítőnyél 2 m|X2;Merítőfej 50 cm")]
    [InlineData("bojli 20 mm", null, "X1;Bojlifúró 20 mm|X2;Bojli 16 mm")]
    [InlineData("feederszék", null, "X1;Feeder orsó 4000|X2;Horog 8")]
    [InlineData("zsinórvágó", null, "X1;Zsinór 0,20 mm|X2;Horog 8")]
    [InlineData("Tavi feeder rúd 3,6 m", "X1", "X1;Tavi feeder rúd 3,6 m|X2;Tavi feederrúd állvány 3,6 m")]
    [InlineData("Fonott előke zsinór 0,16", "X1", "X1;Fonott előke zsinór 0,16|X2;Előkezsinór 0,20")]
    [InlineData("wobbler 7 cm zöld", null, "X1;Wobbler 7 cm Gold|X2;Wobbler 7 cm piros")]
    [InlineData("sátor barna", null, "X1;Sátor Barra|X2;Horog 8")]
    [InlineData("előkötött horog 10-es", null, "X1;Előkötött horog 4-es 10 cm|X2;Előkötött horog 8-as 15 cm")]
    [InlineData("360-as feeder bot 80 g", "X1", "X1;Feeder bot 3,6 m 80 g|X2;Feeder bot 3,9 m 80 g")]
    [InlineData("monofil zsinór 25-ös", "X1", "X1;Monofil zsinór 0,25 mm|X2;Monofil zsinór 0,30 mm")]
    [InlineData("fonott zsinór 1 000 m", "X1", "X1;Fonott zsinór 1000 m|X2;Fonott zsinór 300 m")]
    [InlineData("fonott zsinór 1.000 m", "X1", "X1;Fonott zsinór 1000 m|X2;Fonott zsinór 300 m")]
    [InlineData("zsinór 300/0,25", "X1", "X1;Zsinór 0,25 mm 300 m|X2;Zsinór 0,25 mm 150 m")]
    [InlineData("hűtőtáska 30 l", "X1", "X1;Hűtőtáska 30 literes|X2;Hűtőtáska 20 literes")]
    [InlineData("etetőanyag fél kilós", "X2", "X1;Etetőanyag 250 g|X2;Etetőanyag 500 g|X3;Etetőanyag 1 kg")]
    [InlineData("etetőanyag 25 dekás", "X1", "X1;Etetőanyag 250 g|X2;Etetőanyag 500 g|X3;Etetőanyag 1 kg")]
    [InlineData("etetőanyag egy kilós", "X3", "X1;Etetőanyag 250 g|X2;Etetőanyag 500 g|X3;Etetőanyag 1 kg")]
    [InlineData("horog hármas", "X1", "X1;Horog 3|X2;Horog 14")]
    [InlineData("horog tizennégyes", "X2", "X1;Horog 3|X2;Horog 14")]
    public void Only_the_described_item_is_accepted(string text, string? code, string list) =>
        Assert.Equal(code, OrderMatcher.FindItem(Items(list.Split('|')), text, null, text).Code);

    [Theory]
    [InlineData("zöld karfás horgászszéket", null, "SZ-K-Z")]
    [InlineData("karfás szék zöld", null, "SZ-K-Z")]
    [InlineData("monofil zsinór 0,25 300 m 6,5 kg", "KM-025-300", "KM-025-300")]
    [InlineData("wafter 8 mm fehér 15 g", "WP-08-F", "WP-08-F")]
    [InlineData("monofil zsinór 0,25 150 m", "KM-025-300", null)]
    [InlineData("merítő 2 m", null, null)]
    public void Extra_words_and_numbers(string text, string? written, string? code) => Assert.Equal(code, Find(text, written).Code);

    [Fact]
    public void Two_codes_in_a_line_need_a_decision()
    {
        var match = OrderMatcher.FindItem(Store.Items, "Method kosár", null, "MK-30 helyett MK-40 Method kosár, 2 db", 2);
        Assert.Equal((null, OrderMatcher.SeveralCodes, 2), (match.Code, match.Reason, match.Candidates.Count));
    }

    private static MasterList<MasterItem> Items(params string[] rows) =>
        new([.. rows.Select(r => r.Split(';')).Select(r => new MasterItem(r[0], r[1], r.ElementAtOrDefault(2)))], i => i.Code, i => i.Name, null, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("Nagy Kft.")]
    [InlineData("Tisza Horgászbolt")]
    [InlineData("Arany Kft.")]
    [InlineData("Zsinór Bt.")]
    [InlineData("Három Kárász Horgászbolt Bt.")] // another legal form
    public void Part_of_a_partner_name_is_not_enough(string name)
    {
        Assert.Null(OrderMatcher.FindPartner(Store.Partners, name, null, "X <ismeretlen@example.com>").Code);
        Assert.Null(OrderMatcher.FindPartner(Store.Partners, name, null, null).Code);
    }

    [Fact]
    public void Partner_code_needs_the_name_or_the_address_too()
    {
        Assert.Equal(OrderMatcher.PartnerContradicts, OrderMatcher.FindPartner(Store.Partners, "Teljesen Más Bolt Kft.", "P-005", "X <ismeretlen@example.com>").Reason);
        Assert.Equal("P-005", OrderMatcher.FindPartner(Store.Partners, "Zsinór és Horog", "P-005", null).Code);
        Assert.Equal("P-015", OrderMatcher.FindPartner(Store.Partners, "Nagyhalas", null, Store.Partners.Rows.Single(p => p.Code == "P-015").Email).Code);
    }

    [Theory]
    [InlineData("fonott zsinór 0,10 mm sárga", "VF-010-Z")]
    [InlineData("bojli ananász 20 mm", "BJ-TIN-20")]
    [InlineData("horgászszék karfa nélküli zöld", "SZ-K-Z")]
    [InlineData("karfás zöld horgászszék", "SZ-N-Z")]
    [InlineData("feeder horog 10-es", "HP-10")]
    public void Description_of_another_item_contradicts_the_code(string text, string code) => Assert.Equal(OrderMatcher.CodeContradicts, Find(text, code).Reason);

    [Theory]
    [InlineData("horog 6-os", null)]
    [InlineData("horog 10-es", "X1")]
    [InlineData("horog 1-es", null)]
    [InlineData("horog 1/0", "X3")]
    [InlineData("orsó", null)]
    public void Pack_counts_sizes_and_first_halves_of_compounds_do_not_count(string text, string? code) =>
        Assert.Equal(code, OrderMatcher.FindItem(Items("X1;Horog 10-es 10 db/csomag", "X2;Horog 8-as 6 db/csomag", "X3;Horog méret 1/0", "X4;Orsótartó táska"), text, null, text).Code);

    [Fact]
    public void Rod_is_not_a_rod_bag() => Assert.Null(Find("bot 130 cm zöld").Code);

    [Theory]
    [InlineData("monofil zsinór 0,25", "KM-025 150 tekercs kellene", 150)]
    [InlineData("feeder bot", "NF-360, 80 db", 80)]
    public void Quantity_after_a_code_is_not_part_of_it(string text, string original, double quantity) =>
        Assert.Null(OrderMatcher.FindItem(Store.Items, text, null, original, quantity).Code);

    [Fact]
    public void Codes_that_differ_in_punctuation_are_different()
    {
        var items = Items("A-1/12;Cső", "A-11/2;Rúd", "B-200;Lap");
        Assert.Equal(0, items.IndexOfCode("a-1/12"));
        Assert.Null(items.IndexOfCode("A112")); // could be both
        Assert.Equal(2, items.IndexOfCode("b200"));
        Assert.Null(items.IndexOfCode("B-20/0"));
    }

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
    [InlineData("cikkszam;megnevezes\nA-1;x\na-1;y\n", "már szerepel")]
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
