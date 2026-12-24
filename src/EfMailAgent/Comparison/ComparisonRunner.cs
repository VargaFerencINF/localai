using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Output;
using EfMailAgent.Email;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.MasterData;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using Microsoft.Extensions.Logging;

namespace EfMailAgent.Comparison;

public sealed record SampleLetter(string Name, string Category, EmailFileContent Mail, JsonNode Expected)
{
    public int ItemCount => Expected["elvart"]!["tetelek"]!.AsArray().Count;
}

/// <summary>Score is null when there was no usable answer; Error then says why.</summary>
public sealed record LetterRun(SampleLetter Letter, LetterScore? Score, string? Error, double Seconds, LlmUsage? Usage, bool Repaired);

/// <summary>Stopped: why the rest of the letters did not run (usage limit, sign-in, cancelled).</summary>
public sealed record ModeRun(string Provider, string Model, IReadOnlyList<LetterRun> Letters, string? Stopped);

/// <summary>
/// Runs letters with a known answer through the real processing (prompt, model, repair, matching) for each chosen
/// provider. Nothing gets into the queue or the CSV; tokens and cost are logged like any other call.
/// </summary>
public sealed class ComparisonRunner(EffectiveSettings settings, RuleRepository rules, JobQueue queue, CsvWriter csv, OrderMatcher matcher,
    TimeZoneInfo timeZone, ILoggerFactory loggers)
{
    public static IReadOnlyList<SampleLetter> LoadLetters(string folder)
    {
        var letters = new List<SampleLetter>();
        foreach (var file in Directory.GetFiles(folder, "*.eml").Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var answer = Path.ChangeExtension(file, ".json");
            if (!File.Exists(answer))
                throw new FormatException($"{name}: nincs mellette az elvárt eredmény ({name}.json).");
            JsonNode? expected;
            try
            {
                expected = JsonNode.Parse(File.ReadAllText(answer));
            }
            catch (JsonException ex)
            {
                throw new FormatException($"{name}.json: hibás JSON ({ex.Message})");
            }
            if (expected?["elvart"]?["tetelek"] is not JsonArray items || expected["parositas"]?["tetelek"] is not JsonArray codes || items.Count != codes.Count)
                throw new FormatException($"{name}.json: kell bele elvart.tetelek és parositas.tetelek, azonos darabszámmal.");
            letters.Add(new SampleLetter(name, expected["kategoria"]?.GetValue<string>() ?? "", EmailFile.Load(file), expected));
        }
        return letters;
    }

    /// <summary>The settings with this provider and model, and without a substitute, so that each result belongs to the named one.</summary>
    public EffectiveSettings For(string provider, string? model)
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Settings))!;
        copy.Llm.Provider = provider;
        copy.Llm.Fallback = "";
        if (model is not null)
        {
            if (provider == LlmProviders.ClaudeCli)
                copy.Llm.ClaudeCli.Model = model;
            else if (copy.Llm.PaidApi(provider) is { } api)
                api.Model = model;
            else
                copy.Llm.Model = model;
        }
        return new EffectiveSettings(settings.DataDirectory, copy);
    }

    /// <summary>Order of magnitude only: about 2.5 characters per token in, and the answer grows with the number of items.</summary>
    public decimal? EstimateCost(Rule rule, EffectiveSettings mode, IReadOnlyList<SampleLetter> letters)
    {
        if (mode.Settings.Llm.PaidApi(mode.Settings.Llm.Provider)?.PriceOf(mode.Settings.Llm.ModelFor(rule.Llm.Model)) is not { } price)
            return null;
        var input = letters.Sum(l => PromptBuilder.Build(rule, rules.Current.BaseSystemPrompt, Input(l), DateTimeOffset.Now, timeZone).Messages.Sum(m => m.Content.Length)) / 2.5m;
        var output = letters.Sum(l => 700m + 300m * l.ItemCount);
        return (input * price.Input + output * price.Output) / 1_000_000m;
    }

    public async Task<ModeRun> RunAsync(Rule rule, EffectiveSettings mode, ILlmClient client, IReadOnlyList<SampleLetter> letters, Action<LetterRun> progress,
        CancellationToken cancellationToken)
    {
        var processor = new JobProcessor(rules, queue, client, csv, mode, timeZone, TimeProvider.System, loggers.CreateLogger<JobProcessor>(), matcher);
        var runs = new List<LetterRun>();
        string? stopped = null;
        foreach (var letter in letters)
        {
            var stopwatch = Stopwatch.StartNew();
            LetterRun run;
            try
            {
                var result = await processor.ExtractAsync(rule, rules.Current.BaseSystemPrompt, Input(letter), null, cancellationToken);
                run = result.Final.IsValid
                    ? new LetterRun(letter, LetterScore.Compare(letter.Expected, result.Final.Rows), null, stopwatch.Elapsed.TotalSeconds, result.Usage, result.RepairResponse is not null)
                    : new LetterRun(letter, null, "Érvénytelen válasz: " + string.Join("; ", result.Final.Errors.Take(3)), stopwatch.Elapsed.TotalSeconds, result.Usage, true);
            }
            catch (LlmTransportException ex)
            {
                if (ex.BlocksProvider || ex.IsOutage)
                {
                    stopped = ex.Message; // the other letters would fail the same way
                    break;
                }
                run = new LetterRun(letter, null, ex.Message, stopwatch.Elapsed.TotalSeconds, ex.Billed is { } billed ? LlmUsage.From(billed) : null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopped = "Megszakítva.";
                break;
            }
            runs.Add(run);
            progress(run);
        }
        return new ModeRun(client.Provider, mode.Settings.Llm.ModelFor(rule.Llm.Model), runs, stopped);
    }

    private static PromptInput Input(SampleLetter letter) =>
        new(letter.Mail.From, letter.Mail.Subject, letter.Mail.ReceivedAt, letter.Mail.BodyText, letter.Mail.AttachmentNames);
}
