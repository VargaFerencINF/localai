using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Api;
using EfMailAgent.Configuration;

namespace EfMailAgent.Admin;

public sealed record LlmSettingsDto(string Provider, string BaseUrl, string Model, int TimeoutSeconds, double Temperature, int NumCtx,
    bool Think, string MockDir, int MockDelayMs, string? Fallback = null, string? LocalProvider = null, ClaudeCliDto? ClaudeCli = null, PaidApiDto? ClaudeApi = null,
    PaidApiDto? ZaiApi = null, PaidApiDto? AlibabaApi = null, PaidApiDto? MistralApi = null);

public sealed record ClaudeCliDto(string Path, string Model, bool AllowExtraUsage);

/// <summary>Input and output price belong to Model (USD per million tokens); null: no price known.</summary>
public sealed record PaidApiDto(string Model, int MaxOutputTokens, decimal MonthlyBudgetUsd, decimal? InputPrice, decimal? OutputPrice, string? BaseUrl = null)
{
    public static PaidApiDto From(PaidApiSettings s) => new(s.Model, s.MaxOutputTokens, s.MonthlyBudgetUsd, s.PriceOf(s.Model)?.Input, s.PriceOf(s.Model)?.Output, (s as CloudApiSettings)?.BaseUrl);
}

public sealed record CsvSettingsDto(string Delimiter, string DecimalSeparator, string Encoding, int LockRetrySeconds);

public sealed record SettingsDto(LlmSettingsDto Llm, CsvSettingsDto Csv, string OutputFolder, string OutputFolderResolved, int Port,
    string TokenPreview, string TimeZone, string SettingsFile, string DataDir, int PortInUse);

public sealed record SettingsUpdate(LlmSettingsDto Llm, CsvSettingsDto Csv, string OutputFolder, int Port);

public sealed record SettingsSaveResult(bool Saved, IReadOnlyList<string> Errors, IReadOnlyList<string> AppliedNow, IReadOnlyList<string> RestartRequired);

