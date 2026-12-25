using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;

namespace EfMailAgent.Llm.Claude;

/// <summary>
/// Claude through the installed Claude Code with the subscription sign-in of the Windows user. One call at a time, no tools,
/// no session files; the letter goes in on stdin, never on the command line. The stream-json output is used because only
/// that form tells when a used-up allowance is available again.
/// </summary>
public sealed class ClaudeCliClient(ClaudeCli cli, ClaudeCliSettings settings, TimeProvider time) : ILlmClient
{
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>init.apiKeySource values that mean "no API key": anything else would be billed separately.</summary>
    private static readonly string[] SubscriptionSources = ["none", "oauth"];

    private DateTimeOffset? _extraUsageUntil;

    public string Provider => LlmProviders.ClaudeCli;

    public ClaudeCli Cli => cli;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        if (_extraUsageUntil is { } until && until > time.GetUtcNow() && !settings.AllowExtraUsage)
            throw ExtraUsage(until);

        await OneAtATime.WaitAsync(cancellationToken);
        var promptFile = Path.Combine(cli.WorkRoot, $"prompt-{Guid.NewGuid():N}.txt");
        try
        {
            Directory.CreateDirectory(cli.WorkRoot);
            foreach (var left in Directory.EnumerateFiles(cli.WorkRoot, "prompt-*.txt").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
                Remove(left);
            await File.WriteAllTextAsync(promptFile, request.Messages[0].Content, Utf8, cancellationToken);
            var stopwatch = Stopwatch.StartNew();
            var stream = new StreamReading();
            var result = await cli.RunAsync(Arguments(request, promptFile), BuildInput(request.Messages), request.Timeout, stream.OnLine, cancellationToken);
            if (stream.ExtraUsage)
                _extraUsageUntil = stream.ResetsAt ?? time.GetUtcNow().AddHours(1);
            return ToResponse(stream, result, request, stopwatch.Elapsed);
        }
        finally
        {
            // Whatever happens to the file (a virus scanner may hold it), the next call has to be let in.
            OneAtATime.Release();
            Remove(promptFile);
        }
    }

