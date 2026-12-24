using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Llm.Claude;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using EfMailAgent.Security;
using EfMailAgent.Tests.Fakes;

namespace EfMailAgent.Tests.Llm;

/// <summary>claude_api with the real SDK against scripted HTTP answers.</summary>
public sealed class ClaudeApiTests
{
    private const string Key = "sk-ant-api03-titkos-kulcs-ABCD";
    private readonly TestClock _clock = new();
    private readonly ClaudeApiSettings _settings = new() { QuickRetries = 0 };
    private readonly MemorySecrets _secrets = new() { Value = Key };

    private sealed class MemorySecrets : ISecretStore
    {
        public string? Value { get; set; }
        public StoredSecret Read(string name) => new(Value, null);
        public void Save(string name, string value) => Value = value;
        public void Delete(string name) => Value = null;
    }

    private sealed class Server(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        /// <summary>Header names and values at the moment of sending (the SDK clears the request afterwards).</summary>
        public List<string> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Headers.Add(string.Join("\n", request.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}")));
            Calls.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return answers[Math.Min(Calls.Count, answers.Length) - 1]();
        }
    }

    private static Func<HttpResponseMessage> Json(HttpStatusCode status, string body, int? retryAfter = null) => () =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } seconds)
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        return response;
    };

    private static Func<HttpResponseMessage> Message(string text, string stop = "end_turn", int input = 2000, int output = 1000) =>
        Json(HttpStatusCode.OK, new JsonObject
        {
            ["id"] = "msg_1", ["type"] = "message", ["role"] = "assistant", ["model"] = "claude-haiku-5-5", ["stop_reason"] = stop, ["stop_sequence"] = null,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "x" }, new JsonObject { ["type"] = "text", ["text"] = text }),
            ["usage"] = new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output, ["cache_creation_input_tokens"] = 0, ["cache_read_input_tokens"] = 0 },
        }.ToJsonString());

    private static Func<HttpResponseMessage> Error(int status, string type, string message, int? retryAfter = null) =>
        Json((HttpStatusCode)status, $$"""{"type": "error", "error": {"type": "{{type}}", "message": "{{message}}"}, "request_id": "req_1"}""", retryAfter);

    private ClaudeApiClient Client(HttpMessageHandler server) => new(_settings, _secrets, _clock, server);

    private static LlmRequest Request(int timeoutSeconds = 20, string body = "<email>\nőű\n</email>") => new()
    {
        Messages = [new(LlmRoles.System, "Rendszer"), new(LlmRoles.User, body)],
        Schema = OrderSchema.Build(null),
        SchemaName = "eloreendeles",
        Model = "claude-haiku-5-5",
        Temperature = 0,
        Timeout = TimeSpan.FromSeconds(timeoutSeconds),
    };

    [Fact]
    public async Task Request_uses_structured_output_without_tools_or_temperature()
    {
        var server = new Server(Message("{\"a\": \"ő\"}"));
        var response = await Client(server).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("{\"a\": \"ő\"}", response.Content);
        var (request, text) = Assert.Single(server.Calls);
        Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.GetLeftPart(UriPartial.Path));
        Assert.Contains($"Authorization: Bearer {Key}", server.Headers[0]); // how this SDK sends an API key
        var body = JsonNode.Parse(text)!.AsObject();
        Assert.True(JsonNode.DeepEquals(OrderSchema.Build(null), body["output_config"]!["format"]!["schema"]));
        Assert.Equal("json_schema", body["output_config"]!["format"]!["type"]!.GetValue<string>());
        Assert.Equal("Rendszer", body["system"]!.GetValue<string>());
        Assert.Contains("őű", body["messages"]![0]!["content"]!.GetValue<string>());
        foreach (var absent in new[] { "tools", "temperature", "tool_choice" })
            Assert.False(body.ContainsKey(absent), absent);
        Assert.Equal((2000, 1000, 0.0007m), (response.PromptTokens, response.CompletionTokens, response.CostUsd));
    }

    [Theory]
    [InlineData(401, "authentication_error", "invalid x-api-key", LlmErrorKind.AuthRequired)]
    [InlineData(403, "permission_error", "no", LlmErrorKind.AuthRequired)]
    [InlineData(402, "billing_error", "pay", LlmErrorKind.Billing)]
    [InlineData(400, "invalid_request_error", "Your credit balance is too low to access the Anthropic API.", LlmErrorKind.Billing)]
    [InlineData(400, "invalid_request_error", "bad", LlmErrorKind.ClientError)]
    [InlineData(404, "not_found_error", "model", LlmErrorKind.Configuration)]
    [InlineData(500, "api_error", "x", LlmErrorKind.ServerError)]
    [InlineData(529, "overloaded_error", "x", LlmErrorKind.ServerError)]
    public async Task Errors_are_typed_and_not_retried_when_it_would_not_help(int status, string type, string message, LlmErrorKind kind)
    {
        _settings.QuickRetries = status >= 500 ? 0 : 2;
        var server = new Server(Error(status, type, message));
        var error = await Assert.ThrowsAsync<LlmTransportException>(() => Client(server).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal(kind, error.Kind);
        Assert.Single(server.Calls);
    }

    [Fact]
    public async Task Too_many_requests_passes_on_retry_after_and_a_short_hiccup_is_retried_by_the_sdk()
    {
        var limited = await Assert.ThrowsAsync<LlmTransportException>(() =>
            Client(new Server(Error(429, "rate_limit_error", "slow down", retryAfter: 90))).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal((LlmErrorKind.RateLimited, TimeSpan.FromSeconds(90)), (limited.Kind, limited.RetryAfter));

        _settings.QuickRetries = 2;
        var server = new Server(Error(529, "overloaded_error", "x", retryAfter: 0), Message("{}"));
        Assert.Equal("{}", (await Client(server).CompleteAsync(Request(), CancellationToken.None)).Content);
        Assert.Equal(2, server.Calls.Count);
    }

    [Fact]
    public async Task Key_never_appears_in_an_error()
    {
        var error = await Assert.ThrowsAsync<LlmTransportException>(() =>
            Client(new Server(Error(401, "authentication_error", $"bad key {Key}"))).CompleteAsync(Request(), CancellationToken.None));
        Assert.DoesNotContain(Key, error.ToString());
        Assert.Null(error.InnerException);

        _secrets.Value = null;
        var missing = await Assert.ThrowsAsync<LlmTransportException>(() => Client(new Server()).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal(LlmErrorKind.AuthRequired, missing.Kind);
    }

    [Fact]
    public async Task Network_failure_and_timeout()
    {
        var offline = await Assert.ThrowsAsync<LlmTransportException>(() =>
            Client(new Server(() => throw new HttpRequestException("no route"))).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal(LlmErrorKind.Unreachable, offline.Kind);

        var slow = await Assert.ThrowsAsync<LlmTransportException>(() => Client(new HangingServer()).CompleteAsync(Request(timeoutSeconds: 1), CancellationToken.None));
        Assert.Equal(LlmErrorKind.Timeout, slow.Kind);
    }

    private sealed class HangingServer : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    [Theory]
    [InlineData("refusal", LlmErrorKind.Refused)]
    [InlineData("max_tokens", LlmErrorKind.TooLong)]
    [InlineData("schema_enforcement_failed", LlmErrorKind.Other)]
    public async Task Incomplete_answers_are_not_used_but_their_cost_counts(string stop, LlmErrorKind kind)
    {
        var error = await Assert.ThrowsAsync<LlmTransportException>(() => Client(new Server(Message("{", stop))).CompleteAsync(Request(), CancellationToken.None));
        Assert.Equal((kind, 0.0007m), (error.Kind, error.Billed!.CostUsd));
    }

    [Fact]
    public async Task Health_checks_the_key_with_a_free_request_and_remembers_it()
    {
        var server = new Server(Error(401, "authentication_error", "x"),
            Json(HttpStatusCode.OK, """{"id": "claude-haiku-5-5", "type": "model", "display_name": "x", "created_at": "2026-01-01T00:00:00Z"}"""));
        var client = Client(server);
        Assert.False((await client.CheckHealthAsync(CancellationToken.None)).Reachable);
        Assert.False((await client.CheckHealthAsync(CancellationToken.None)).Reachable);
        Assert.Single(server.Calls);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var health = await client.CheckHealthAsync(CancellationToken.None);
        Assert.True(health.Reachable, health.Error);
        Assert.All(server.Calls, c => Assert.Equal(HttpMethod.Get, c.Request.Method));
    }

    [Fact]
    public async Task Monthly_limit_stops_the_queue_until_the_next_month()
    {
        const string answer = """{"partner": {"nev": "Minta Bt.", "azonosito_a_levelbol": null, "bizonytalan": false}, "tetelek": [], "nem_ertelmezett_sorok": []}""";
        var server = new Server(Message(answer, input: 2_000_000, output: 1_000_000)); // 0.70 USD
        using var harness = new PipelineHarness(s =>
        {
            s.Llm.Provider = LlmProviders.ClaudeApi;
            s.Llm.ClaudeApi.MonthlyBudgetUsd = 0.5m;
        }, s => new ClaudeApiClient(s.Settings.Llm.ClaudeApi, _secrets, _clock, server));
        Directory.Delete(harness.Settings.RulesDir, true);
        SettingsBootstrapper.CopyDirectory(TestPaths.SampleRules, harness.Settings.RulesDir);
        harness.Rules.Reload(force: true);
        harness.Enqueue();
        harness.Enqueue();

        var (_, first) = await harness.ProcessNextAsync();
        Assert.Equal((JobStatus.NeedsReview, 0.7), (first.Status, first.CostUsd));
        var (result, second) = await harness.ProcessNextAsync();

        Assert.Equal((AttemptResult.PausedByProvider, JobStatus.Queued), (result.Result, second.Status));
        Assert.Contains("0,70 / 0,50 USD", result.Error);
        Assert.Single(server.Calls);
        var pause = harness.Processor.ActivePause()!;
        Assert.Equal(LlmErrorKind.BudgetReached, pause.Kind);
        var until = TimeZoneInfo.ConvertTime(pause.Until!.Value, harness.TimeZone);
        var now = TimeZoneInfo.ConvertTime(harness.Clock.GetUtcNow(), harness.TimeZone);
        Assert.Equal((new DateTime(now.Year, now.Month, 1).AddMonths(1)), until.DateTime);
    }

    [Fact]
    public void Budget_needs_a_price_for_the_model()
    {
        var settings = new AppSettings();
        settings.Server.Token = new string('x', 40);
        settings.Llm.Provider = LlmProviders.ClaudeApi;
        settings.Llm.ClaudeApi.MonthlyBudgetUsd = 5;
        Assert.Empty(SettingsValidator.Validate(settings));
        settings.Llm.ClaudeApi.Model = "claude-ismeretlen";
        Assert.Contains(SettingsValidator.Validate(settings), e => e.Contains("egységár"));
    }

    [Fact]
    public async Task Same_answer_gives_the_same_rows_with_every_provider()
    {
        var answer = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.SamplesRoot, "generated", "03-arakkal.json")))!["elvart"]!.ToJsonString();
        var rule = RuleLoader.LoadAll(TestPaths.SampleRules).FindById("eloreendeles")!;
        var api = await Client(new Server(Message(answer))).CompleteAsync(Request(), CancellationToken.None);
        await using var ollama = await FakeLlmServer.StartAsync();
        ollama.Handler = (_, _) => new FakeReply(answer);
        var local = await new OllamaClient(new HttpClient(), ollama.BaseUrl).CompleteAsync(Request() with { Model = "helyi" }, CancellationToken.None);
        var rows = new[] { api, local }.Select(r => string.Join("\n", ResponseValidator.Validate(rule, r.Content).Rows.Select(x => x.Values.ToJsonString()))).ToList();
        Assert.NotEmpty(rows[0]);
        Assert.Equal(rows[0], rows[1]);
    }
}
