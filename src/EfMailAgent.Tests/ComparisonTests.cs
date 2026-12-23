using System.Text.Json.Nodes;
using EfMailAgent.Cli;
using EfMailAgent.Comparison;
using EfMailAgent.Configuration;
using EfMailAgent.Llm;
using Serilog.Events;

namespace EfMailAgent.Tests;

[Collection("Console")]
public class ComparisonTests
{
    private static readonly string Generated = Path.Combine(TestPaths.SamplesRoot, "generated");

    /// <summary>Answers with the expected reading of the letter in the prompt, optionally spoiled.</summary>
    private sealed class KnowingClient(string provider, Action<JsonNode, string>? spoil = null, int failAfter = int.MaxValue) : ILlmClient
    {
        private readonly IReadOnlyList<SampleLetter> _letters = ComparisonRunner.LoadLetters(Generated);
        public int Calls { get; private set; }
        public string Provider => provider;
        public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(new LlmHealth(true, provider, null, [], TimeSpan.Zero));

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            if (++Calls > failAfter)
                throw new LlmTransportException(LlmErrorKind.UsageLimit, "elfogyott a keret");
            // Line ends differ between the file (CRLF on a Windows checkout) and the prompt.
            static string Plain(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var prompt = Plain(request.Messages[^1].Content);
            var letter = _letters.Single(l => l.Mail.Subject == request.Subject && prompt.Contains(Plain(l.Mail.BodyText)[..40]));
            var answer = letter.Expected["elvart"]!.DeepClone();
            spoil?.Invoke(answer, letter.Name);
            return Task.FromResult(new LlmResponse(answer.ToJsonString(), TimeSpan.Zero, request.Model, 1000, 200, CostUsd: 0.001m));
        }
    }

    private static async Task<(int Code, string Out, string Error, string? Html)> Run(Func<EffectiveSettings, ILlmClient> create, string modes, string answer = "igen", string? only = null)
    {
        using var temp = new TempDir();
        SettingsBootstrapper.CopyDirectory(TestPaths.SampleRules, temp.Combine("data", "rules"));
        var (output, error, report) = (new StringWriter(), new StringWriter(), temp.Combine("riport.html"));
        using var context = AgentContextFactory.Create(temp.Combine("data"), error, LogEventLevel.Warning)!;
        var code = await CompareCommand.RunAsync(context, new CompareCommand.CompareOptions(Generated, modes, only, "eloreendeles", report), create, new StringReader(answer), output, error, CancellationToken.None);
        Assert.Empty(Directory.Exists(context.Settings.OutputDir) ? Directory.GetFiles(context.Settings.OutputDir) : []);
        return (code, output.ToString(), error.ToString(), File.Exists(report) ? File.ReadAllText(report) : null);
    }

    [Fact]
    public async Task Perfect_answers_give_a_perfect_report()
    {
        var (code, text, error, html) = await Run(s => new KnowingClient(s.Settings.Llm.Provider), "claude_cli,claude_api");

        Assert.True(code == ExitCodes.Ok, error + text);
        Assert.Contains("40 levél, összesen 80 valódi hívás", text);
        Assert.Contains("FIZETŐS", text);
        Assert.Equal(2, text.Split("Hibátlan levél           40/40 (100,0%)").Length - 1);
        Assert.Equal(2, text.Split("Cikk                     130/130 (100,0%)").Length - 1);
        Assert.Contains("0,0400 USD", text);
        Assert.Contains("az előfizetés keretéből", System.Net.WebUtility.HtmlDecode(html));
        Assert.Equal(2, html!.Split("Nincs eltérés.").Length - 1);
    }

    [Fact]
    public async Task Every_kind_of_error_is_counted_in_its_own_line()
    {
        void Spoil(JsonNode answer, string name)
        {
            var items = answer["tetelek"]!.AsArray();
            switch (name[..2])
            {
                case "14": items[0]!["mennyiseg"] = 2; break; // two dozen read as two
                case "02": items.RemoveAt(1); break;
                case "40": items[0]!["cikk_leiras"] = "Bodri bojlis bot 3,9 m 3,5 lb"; break;
                case "39": items.Add(JsonNode.Parse("""{"eredeti_szoveg":"<b>érdeklődnék</b>","cikk_leiras":"Method kosár 30 g","cikkszam_a_levelbol":null,"mennyiseg":1,"egyseg":"db","egysegar":null,"penznem":null,"szallitasi_datum":null,"bizonytalan":false,"megjegyzes":null}""")); break;
            }
        }
        var (_, text, _, html) = await Run(s => new KnowingClient("claude_cli", Spoil), "claude_cli");

        Assert.Contains("Hibátlan levél           36/40", text);
        Assert.Contains("Cikk                     128/130", text);
        Assert.Contains("Mennyiség                128/130", text);
        Assert.Contains("Rossz cikkszám           1\n", text.ReplaceLineEndings("\n"));
        Assert.Contains("Hiányzó tétel            1\n", text.ReplaceLineEndings("\n"));
        Assert.Contains("Fölösleges tétel         1\n", text.ReplaceLineEndings("\n"));
        Assert.Contains("Észrevétlen hiba         4\n", text.ReplaceLineEndings("\n"));
        Assert.Contains("&lt;b&gt;", html);
        Assert.DoesNotContain("<b>", html);
    }

    [Theory]
    [InlineData("nem")]
    [InlineData("i")]
    [InlineData("")]
    public async Task Without_a_typed_yes_there_is_no_call(string answer)
    {
        var client = new KnowingClient("claude_api");
        var (code, text, _, html) = await Run(_ => client, "claude_api", answer);
        Assert.Equal((ExitCodes.Ok, 0), (code, client.Calls));
        Assert.Contains("nem történt hívás", text);
        Assert.Null(html);
    }

    [Fact]
    public async Task Used_up_quota_stops_the_mode_but_the_report_is_made()
    {
        var (code, _, error, html) = await Run(_ => new KnowingClient("claude_cli", failAfter: 1), "claude_cli", only: "01,02,03");
        Assert.Equal(ExitCodes.ProcessingFailed, code);
        Assert.Contains("elfogyott a keret", error);
        Assert.Contains("1 levél után leállt", html);
        Assert.Contains("nem futott le", html);
    }

    [Fact]
    public async Task Unknown_mode_is_refused() =>
        Assert.Equal(ExitCodes.UsageError, (await Run(_ => new KnowingClient("mock"), "gpt")).Code);
}
