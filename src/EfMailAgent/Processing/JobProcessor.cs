using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Output;
using EfMailAgent.Rules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfMailAgent.Processing;

/// <summary>What happened with one processing attempt.</summary>
public enum AttemptResult
{
    Completed,
    RetryScheduled,
    PausedForOutage,
    PausedForOutput,
    PausedByProvider,
    Released,
}

public sealed record ProcessResult(AttemptResult Result, string? Status, string? Error, LlmTransportException? Transport = null);

/// <summary>Result of running a prompt against the LLM including the optional repair call (no side effects).</summary>
public sealed record ExtractionResult(
    AssembledPrompt Prompt,
    string RawResponse,
    string? RepairResponse,
    ValidationOutcome FirstValidation,
    ValidationOutcome? RepairValidation,
    TimeSpan Duration,
    LlmUsage? Usage = null)
{
    public ValidationOutcome Final => RepairValidation ?? FirstValidation;
}

/// <summary>
/// Processes one dequeued job: prompt, LLM call, validation, one repair call, row statuses, CSV, job completion.
/// Transport errors are turned into retries / outage pauses here; everything else ends the job.
/// </summary>
public sealed class JobProcessor(
    RuleRepository rules,
    JobQueue queue,
    ILlmClient llm,
    CsvWriter csv,
    EffectiveSettings settings,
    TimeZoneInfo timeZone,
    TimeProvider? timeProvider = null,
    ILogger<JobProcessor>? logger = null,
    MasterData.OrderMatcher? matcher = null)
{
    private static readonly JsonSerializerOptions RowsJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Item and partner list; without the files the codes simply stay empty.</summary>
    public MasterData.OrderMatcher Matcher { get; } = matcher ?? new(new MasterData.MasterDataStore(Path.Combine(settings.DataDirectory.Path, "torzs")));

    private static readonly TimeSpan UnknownUsageLimitPause = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    private readonly LlmCallLog _calls = new(queue.Database);

    public ILlmClient Llm => llm;

    public ProviderPauseStore Pauses { get; } = new(queue.Database);

    /// <summary>The reason why the active provider must not be called now, or null.</summary>
    public ProviderPause? ActivePause()
    {
        var now = _time.GetUtcNow();
        if (Pauses.Active(llm.Provider, now) is not { } pause || Fallback is not { } fallback)
            return Pauses.Active(llm.Provider, now);
        // With a substitute the queue stops only while neither of them can work.
        return Pauses.Active(fallback.Provider, now) is not { } second ? null
            : (second.Until ?? DateTimeOffset.MaxValue) < (pause.Until ?? DateTimeOffset.MaxValue) ? second : pause;
    }

    /// <summary>Set while the substitute works instead of the chosen provider.</summary>
    public (string Provider, ProviderPause Reason)? Substitution() =>
        Fallback is { } fallback && Pauses.Active(llm.Provider, _time.GetUtcNow()) is { } pause ? (fallback.Provider, pause) : null;

    private ILlmClient? Fallback => (llm as ILlmRouter)?.Fallback;

    private const int AssumedTimeoutOutputTokens = 4000;

    private bool _onFallback;

    public async Task<ProcessResult> ProcessAsync(Job job, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["JobId"] = job.Id, ["RuleId"] = job.RuleId });
        _logger.LogInformation("Feldolgozás indul: {JobId}, szabály {RuleId}, {Attempt}. kísérlet", job.Id, job.RuleId, job.Attempts);

        var ruleSet = rules.Current;
        var rule = ruleSet.FindById(job.RuleId);
        if (rule is null || !rule.Enabled)
        {
            var error = rule is null
                ? $"A(z) '{job.RuleId}' szabály nem található (törölték vagy hibás)."
                : $"A(z) '{job.RuleId}' szabály ki van kapcsolva.";
            return Fail(job, error, null, null, stopwatch);
        }

        // An order that is only in an attachment: there is nothing to read, but somebody has to know about it.
        if (string.IsNullOrWhiteSpace(ToPromptInput(job).BodyText))
        {
            var empty = job.AttachmentNames.Count > 0
                ? $"A levélnek nincs szövege, a rendelés a mellékletben lehet: {string.Join(", ", job.AttachmentNames)}. A program csak a levél szövegét olvassa."
                : "A levélnek nincs szövege.";
            queue.Complete(job.Id, new JobCompletion(JobStatus.NeedsReview, empty, null, null, null, 0, "[]", stopwatch.ElapsedMilliseconds));
            _logger.LogWarning("Üres szövegű levél, ellenőrzendő: {JobId}", job.Id);
            return new ProcessResult(AttemptResult.Completed, JobStatus.NeedsReview, empty);
        }

        // Nothing is paid for an answer that could not be written anyway.
        if (job.ExportedAt is null && csv.CheckFolder() is { } problem)
        {
            queue.Release(job.Id, problem, _time.GetUtcNow().AddSeconds(settings.Settings.Worker.LlmOutagePauseSeconds));
            return new ProcessResult(AttemptResult.PausedForOutput, JobStatus.Queued, problem);
        }

        // The answer is there, only the CSV write failed or has to be repeated: the stored rows are written, without a new call.
        if (job.ExportedAt is null && StoredRows(job) is { Count: > 0 } stored)
            return await ExportAsync(job, rule, stored, new Answer(job.RawResponse, job.RepairResponse, null, job.OriginalSender, null), stopwatch, cancellationToken);

        ExtractionResult extraction;
        try
        {
            extraction = await ExtractAsync(rule, ruleSet.BaseSystemPrompt, ToPromptInput(job), job, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            queue.Release(job.Id, "A szolgáltatás leállt feldolgozás közben, a feladat visszakerült a sorba.", null);
            _logger.LogInformation("Leállítás: a(z) {JobId} feladat visszakerült a sorba.", job.Id);
            return new ProcessResult(AttemptResult.Released, JobStatus.Queued, null);
        }
        catch (LlmTransportException ex)
        {
            return HandleTransportError(job, ex);
        }

        var final = extraction.Final;
        if (!final.IsValid)
        {
            var error = "A modell válasza a javító hívás után sem felel meg a sémának: " + string.Join("; ", final.Errors.Take(10));
            return Fail(job, error, extraction.RawResponse, extraction.RepairResponse, stopwatch, extraction.Usage);
        }

        return await ExportAsync(job, rule, final.Rows, new Answer(extraction.RawResponse, extraction.RepairResponse, extraction.Usage, extraction.Prompt.OriginalSender,
            extraction.Prompt.BodyTruncated ? CutOff(extraction.Prompt) : null), stopwatch, cancellationToken);
    }

    private sealed record Answer(string? RawResponse, string? RepairResponse, LlmUsage? Usage, string? OriginalSender, string? CutOff);

    /// <summary>Rows of an earlier run that never got into a CSV (or have to go there again on request); null if there are none.</summary>
    private static IReadOnlyList<ExtractedRow>? StoredRows(Job job)
    {
        if (job.ParsedRows is null || JsonNode.Parse(job.ParsedRows) is not JsonArray rows)
            return null;
        return [.. rows.OfType<JsonObject>().Select(r => new ExtractedRow(JsonNode.Parse(r["values"]!.ToJsonString())!.AsObject(), r["status"]!.GetValue<string>(),
            [.. (r["reasons"] as JsonArray ?? []).Select(x => x!.GetValue<string>())]))];
    }

    private async Task<ProcessResult> ExportAsync(Job job, Rule rule, IReadOnlyList<ExtractedRow> rows, Answer extraction, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var provider = extraction.Usage?.Provider ?? job.Provider ?? llm.Provider;
        var status = rows.Count == 0 || rows.Any(r => r.Status == RowStatus.NeedsReview) ? JobStatus.NeedsReview : JobStatus.Done;
        var parsedRows = JsonSerializer.Serialize(rows.Select(r => new { status = r.Status, reasons = r.ReviewReasons, values = r.Values }), RowsJson);

        // A letter is exported at most once, even after a retry or a crash between the CSV write and the database update.
        string? exportedFile = null;
        try
        {
            exportedFile = job.ExportedAt is not null ? job.OutputFile
                : job.ExportStartedAt is not null ? await csv.FindExportedAsync(job.Id, job.ExportRows, job.ExportStartedAt.Value, cancellationToken, job.ExportFile) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            queue.Release(job.Id, "A szolgáltatás leállt a CSV ellenőrzése közben, a feladat visszakerült a sorba.", null);
            return new ProcessResult(AttemptResult.Released, JobStatus.Queued, null);
        }
        catch (CsvWriteException ex)
        {
            queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, ex.Message, extraction.RawResponse, extraction.RepairResponse,
                null, job.RowCount, parsedRows, stopwatch.ElapsedMilliseconds, extraction.Usage, provider));
            _logger.LogError("Feldolgozás sikertelen: {JobId}, CSV hiba: {Error}", job.Id, ex.Message);
            return new ProcessResult(AttemptResult.Completed, JobStatus.Failed, ex.Message);
        }
        if (job.ExportedAt is not null || exportedFile is not null)
        {
            if (job.ExportedAt is null)
                queue.MarkExported(job.Id, exportedFile!);
            var skipped = $"A levél sorai már korábban a CSV-be kerültek ({exportedFile ?? "ismeretlen fájl"}), ezért most nem íródtak ki újra.";
            queue.Complete(job.Id, new JobCompletion(status, skipped, extraction.RawResponse, extraction.RepairResponse,
                exportedFile, rows.Count, parsedRows, stopwatch.ElapsedMilliseconds, extraction.Usage, provider));
            _logger.LogInformation("Feldolgozás kész: {JobId}, állapot {Status}; a sorok már korábban exportálva lettek.", job.Id, status);
            return new ProcessResult(AttemptResult.Completed, status, skipped);
        }

        CsvWriteResult? written;
        var now = _time.GetUtcNow();
        try
        {
            if (rows.Count > 0)
                queue.MarkExportStarted(job.Id, rows.Count, csv.TargetOf(rule, job, now));
            written = await csv.WriteAsync(rule, job, rows, now, extraction.OriginalSender, cancellationToken);
            if (written is not null)
                queue.MarkExported(job.Id, written.FilePath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            queue.Release(job.Id, "A szolgáltatás leállt a CSV írása közben, a feladat visszakerült a sorba.", null);
            return new ProcessResult(AttemptResult.Released, JobStatus.Queued, null);
        }
        catch (CsvWriteException ex)
        {
            // The parsed rows stay in the database (parsed_rows), so nothing is lost; a retry rewrites them.
            queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, ex.Message, extraction.RawResponse, extraction.RepairResponse,
                null, rows.Count, parsedRows, stopwatch.ElapsedMilliseconds, extraction.Usage, provider));
            _logger.LogError("Feldolgozás sikertelen: {JobId}, CSV hiba: {Error}", job.Id, ex.Message);
            return new ProcessResult(AttemptResult.Completed, JobStatus.Failed, ex.Message);
        }

        var note = rows.Count == 0 && extraction.CutOff is { } cutOff ? cutOff
            : rows.Count == 0 ? "A modell nem talált egyetlen tételt sem." : written?.IsPending == true
            ? $"A CSV fájl zárolva volt, a sorok ide kerültek: {written.FilePath}"
            : null;
        queue.Complete(job.Id, new JobCompletion(status, note, extraction.RawResponse, extraction.RepairResponse,
            written?.FilePath, rows.Count, parsedRows, stopwatch.ElapsedMilliseconds, extraction.Usage, provider));

        _logger.LogInformation(
            "Feldolgozás kész: {JobId}, szabály {RuleId}, állapot {Status}, {RowCount} sor, {DurationMs} ms, javító hívás: {Repaired}, fájl: {OutputFile}",
            job.Id, rule.Id, status, rows.Count, stopwatch.ElapsedMilliseconds, extraction.RepairResponse is not null ? "igen" : "nem",
            written?.FilePath ?? "-");
        if (extraction.Usage?.CostUsd is { } cost)
            _logger.LogInformation("Költség: {JobId}, {InputTokens} + {OutputTokens} token, becsülve {CostUsd:0.0000} USD", job.Id,
                extraction.Usage.PromptTokens, extraction.Usage.OutputTokens, cost);
        return new ProcessResult(AttemptResult.Completed, status, note);
    }

    /// <summary>
    /// Prompt + LLM call + validation + one repair call. Used by the worker and by test-rule / the admin test console.
    /// Throws <see cref="LlmTransportException"/> when the model gives no answer.
    /// </summary>
    public async Task<ExtractionResult> ExtractAsync(Rule rule, string baseSystemPrompt, PromptInput input, Job? job,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var prompt = PromptBuilder.Build(rule, baseSystemPrompt, input, _time.GetUtcNow(), timeZone);
        if (job is not null)
            queue.SavePrompt(job.Id, prompt.System, prompt.User, prompt.OriginalSender);
        _logger.LogDebug("Összeállított prompt ({JobId}):\n{Prompt}", job?.Id, prompt.ToDisplayString());

        var schema = RuleSchemaBuilder.Build(rule);
        var request = CreateRequest(rule, prompt.Messages, schema, input, job);
        LlmResponse? first = null;
        first = await CallAsync(request, cancellationToken);
        var firstValidation = Matched(ResponseValidator.Validate(rule.Output, schema, first.Content));
        if (firstValidation.IsValid)
            return new ExtractionResult(prompt, first.Content, null, firstValidation, null, stopwatch.Elapsed, LlmUsage.From(first));

        _logger.LogWarning("A modell válasza nem felel meg a sémának ({JobId}), javító hívás következik. Hibák: {Errors}",
            job?.Id, string.Join("; ", firstValidation.Errors.Take(5)));

        var repairMessages = new List<LlmMessage>(prompt.Messages)
        {
            new(LlmRoles.Assistant, HttpLlmClientBase.Shorten(first.Content, 20000)),
            new(LlmRoles.User, BuildRepairMessage(firstValidation.Errors)),
        };
        LlmResponse repair;
        try
        {
            repair = await CallAsync(request with { Messages = repairMessages }, cancellationToken);
        }
        catch (LlmTransportException ex)
        {
            ex.Earlier = first; // it was paid too
            throw;
        }
        var repairValidation = Matched(ResponseValidator.Validate(rule.Output, schema, repair.Content));
        return new ExtractionResult(prompt, first.Content, repair.Content, firstValidation, repairValidation, stopwatch.Elapsed, LlmUsage.From(first, repair));

        ValidationOutcome Matched(ValidationOutcome outcome)
        {
            if (!outcome.IsValid)
                return outcome;
            var rows = rule.Output.Kind == OutputKind.Order ? Matcher.Apply(outcome.Rows, input.Sender, prompt.OriginalSender) : outcome.Rows;
            if (input.BodyText?.Contains(BothVersions, StringComparison.Ordinal) == true)
                rows = [.. rows.Select(row => row.WithReason("A levél egyszerű és formázott szövege eltér, ezért egy tétel kétszer is szerepelhet, vagy eltérhet az adata. Nézd át az eredeti levelet."))];
            if (settings.Settings.Llm.NumCtx is > 0 and var context && (first?.Provider ?? llm.Provider) == LlmProviders.Ollama
                && ((first?.PromptTokens ?? 0) >= context * 0.98 || (prompt.System.Length + prompt.User.Length) / 4 > context))
            {
                rows = [.. rows.Select(row => row.WithReason("A levél hosszabb, mint amennyit a modell egyszerre lát, ezért tételek maradhattak ki. Emeld meg a Kontextus (num_ctx) értékét, és nézd át az eredeti levelet."))];
            }
            // The items after the cut are missing, and nobody can tell which: every row of the letter has to be looked at.
            if (input.ReceivedAt is { } received)
            {
                var arrived = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(received, timeZone).DateTime);
                rows = [.. rows.Select(row => row.Values["kert_szallitasi_datum"] is JsonValue date && DateOnly.TryParseExact(date.ToString(), "yyyy-MM-dd", out var due) && due < arrived
                    ? row.WithReason("A kért szállítási dátum korábbi, mint a levél érkezése.") : row)];
            }
            return outcome with { Rows = prompt.BodyTruncated ? [.. rows.Select(row => row.WithReason(CutOff(prompt)))] : rows };
        }
    }

    /// <summary>Written by the add-on (payload.js, BOTH_VERSIONS) between two versions of a letter that say different things.</summary>
    private const string BothVersions = "[EfMailAgent: a levél egyszerű és formázott szövege eltér";

    private static string CutOff(AssembledPrompt prompt) =>
        $"A levél túl hosszú ({prompt.BodyLength} karakter), a vége kimaradt a feldolgozásból. Nézd át az eredeti levelet.";

    /// <summary>Calls the chosen provider; if it cannot work and a substitute is switched on, calls that instead.</summary>
    private async Task<LlmResponse> CallAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        if (Fallback is not { } fallback)
            return await CallAsync(llm, request, cancellationToken);

        var pause = Pauses.Active(llm.Provider, _time.GetUtcNow());
        if (pause is null)
        {
            try
            {
                var response = await CallAsync(llm, request, cancellationToken);
                if (_onFallback)
                    _logger.LogInformation("AI-szolgáltató váltás: vissza a beállított szolgáltatóra ({Provider}).", llm.Provider);
                _onFallback = false;
                return response;
            }
            catch (LlmTransportException ex) when (ex.BlocksProvider || ex.IsOutage)
            {
                pause = new ProviderPause(llm.Provider, ex.Kind, ex.Message, _time.GetUtcNow(), PauseEnd(ex));
                Pauses.Set(pause);
            }
        }

        if (!_onFallback)
            _logger.LogWarning("AI-szolgáltató váltás: {Provider} helyett a tartalék ({Fallback}) dolgozik. Ok: {Reason}", llm.Provider, fallback.Provider, pause.Message);
        _onFallback = true;
        return await CallAsync(fallback, request with { Model = settings.Settings.Llm.ModelFor(fallback.Provider, request.RuleModel) }, cancellationToken);
    }

    /// <summary>A usage limit without a known end is checked again later, an outage soon; the other reasons need a person.</summary>
    private DateTimeOffset? PauseEnd(LlmTransportException ex) =>
        ex.ResumeAt ?? (ex.IsOutage ? _time.GetUtcNow().AddSeconds(settings.Settings.Worker.LlmOutagePauseSeconds)
            : ex.Kind == LlmErrorKind.UsageLimit ? _time.GetUtcNow() + UnknownUsageLimitPause : null);

    /// <summary>One provider call; tokens, cost, duration and the kind of a failure are logged (never the content).</summary>
    private async Task<LlmResponse> CallAsync(ILlmClient client, LlmRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            CheckBudget(client.Provider);
            var response = await client.CompleteAsync(request, cancellationToken) with { Provider = client.Provider };
            _calls.Add(new LlmCall(request.JobId, client.Provider, response.Model ?? request.Model, response.PromptTokens, response.CachedTokens,
                response.CompletionTokens, response.CostUsd, stopwatch.ElapsedMilliseconds, null, _time.GetUtcNow()));
            return response;
        }
        catch (LlmTransportException ex)
        {
            ex.Provider = client.Provider;
            // Whether a call that timed out or was cut off is billed is up to the provider; for the monthly limit it counts as if it were.
            if (ex.Kind is LlmErrorKind.Timeout or LlmErrorKind.ConnectionLost)
                ex.Billed ??= Unanswered(settings.Settings.Llm, client.Provider, request, stopwatch.Elapsed);
            _calls.Add(new LlmCall(request.JobId, client.Provider, request.Model, ex.Billed?.PromptTokens, ex.Billed?.CachedTokens,
                ex.Billed?.CompletionTokens, ex.Billed?.CostUsd, stopwatch.ElapsedMilliseconds, ex.Kind.ToString(), _time.GetUtcNow()));
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (Unanswered(settings.Settings.Llm, client.Provider, request, stopwatch.Elapsed) is { } assumed)
                _calls.Add(new LlmCall(request.JobId, client.Provider, request.Model, assumed.PromptTokens, null, assumed.CompletionTokens, assumed.CostUsd,
                    stopwatch.ElapsedMilliseconds, "Cancelled", _time.GetUtcNow()));
            throw;
        }
    }

    /// <summary>What a paid call without an answer may have cost; null for providers without a price.</summary>
    internal static LlmResponse? Unanswered(LlmSettings llm, string provider, LlmRequest request, TimeSpan elapsed)
    {
        if (llm.PaidApi(provider)?.PriceOf(request.Model) is not { } price)
            return null;
        var input = (int)(request.Messages.Sum(m => m.Content.Length) / 2.5);
        return new LlmResponse("", elapsed, request.Model, input, AssumedTimeoutOutputTokens, CostUsd: price.Cost(input, 0, 0, AssumedTimeoutOutputTokens));
    }

    /// <summary>Estimated cost of a paid API since the first day of the month, in the configured time zone.</summary>
    public (decimal Spent, DateTimeOffset NextMonth) MonthlyCost(string provider)
    {
        var local = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), timeZone);
        var first = new DateTime(local.Year, local.Month, 1);
        DateTimeOffset At(DateTime day) => new(day, timeZone.GetUtcOffset(day));
        return (_calls.CostBetween(provider, At(first), At(first.AddMonths(1))), At(first.AddMonths(1)));
    }

    /// <summary>The limit is checked before every call, so it can be exceeded by the cost of one letter at most.</summary>
    internal void CheckBudget(string provider, LlmSettings? unsaved = null)
    {
        if ((unsaved ?? settings.Settings.Llm).PaidApi(provider)?.MonthlyBudgetUsd is not (> 0 and var budget))
            return;
        var (spent, nextMonth) = MonthlyCost(provider);
        if (spent >= budget)
            throw new LlmTransportException(LlmErrorKind.BudgetReached,
                string.Create(System.Globalization.CultureInfo.GetCultureInfo("hu-HU"), $"Elérted a havi költségplafont ({spent:0.00} / {budget:0.00} USD).")) { ResumeAt = nextMonth };
    }

    public static string BuildRepairMessage(IReadOnlyList<string> errors) =>
        "Az előző válaszod nem felel meg az előírt JSON sémának. A hibák:\n"
        + string.Join("\n", errors.Take(30).Select(e => "- " + e))
        + "\n\nAdd vissza a javított választ: kizárólag a sémának megfelelő JSON objektumot, magyarázat és más szöveg nélkül. "
        + "Ne találj ki új adatot; ami nem szerepel egyértelműen az e-mailben, annak az értéke null.";

    public static PromptInput ToPromptInput(Job job) =>
        new(job.Sender, job.Subject, job.ReceivedAt, job.BodyText, job.AttachmentNames, job.Recipients is null ? null : [job.Recipients]);

    private LlmRequest CreateRequest(Rule rule, IReadOnlyList<LlmMessage> messages, JsonObject schema, PromptInput input, Job? job)
    {
        var llmSettings = settings.Settings.Llm;
        return new LlmRequest
        {
            Messages = messages,
            Schema = schema,
            SchemaName = rule.Id.Replace('-', '_'),
            Model = llmSettings.ModelFor(rule.Llm.Model),
            RuleModel = rule.Llm.Model,
            Temperature = rule.Llm.Temperature ?? llmSettings.Temperature,
            NumCtx = llmSettings.NumCtx,
            Think = llmSettings.Think,
            Timeout = TimeSpan.FromSeconds(llmSettings.TimeoutSeconds),
            JobId = job?.Id,
            RuleId = rule.Id,
            Subject = input.Subject,
            MessageId = job?.MessageId,
        };
    }

    private ProcessResult HandleTransportError(Job job, LlmTransportException ex)
    {
        var worker = settings.Settings.Worker;
        if (ex.BlocksProvider)
        {
            var provider = ex.Provider ?? llm.Provider;
            var until = PauseEnd(ex);
            Pauses.Set(new ProviderPause(provider, ex.Kind, ex.Message, _time.GetUtcNow(), until));
            queue.Release(job.Id, ex.Message, null);
            _logger.LogWarning("A feldolgozás szünetel ({Provider}, {Kind}), a feladatok a sorban maradnak. Vége: {Until}. {Error}",
                provider, ex.Kind, until?.ToString("O") ?? "kézi folytatásig", ex.Message);
            return new ProcessResult(AttemptResult.PausedByProvider, JobStatus.Queued, ex.Message, ex);
        }

        if (ex.IsFinal)
        {
            queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, WithEarlierRows(job, ex.Message), null, null, null, null, null, null, ex.Usage, ex.Provider));
            _logger.LogError("Feldolgozás sikertelen: {JobId}, nincs értelme újrapróbálni ({Kind}).", job.Id, ex.Kind);
            return new ProcessResult(AttemptResult.Completed, JobStatus.Failed, ex.Message, ex);
        }

        if (ex.IsOutage)
        {
            var until = _time.GetUtcNow().AddSeconds(worker.LlmOutagePauseSeconds);
            queue.Release(job.Id, ex.Message, until);
            return new ProcessResult(AttemptResult.PausedForOutage, JobStatus.Queued, ex.Message, ex);
        }

        var delays = worker.EffectiveRetryDelays;
        if (job.Attempts <= delays.Count)
        {
            var delay = delays[job.Attempts - 1];
            if (ex.RetryAfter > delay)
                delay = ex.RetryAfter.Value;
            var next = _time.GetUtcNow().Add(delay);
            var message = $"{ex.Message} ({job.Attempts}. kísérlet, újrapróbálás {delay.TotalSeconds:0} másodperc múlva)";
            queue.ScheduleRetry(job.Id, message, next);
            _logger.LogWarning("Átmeneti LLM hiba: {JobId}, {Attempt}/{MaxAttempts}. kísérlet, újra: {Next:O}. {Error}",
                job.Id, job.Attempts, worker.MaxAttempts, next, ex.Message);
            return new ProcessResult(AttemptResult.RetryScheduled, JobStatus.Queued, message, ex);
        }

        var error = $"{ex.Message} (a(z) {worker.MaxAttempts}. kísérlet után is sikertelen)";
        queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, WithEarlierRows(job, error), null, null, null, null, null, null, ex.Usage, ex.Provider));
        _logger.LogError("Feldolgozás sikertelen: {JobId}, elfogytak a kísérletek. {Error}", job.Id, ex.Message);
        return new ProcessResult(AttemptResult.Completed, JobStatus.Failed, error, ex);
    }

    private static string WithEarlierRows(Job job, string error) =>
        job.ExportedAt is null ? error : $"{error} A levél korábban kiírt sorai a CSV-ben vannak{(job.OutputFile is null ? "" : $" ({job.OutputFile})")}.";

    private ProcessResult Fail(Job job, string error, string? raw, string? repair, Stopwatch stopwatch, LlmUsage? usage = null)
    {
        queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, WithEarlierRows(job, error), raw, repair, null, null, null, stopwatch.ElapsedMilliseconds, usage, usage?.Provider));
        _logger.LogError("Feldolgozás sikertelen: {JobId}, szabály {RuleId}: {Error}", job.Id, job.RuleId, error);
        return new ProcessResult(AttemptResult.Completed, JobStatus.Failed, error);
    }
}
