namespace EfMailAgent.Configuration;

/// <summary>Root of appsettings.json. Property names are PascalCase in the file, as is usual for .NET configuration.</summary>
public sealed class AppSettings
{
    public ServerSettings Server { get; set; } = new();
    public LlmSettings Llm { get; set; } = new();
    public PathSettings Paths { get; set; } = new();
    public CsvSettings Csv { get; set; } = new();
    public AppGeneralSettings App { get; set; } = new();
    public WorkerSettings Worker { get; set; } = new();
}

public sealed class ServerSettings
{
    public const int DefaultPort = 47811;

    public int Port { get; set; } = DefaultPort;

    /// <summary>Shared secret for the X-EfMailAgent-Token header (32 random bytes, base64url).</summary>
    public string Token { get; set; } = "";
}

public static class LlmProviders
{
    public const string Ollama = "ollama";
    public const string OpenAiCompatible = "openai_compatible";
    public const string ClaudeCli = "claude_cli";
    public const string ClaudeApi = "claude_api";
    public const string Mock = "mock";

    public static readonly IReadOnlyList<string> All = [Ollama, OpenAiCompatible, ClaudeCli, ClaudeApi, Mock];

    /// <summary>Providers that send the letters out of this machine.</summary>
    public static bool IsCloud(string provider) => provider is ClaudeCli or ClaudeApi;
}

public static class LlmFallbacks
{
    public const string Local = "local";
    public const string ClaudeCli = "claude_cli";

    public static readonly IReadOnlyList<string> All = ["", Local, ClaudeCli];
}

public sealed class LlmSettings
{
    public string Provider { get; set; } = LlmProviders.Ollama;
    public string BaseUrl { get; set; } = "http://127.0.0.1:11434";
    public string Model { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 300;
    public double Temperature { get; set; }

    /// <summary>Context window for Ollama. Ollama's own default is small and silently truncates long prompts.</summary>
    public int NumCtx { get; set; } = 16384;

    /// <summary>Ollama "think" flag. Off by default: reasoning models may otherwise put the JSON into the thinking field.</summary>
    public bool Think { get; set; }

    /// <summary>Folder with simulated answers for the "mock" provider (see docs/DEV_MODE.md).</summary>
    public string MockDir { get; set; } = "";

    public int MockDelayMs { get; set; } = 1500;

    /// <summary>Settings of the claude_cli provider (installed Claude Code, subscription sign-in).</summary>
    public ClaudeCliSettings ClaudeCli { get; set; } = new();

    /// <summary>Settings of the claude_api provider. The key is not here: it is encrypted in the data folder.</summary>
    public ClaudeApiSettings ClaudeApi { get; set; } = new();

    /// <summary>The kind of local server used last (ollama or openai_compatible), kept while a Claude provider is active.</summary>
    public string LocalProvider { get; set; } = LlmProviders.Ollama;

    /// <summary>
    /// Substitute while the chosen provider cannot work: empty (default, off), "local" or "claude_cli". The paid API is not
    /// possible here on purpose: the program must never start to use it on its own.
    /// </summary>
    public string Fallback { get; set; } = "";

    /// <summary>Provider name of the substitute; null when it is off or the same as the active one.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FallbackProvider
    {
        get
        {
            var provider = Fallback switch { LlmFallbacks.Local => LocalProvider, LlmFallbacks.ClaudeCli => LlmProviders.ClaudeCli, _ => null };
            return provider == Provider ? null : provider;
        }
    }

    /// <summary>The model of the active provider. A rule's own llm.model names a local model, so it does not apply to Claude.</summary>
    public string ModelFor(string? ruleModel) => ModelFor(Provider, ruleModel);

    public string ModelFor(string provider, string? ruleModel) => provider switch
    {
        LlmProviders.ClaudeCli => ClaudeCli.Model,
        LlmProviders.ClaudeApi => ClaudeApi.Model,
        _ => ruleModel ?? Model,
    };
}

public sealed class ClaudeApiSettings
{
    public string Model { get; set; } = "claude-haiku-5-5";

    /// <summary>Upper limit of one answer, thinking included. Only what is used is billed.</summary>
    public int MaxOutputTokens { get; set; } = 32000;

