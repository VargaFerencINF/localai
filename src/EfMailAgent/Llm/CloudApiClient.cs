using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EfMailAgent.Configuration;
using EfMailAgent.Security;

namespace EfMailAgent.Llm;

/// <summary>
/// Paid APIs with the OpenAI chat format and an own key: Mistral (EU), Alibaba Cloud Model Studio (Qwen) and Z.AI (GLM). The key is read
/// per call from the secret store and never appears in a message or a log. Thinking is switched off or to its lowest level:
/// it is billed as output, and copying items out of a letter does not need it.
/// </summary>
public sealed partial class CloudApiClient(string provider, CloudApiSettings settings, ISecretStore secrets, TimeProvider time, HttpMessageHandler? handler = null) : ILlmClient
{
    private static readonly HttpMessageHandler SharedHandler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10), AllowAutoRedirect = false };
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http = new(handler ?? SharedHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _healthLock = new(1, 1);
    private (LlmHealth Health, DateTimeOffset At)? _health;

    /// <summary>Z.AI only promises valid JSON; the others enforce a schema, unless the model refused ours once.</summary>
    private volatile bool _schemaInPrompt = provider == LlmProviders.ZaiApi;

    /// <summary>
    /// Mistral: which levels a model takes is documented for some models only, so the cheapest is tried first and the next
    /// one is used from then on when it is refused. The last entry leaves the choice to the model.
    /// </summary>
    private static readonly string?[] MistralEfforts = ["none", "low", null];
    private volatile int _effort;

    public string Provider => provider;

    private string Name => LlmProviders.CloudName(provider);

    [GeneratedRegex(@"^glm-(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex GlmVersion();

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        JsonNode? body = null;
        while (body is null)
        {
            try
            {
                body = await SendAsync(HttpMethod.Post, "chat/completions", Payload(request), request.Timeout, cancellationToken);
            }
            catch (LlmTransportException ex) when (ex.Kind == LlmErrorKind.ClientError && Adapt(ex.Message))
            {
                // Refused before any work was done, so nothing was billed.
            }
        }

        var usage = body["usage"];
        var (input, output) = (Count(usage?["prompt_tokens"]), Count(usage?["completion_tokens"]));
        var choice = (body["choices"] as JsonArray)?.FirstOrDefault();
        var response = new LlmResponse(Answer(choice?["message"]?["content"]), stopwatch.Elapsed, request.Model, input, output,
            CachedTokens: Count(usage?["prompt_tokens_details"]?["cached_tokens"]),
            // Cached input is counted at the full price: the discounts differ, and the limit must not be passed because of a guess.
            CostUsd: settings.PriceOf(request.Model)?.Cost(input ?? 0, 0, 0, output ?? 0));

        return Text(choice?["finish_reason"]) switch
        {
            "stop" => response,
            "length" or "model_length" => throw new LlmTransportException(LlmErrorKind.TooLong,
                $"A válasz nem fért bele a megengedett hosszba ({settings.MaxOutputTokens} token). Emeld meg a „Leghosszabb válasz” értékét a Beállításokban, majd futtasd újra a levelet.") { Billed = response },
            "sensitive" or "content_filter" => throw new LlmTransportException(LlmErrorKind.Refused, $"A(z) {Name} tartalomszűrője visszautasította a levelet.") { Billed = response },
            var reason => throw new LlmTransportException(LlmErrorKind.Other, $"A(z) {Name} nem adott teljes választ ({reason ?? "ismeretlen ok"}).") { Billed = response },
        };
    }

    /// <summary>True when the refusal names something that can be asked in another way.</summary>
    private bool Adapt(string message)
    {
        bool Says(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (provider == LlmProviders.MistralApi && Says("reasoning") && _effort < MistralEfforts.Length - 1)
        {
            _effort++;
            return true;
        }
        if (_schemaInPrompt || !Says("schema") && !Says("response_format"))
            return false;
        // The model does not take a schema: describe it in the prompt instead. The answer is validated either way.
        _schemaInPrompt = true;
        return true;
    }

    private JsonObject Payload(LlmRequest request)
    {
        var messages = request.Messages.Select((m, i) => (JsonNode?)new JsonObject
        {
            ["role"] = m.Role,
            ["content"] = i == 0 && _schemaInPrompt ? $"{m.Content}\n\n### A válasz JSON sémája\n\nKizárólag egyetlen JSON objektumot adj vissza, amely megfelel ennek a sémának:\n{request.Schema.ToJsonString()}" : m.Content,
        });
        var payload = new JsonObject
        {
            ["model"] = request.Model,
            ["messages"] = new JsonArray([.. messages]),
            ["max_tokens"] = settings.MaxOutputTokens,
            ["temperature"] = Math.Min(request.Temperature, 1),
            ["stream"] = false,
            ["response_format"] = _schemaInPrompt ? new JsonObject { ["type"] = "json_object" } : new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = request.SchemaName, ["schema"] = request.Schema.DeepClone(), ["strict"] = true },
            },
        };
        if (provider == LlmProviders.AlibabaApi)
        {
            if (request.Model.StartsWith("qwen", StringComparison.OrdinalIgnoreCase))
                payload["enable_thinking"] = false;
        }
        else if (provider == LlmProviders.MistralApi)
        {
            if (MistralEfforts[_effort] is { } effort)
                payload["reasoning_effort"] = effort;
        }
        else if (GlmVersion().Match(request.Model) is { Success: true } match)
        {
            // From GLM-5.3 on thinking cannot be switched off, and its default is the most expensive level.
            var minor = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
            if ((int.Parse(match.Groups[1].Value), minor).CompareTo((5, 3)) >= 0)
                payload["reasoning_effort"] = "low";
            else
                payload["thinking"] = new JsonObject { ["type"] = "disabled" };
        }
        return payload;
    }

    /// <summary>Checks the key with a free request, at most hourly (every minute while something is wrong).</summary>
    public async Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        await _healthLock.WaitAsync(cancellationToken);
        try
        {
            if (_health is { } last && time.GetUtcNow() - last.At < (last.Health.Reachable ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1)))
                return last.Health;

            var stopwatch = Stopwatch.StartNew();
            string? error = null;
            try
            {
                var list = await SendAsync(HttpMethod.Get, "models", null, CheckTimeout, cancellationToken);
                // The EU endpoint serves a part of the models only.
                if (provider == LlmProviders.MistralApi && Models(list) is { Count: > 0 } models && !models.Contains(settings.Model))
                    error = $"Ez a modell nem érhető el a Mistral uniós végpontján: {settings.Model}. Válassz másikat a Beállításokban.";
            }
            catch (LlmTransportException ex) when (ex.Kind is not (LlmErrorKind.ClientError or LlmErrorKind.Configuration or LlmErrorKind.Other))
            {
                error = ex.Message;
            }
            catch (LlmTransportException)
            {
                // The server answered and did not complain about the key; the list itself is not needed.
            }
            var health = new LlmHealth(error is null, Provider, error, error is null ? [settings.Model] : [], stopwatch.Elapsed);
            _health = (health, time.GetUtcNow());
            return health;
        }
        finally
        {
            _healthLock.Release();
        }
    }

    private static HashSet<string> Models(JsonNode list) =>
        [.. (list["data"] as JsonArray ?? []).SelectMany(m => new[] { m?["id"] }.Concat(m?["aliases"] as JsonArray ?? [])).Select(Text).OfType<string>()];

    private string RequireKey()
    {
        var secret = secrets.Read(SecretNames.For(provider));
        return secret.Value ?? throw new LlmTransportException(LlmErrorKind.AuthRequired, secret.Error ?? $"Nincs megadva {Name} API-kulcs a Beállításokban.");
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonObject? payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var key = RequireKey();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, $"{settings.BaseUrl.TrimEnd('/')}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (payload is not null)
            request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.SendAsync(request, limit.Token);
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            JsonNode? body = null;
            try
            {
                body = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
            }
            var error = body is JsonObject ? body["error"] ?? (response.IsSuccessStatusCode ? null : body) : null;
            if (!response.IsSuccessStatusCode || error is not null)
                throw Classify(response, Code(error as JsonObject), WithoutLetter(Message(error as JsonObject), payload).Replace(key, "***", StringComparison.Ordinal));
            return body as JsonObject ?? throw new LlmTransportException(LlmErrorKind.Other, $"A(z) {Name} válasza nem értelmezhető.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LlmTransportException(LlmErrorKind.Timeout, $"A(z) {Name} nem válaszolt {timeout.TotalSeconds:0} másodpercen belül (időtúllépés).");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException)
        {
            if (LlmTransportException.IsConnectionLost(ex))
                throw new LlmTransportException(LlmErrorKind.ConnectionLost, $"A kapcsolat megszakadt, mielőtt a(z) {Name} válasza megérkezett.");
            throw new LlmTransportException(LlmErrorKind.Unreachable, $"A(z) {Name} nem érhető el. Ellenőrizd a címet, a gép internetkapcsolatát és a tűzfalat.");
        }
    }

    /// <summary>Some services quote the refused request; a letter must not get into the log or the job error that way.</summary>
    private static string WithoutLetter(string message, JsonObject? payload)
    {
        const int Window = 24;
        // The repair call also carries the previous answer, with the data of the letter in it.
        var letter = string.Join("\n", (payload?["messages"] as JsonArray ?? []).Skip(1).Select(m => Text(m?["content"])));
        for (var i = 0; i + Window <= message.Length; i++)
        {
            if (letter.Contains(message.Substring(i, Window), StringComparison.Ordinal))
                return "(A szolgáltató üzenete a levelet idézi, ezért nem jelenik meg.)";
        }
        return message;
    }

    private static string Code(JsonObject? error) => Text(error?["type"]) == "invalid_model" ? "invalid_model" : error?["code"]?.ToString() ?? "";

    /// <summary>A list of details quotes the refused input (the letter), so only the place and the reason are taken from it.</summary>
    private static string Message(JsonObject? error) =>
        Text(error?["message"]) ?? Text(error?["detail"])
        ?? string.Join("; ", ((error?["detail"] ?? error?["message"]?["detail"]) as JsonArray ?? []).OfType<JsonObject>().Take(3)
            .Select(d => $"{string.Join('.', (d["loc"] as JsonArray ?? []).Select(l => l?.ToString()))}: {Text(d["msg"])}"));

    /// <summary>Plain text, or a list of parts when the model thinks; the thoughts are left out.</summary>
    private static string Answer(JsonNode? content) =>
        Text(content) ?? string.Concat((content as JsonArray ?? []).Where(p => Text(p?["type"]) == "text").Select(p => Text(p?["text"])));

    /// <summary>Error codes: docs.z.ai/api-reference/api-code and the Model Studio error code page.</summary>
    private LlmTransportException Classify(HttpResponseMessage response, string code, string message)
    {
        var status = (int)response.StatusCode;
        var (kind, text) = code switch
        {
            "1113" or "1309" or "1314" or "Arrearage" or "AllocationQuota.FreeTierOnly" => (LlmErrorKind.Billing, "A fiókon elfogyott az egyenleg vagy az ingyenes keret."),
            "1308" or "1310" or "1316" or "1317" or "1318" or "1319" or "1320" or "1321" => (LlmErrorKind.UsageLimit, "A fiók kerete most elfogyott."),
            "1311" or "1315" => (LlmErrorKind.AuthRequired, "Az API-kulcs nem jogosult erre a modellre."),
            "1301" or "data_inspection_failed" or "DataInspectionFailed" => (LlmErrorKind.Refused, "A tartalomszűrő visszautasította a levelet."),
            "1211" or "1221" or "1222" or "model_not_found" or "invalid_model" => (LlmErrorKind.Configuration, $"A beállított modell nem érhető el ({settings.Model})."),
            _ when response.StatusCode is HttpStatusCode.Unauthorized => (LlmErrorKind.AuthRequired, "Az API-kulcs hibás, visszavonták, vagy nem ehhez a címhez (régióhoz) tartozik."),
            _ when response.StatusCode is HttpStatusCode.Forbidden => (LlmErrorKind.AuthRequired, "Az API-kulcs nem jogosult erre a kérésre."),
            _ when response.StatusCode is HttpStatusCode.PaymentRequired => (LlmErrorKind.Billing, "A fiókon elfogyott az egyenleg."),
            _ when response.StatusCode is HttpStatusCode.NotFound => (LlmErrorKind.Configuration, $"A beállított cím vagy modell nem érhető el ({settings.Model})."),
            _ when response.StatusCode is HttpStatusCode.TooManyRequests => (LlmErrorKind.RateLimited, "Túl sok kérés, a szolgáltató lassítást kér."),
            _ when status >= 500 => (LlmErrorKind.ServerError, "Átmeneti hiba a szolgáltatónál."),
            _ => (LlmErrorKind.ClientError, "A szolgáltató elutasította a kérést."),
        };
        return new LlmTransportException(kind, $"{Name}: {text} {HttpLlmClientBase.Shorten(message)}".Trim()) { RetryAfter = response.Headers.RetryAfter?.Delta };
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Count(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? (int)number : null;
}