/// <summary>
/// Reads and rewrites appsettings.json for the Beállítások page. LLM, CSV and output folder changes are applied to the
/// running instance at once (the LLM client is recreated, CSV settings are read per write); the port needs a restart.
/// </summary>
public sealed class SettingsService(EffectiveSettings settings, LlmHealthCache healthCache)
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _lock = new();

    /// <summary>A saved port works after a restart only; until then the page has to show it, or the next save would undo it.</summary>
    private int? _savedPort;

    public SettingsDto Get()
    {
        var s = settings.Settings;
        var token = s.Server.Token;
        return new SettingsDto(
            new LlmSettingsDto(s.Llm.Provider, s.Llm.BaseUrl, s.Llm.Model, s.Llm.TimeoutSeconds, s.Llm.Temperature, s.Llm.NumCtx, s.Llm.Think,
                s.Llm.MockDir, s.Llm.MockDelayMs, s.Llm.Fallback, s.Llm.LocalProvider,
                new ClaudeCliDto(s.Llm.ClaudeCli.Path, s.Llm.ClaudeCli.Model, s.Llm.ClaudeCli.AllowExtraUsage),
                PaidApiDto.From(s.Llm.ClaudeApi), PaidApiDto.From(s.Llm.ZaiApi), PaidApiDto.From(s.Llm.AlibabaApi),
                PaidApiDto.From(s.Llm.MistralApi)),
            new CsvSettingsDto(s.Csv.Delimiter, s.Csv.DecimalSeparator, s.Csv.Encoding, s.Csv.LockRetrySeconds),
            s.Paths.Output, settings.OutputDir, _savedPort ?? s.Server.Port,
            token.Length > 8 ? $"{token[..4]}…{token[^4..]}" : "****", s.App.TimeZone, settings.SettingsFile, settings.DataDirectory.Path, s.Server.Port);
    }

    public SettingsSaveResult Save(SettingsUpdate update)
    {
        lock (_lock)
        {
            // Validate a candidate copy with the same rules as at startup.
            var candidate = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Settings))!;
            Apply(candidate, update);
            var errors = SettingsValidator.Validate(candidate).ToList();
            var outputDir = new EffectiveSettings(settings.DataDirectory, candidate).OutputDir;
            if (errors.Count == 0 && CheckWritable(outputDir) is { } writeError)
                errors.Add(writeError);
            if (errors.Count > 0)
                return new SettingsSaveResult(false, errors, [], []);

            var current = settings.Settings;
            var applied = new List<string>();
            var restart = new List<string>();
            if (JsonSerializer.Serialize(current.Llm) != JsonSerializer.Serialize(candidate.Llm))
                applied.Add("AI (LLM) beállítások");
            if (current.Csv.Delimiter != candidate.Csv.Delimiter || current.Csv.DecimalSeparator != candidate.Csv.DecimalSeparator
                || current.Csv.Encoding != candidate.Csv.Encoding || current.Csv.LockRetrySeconds != candidate.Csv.LockRetrySeconds)
                applied.Add("CSV beállítások");
            if (current.Paths.Output != candidate.Paths.Output)
                applied.Add("Kimeneti mappa");
            if (current.Server.Port != candidate.Server.Port)
                restart.Add("a port. Utána a Thunderbird-bővítményt is telepítsd újra (Telepítés a Thunderbirdbe gomb), hogy az új portot használja.");

            WriteFile(update, candidate.Llm);

            // Live apply: the same AppSettings instance is used everywhere.
            _savedPort = update.Port;
            var port = current.Server.Port;
            Apply(current, update);
            current.Server.Port = port; // only after restart
            healthCache.Invalidate();
            return new SettingsSaveResult(true, [], applied, restart);
        }
    }

    private static void Apply(AppSettings target, SettingsUpdate update)
    {
        ApplyLlm(target.Llm, update.Llm);
        target.Csv.Delimiter = update.Csv.Delimiter;
        target.Csv.DecimalSeparator = update.Csv.DecimalSeparator;
        target.Csv.Encoding = update.Csv.Encoding;
        target.Csv.LockRetrySeconds = update.Csv.LockRetrySeconds;
        target.Paths.Output = string.IsNullOrWhiteSpace(update.OutputFolder) ? "output" : update.OutputFolder.Trim();
        target.Server.Port = update.Port;
    }

    /// <summary>Parts the caller did not send stay as they are.</summary>
    internal static void ApplyLlm(LlmSettings target, LlmSettingsDto update)
    {
        target.Provider = update.Provider.Trim();
        target.BaseUrl = update.BaseUrl.Trim();
        target.Model = update.Model.Trim();
        target.TimeoutSeconds = update.TimeoutSeconds;
        target.Temperature = update.Temperature;
        target.NumCtx = update.NumCtx;
        target.Think = update.Think;
        target.MockDir = update.MockDir.Trim();
        target.MockDelayMs = update.MockDelayMs;
        target.Fallback = update.Fallback?.Trim() ?? target.Fallback;
        target.LocalProvider = target.Provider is LlmProviders.Ollama or LlmProviders.OpenAiCompatible ? target.Provider : update.LocalProvider ?? target.LocalProvider;
        if (update.ClaudeCli is { } cli)
        {
            target.ClaudeCli.Path = (cli.Path ?? "").Trim().Trim('"');
            target.ClaudeCli.Model = (cli.Model ?? "").Trim();
            target.ClaudeCli.AllowExtraUsage = cli.AllowExtraUsage;
        }
        ApplyApi(target.ClaudeApi, update.ClaudeApi);
        ApplyApi(target.ZaiApi, update.ZaiApi);
        ApplyApi(target.AlibabaApi, update.AlibabaApi);
        ApplyApi(target.MistralApi, update.MistralApi);
    }

    private static void ApplyApi(PaidApiSettings target, PaidApiDto? api)
    {
        if (api is null)
            return;
        target.Model = (api.Model ?? "").Trim();
        target.MaxOutputTokens = api.MaxOutputTokens;
        target.MonthlyBudgetUsd = api.MonthlyBudgetUsd;
        if (api is { InputPrice: { } input, OutputPrice: { } output } && target.Model.Length > 0)
            target.Prices = new(target.Prices) { [target.Model] = new ModelPrice { Input = input, Output = output } };
        if (target is CloudApiSettings cloud && api.BaseUrl is { } url)
            cloud.BaseUrl = url.Trim().TrimEnd('/');
    }

    /// <summary>Rewrites only the edited keys; everything else in the file (token, worker settings, unknown keys) stays.</summary>
    private void WriteFile(SettingsUpdate update, LlmSettings newLlm)
    {
        var path = settings.SettingsFile;
        var root = (File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) : null) as JsonObject
                   ?? new JsonObject();
        JsonObject Section(string name) => root[name] as JsonObject ?? (JsonObject)(root[name] = new JsonObject());

        var llm = Section("Llm");
        llm["Provider"] = update.Llm.Provider.Trim();
        llm["BaseUrl"] = update.Llm.BaseUrl.Trim();
        llm["Model"] = update.Llm.Model.Trim();
        llm["TimeoutSeconds"] = update.Llm.TimeoutSeconds;
        llm["Temperature"] = update.Llm.Temperature;
        llm["NumCtx"] = update.Llm.NumCtx;
        llm["Think"] = update.Llm.Think;
        llm["MockDir"] = update.Llm.MockDir.Trim();
        llm["MockDelayMs"] = update.Llm.MockDelayMs;
        llm["Fallback"] = newLlm.Fallback;
        llm["LocalProvider"] = newLlm.LocalProvider;
        llm["ClaudeCli"] = JsonSerializer.SerializeToNode(newLlm.ClaudeCli);
        llm["ClaudeApi"] = JsonSerializer.SerializeToNode(newLlm.ClaudeApi);
        llm["ZaiApi"] = JsonSerializer.SerializeToNode(newLlm.ZaiApi);
        llm["AlibabaApi"] = JsonSerializer.SerializeToNode(newLlm.AlibabaApi);
        llm["MistralApi"] = JsonSerializer.SerializeToNode(newLlm.MistralApi);
        var csv = Section("Csv");
        csv["Delimiter"] = update.Csv.Delimiter;
        csv["DecimalSeparator"] = update.Csv.DecimalSeparator;
        csv["Encoding"] = update.Csv.Encoding;
        csv["LockRetrySeconds"] = update.Csv.LockRetrySeconds;
        Section("Paths")["Output"] = string.IsNullOrWhiteSpace(update.OutputFolder) ? "output" : update.OutputFolder.Trim();
        Section("Server")["Port"] = update.Port;

        if (File.Exists(path))
            File.Copy(path, path + ".bak", overwrite: true);
        SettingsBootstrapper.WriteAtomic(path, root.ToJsonString(WriteOptions));
    }

    private static string? CheckWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".efmailagent-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"A kimeneti mappa nem írható: {dir} ({ex.Message})";
        }
    }
}
