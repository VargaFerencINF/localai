using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Addon;
using EfMailAgent.Api;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace EfMailAgent.Admin;

public sealed record LoginRequest(string? Token);
public sealed record FileSaveRequest(string? Content);
public sealed record EnabledRequest(bool Enabled);

public sealed record OutputRequest(string? Mode, string? File);

public sealed record OllamaModelRequest(string? Model, string? BaseUrl);

public sealed record OllamaDeleteRequest(IReadOnlyList<string>? Models, string? SwitchTo, string? BaseUrl);
public sealed record SkillRequest(string? FileName, string? Content);
public sealed record CreateRuleRequest(string? Id, string? Name, string? CopyFrom);
public sealed record TestRequest(string? RuleId, string? Subject, string? From, string? Body, DateTimeOffset? ReceivedAt);
public sealed record ApiKeyRequest(string? Key);

public sealed record LlmTestRequest(string? Provider, string? BaseUrl, string? MockDir);

public sealed record AdminJobListItem(string Id, string Status, string RuleId, string? Subject, string? Sender, string Source, int Attempts,
    int? RowCount, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, long? DurationMs, double? TokensPerSecond = null);

/// <summary>JSON endpoints of the admin UI under /admin/api (cookie session + CSRF, see <see cref="AdminGuardMiddleware"/>).</summary>
public static partial class AdminEndpoints
{
    [System.Text.RegularExpressions.GeneratedRegex("^sk-ant-[A-Za-z0-9_-]{20,300}$")]
    private static partial System.Text.RegularExpressions.Regex ClaudeKey();

    [System.Text.RegularExpressions.GeneratedRegex("^(?!sk-ant-)[A-Za-z0-9._-]{16,300}$")]
    private static partial System.Text.RegularExpressions.Regex OtherKey();

