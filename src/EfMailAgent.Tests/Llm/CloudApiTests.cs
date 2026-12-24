using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Security;
using EfMailAgent.Tests.Fakes;

namespace EfMailAgent.Tests.Llm;

public class CloudApiTests
{
    private const string Key = "teszt-kulcs-1234567890-ABCD";

    private sealed class Secrets(string? value = Key) : ISecretStore
    {
        public StoredSecret Read(string name) => new(value, null);
        public void Save(string name, string value) { }
        public void Delete(string name) { }
    }

    private sealed class Server(Func<int, (int Status, string Body)> answer) : HttpMessageHandler
    {
        public List<(string Url, string? Auth, JsonObject? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            var (status, text) = answer(Requests.Count - 1);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string content = "{}", string finish = "stop") => new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = content }, ["finish_reason"] = finish }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = 5000, ["completion_tokens"] = 1000, ["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = 4000 } },
    }.ToJsonString();

    private static (CloudApiClient Client, Server Server) Create(string provider, Func<int, (int, string)> answer, string? key = Key)
    {
        var server = new Server(answer);
        return (new CloudApiClient(provider, (CloudApiSettings)new LlmSettings().PaidApi(provider)!, new Secrets(key), TimeProvider.System, server), server);
    }

    private static LlmRequest Request(string model) => new()
    {
        Messages = [new LlmMessage(LlmRoles.System, "szabály"), new LlmMessage(LlmRoles.User, "levél")],
        Schema = JsonNode.Parse("""{"type":"object","title":"proba_sema"}""")!.AsObject(), SchemaName = "proba", Model = model,
    };

    [Fact]
    public async Task Alibaba_gets_the_schema_and_no_thinking()
    {
        var (client, server) = Create(LlmProviders.AlibabaApi, _ => (200, Reply("{\"a\":1}")));

        var response = await client.CompleteAsync(Request("qwen3.7-flash"), default);

        var (url, auth, body) = Assert.Single(server.Requests);
        Assert.Equal(("https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions", "Bearer " + Key), (url, auth));
        Assert.Equal("json_schema", body!["response_format"]!["type"]!.GetValue<string>());
        Assert.False(body["enable_thinking"]!.GetValue<bool>());
        Assert.Equal(("{\"a\":1}", 5000, 1000, 0.00028m), (response.Content, response.PromptTokens, response.CompletionTokens, response.CostUsd));
    }

    [Fact]
    public async Task Alibaba_model_without_schema_support_gets_it_in_the_prompt_from_then_on()
    {
        var (client, server) = Create(LlmProviders.AlibabaApi, i => i == 0 ? (400, """{"error":{"code":"invalid_parameter_error","message":"response_format json_schema is not supported"}}""") : (200, Reply()));

        await client.CompleteAsync(Request("qwen-x"), default);
        await client.CompleteAsync(Request("qwen-x"), default);

        Assert.Equal(["json_schema", "json_object", "json_object"], server.Requests.Select(r => r.Body!["response_format"]!["type"]!.GetValue<string>()));
        Assert.Contains("proba_sema", server.Requests[2].Body!["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Mistral_uses_the_eu_address_and_the_lowest_effort_the_model_takes()
    {
        var parts = """{"choices":[{"message":{"content":[{"type":"thinking","thinking":[{"type":"text","text":"hm"}]},{"type":"text","text":"{\"a\":1}"}]},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000,"completion_tokens":100}}""";
        var (client, server) = Create(LlmProviders.MistralApi, i => i == 0 ? (400, """{"object":"error","message":"reasoning_effort none is not supported","type":"invalid_request_error","code":"3051"}""") : (200, parts));

        var response = await client.CompleteAsync(Request("mistral-5-nano"), default);
        await client.CompleteAsync(Request("mistral-5-nano"), default);

        Assert.All(server.Requests, r => Assert.Equal("https://api.eu.mistral.ai/v1/chat/completions", r.Url));
        Assert.Equal(["none", "low", "low"], server.Requests.Select(r => r.Body!["reasoning_effort"]!.GetValue<string>()));
        Assert.All(server.Requests, r => Assert.Equal("json_schema", r.Body!["response_format"]!["type"]!.GetValue<string>()));
        Assert.Equal("{\"a\":1}", response.Content);
    }

    [Fact]
    public async Task Mistral_error_details_do_not_quote_the_letter()
    {
        var (client, server) = Create(LlmProviders.MistralApi, _ => (422, """{"detail":[{"type":"x","loc":["body","messages"],"msg":"Field wrong","input":"titkos levél"}]}"""));
        var error = await Assert.ThrowsAsync<LlmTransportException>(() => client.CompleteAsync(Request("mistral-5-nano"), default));
        Assert.Contains("body.messages: Field wrong", error.Message);
        Assert.DoesNotContain("titkos", error.Message);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("mistral-5-nano", true)]
    [InlineData("masik", false)]
    public async Task Mistral_model_must_exist_at_the_eu_endpoint(string id, bool ok) =>
        Assert.Equal(ok, (await Create(LlmProviders.MistralApi, _ => (200, """{"data":[{"id":"ID","aliases":[]}]}""".Replace("ID", id))).Client.CheckHealthAsync(default)).Reachable);

    [Theory]
    [InlineData("https://api.mistral.ai/v1", false)]
    [InlineData("https://api.eu.mistral.ai/v1", true)]
    public void Mistral_address_can_only_be_the_eu_one(string url, bool valid)
    {
        var settings = new AppSettings();
        settings.Server.Token = new string('x', 40);
        settings.Llm.MistralApi.BaseUrl = url;
        Assert.Equal(valid, SettingsValidator.Validate(settings).Count() == 0);
    }

    [Theory]
    [InlineData("glm-5.3-flash", "low", null)]
    [InlineData("glm-5.4", "low", null)]
    [InlineData("glm-4.7-flashx", null, "disabled")]
    [InlineData("glm-5", null, "disabled")]
    public async Task Zai_gets_the_schema_in_the_prompt_and_as_little_thinking_as_possible(string model, string? effort, string? thinking)
    {
        var (client, server) = Create(LlmProviders.ZaiApi, _ => (200, Reply()));

        await client.CompleteAsync(Request(model), default);

        var (url, _, body) = Assert.Single(server.Requests);
        Assert.Equal("https://api.z.ai/api/paas/v4/chat/completions", url);
        Assert.Equal("json_object", body!["response_format"]!["type"]!.GetValue<string>());
        Assert.Contains("proba_sema", body["messages"]![0]!["content"]!.GetValue<string>());
        Assert.Equal((effort, thinking), (body["reasoning_effort"]?.GetValue<string>(), body["thinking"]?["type"]?.GetValue<string>()));
    }

    [Theory]
    [InlineData(LlmProviders.ZaiApi, 401, "401", LlmErrorKind.AuthRequired)]
    [InlineData(LlmProviders.ZaiApi, 429, "1113", LlmErrorKind.Billing)]
    [InlineData(LlmProviders.ZaiApi, 429, "1302", LlmErrorKind.RateLimited)]
    [InlineData(LlmProviders.ZaiApi, 429, "1310", LlmErrorKind.UsageLimit)]
    [InlineData(LlmProviders.ZaiApi, 400, "1211", LlmErrorKind.Configuration)]
    [InlineData(LlmProviders.ZaiApi, 400, "1301", LlmErrorKind.Refused)]
    [InlineData(LlmProviders.MistralApi, 401, "", LlmErrorKind.AuthRequired)]
    [InlineData(LlmProviders.MistralApi, 400, "invalid_model", LlmErrorKind.Configuration)]
    [InlineData(LlmProviders.MistralApi, 429, "1300", LlmErrorKind.RateLimited)]
    [InlineData(LlmProviders.AlibabaApi, 401, "invalid_api_key", LlmErrorKind.AuthRequired)]
    [InlineData(LlmProviders.AlibabaApi, 400, "Arrearage", LlmErrorKind.Billing)]
    [InlineData(LlmProviders.AlibabaApi, 429, "insufficient_quota", LlmErrorKind.RateLimited)]
    [InlineData(LlmProviders.AlibabaApi, 404, "model_not_found", LlmErrorKind.Configuration)]
    [InlineData(LlmProviders.AlibabaApi, 503, "x", LlmErrorKind.ServerError)]
    public async Task Errors_are_told_apart_and_never_show_the_key(string provider, int status, string code, LlmErrorKind kind)
    {
        var (client, _) = Create(provider, _ => (status, $$"""{"error": {"code": "{{code}}", "message": "baj van: {{Key}}"} }"""));

        var error = await Assert.ThrowsAsync<LlmTransportException>(() => client.CompleteAsync(Request("m"), default));

        Assert.Equal(kind, error.Kind);
        Assert.DoesNotContain(Key, error.ToString());
    }

    [Fact]
    public async Task Cut_or_filtered_answers_are_errors_with_their_cost()
    {
        var (cut, _) = Create(LlmProviders.AlibabaApi, _ => (200, Reply(finish: "length")));
        Assert.Equal(0.00028m, (await Assert.ThrowsAsync<LlmTransportException>(() => cut.CompleteAsync(Request("qwen3.7-flash"), default))).Billed!.CostUsd);
        var (filtered, _) = Create(LlmProviders.ZaiApi, _ => (200, Reply(finish: "sensitive")));
        Assert.Equal(LlmErrorKind.Refused, (await Assert.ThrowsAsync<LlmTransportException>(() => filtered.CompleteAsync(Request("glm-5.3-flash"), default))).Kind);
    }

    [Fact]
    public async Task Health_needs_a_key_that_the_server_accepts()
    {
        var (none, server) = Create(LlmProviders.ZaiApi, _ => (200, "{}"), key: null);
        Assert.Contains("Nincs megadva Z.AI API-kulcs", (await none.CheckHealthAsync(default)).Error);
        Assert.Empty(server.Requests);
        Assert.False((await Create(LlmProviders.ZaiApi, _ => (401, "{}")).Client.CheckHealthAsync(default)).Reachable);
        Assert.True((await Create(LlmProviders.ZaiApi, _ => (404, "nincs")).Client.CheckHealthAsync(default)).Reachable);
    }

    [Theory]
    [InlineData("http://api.pelda.hu/v1", false)]
    [InlineData("https://u:p@api.pelda.hu/v1", false)]
    [InlineData("valami", false)]
    [InlineData("https://ws1.eu-central-1.maas.aliyuncs.com/compatible-mode/v1", true)]
    public void Key_goes_to_an_encrypted_address_only(string url, bool valid)
    {
        var settings = new AppSettings();
        settings.Server.Token = new string('x', 40);
        settings.Llm.AlibabaApi.BaseUrl = url;
        Assert.Equal(valid, !SettingsValidator.Validate(settings).Any(e => e.Contains("AlibabaApi.BaseUrl")));
    }

    [Fact]
    public async Task Each_api_has_its_own_monthly_limit()
    {
        var answers = 0;
        using var harness = new PipelineHarness(s =>
        {
            s.Llm.Provider = LlmProviders.AlibabaApi;
            s.Llm.AlibabaApi.MonthlyBudgetUsd = 0.0001m;
        }, s => new CloudApiClient(LlmProviders.AlibabaApi, s.Settings.Llm.AlibabaApi, new Secrets(), TimeProvider.System, new Server(_ => { answers++; return (200, Reply(LlmAnswers.ValidOneRow)); })));
        harness.Enqueue();
        harness.Enqueue();

        Assert.Equal(JobStatus.Done, (await harness.ProcessNextAsync()).Job.Status);
        var (_, second) = await harness.ProcessNextAsync();

        Assert.Equal((JobStatus.Queued, 1), (second.Status, answers));
        Assert.Equal(LlmErrorKind.BudgetReached, harness.Processor.ActivePause()!.Kind);
        Assert.Equal(0m, harness.Processor.MonthlyCost(LlmProviders.ZaiApi).Spent);
    }

    [Fact]
    public async Task Error_that_quotes_the_letter_is_not_shown()
    {
        var (client, _) = Create(LlmProviders.AlibabaApi, _ => (400, """{"error": {"code": "x", "message": "bad input: Kérünk 10 db feeder botot a Minta Bt. részére"} }"""));
        var request = Request("qwen3.7-flash") with { Messages = [new LlmMessage(LlmRoles.System, "s"), new LlmMessage(LlmRoles.User, "Szia! Kérünk 10 db feeder botot a Minta Bt. részére. Üdv")] };
        var error = await Assert.ThrowsAsync<LlmTransportException>(() => client.CompleteAsync(request, default));
        Assert.DoesNotContain("Minta", error.Message);
    }
}
