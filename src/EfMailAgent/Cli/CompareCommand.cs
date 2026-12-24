using System.CommandLine;
using System.Globalization;
using System.Text;
using EfMailAgent.Comparison;
using EfMailAgent.Configuration;
using EfMailAgent.Output;
using EfMailAgent.Hosting;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.MasterData;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace EfMailAgent.Cli;

/// <summary>
/// compare: letters with a known answer through one or more providers, and a report about accuracy, time and cost. Before
/// real calls it prints how many there will be and waits for a typed "igen"; there is no switch to skip that on purpose.
/// </summary>
public static class CompareCommand
{
    public static void Add(RootCommand root, Option<string?> dataDirOption, TextWriter output, TextWriter error)
    {
        var dir = new Option<string>("--dir") { Description = "A levelek mappája: .eml, mellette azonos nevű .json az elvárt eredménnyel, és torzs\\cikkek.csv, torzs\\partnerek.csv.", HelpName = "mappa", Required = true };
        var modes = new Option<string?>("--modes") { Description = "Vesszővel: local, claude_cli, claude_api, mistral_api, alibaba_api, zai_api, mock. Modell is megadható: claude_cli:claude-sonnet-5-6. Alapból a beállított mód.", HelpName = "módok" };
        var only = new Option<string?>("--only") { Description = "Csak ezek a levelek, a nevük elejével, vesszővel (pl. 01,14,23).", HelpName = "nevek" };
        var ruleId = new Option<string>("--rule") { Description = "A szabály azonosítója (alapból eloreendeles).", HelpName = "szabály", DefaultValueFactory = _ => "eloreendeles" };
        var report = new Option<string?>("--out") { Description = "A riport fájlja (.html). Alapból az adatmappa meresek mappájába kerül.", HelpName = "fájl" };
        var command = new Command("compare", "Összehasonlítás: ismert eredményű leveleket futtat le a kiválasztott módokkal, és riportot készít a pontosságról, az időről és a költségről. A sorba és a CSV-be nem ír.");
        foreach (var option in new Option[] { dir, modes, only, ruleId, report })
            command.Options.Add(option);
        command.SetAction(async (parse, cancellationToken) =>
        {
            using var context = AgentContextFactory.Create(parse.GetValue(dataDirOption), error, LogEventLevel.Warning);
            if (context is null)
                return ExitCodes.ConfigurationError;
            return await RunAsync(context, new CompareOptions(parse.GetValue(dir)!, parse.GetValue(modes), parse.GetValue(only), parse.GetValue(ruleId)!, parse.GetValue(report)),
                s => LlmClientFactory.Create(s), Console.In, output, error, cancellationToken);
        });
        root.Subcommands.Add(command);
    }

    public sealed record CompareOptions(string Dir, string? Modes, string? Only, string RuleId, string? Out);