    /// <summary>Retries inside one attempt (429, 5xx, network), by the SDK; after that the queue's own backoff applies.</summary>
    public int QuickRetries { get; set; } = 2;

    /// <summary>Processing stops for the rest of the month when the estimated cost reaches this. 0: no limit.</summary>
    public decimal MonthlyBudgetUsd { get; set; }

    /// <summary>USD per million tokens, for the cost estimate. Prices of 2026-12; check them on the Claude pricing page.</summary>
    public Dictionary<string, ModelPrice> Prices { get; set; } = new()
    {
        ["claude-haiku-5-5"] = new() { Input = 0.10m, Output = 0.50m },
        ["claude-sonnet-5-6"] = new() { Input = 2m, Output = 10m },
        ["claude-opus-5-6"] = new() { Input = 4m, Output = 20m },
    };

    public ModelPrice? PriceOf(string model) => Prices.GetValueOrDefault(model);
}

public sealed class ModelPrice
{
    public decimal Input { get; set; }
    public decimal Output { get; set; }

    /// <summary>Cache writes cost 1.25 times, reads a tenth of the input price.</summary>
    public decimal Cost(long input, long cacheWrite, long cacheRead, long output) =>
        (Input * (input + 1.25m * cacheWrite + 0.1m * cacheRead) + Output * output) / 1_000_000m;
}

public sealed class ClaudeCliSettings
{
    /// <summary>Full path of claude.exe; empty: the default install folder of the user, then the PATH.</summary>
    public string Path { get; set; } = "";

    public string Model { get; set; } = "claude-haiku-5-5";

    /// <summary>False: processing stops when the allowance is used up, even if the account would allow paid extra usage.</summary>
    public bool AllowExtraUsage { get; set; }
}

/// <summary>Relative paths are resolved against the data directory.</summary>
public sealed class PathSettings
{
    public string Rules { get; set; } = "rules";
    public string Output { get; set; } = "output";
    public string Data { get; set; } = "data";
    public string Logs { get; set; } = "logs";
}

public static class CsvEncodings
{
    public const string Utf8Bom = "utf-8-bom";
    public const string Utf8 = "utf-8";
}

public sealed class CsvSettings
{
    public string Delimiter { get; set; } = ";";
    public string DecimalSeparator { get; set; } = ",";
    public string Encoding { get; set; } = CsvEncodings.Utf8Bom;

    /// <summary>How long to keep retrying when the CSV file is locked (e.g. open in Excel) before writing a _pending_ file.</summary>
    public int LockRetrySeconds { get; set; } = 600;

    public int LockRetryIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Text cells starting with = + - @ (or tab / CR) get a leading apostrophe so Excel never runs them as formulas
    /// (CSV injection: subjects and extracted texts come from outside). Number columns are not affected.
    /// </summary>
    public bool EscapeFormulas { get; set; } = true;
}

public sealed class AppGeneralSettings
{
    /// <summary>IANA or Windows time zone id used for every local timestamp we write (CSV, prompts).</summary>
    public string TimeZone { get; set; } = "Europe/Budapest";
}

public sealed class WorkerSettings
{
    public static readonly int[] DefaultRetryDelaysSeconds = [30, 120, 600];

    /// <summary>
    /// Backoff before each retry after a transport error. One initial attempt plus one retry per entry
    /// (default: 30 s, 2 min, 10 min, i.e. 4 attempts in total). Null or empty means the default.
    /// </summary>
    public int[]? RetryDelaysSeconds { get; set; }

    /// <summary>How long the worker pauses when the LLM server is unreachable; such pauses do not use up attempts.</summary>
    public int LlmOutagePauseSeconds { get; set; } = 30;

    /// <summary>Safety poll interval while the queue is empty (new jobs also wake the worker immediately).</summary>
    public int IdlePollMilliseconds { get; set; } = 2000;

    public IReadOnlyList<TimeSpan> EffectiveRetryDelays =>
        (RetryDelaysSeconds is { Length: > 0 } ? RetryDelaysSeconds : DefaultRetryDelaysSeconds)
        .Select(s => TimeSpan.FromSeconds(s)).ToArray();

    public int MaxAttempts => EffectiveRetryDelays.Count + 1;
}
