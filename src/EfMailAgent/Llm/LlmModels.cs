using System.Text.Json.Nodes;

namespace EfMailAgent.Llm;

public static class LlmRoles
{
    public const string System = "system";
    public const string User = "user";
    public const string Assistant = "assistant";
}

public sealed record LlmMessage(string Role, string Content);

/// <summary>One chat completion request. JobId/RuleId/Subject/MessageId are context (used by the mock provider).</summary>
public sealed record LlmRequest
{
    public required IReadOnlyList<LlmMessage> Messages { get; init; }
    public required JsonObject Schema { get; init; }
    public required string SchemaName { get; init; }
    public string Model { get; init; } = "";

    /// <summary>The model named in the rule, if any (for choosing the model of a substitute provider).</summary>
    public string? RuleModel { get; init; }
    public double Temperature { get; init; }
    public int NumCtx { get; init; }
    public bool Think { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);

    public string? JobId { get; init; }
    public string? RuleId { get; init; }
    public string? Subject { get; init; }
    public string? MessageId { get; init; }

    /// <summary>True for the repair call (the request contains the invalid answer and the validation errors).</summary>
    public bool IsRepair => Messages.Count > 2;
}

public sealed record LlmResponse(string Content, TimeSpan Duration, string? Model = null, int? PromptTokens = null, int? CompletionTokens = null,
    double? TokensPerSecond = null, int? CachedTokens = null, decimal? CostUsd = null, string? Provider = null);

/// <summary>Token counts and generation speed of the LLM call(s) of one job (Teljesítmény page, job details).</summary>
public sealed record LlmUsage(int? PromptTokens, int? OutputTokens, double? TokensPerSecond, string? Model, decimal? CostUsd = null, string? Provider = null)
{
    /// <summary>Sums the calls; the speed is weighted by the output tokens of each call.</summary>
    public static LlmUsage? From(params LlmResponse?[] responses)
    {
        var calls = responses.OfType<LlmResponse>().ToList();
        if (calls.Count == 0)
            return null;
        int? Sum(Func<LlmResponse, int?> pick) => calls.Any(c => pick(c) is not null) ? calls.Sum(c => pick(c) ?? 0) : null;
        var timed = calls.Where(c => c.CompletionTokens is > 0 && c.TokensPerSecond is > 0).ToList();
        double? speed = timed.Count == 0 ? null
            : timed.Sum(c => (double)c.CompletionTokens!.Value) / timed.Sum(c => c.CompletionTokens!.Value / c.TokensPerSecond!.Value);
        return new LlmUsage(Sum(c => c.PromptTokens), Sum(c => c.CompletionTokens), speed is null ? null : Math.Round(speed.Value, 1),
            calls.Select(c => c.Model).LastOrDefault(m => m is not null),
            calls.Any(c => c.CostUsd is not null) ? calls.Sum(c => c.CostUsd ?? 0) : null,
            calls.Select(c => c.Provider).LastOrDefault(p => p is not null));
    }
}

public sealed record LlmHealth(bool Reachable, string Provider, string? Error, IReadOnlyList<string> Models, TimeSpan Duration);

public enum LlmErrorKind
{
    /// <summary>Server not reachable (connection refused, DNS). The worker pauses; job attempts are not used up.</summary>
    Unreachable,

    /// <summary>Configuration problem (e.g. no model set). Treated like <see cref="Unreachable"/>.</summary>
    Configuration,

    /// <summary>No answer within the configured timeout. Counts as an attempt.</summary>
    Timeout,

    /// <summary>The connection broke while waiting for the answer. The provider may have done (and billed) the work: counts as an attempt.</summary>
    ConnectionLost,

    /// <summary>HTTP 5xx. Counts as an attempt.</summary>
    ServerError,

    /// <summary>HTTP 4xx (e.g. unknown model). Counts as an attempt.</summary>
    ClientError,

    /// <summary>HTTP 429. Counts as an attempt; the server's retry-after is respected.</summary>
    RateLimited,

    /// <summary>The model declined to answer. Trying again would not help: the job fails at once.</summary>
    Refused,

    /// <summary>The answer did not fit into the configured length. The same call would be cut and billed again: the job fails at once.</summary>
    TooLong,

    /// <summary>The usage allowance is used up until <see cref="LlmTransportException.ResumeAt"/>. Processing pauses.</summary>
    UsageLimit,

    /// <summary>Not signed in or wrong key. Processing pauses until somebody fixes it.</summary>
    AuthRequired,

    /// <summary>No credit left at the provider. Processing pauses until somebody fixes it.</summary>
    Billing,

    /// <summary>The monthly cost limit set in the program is reached. Processing pauses.</summary>
    BudgetReached,

    /// <summary>Anything else (malformed envelope, missing mock answer). Counts as an attempt.</summary>
    Other,
}

/// <summary>A transport-level failure: the model gave no usable answer at all (as opposed to an invalid answer).</summary>
public sealed class LlmTransportException(LlmErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public LlmErrorKind Kind { get; } = kind;

    /// <summary>The provider that failed.</summary>
    public string? Provider { get; set; }

    /// <summary>When the provider accepts calls again (usage limit), if known.</summary>
    public DateTimeOffset? ResumeAt { get; init; }

    /// <summary>Set when the failed call was billed: its tokens and cost still count.</summary>
    public LlmResponse? Billed { get; set; }

    /// <summary>The first answer when the repair call failed.</summary>
    public LlmResponse? Earlier { get; set; }

    /// <summary>Tokens and cost of all calls of the attempt, as far as known.</summary>
    public LlmUsage? Usage => (Earlier, Billed) switch
    {
        (null, null) => null,
        ({ } first, { } second) => LlmUsage.From(first, second),
        var (first, second) => LlmUsage.From((first ?? second)!),
    };

    /// <summary>Minimum wait asked for by the provider (HTTP retry-after).</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>True when no job can succeed until the reason is gone: the whole queue pauses and no attempt is lost.</summary>
    public bool BlocksProvider => Kind is LlmErrorKind.UsageLimit or LlmErrorKind.AuthRequired or LlmErrorKind.Billing or LlmErrorKind.BudgetReached;

    /// <summary>Broken after the request went out, as opposed to a server that could not be reached at all.</summary>
    public static bool IsConnectionLost(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError })
                return false;
            if (ex is HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded } or HttpIOException || ex is IOException && ex.GetType() == typeof(IOException))
                return true;
        }
        return false;
    }

    /// <summary>True when the same letter would fail in the same way again.</summary>
    public bool IsFinal => Kind is LlmErrorKind.Refused or LlmErrorKind.TooLong;

    /// <summary>When true the job should not lose an attempt and the worker should pause.</summary>
    public bool IsOutage => Kind is LlmErrorKind.Unreachable or LlmErrorKind.Configuration;
}

public interface ILlmClient
{
    string Provider { get; }

    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);

    Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken);
}