    private static void Remove(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Removed by a later call.
        }
    }

    public async Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var status = await cli.GetStatusAsync(TimeSpan.FromHours(1), cancellationToken);
        return new LlmHealth(status.Usable, Provider, status.Error, status.Usable ? [settings.Model] : [], stopwatch.Elapsed);
    }

    internal static IReadOnlyList<string> Arguments(LlmRequest request, string promptFile) =>
    [
        "-p", "--output-format", "stream-json", "--verbose",
        "--json-schema", request.Schema.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
        "--tools", "", "--disallowedTools", "mcp__*", "--strict-mcp-config", "--safe-mode", "--no-session-persistence", "--permission-prompts", "none",
        "--model", request.Model, "--system-prompt-file", promptFile,
    ];

    /// <summary>One text on stdin: the user message, and for the repair call the wrong answer and its errors after it.</summary>
    internal static string BuildInput(IReadOnlyList<LlmMessage> messages) =>
        string.Join("\n\n", messages.Skip(1).Select(m => m.Role == LlmRoles.Assistant ? $"Az előző válaszod:\n{m.Content}" : m.Content));

    private LlmResponse ToResponse(StreamReading stream, ProcessExit process, LlmRequest request, TimeSpan duration)
    {
        if (stream.KeySource is { } source && !SubscriptionSources.Contains(source))
            throw new LlmTransportException(LlmErrorKind.AuthRequired,
                $"A Claude Code nem az előfizetést, hanem API-kulcsot használna ({source}), ezért a hívást leállítottam. Jelentkezz be az előfizetéses fiókkal: claude auth login");
        if (stream.FatalRetry is { } retry)
            throw Map(null, retry, "", stream);
        if (process.TimedOut && stream.Result is null)
            throw new LlmTransportException(LlmErrorKind.Timeout, $"A Claude Code nem válaszolt {request.Timeout.TotalSeconds:0} másodpercen belül (időtúllépés), a folyamatot leállítottam.");
        if (stream.Result is not { } result)
            throw new LlmTransportException(LlmErrorKind.Other,
                $"A Claude Code válasz nélkül állt le (kilépési kód: {process.ExitCode}). {HttpLlmClientBase.Shorten(process.Errors)}".Trim());

        if (result["is_error"]?.GetValueKind() != JsonValueKind.False)
            throw Map(Number(result, "api_error_status"), ClaudeCli.Text(result, "api_error_type"), ClaudeCli.Text(result, "result") ?? process.Errors, stream);
        if (ClaudeCli.Text(result, "stop_reason") == "refusal")
            throw new LlmTransportException(LlmErrorKind.Refused, "A Claude visszautasította a kérést.");
        if (result["structured_output"] is not JsonObject output)
            throw new LlmTransportException(LlmErrorKind.Other, "A Claude válaszából hiányzik a sémának megfelelő eredmény (structured_output).");

        var usage = result["usage"];
        var cached = Number(usage, "cache_read_input_tokens") ?? 0;
        var input = (Number(usage, "input_tokens") ?? 0) + (Number(usage, "cache_creation_input_tokens") ?? 0) + cached;
        // No cost: the call is covered by the subscription, total_cost_usd is only what the API would have charged.
        return new LlmResponse(output.ToJsonString(), duration, request.Model, input, Number(usage, "output_tokens"), CachedTokens: cached);
    }

    /// <summary>Turns the error of Claude Code into a typed one. The texts are only used where there is no code.</summary>
    private LlmTransportException Map(int? status, string? type, string message, StreamReading stream)
    {
        bool Says(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);
        var shown = HttpLlmClientBase.Shorten(message);

        if (status is 401 or 403 || type is "authentication_error" or "authentication_failed" or "permission_error" or "oauth_org_not_allowed" or "account_on_hold"
            || Says("/login") || Says("not logged in") || Says("login expired"))
            return new LlmTransportException(LlmErrorKind.AuthRequired,
                $"A Claude-belépés hiányzik vagy lejárt. A(z) {Environment.UserName} Windows-felhasználóval futtasd: claude auth login. {shown}".Trim());
        if (status == 402 || type == "billing_error" || Says("credit balance"))
            return new LlmTransportException(LlmErrorKind.Billing, $"A Claude-fiókkal fizetési gond van. {shown}".Trim());
        if (stream.Rejected || Says("hit your") && Says("limit"))
            return new LlmTransportException(LlmErrorKind.UsageLimit, "Elfogyott a Claude-előfizetés kerete.") { ResumeAt = stream.ResetsAt > time.GetUtcNow() ? stream.ResetsAt : null };
        if (status == 429)
            return new LlmTransportException(LlmErrorKind.RateLimited, "A Claude átmenetileg túl sok kérést jelez.");
        if (status >= 500 || type is "overloaded_error" or "api_error")
            return new LlmTransportException(LlmErrorKind.ServerError, $"A Claude szolgáltatás átmeneti hibát jelez. {shown}".Trim());
        if (status == 404)
            return new LlmTransportException(LlmErrorKind.Configuration, $"A beállított Claude modell nem érhető el ({settings.Model}).");
        return new LlmTransportException(status >= 400 ? LlmErrorKind.ClientError : LlmErrorKind.Other, $"A Claude Code hibát jelzett. {shown}".Trim());
    }

    private static LlmTransportException ExtraUsage(DateTimeOffset until) =>
        new(LlmErrorKind.UsageLimit, "Az előfizetés kerete elfogyott, a további használat külön pénzbe kerülne, ezért a feldolgozás megállt.") { ResumeAt = until };

    private static int? Number(JsonNode? node, string name) =>
        node is JsonObject obj && obj[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.GetValue<int>() : null;

    /// <summary>Collects what matters from the event lines and stops a call that can no longer succeed or must not go on.</summary>
    private sealed class StreamReading
    {
        private static readonly string[] FatalErrors = ["authentication_failed", "oauth_org_not_allowed", "account_on_hold", "billing_error"];

        public string? KeySource { get; private set; }
        public string? FatalRetry { get; private set; }
        public JsonObject? Result { get; private set; }
        public bool Rejected { get; private set; }
        public bool ExtraUsage { get; private set; }
        public DateTimeOffset? ResetsAt { get; private set; }

        public bool OnLine(string line)
        {
            if (ClaudeCli.ParseObject(line) is not { } message)
                return true;
            switch (ClaudeCli.Text(message, "type"), ClaudeCli.Text(message, "subtype"))
            {
                case ("system", "init"):
                    KeySource = ClaudeCli.Text(message, "apiKeySource");
                    return KeySource is null || SubscriptionSources.Contains(KeySource);
                case ("system", "api_retry"):
                    // Claude Code keeps trying for minutes with a bad sign-in; waiting would only block the queue.
                    if (ClaudeCli.Text(message, "error") is { } error && FatalErrors.Contains(error))
                    {
                        FatalRetry = error;
                        return false;
                    }
                    return true;
                case ("rate_limit_event", _) when message["rate_limit_info"] is JsonObject info:
                    Rejected = ClaudeCli.Text(info, "status") == "rejected";
                    ExtraUsage |= info["isUsingOverage"]?.GetValueKind() == JsonValueKind.True;
                    if (info["resetsAt"] is JsonValue at && at.GetValueKind() == JsonValueKind.Number)
                        ResetsAt = DateTimeOffset.FromUnixTimeSeconds((long)at.GetValue<double>());
                    return true;
                case ("result", _):
                    Result = message;
                    return true;
                default:
                    return true;
            }
        }
    }
}