    public static async Task<int> RunAsync(AgentContext context, CompareOptions options, Func<EffectiveSettings, ILlmClient> createClient, TextReader input, TextWriter output,
        TextWriter error, CancellationToken cancellationToken)
    {
        int Fail(string message)
        {
            error.WriteLine($"Hiba: {message}");
            return ExitCodes.UsageError;
        }

        var folder = Path.GetFullPath(options.Dir);
        if (!Directory.Exists(folder))
            return Fail($"A mappa nem található: {folder}");
        IReadOnlyList<SampleLetter> letters;
        try
        {
            letters = ComparisonRunner.LoadLetters(folder);
        }
        catch (FormatException ex)
        {
            return Fail(ex.Message);
        }
        if (options.Only is not null)
        {
            var names = options.Only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            letters = [.. letters.Where(l => names.Any(n => l.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))];
        }
        if (letters.Count == 0)
            return Fail($"Nincs futtatható levél itt: {folder}");

        // The expected codes belong to the lists next to the letters.
        var store = new MasterDataStore(Path.Combine(folder, "torzs"));
        foreach (var (exists, problem, listFile) in new[] { (store.Items.Exists, store.Items.Error, MasterDataStore.ItemsFile), (store.Partners.Exists, store.Partners.Error, MasterDataStore.PartnersFile) })
        {
            if (!exists || problem is not null)
                return Fail(problem ?? $"Hiányzik a törzsfájl: {Path.Combine(store.Folder, listFile)}");
        }

        var services = new ServiceCollection().AddSingleton(context.LoggerFactory).AddSingleton(typeof(ILogger<>), typeof(Logger<>))
            .AddEfMailAgentCore(context.Settings, startRuleWatcher: false);
        await using var provider = services.BuildServiceProvider();
        var rules = provider.GetRequiredService<RuleRepository>();
        if (rules.Current.FindById(options.RuleId) is not { } rule)
            return Fail($"Nincs ilyen érvényes szabály: '{options.RuleId}'.");
        if (rule.Output.Kind != OutputKind.Order)
            return Fail($"A(z) '{rule.Id}' szabály nem az új rendelési formát használja (output.kind: order), ezért nem mérhető.");

        var runner = new ComparisonRunner(context.Settings, rules, provider.GetRequiredService<JobQueue>(), provider.GetRequiredService<CsvWriter>(), new OrderMatcher(store),
            provider.GetRequiredService<TimeZoneInfo>(), context.LoggerFactory);

        var chosen = new List<(EffectiveSettings Settings, ILlmClient Client)>();
        var llm = context.Settings.Settings.Llm;
        foreach (var text in (options.Modes ?? llm.Provider).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
        {
            var parts = text.Split(':', 2); // a local model name has its own colon: local:qwen3.5:9b
            var name = parts[0] == "local" ? llm.LocalProvider : parts[0];
            if (!LlmProviders.All.Contains(name))
                return Fail($"Ismeretlen mód: '{parts[0]}'. Választható: local, claude_cli, claude_api, mistral_api, alibaba_api, zai_api, mock.");
            var settings = runner.For(name, parts.Length > 1 ? parts[1] : null);
            var client = createClient(settings);
            var health = await client.CheckHealthAsync(cancellationToken);
            if (health.Reachable)
                chosen.Add((settings, client));
            else
                error.WriteLine($"Kimarad: {ComparisonReport.Name(name)}. {health.Error}");
        }
        if (chosen.Count == 0)
            return Fail("Egyik kiválasztott mód sem használható.");

        if (!Confirm(runner, rule, letters, chosen, input, output))
        {
            output.WriteLine("Nem indult el, nem történt hívás.");
            return ExitCodes.Ok;
        }

        var runs = new List<ModeRun>();
        foreach (var (settings, client) in chosen)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            output.WriteLine();
            output.WriteLine($"{ComparisonReport.Name(client.Provider)}, {settings.Settings.Llm.ModelFor(rule.Llm.Model)}");
            var number = 0;
            var run = await runner.RunAsync(rule, settings, client, letters, r => output.WriteLine(string.Create(CultureInfo.GetCultureInfo("hu-HU"),
                $"  {++number,3}/{letters.Count}  {r.Letter.Name,-36} {r.Seconds,7:0.0} mp  {(r.Score is null ? "hiba: " + r.Error : r.Score.Perfect ? "hibátlan" : "eltérés")}")), cancellationToken);
            if (run.Stopped is not null)
                error.WriteLine($"Leállt: {run.Stopped}");
            runs.Add(run);
        }

        var file = Path.GetFullPath(options.Out ?? Path.Combine(context.Settings.DataDirectory.Path, "meresek", $"osszehasonlitas_{DateTime.Now:yyyy-MM-dd_HHmmss}.html"));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, ComparisonReport.Html(runs, letters, folder, DateTime.Now), new UTF8Encoding(true));

        foreach (var run in runs)
        {
            output.WriteLine();
            output.WriteLine(ComparisonReport.Title(run));
            var summary = new ModeSummary(run);
            foreach (var (label, value, _) in ComparisonReport.Lines)
                output.WriteLine($"  {label,-24} {value(summary)}");
        }
        output.WriteLine();
        output.WriteLine($"Riport: {file}");
        return runs.All(r => r.Stopped is null) ? ExitCodes.Ok : ExitCodes.ProcessingFailed;
    }

    private static bool Confirm(ComparisonRunner runner, Rule rule, IReadOnlyList<SampleLetter> letters, IReadOnlyList<(EffectiveSettings Settings, ILlmClient Client)> chosen,
        TextReader input, TextWriter output)
    {
        var real = chosen.Where(c => c.Client.Provider != LlmProviders.Mock).ToList();
        if (real.Count == 0)
            return true;
        output.WriteLine($"{letters.Count} levél, összesen {letters.Count * real.Count} valódi hívás:");
        foreach (var (settings, client) in real)
        {
            var note = client.Provider switch
            {
                LlmProviders.ClaudeCli => "az előfizetés keretéből, a levelek az Anthropichoz kerülnek",
                var p when LlmProviders.PaidApis.Contains(p) => $"FIZETŐS, a levelek ide kerülnek: {(p == LlmProviders.ClaudeApi ? "Anthropic" : LlmProviders.CloudName(p))}, " + (runner.EstimateCost(rule, settings, letters) is { } cost
                    ? $"becsült költség nagyságrendileg {cost.ToString("0.000", CultureInfo.GetCultureInfo("hu-HU"))} USD" : "a modell ára nincs beállítva, a költség nem becsülhető"),
                _ => "ezen a gépen fut",
            };
            output.WriteLine($"  {ComparisonReport.Name(client.Provider)}, {settings.Settings.Llm.ModelFor(rule.Llm.Model)}: {letters.Count} hívás, {note}");
        }
        output.WriteLine("Hibás formájú válasznál levelenként még egy javító hívás jöhet.");
        output.Write("Indulhat? Írd be, hogy igen: ");
        var answer = input.ReadLine()?.Trim();
        output.WriteLine();
        return string.Equals(answer, "igen", StringComparison.OrdinalIgnoreCase);
    }
}
