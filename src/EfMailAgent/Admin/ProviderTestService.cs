using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Processing;
using EfMailAgent.Rules;

namespace EfMailAgent.Admin;

public sealed record ProviderTestResult(bool Ok, string Provider, string Model, string? Error, long DurationMs, bool? AsExpected,
    IReadOnlyList<ExtractedRow> Rows, int? InputTokens, int? OutputTokens, decimal? CostUsd);

/// <summary>
/// "Kapcsolat tesztelése": sends one built-in, invented letter through a provider with the settings on the page (saved or
/// not) and the built-in rule. Nothing gets into the queue or the CSV; only tokens and cost are logged.
/// </summary>
public sealed class ProviderTestService(EffectiveSettings settings, JobDatabase database, TimeProvider time, TimeZoneInfo timeZone, JobProcessor processor)
{
    public const string Letter = """
        Tisztelt Partnerünk!

        Próbalevél, nem valódi rendelés. Kérünk:
        - 12 db feeder bot 3,6 m (AB-1234)
        - monofil zsinór 0,25 mm, a mennyiséget később írjuk

        Minta Mihály
        Próba Horgászbolt Bt.
        """;

    public async Task<ProviderTestResult> RunAsync(LlmSettingsDto? unsaved, CancellationToken cancellationToken)
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Settings))!;
        if (unsaved is not null)
            SettingsService.ApplyLlm(copy.Llm, unsaved);
        var llm = copy.Llm;
        var model = llm.ModelFor(null);
        ProviderTestResult Failed(string error, long ms = 0) => new(false, llm.Provider, model, error, ms, null, [], null, null, null);

        var problems = SettingsValidator.Validate(copy).ToList();
        if (Hosting.ServiceContext.IsWindowsService && llm.ClaudeCli.Path != settings.Settings.Llm.ClaudeCli.Path)
            problems.Add("A claude.exe helyét szolgáltatásként futó programnál itt nem lehet átírni.");
        if (problems.Count > 0)
            return Failed(string.Join(" ", problems));
        if (EmbeddedSamples.ExtractedFolder("rules") is not { } folder || RuleLoader.LoadAll(folder) is not { } set || set.FindById("eloreendeles") is not { } rule)
            return Failed("A beépített mintaszabály nem tölthető be.");

        var prompt = PromptBuilder.Build(rule, set.BaseSystemPrompt, new PromptInput("Minta Mihály <minta@example.com>", "Előrendelés (próba)", time.GetUtcNow(), Letter, []),
            time.GetUtcNow(), timeZone);
        var schema = RuleSchemaBuilder.Build(rule);
        var client = LlmClientFactory.Create(new EffectiveSettings(settings.DataDirectory, copy));
        var log = new LlmCallLog(database);
        var stopwatch = Stopwatch.StartNew();
        var request = new LlmRequest
            {
                Messages = prompt.Messages, Schema = schema, SchemaName = "proba", Model = model, Temperature = llm.Temperature, NumCtx = llm.NumCtx,
                Think = llm.Think, Timeout = TimeSpan.FromSeconds(llm.TimeoutSeconds), RuleId = rule.Id, Subject = "Előrendelés (próba)",
            };
        try
        {
            processor.CheckBudget(client.Provider, llm); // with the limit typed on the page, saved or not
            var response = await client.CompleteAsync(request, cancellationToken);
            log.Add(new LlmCall(null, client.Provider, model, response.PromptTokens, response.CachedTokens, response.CompletionTokens, response.CostUsd,
                stopwatch.ElapsedMilliseconds, null, time.GetUtcNow()));

            var outcome = ResponseValidator.Validate(rule.Output, schema, response.Content);
            if (!outcome.IsValid)
                return Failed("A válasz nem felel meg az elvárt formának: " + string.Join("; ", outcome.Errors.Take(3)), stopwatch.ElapsedMilliseconds);
            return new ProviderTestResult(true, llm.Provider, model, null, stopwatch.ElapsedMilliseconds, llm.Provider == LlmProviders.Mock ? null : IsExpected(outcome.Rows),
                outcome.Rows, response.PromptTokens, response.CompletionTokens, response.CostUsd);
        }
        catch (LlmTransportException ex) when (ex.Kind == LlmErrorKind.BudgetReached)
        {
            return Failed($"{ex.Message} A próba is pénzbe kerülne, ezért nem indult el.");
        }
        catch (LlmTransportException ex)
        {
            if (ex.Kind is LlmErrorKind.Timeout or LlmErrorKind.ConnectionLost)
                ex.Billed ??= JobProcessor.Unanswered(llm, client.Provider, request, stopwatch.Elapsed);
            log.Add(new LlmCall(null, client.Provider, model, ex.Billed?.PromptTokens, ex.Billed?.CachedTokens, ex.Billed?.CompletionTokens, ex.Billed?.CostUsd,
                stopwatch.ElapsedMilliseconds, ex.Kind.ToString(), time.GetUtcNow()));
            return Failed(ex.Message, stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>Two items: 12 pieces with the code of the letter, and one without a quantity.</summary>
    internal static bool IsExpected(IReadOnlyList<ExtractedRow> rows) =>
        rows.Count == 2
        && rows[0].Values["mennyiseg"] is JsonValue quantity && quantity.GetValue<double>() == 12
        && rows[0].Values["levelbeli_cikkszam"]?.GetValue<string>() == "AB-1234"
        && rows[1].Values["mennyiseg"] is null && rows[1].Status == RowStatus.NeedsReview;
}
