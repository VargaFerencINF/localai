using System.Net.Http.Json;
using System.Text.Json.Nodes;
using EfMailAgent.Admin;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Processing;
using EfMailAgent.Tests.Api;
using EfMailAgent.Tests.Fakes;

namespace EfMailAgent.Tests.Admin;

public class ProviderSettingsTests
{
    private const string Key = "sk-ant-api03-titkos-teszt-kulcs-WXYZ";

    [Fact]
    public async Task Provider_can_be_changed_and_every_part_is_kept_in_the_file()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var settings = (await admin.GetJsonAsync("/admin/api/settings")).AsObject();
        var llm = settings["llm"]!.AsObject();
        Assert.Equal("", llm["fallback"]!.GetValue<string>());
        llm["provider"] = "claude_api";
        llm["model"] = "helyi-modell";
        llm["fallback"] = "local";
        llm["claudeCli"] = new JsonObject { ["path"] = "", ["model"] = "claude-sonnet-5-6", ["allowExtraUsage"] = false };
        llm["claudeApi"] = new JsonObject { ["model"] = "claude-uj-modell", ["maxOutputTokens"] = 20000, ["monthlyBudgetUsd"] = 5, ["inputPrice"] = 1.5, ["outputPrice"] = 7 };

        var (status, result) = await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings);

        Assert.True(status == 200, result!.ToJsonString());
        var live = api.Settings.Settings.Llm;
        Assert.Equal(("claude_api", "claude-uj-modell", "ollama"), (live.Provider, live.ModelFor(null), live.FallbackProvider));
        var loaded = SettingsBootstrapper.Load(api.Settings.SettingsFile);
        Assert.Equal((5m, 1.5m, 7m), (loaded.Llm.ClaudeApi.MonthlyBudgetUsd, loaded.Llm.ClaudeApi.PriceOf("claude-uj-modell")!.Input, loaded.Llm.ClaudeApi.PriceOf("claude-uj-modell")!.Output));
        Assert.NotNull(loaded.Llm.ClaudeApi.PriceOf("claude-haiku-5-5"));
        Assert.Equal("claude-sonnet-5-6", loaded.Llm.ClaudeCli.Model);
        Assert.Equal("helyi-modell", loaded.Llm.Model);

        // A client that knows nothing about the new parts must not reset them.
        foreach (var name in new[] { "fallback", "localProvider", "claudeCli", "claudeApi", "zaiApi", "alibabaApi", "mistralApi" })
            llm.Remove(name);
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings)).Status);
        Assert.Equal(("local", "claude-uj-modell"), (live.Fallback, live.ClaudeApi.Model));
    }

    [Fact]
    public async Task Changed_port_survives_the_next_save_before_the_restart()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var settings = (await admin.GetJsonAsync("/admin/api/settings")).AsObject();
        settings["port"] = 50123;
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings)).Status);

        var again = (await admin.GetJsonAsync("/admin/api/settings")).AsObject();
        Assert.Equal((50123, 47811), (again["port"]!.GetValue<int>(), again["portInUse"]!.GetValue<int>()));
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", again)).Status);
        Assert.Equal(50123, SettingsBootstrapper.Load(api.Settings.SettingsFile).Server.Port);
    }

    [Fact]
    public async Task Paid_api_can_never_be_the_substitute()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var settings = (await admin.GetJsonAsync("/admin/api/settings")).AsObject();
        settings["llm"]!["fallback"] = "claude_api";
        Assert.Equal(422, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings)).Status);
    }

    [Fact]
    public async Task Key_is_stored_and_only_its_end_comes_back()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        Assert.Equal(422, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/llm/keys/claude_api", new { key = "valami" })).Status);
        var (status, saved) = await admin.JsonAsync(HttpMethod.Put, "/admin/api/llm/keys/claude_api", new { key = $"  {Key}\n" });
        Assert.Equal((200, "WXYZ"), (status, saved!["keyTail"]!.GetValue<string>()));

        var state = await admin.GetJsonAsync("/admin/api/llm/status");
        Assert.Equal("WXYZ", state["apis"]!["claude_api"]!["keyTail"]!.GetValue<string>());
        foreach (var text in new[] { state.ToJsonString(), (await admin.GetJsonAsync("/admin/api/settings")).ToJsonString(), File.Exists(api.Settings.SettingsFile) ? File.ReadAllText(api.Settings.SettingsFile) : "" })
            Assert.DoesNotContain("titkos-teszt", text);

        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Delete, "/admin/api/llm/keys/claude_api")).Status);
        Assert.False((await admin.GetJsonAsync("/admin/api/llm/status"))["apis"]!["claude_api"]!["keyStored"]!.GetValue<bool>());
        Assert.Equal(401, (int)(await admin.SendAsync(HttpMethod.Get, "/admin/api/llm/status", withCookie: false)).StatusCode);
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(10, false)]
    public async Task Connection_test_runs_the_built_in_letter_with_unsaved_settings(int quantity, bool asExpected)
    {
        await using var ollama = await FakeLlmServer.StartAsync();
        ollama.Handler = (body, _) =>
        {
            Assert.Contains("Próbalevél", body["messages"]![1]!["content"]!.GetValue<string>());
            return new FakeReply($$"""
                {"partner": {"nev": "Próba Horgászbolt Bt.", "azonosito_a_levelbol": null, "bizonytalan": false}, "nem_ertelmezett_sorok": [], "tetelek": [
                 {"eredeti_szoveg": "a", "cikk_leiras": "feeder bot 3,6 m", "cikkszam_a_levelbol": "AB-1234", "mennyiseg": {{quantity}}, "egyseg": "db", "egysegar": null, "penznem": null, "szallitasi_datum": null, "bizonytalan": false, "megjegyzes": null},
                 {"eredeti_szoveg": "b", "cikk_leiras": "monofil", "cikkszam_a_levelbol": null, "mennyiseg": null, "egyseg": null, "egysegar": null, "penznem": null, "szallitasi_datum": null, "bizonytalan": true, "megjegyzes": null}]}
                """);
        };
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var llm = (await admin.GetJsonAsync("/admin/api/settings"))["llm"]!.DeepClone();
        llm["provider"] = "ollama";
        llm["baseUrl"] = ollama.BaseUrl;
        llm["model"] = "qwen3.5:9b";

        var (status, result) = await admin.JsonAsync(HttpMethod.Post, "/admin/api/llm/test", llm);

        Assert.Equal(200, status);
        Assert.True(result!["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal(asExpected, result["asExpected"]!.GetValue<bool>());
        Assert.Equal("mock", api.Settings.Settings.Llm.Provider);
        Assert.Equal(0, api.Queue.QueueLength());
    }

    private sealed class Router(ScriptedClient main, ScriptedClient? fallback) : ILlmRouter
    {
        public ILlmClient? Fallback => fallback;
        public string Provider => main.Provider;
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) => main.CompleteAsync(request, cancellationToken);
        public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) => main.CheckHealthAsync(cancellationToken);
    }

    private sealed class ScriptedClient(string provider) : ILlmClient
    {
        public LlmTransportException? Error { get; set; }
        public int Calls { get; private set; }
        public string Provider => provider;
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Error is null ? Task.FromResult(new LlmResponse(LlmAnswers.ValidOneRow, TimeSpan.Zero, request.Model)) : throw Error;
        }
        public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(new LlmHealth(true, provider, null, [], TimeSpan.Zero));
    }

    [Fact]
    public async Task Substitute_works_while_the_chosen_provider_is_paused_and_then_steps_back()
    {
        var main = new ScriptedClient("claude_api") { Error = new LlmTransportException(LlmErrorKind.UsageLimit, "elfogyott") { ResumeAt = TestClock.DefaultStart.AddHours(2) } };
        var spare = new ScriptedClient("ollama");
        using var harness = new PipelineHarness(null, _ => new Router(main, spare));
        for (var i = 0; i < 3; i++)
            harness.Enqueue();

        Assert.Equal((JobStatus.Done, "ollama", "qwen3.5:9b"), Seen(await harness.ProcessNextAsync()));
        Assert.Equal("ollama", harness.Processor.Substitution()!.Value.Provider);
        Assert.Null(harness.Processor.ActivePause());
        Assert.Equal((JobStatus.Done, "ollama", "qwen3.5:9b"), Seen(await harness.ProcessNextAsync()));
        Assert.Equal(1, main.Calls); // not asked again before the end of the pause

        main.Error = null;
        harness.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal("claude_api", (await harness.ProcessNextAsync()).Job.Provider);
        Assert.Null(harness.Processor.Substitution());

        static (string, string?, string?) Seen((ProcessResult, Job Job) r) => (r.Job.Status, r.Job.Provider, r.Job.LlmModel);
    }

    [Fact]
    public async Task Queue_stops_when_neither_can_work_and_without_a_substitute()
    {
        var main = new ScriptedClient("claude_cli") { Error = new LlmTransportException(LlmErrorKind.AuthRequired, "nincs belépés") };
        var spare = new ScriptedClient("ollama") { Error = new LlmTransportException(LlmErrorKind.Unreachable, "nem fut") };
        using var harness = new PipelineHarness(null, _ => new Router(main, spare));
        harness.Enqueue();
        var (result, job) = await harness.ProcessNextAsync();
        Assert.Equal((AttemptResult.PausedForOutage, JobStatus.Queued, 0), (result.Result, job.Status, job.Attempts));

        using var alone = new PipelineHarness(null, _ => new Router(main, null));
        alone.Enqueue();
        Assert.Equal(AttemptResult.PausedByProvider, (await alone.ProcessNextAsync()).Result.Result);
        Assert.NotNull(alone.Processor.ActivePause());
    }

    [Fact]
    public async Task Value_changed_in_the_file_meanwhile_survives_a_save()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var settings = (await admin.GetJsonAsync("/admin/api/settings")).AsObject();
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings)).Status);
        Assert.Empty(SettingsEditor.Update(api.Settings.SettingsFile, root => SettingsEditor.Section(root, "Llm")["Model"] = "kezzel-irt"));

        settings["csv"]!["lockRetrySeconds"] = 77;
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Put, "/admin/api/settings", settings)).Status);

        var file = SettingsBootstrapper.Load(api.Settings.SettingsFile);
        Assert.Equal(("kezzel-irt", 77), (file.Llm.Model, file.Csv.LockRetrySeconds));
    }
}
