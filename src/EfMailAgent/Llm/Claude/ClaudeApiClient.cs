using System.Diagnostics;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using EfMailAgent.Configuration;
using EfMailAgent.Security;

namespace EfMailAgent.Llm.Claude;

/// <summary>
/// Claude API with the official SDK: one request per letter, structured output, no tools. The SDK retries short hiccups
/// itself (twice, with retry-after); what is left becomes a typed error for the queue. The key is read per call from the
/// secret store and never appears in a message or a log.
/// </summary>
public sealed class ClaudeApiClient(ClaudeApiSettings settings, ISecretStore secrets, TimeProvider time, HttpMessageHandler? handler = null,
    string baseUrl = ClaudeApiClient.DefaultBaseUrl) : ILlmClient
{
    public const string DefaultBaseUrl = "https://api.anthropic.com";
    private static readonly HttpMessageHandler SharedHandler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _healthLock = new(1, 1);
    private (LlmHealth Health, DateTimeOffset At)? _health;

    public string Provider => LlmProviders.ClaudeApi;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var key = RequireKey();
        var parameters = new MessageCreateParams
        {
            // No temperature: current Claude models refuse it. Thinking stays on the model's default.
            Model = request.Model,
            MaxTokens = settings.MaxOutputTokens,
            System = request.Messages[0].Content,
            Messages = [.. request.Messages.Skip(1).Select(ToParam)],
            OutputConfig = new OutputConfig
            {
                Format = new JsonOutputFormat { Schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.Schema.ToJsonString())! },
            },
        };

        var stopwatch = Stopwatch.StartNew();
        var message = await CallAsync(key, request.Timeout, (client, token) => client.Messages.Create(parameters, token), cancellationToken);
        var usage = message.Usage;
        var cached = usage.CacheReadInputTokens ?? 0;
        var written = usage.CacheCreationInputTokens ?? 0;
        var text = string.Concat(message.Content.Select(b => b.Value).OfType<TextBlock>().Select(b => b.Text));
        var response = new LlmResponse(text, stopwatch.Elapsed, request.Model, (int)(usage.InputTokens + cached + written), (int)usage.OutputTokens,
            CachedTokens: (int)cached, CostUsd: settings.PriceOf(request.Model)?.Cost(usage.InputTokens, written, cached, usage.OutputTokens));

        return message.StopReason?.Raw() switch
        {
            "end_turn" or "stop_sequence" => response,
            "refusal" => throw new LlmTransportException(LlmErrorKind.Refused, "A Claude visszautasította a kérést.") { Billed = response },
            "max_tokens" => throw new LlmTransportException(LlmErrorKind.TooLong,
                $"A válasz nem fért bele a megengedett hosszba ({settings.MaxOutputTokens} token). Emeld meg a „Leghosszabb válasz” értékét a Beállításokban, majd futtasd újra a levelet.") { Billed = response },
            var reason => throw new LlmTransportException(LlmErrorKind.Other, $"A Claude nem adott teljes választ ({reason ?? "ismeretlen ok"}).") { Billed = response },
        };
    }

    /// <summary>Checks the key and the model with a free request, at most hourly (every minute while something is wrong).</summary>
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
                await CallAsync(RequireKey(), CheckTimeout, (client, token) => client.Models.Retrieve(settings.Model, cancellationToken: token), cancellationToken);
            }
            catch (LlmTransportException ex)
            {
                error = ex.Message;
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

    private static MessageParam ToParam(LlmMessage message) =>
        message.Role == LlmRoles.Assistant ? new AssistantMessageParam { Content = message.Content } : new UserMessageParam { Content = message.Content };

    private string RequireKey()
    {
        var secret = secrets.Read(SecretNames.ClaudeApiKey);
        return secret.Value ?? throw new LlmTransportException(LlmErrorKind.AuthRequired, secret.Error ?? "Nincs megadva Claude API-kulcs a Beállításokban.");
    }

    private async Task<T> CallAsync<T>(string key, TimeSpan timeout, Func<AnthropicClient, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout); // over the SDK's own retries too
        var retryAfter = new RetryAfterReader(handler ?? SharedHandler);
        using var http = new HttpClient(retryAfter, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        // Key and address are set explicitly, so variables of the machine cannot send the letter to another address or account.
        var client = new AnthropicClient { ApiKey = key, BaseUrl = baseUrl, HttpClient = http, Timeout = timeout, MaxRetries = settings.QuickRetries };

        LlmTransportException Error(LlmErrorKind kind, string text, Exception inner) =>
            // The inner exception is not passed on: it could be logged with the request.
            new(kind, $"{text} {Detail(inner, key)}".Trim()) { RetryAfter = retryAfter.Last };
        try
        {
            return await call(client, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LlmTransportException(LlmErrorKind.Timeout, $"A Claude API nem válaszolt {timeout.TotalSeconds:0} másodpercen belül (időtúllépés).");
        }
        catch (AnthropicServiceException ex) when (IsBilling(ex))
        {
            throw Error(LlmErrorKind.Billing, "A Claude API-fiókon elfogyott az egyenleg, vagy fizetési gond van.", ex);
        }
        catch (Exception ex) when (ex is AnthropicUnauthorizedException or AnthropicForbiddenException)
        {
            throw Error(LlmErrorKind.AuthRequired, "A Claude API-kulcs hibás, visszavonták, vagy nincs hozzá jogosultság.", ex);
        }
        catch (AnthropicNotFoundException ex)
        {
            throw Error(LlmErrorKind.Configuration, $"A beállított Claude modell nem érhető el ({settings.Model}).", ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw Error(LlmErrorKind.RateLimited, "A Claude API túl sok kérést jelez.", ex);
        }
        catch (Anthropic5xxException ex)
        {
            throw Error(LlmErrorKind.ServerError, "A Claude API átmeneti hibát jelez.", ex);
        }
        catch (Anthropic4xxException ex)
        {
            throw Error(LlmErrorKind.ClientError, "A Claude API elutasította a kérést.", ex);
        }
        catch (Exception ex) when (ex is AnthropicIOException or HttpRequestException)
        {
            if (LlmTransportException.IsConnectionLost(ex))
                throw new LlmTransportException(LlmErrorKind.ConnectionLost, "A kapcsolat megszakadt, mielőtt a Claude API válasza megérkezett.");
            throw new LlmTransportException(LlmErrorKind.Unreachable, "A Claude API nem érhető el. Ellenőrizd a gép internetkapcsolatát és a tűzfalat.");
        }
        catch (AnthropicException ex)
        {
            throw Error(LlmErrorKind.Other, "A Claude API válasza nem értelmezhető.", ex);
        }
    }

    private static bool IsBilling(AnthropicServiceException ex) =>
        ex.Type?.Raw() == "billing_error"
        || ex.ErrorCode is { } code && (code.Contains("spend_limit") || code.Contains("billing") || code.Contains("on_hold"))
        || ex.ApiMessage?.Contains("credit balance", StringComparison.OrdinalIgnoreCase) == true;

    private static string Detail(Exception ex, string key) =>
        HttpLlmClientBase.Shorten(((ex as AnthropicServiceException)?.ApiMessage ?? "").Replace(key, "***", StringComparison.Ordinal));

    /// <summary>The SDK's exceptions do not carry the retry-after header, so it is read on the way.</summary>
    private sealed class RetryAfterReader(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public TimeSpan? Last { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken);
            }
            catch (Exception ex) when (LlmTransportException.IsConnectionLost(ex))
            {
                // Not an exception the SDK knows, so it does not send the letter again on its own: every such call may be
                // billed, and only the queue counts them.
                throw new LlmTransportException(LlmErrorKind.ConnectionLost, "A kapcsolat megszakadt, mielőtt a Claude API válasza megérkezett.");
            }
            Last = response.Headers.RetryAfter?.Delta;
            return response;
        }
    }
}