    public static IEndpointRouteBuilder MapEfMailAgentAdmin(this IEndpointRouteBuilder app)
    {
        app.MapAdminStaticAssets();

        // One-time login link (opened by the exe on start and by open-admin): sets the session cookie, then the UI.
        app.MapGet("/admin/login", (HttpContext http, string? code, string? page, AdminSessions sessions, LoginCodeRegistry codes,
            AppSettings settings, ILoggerFactory loggers) =>
        {
            var log = loggers.CreateLogger("EfMailAgent.Admin");
            if (!codes.TryConsume(settings.Server.Token, code))
            {
                log.LogWarning("Lejárt vagy már felhasznált bejelentkező link.");
                return Results.Redirect("/admin/?link=lejart");
            }
            log.LogInformation("Admin bejelentkezés (indítási link).");
            http.Response.Cookies.Append(AdminSessions.CookieName, sessions.Issue(), AdminSessions.CookieOptions());
            return Results.Redirect($"/admin/#/{(page is not null && LoginLink.Pages.Contains(page) ? page : "attekintes")}");
        }).ExcludeFromDescription();
        var api = app.MapGroup("/admin/api").ExcludeFromDescription().AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (AdminRequestException ex)
            {
                return Results.Json(new ErrorResponse(ex.Message), statusCode: ex.StatusCode);
            }
        });

        // ---- session ----
        api.MapGet("/session", (HttpContext http, AdminSessions sessions, Hosting.RuntimeInfo runtime) =>
            Results.Ok(new { authenticated = sessions.IsValid(http.Request.Cookies[AdminSessions.CookieName]), version = VersionInfo.Current,
                canQuit = runtime.QuitAllowed }));

        // Desktop app / console instance: the UI can stop the program (the Windows service is stopped in Windows).
        api.MapPost("/quit", (Hosting.RuntimeInfo runtime, Microsoft.Extensions.Hosting.IHostApplicationLifetime lifetime, ILoggerFactory loggers) =>
        {
            if (!runtime.QuitAllowed)
                return Results.Json(new ErrorResponse("Az EfMailAgent Windows szolgáltatásként fut, a Szolgáltatások között állítható le."), statusCode: StatusCodes.Status409Conflict);
            loggers.CreateLogger("EfMailAgent.Admin").LogInformation("Kilépés a kezelőfelületről.");
            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                lifetime.StopApplication();
            });
            return Results.Ok(new { stopping = true });
        });

        api.MapPost("/login", async (HttpContext http, LoginRequest request, AdminSessions sessions, ILoggerFactory loggers) =>
        {
            var logger = loggers.CreateLogger("EfMailAgent.Admin");
            if (!sessions.TokenMatches(request.Token?.Trim()))
            {
                logger.LogWarning("Sikertelen admin bejelentkezés.");
                await Task.Delay(500); // slows down guessing
                return Results.Json(new ErrorResponse("Hibás token."), statusCode: StatusCodes.Status401Unauthorized);
            }
            http.Response.Cookies.Append(AdminSessions.CookieName, sessions.Issue(), AdminSessions.CookieOptions());
            logger.LogInformation("Admin bejelentkezés.");
            return Results.Ok(new { authenticated = true });
        });

        api.MapPost("/logout", (HttpContext http) =>
        {
            http.Response.Cookies.Delete(AdminSessions.CookieName, AdminSessions.CookieOptions());
            return Results.Ok(new { authenticated = false });
        });

        // ---- overview & jobs ----
        api.MapGet("/overview", async (LlmHealthCache health, JobQueue queue, RuleRepository rules, EffectiveSettings settings, JobWorker worker, JobProcessor processor, ReloadableLlmClient reloadable, AddonSetupService addonSetup,
            CancellationToken cancellationToken) =>
        {
            var llm = await health.GetAsync(cancellationToken);
            var set = rules.Current;
            return Results.Ok(new
            {
                version = VersionInfo.Current,
                dataDir = settings.DataDirectory.Path,
                outputDir = settings.OutputDir,
                outputProblem = worker.OutputProblem,
                llm = new
                {
                    provider = settings.Settings.Llm.Provider,
                    model = settings.Settings.Llm.ModelFor(null),
                    baseUrl = settings.Settings.Llm.BaseUrl,
                    reachable = llm.Reachable,
                    error = llm.Error,
                    outage = worker.InOutage,
                    cloud = LlmProviders.IsCloud(settings.Settings.Llm.Provider),
                    substitute = processor.Substitution() is { } sub ? new { provider = sub.Provider, reason = sub.Reason.Message, sub.Reason.Until } : null,
                    warning = (reloadable.Current as Llm.Claude.ClaudeCliClient)?.Cli.LastStatus?.Warning,
                    pause = processor.ActivePause() is { } p ? new { kind = p.Kind.ToString(), p.Message, p.Since, p.Until } : null,
                },
                queueLength = queue.QueueLength(),
                counts = queue.CountByStatus(),
                rules = new
                {
                    version = set.Version,
                    valid = set.Rules.Count,
                    enabled = set.EnabledRules.Count(),
                    invalid = set.InvalidFolders,
                    errors = set.Issues.Count(i => !i.IsWarning),
                },
                addon = addonSetup.Status(),
            });
        });

        // Guided Ollama setup: detect, install (Windows), download a model with progress, switch the settings to it.
        api.MapGet("/llm/status", async (LlmHealthCache health, EffectiveSettings settings, JobQueue queue, JobProcessor processor, ReloadableLlmClient llm,
            Security.ISecretStore secrets, CancellationToken cancellationToken) =>
        {
            var state = await health.GetAsync(cancellationToken);
            var cli = (llm.Current as Llm.Claude.ClaudeCliClient ?? llm.Fallback as Llm.Claude.ClaudeCliClient)?.Cli.LastStatus;
            return Results.Ok(new
            {
                provider = settings.Settings.Llm.Provider,
                model = settings.Settings.Llm.ModelFor(null),
                state.Reachable,
                state.Error,
                queueLength = queue.QueueLength(),
                substitute = processor.Substitution() is { } sub ? new { provider = sub.Provider, reason = sub.Reason.Message } : null,
                pause = processor.ActivePause() is { } p ? new { kind = p.Kind.ToString(), p.Message, p.Until } : null,
                claudeCli = cli is null ? null : new { cli.Usable, cli.Version, cli.LoginExpiresAt, cli.Error, cli.Warning },
                apis = LlmProviders.PaidApis.ToDictionary(p => p, p =>
                {
                    var key = secrets.Read(Security.SecretNames.For(p));
                    return new { keyTail = key.Tail, keyStored = key.Value is not null, keyError = key.Error, spentUsd = processor.MonthlyCost(p).Spent, budgetUsd = settings.Settings.Llm.PaidApi(p)!.MonthlyBudgetUsd };
                }),
            });
        });

        api.MapPost("/llm/test", async (LlmSettingsDto? unsaved, ProviderTestService test, CancellationToken cancellationToken) =>
        {
            var r = await test.RunAsync(unsaved, cancellationToken);
            return Results.Ok(new { r.Ok, r.Provider, r.Model, r.Error, r.DurationMs, r.AsExpected, r.InputTokens, r.OutputTokens, r.CostUsd,
                rows = r.Rows.Select(row => new { status = row.Status, reasons = row.ReviewReasons, values = row.Values }) });
        });

        // The key travels only in this direction; the UI gets back its last four characters.
        api.MapPut("/llm/keys/{provider}", (string provider, ApiKeyRequest request, Security.ISecretStore secrets, ReloadableLlmClient llm, LlmHealthCache health,
            ProviderPauseStore pauses, JobQueue queue, ILoggerFactory loggers) =>
        {
            if (!LlmProviders.PaidApis.Contains(provider))
                return Results.NotFound(new ErrorResponse($"Ismeretlen szolgáltató: {provider}"));
            var key = request.Key?.Trim() ?? "";
            var claude = provider == LlmProviders.ClaudeApi;
            // A Claude key pasted into the wrong field must not be sent to another company, and the other way round.
            if (claude ? !ClaudeKey().IsMatch(key) : !OtherKey().IsMatch(key))
                return Results.Json(new ErrorResponse(claude ? "Ez nem Claude API-kulcs. A kulcs „sk-ant-” kezdetű, és a Claude Console oldalán hozható létre."
                    : $"Ez nem {LlmProviders.CloudName(provider)} API-kulcs. Másold be újra a szolgáltató oldaláról, szóközök nélkül."), statusCode: StatusCodes.Status422UnprocessableEntity);
            secrets.Save(Security.SecretNames.For(provider), key);
            loggers.CreateLogger("EfMailAgent.Admin").LogInformation("Új API-kulcs mentve: {Provider}", provider);
            Changed(provider, llm, health, pauses, queue);
            return Results.Ok(new { keyTail = secrets.Read(Security.SecretNames.For(provider)).Tail });
        });

        api.MapDelete("/llm/keys/{provider}", (string provider, Security.ISecretStore secrets, ReloadableLlmClient llm, LlmHealthCache health, ProviderPauseStore pauses, JobQueue queue, ILoggerFactory loggers) =>
        {
            if (!LlmProviders.PaidApis.Contains(provider))
                return Results.NotFound(new ErrorResponse($"Ismeretlen szolgáltató: {provider}"));
            secrets.Delete(Security.SecretNames.For(provider));
            loggers.CreateLogger("EfMailAgent.Admin").LogInformation("API-kulcs törölve: {Provider}", provider);
            Changed(provider, llm, health, pauses, queue);
            return Results.Ok(new { deleted = true });
        });

        static void Changed(string provider, ReloadableLlmClient llm, LlmHealthCache health, ProviderPauseStore pauses, JobQueue queue)
        {
            llm.Reset();
            health.Invalidate();
            pauses.Clear(provider);
            queue.Wake();
        }

        api.MapPost("/llm/resume", (ProviderPauseStore pauses, JobQueue queue) =>
        {
            pauses.Clear();
            queue.Wake();
            return Results.Ok(new { resumed = true });
        });

        api.MapGet("/ollama", async (OllamaSetupService ollama, string? baseUrl, CancellationToken cancellationToken) =>
            Results.Ok(await ollama.StatusAsync(baseUrl, cancellationToken)));
        api.MapGet("/ollama/task", (OllamaSetupService ollama) => Results.Ok(ollama.CurrentTask));
        api.MapPost("/ollama/install", (OllamaSetupService ollama) =>
        {
            ollama.StartInstall();
            return Results.Accepted(value: ollama.CurrentTask);
        });
        api.MapPost("/ollama/pull", (OllamaModelRequest request, OllamaSetupService ollama) =>
        {
            ollama.StartPull(request.Model, request.BaseUrl);
            return Results.Accepted(value: ollama.CurrentTask);
        });
        api.MapPost("/ollama/apply", (OllamaModelRequest request, OllamaSetupService ollama) =>
        {
            var result = ollama.Apply(request.Model, request.BaseUrl);
            return result.Saved ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status422UnprocessableEntity);
        });

        api.MapPost("/ollama/benchmark", async (OllamaModelRequest request, OllamaSetupService ollama, CancellationToken cancellationToken) =>
            Results.Ok(await ollama.BenchmarkAsync(request.Model, request.BaseUrl, cancellationToken)));
        api.MapPost("/ollama/delete", async (OllamaDeleteRequest request, OllamaSetupService ollama, CancellationToken cancellationToken) =>
            Results.Ok(await ollama.DeleteAsync(request.Models, request.SwitchTo, request.BaseUrl, cancellationToken)));

        // Teljesítmény page: machine load, Ollama state, LLM speed per job, warnings.
        api.MapGet("/perf", (Hosting.PerformanceMonitor monitor, Hosting.ISystemMetrics metrics, JobQueue queue, EffectiveSettings settings) =>
            Results.Ok(PerfReport.Build(monitor, metrics.Hardware(), queue.RecentLlmUsage(30), queue.RecentLlmUsage(100_000, PerfReport.StartOfToday(settings)), settings)));

        // Thunderbird add-on: status and one-click install / repair (UAC prompt when not elevated).
        api.MapGet("/addon", (AddonSetupService addonSetup) => Results.Ok(addonSetup.Status()));
        api.MapPost("/addon/install", async (AddonSetupService addonSetup, CancellationToken cancellationToken) =>
        {
            var result = await addonSetup.InstallAsync(cancellationToken);
            return Results.Json(new { ok = result.Ok, messages = result.Messages, status = addonSetup.Status() },
                statusCode: result.Ok ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity);
        });

        api.MapGet("/jobs", (JobQueue queue, string? status, int? limit) =>
        {
            if (!string.IsNullOrWhiteSpace(status) && !JobStatus.All.Contains(status))
                return Results.BadRequest(new ErrorResponse($"Ismeretlen állapot: {status}"));
            var jobs = queue.List(string.IsNullOrWhiteSpace(status) ? null : status, Math.Clamp(limit ?? 50, 1, 10_000));
            return Results.Ok(jobs.Select(j => new AdminJobListItem(j.Id, j.Status, j.RuleId, j.Subject, j.Sender, j.Source, j.Attempts, j.RowCount,
                j.LastError, j.CreatedAt, j.FinishedAt, j.DurationMs, j.TokensPerSecond)));
        });

        api.MapGet("/jobs/{id}", (string id, JobQueue queue) =>
        {
            var job = queue.Get(id);
            if (job is null)
                return Results.NotFound(new ErrorResponse("A feladat nem található."));
            JsonNode? rows = null;
            try
            {
                rows = job.ParsedRows is null ? null : JsonNode.Parse(job.ParsedRows);
            }
            catch (JsonException)
            {
            }
            return Results.Ok(new
            {
                job.Id, job.Status, job.RuleId, job.MessageId, job.Account, job.Folder, job.ReceivedAt, job.Sender, job.Recipients, job.Subject,
                job.AttachmentNames, job.Source, job.Attempts, job.NextAttemptAt, error = job.LastError, job.OutputFile, job.RowCount,
                job.CreatedAt, job.StartedAt, job.FinishedAt, job.DurationMs, job.OriginalSender, job.PromptSystem, job.PromptUser,
                job.RawResponse, job.RepairResponse, parsedRows = rows, job.PromptTokens, job.OutputTokens, job.TokensPerSecond, job.LlmModel, job.Provider, job.CostUsd,
                job.ExportedAt,
                bodyText = job.BodyText is { Length: > 50_000 } body ? body[..50_000] + "\n[…]" : job.BodyText,
            });
        });

        api.MapPost("/jobs/{id}/retry", (string id, bool? writeAgain, JobQueue queue) =>
        {
            var job = queue.Get(id);
            if (job is null)
                return Results.NotFound(new ErrorResponse("A feladat nem található."));
            return queue.Requeue(id, writeAgain == true)
                ? Results.Ok(new { id, status = JobStatus.Queued })
                : Results.Conflict(new ErrorResponse($"Csak hibás vagy ellenőrzendő feladat futtatható újra. Ez a levél most: {(job.Status switch { JobStatus.Queued => "sorban", JobStatus.Processing => "feldolgozás alatt", JobStatus.Done => "kész", _ => job.Status })}."));
        });

        // ---- rules ----
        api.MapGet("/rules", (RuleFileService files) => Results.Ok(files.List()));

        api.MapGet("/rules/{folder}/file", (string folder, string path, RuleFileService files) =>
            Results.Ok(new { folder, path, content = files.Read(folder, path) }));

        api.MapPut("/rules/{folder}/file", (string folder, string path, FileSaveRequest request, RuleFileService files) =>
            SaveResponse(files.Save(folder, path, request.Content ?? "")));

        api.MapPost("/rules/{folder}/enabled", (string folder, EnabledRequest request, RuleFileService files) =>
            SaveResponse(files.SetEnabled(folder, request.Enabled)));

        api.MapPost("/rules/{folder}/output", (string folder, OutputRequest request, RuleFileService files) =>
            SaveResponse(files.SetOutput(folder, request.Mode ?? "", request.File ?? "")));

        api.MapPost("/rules/{folder}/skills", (string folder, SkillRequest request, RuleFileService files) =>
            SaveResponse(files.AddSkill(folder, request.FileName?.Trim() ?? "", request.Content ?? "")));

        api.MapDelete("/rules/{folder}/file", (string folder, string path, RuleFileService files) =>
            SaveResponse(files.RemoveSkill(folder, path)));

        api.MapPost("/rules", (CreateRuleRequest request, RuleFileService files) =>
            SaveResponse(files.Create(request.Id ?? "", request.Name ?? "", string.IsNullOrWhiteSpace(request.CopyFrom) ? null : request.CopyFrom)));

        // ---- prompt package ----
        api.MapGet("/prompt-package", (PromptPackageService packages, TimeProvider time) =>
            Results.File(packages.Export(), "application/zip", $"efmailagent-prompt-{time.GetLocalNow():yyyy-MM-dd}.zip"));

        api.MapPost("/prompt-package", async (HttpContext http, bool? apply, PromptPackageService packages, CancellationToken cancellationToken) =>
        {
            using var buffer = new MemoryStream();
            await http.Request.Body.CopyToAsync(buffer, cancellationToken);
            return Results.Ok(packages.Import(buffer.ToArray(), apply == true));
        });

        api.MapPost("/prompt-package/built-in", (bool? apply, PromptPackageService packages) => Results.Ok(packages.InstallBuiltIn(apply == true)));

        api.MapGet("/prompt-package/backups", (PromptPackageService packages) => Results.Ok(packages.Backups()));

        api.MapPost("/prompt-package/backups/{name}/restore", (string name, PromptPackageService packages) => Results.Ok(packages.Restore(name)));

        // ---- item and partner list ----
        api.MapGet("/master-data", (JobProcessor processor) =>
        {
            var store = processor.Matcher.Store;
            var (items, partners) = (store.Items, store.Partners);
            return Results.Ok(new
            {
                folder = store.Folder,
                items = new { file = MasterData.MasterDataStore.ItemsFile, items.Exists, count = items.Rows.Count, items.Error, items.ChangedAt },
                partners = new { file = MasterData.MasterDataStore.PartnersFile, partners.Exists, count = partners.Rows.Count, partners.Error, partners.ChangedAt },
            });
        });

        api.MapPost("/master-data/{file}", async (string file, HttpContext http, JobProcessor processor, ILoggerFactory loggers, CancellationToken cancellationToken) =>
        {
            using var buffer = new MemoryStream();
            await http.Request.Body.CopyToAsync(buffer, cancellationToken);
            if (processor.Matcher.Store.Replace(file, buffer.ToArray()) is { } error)
                return Results.Json(new ErrorResponse(error), statusCode: StatusCodes.Status422UnprocessableEntity);
            loggers.CreateLogger("EfMailAgent.Admin").LogInformation("Új törzsfájl betöltve: {File}", file);
            return Results.Ok(new { saved = true });
        });

        // ---- test console ----
        api.MapGet("/samples", () => Results.Ok(SampleEmails.Load()));

        api.MapPost("/test", async (TestRequest request, RuleRepository rules, JobProcessor processor, EffectiveSettings settings, TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            var set = rules.Reload(); // include changes saved a moment ago
            var rule = set.FindById(request.RuleId ?? "");
            if (rule is null)
                return Results.NotFound(new ErrorResponse($"Nincs ilyen érvényes szabály: '{request.RuleId}'."));

            var input = new PromptInput(request.From, request.Subject, request.ReceivedAt ?? time.GetUtcNow(), request.Body, []);
            var stopwatch = Stopwatch.StartNew();
            var columns = rule.Output.Columns.Select(c => new { c.Name, type = c.Type.ToString().ToLowerInvariant(), c.Required, c.Description });
            var model = settings.Settings.Llm.ModelFor(rule.Llm.Model);
            try
            {
                var result = await processor.ExtractAsync(rule, set.BaseSystemPrompt, input, job: null, cancellationToken);
                var final = result.Final;
                var status = !final.IsValid ? JobStatus.Failed
                    : final.Rows.Count == 0 || final.Rows.Any(r => r.Status == RowStatus.NeedsReview) ? JobStatus.NeedsReview : JobStatus.Done;
                return Results.Ok(new
                {
                    ok = true,
                    provider = processor.Llm.Provider,
                    model,
                    durationMs = stopwatch.ElapsedMilliseconds,
                    prompt = new { system = result.Prompt.System, user = result.Prompt.User },
                    originalSender = result.Prompt.OriginalSender,
                    bodyTruncated = result.Prompt.BodyTruncated,
                    rawResponse = result.RawResponse,
                    repairResponse = result.RepairResponse,
                    firstErrors = result.FirstValidation.Errors,
                    finalErrors = final.Errors,
                    valid = final.IsValid,
                    status,
                    rows = final.Rows.Select(r => new { status = r.Status, reasons = r.ReviewReasons, values = r.Values }),
                    columns,
                });
            }
            catch (LlmTransportException ex)
            {
                return Results.Ok(new { ok = false, provider = processor.Llm.Provider, model, durationMs = stopwatch.ElapsedMilliseconds, transportError = ex.Message, columns });
            }
        });

        // ---- settings ----
        api.MapGet("/settings", (SettingsService service) => Results.Ok(service.Get()));

        api.MapPut("/settings", (SettingsUpdate update, SettingsService service, EffectiveSettings settings, ProviderPauseStore pauses, JobQueue queue, ILoggerFactory loggers) =>
        {
            var (oldProvider, oldFallback) = (settings.Settings.Llm.Provider, settings.Settings.Llm.Fallback);
            var result = service.Save(update);
            var llm = settings.Settings.Llm;
            if (llm.Provider != oldProvider)
                loggers.CreateLogger("EfMailAgent.Admin").LogWarning("AI-szolgáltató váltás a felületen: {Old} helyett {New}.", oldProvider, llm.Provider);
            if (llm.Fallback != oldFallback)
                loggers.CreateLogger("EfMailAgent.Admin").LogWarning("Tartalék AI-szolgáltató: {New} (eddig: {Old}).", llm.Fallback.Length > 0 ? llm.Fallback : "kikapcsolva", oldFallback.Length > 0 ? oldFallback : "kikapcsolva");
            if (result.Saved && result.AppliedNow.Count > 0)
            {
                pauses.Clear(); // e.g. a new key or another provider: try again at once
                queue.Wake();
            }
            return result.Saved ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status422UnprocessableEntity);
        });

        api.MapPost("/settings/test-llm", async (LlmTestRequest request, EffectiveSettings settings, CancellationToken cancellationToken) =>
        {
            var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Settings))!;
            copy.Llm.Provider = request.Provider ?? copy.Llm.Provider;
            copy.Llm.BaseUrl = request.BaseUrl ?? copy.Llm.BaseUrl;
            copy.Llm.MockDir = request.MockDir ?? copy.Llm.MockDir;
            if (!LlmProviders.All.Contains(copy.Llm.Provider))
                return Results.BadRequest(new ErrorResponse($"Ismeretlen szolgáltató: {copy.Llm.Provider}"));
            if (copy.Llm.Provider is LlmProviders.Ollama or LlmProviders.OpenAiCompatible && !Uri.TryCreate(copy.Llm.BaseUrl, UriKind.Absolute, out _))
                return Results.BadRequest(new ErrorResponse($"Érvénytelen URL: {copy.Llm.BaseUrl}"));
            var client = LlmClientFactory.Create(new EffectiveSettings(settings.DataDirectory, copy));
            var health = await client.CheckHealthAsync(cancellationToken);
            return Results.Ok(new { health.Reachable, health.Error, health.Models, durationMs = (long)health.Duration.TotalMilliseconds });
        });

        // ---- log ----
        api.MapGet("/logs", (EffectiveSettings settings, string? level, int? lines) =>
            Results.Ok(LogTail.Read(settings.LogsDir, string.IsNullOrWhiteSpace(level) ? "INF" : level, lines ?? 300)));

        return app;
    }

    private static IResult SaveResponse(SaveResult result) =>
        result.Saved ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status422UnprocessableEntity);

}
