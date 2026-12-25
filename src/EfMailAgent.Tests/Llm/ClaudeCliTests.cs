using System.Diagnostics;
using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Llm.Claude;
using EfMailAgent.Processing;
using EfMailAgent.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfMailAgent.Tests.Llm;

/// <summary>claude_cli against a stand-in program (src/FakeClaude): real processes, no network.</summary>
public sealed class ClaudeCliTests : IDisposable
{
    private const string Letter = "Árvíztűrő tükörfúrógép \"idézet\" & $HOME %PATH%\r\n<email> őű €";
    private readonly TempDir _tmp = new();
    private readonly TestClock _clock = new();
    private readonly ClaudeCliSettings _settings = new();
    private readonly string _bin;

    public ClaudeCliTests()
    {
        _bin = _tmp.Combine("claude bin");
        Directory.CreateDirectory(_bin);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "FakeClaude*"))
            File.Copy(file, Path.Combine(_bin, Path.GetFileName(file)));
        _settings.Path = Path.Combine(_bin, OperatingSystem.IsWindows() ? "FakeClaude.exe" : "FakeClaude");
    }

    public void Dispose() => _tmp.Dispose();

    private ClaudeCli Cli(IProcessRunner? runner = null) => new(runner ?? new ProcessRunner(), () => _settings.Path, _tmp.Combine("work"), _clock);

    private ClaudeCliClient Client(IProcessRunner? runner = null) => new(Cli(runner), _settings, _clock);

    private static LlmRequest Request(string scenario, string body = Letter, int timeoutSeconds = 30) => new()
    {
        Messages = [new(LlmRoles.System, "Rendszer: őű"), new(LlmRoles.User, body)],
        Schema = new JsonObject { ["type"] = "object", ["description"] = "Ékezetes \"leírás\"" },
        SchemaName = "teszt",
        Model = scenario,
        Timeout = TimeSpan.FromSeconds(timeoutSeconds),
    };

    private async Task<LlmTransportException> FailAsync(string scenario, int timeoutSeconds = 30) =>
        await Assert.ThrowsAsync<LlmTransportException>(() => Client().CompleteAsync(Request(scenario, timeoutSeconds: timeoutSeconds), CancellationToken.None));

    [Fact]
    public async Task Letter_arrives_unchanged_on_stdin_and_never_on_the_command_line()
    {
        var response = await Client().CompleteAsync(Request("siker"), CancellationToken.None);

        var seen = JsonNode.Parse(response.Content)!;
        Assert.Equal(Letter, seen["input"]!.GetValue<string>());
        Assert.Equal("Rendszer: őű", seen["system"]!.GetValue<string>());
        var args = seen["args"]!.AsArray().Select(a => a!.GetValue<string>()).ToList();
        Assert.DoesNotContain(args, a => a.Contains("tükörfúrógép"));
        Assert.Contains("Ékezetes \"leírás\"", JsonNode.Parse(args[args.IndexOf("--json-schema") + 1])!["description"]!.GetValue<string>());
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        foreach (var option in new[] { "-p", "--strict-mcp-config", "--safe-mode", "--no-session-persistence" })
            Assert.Contains(option, args);
        Assert.DoesNotContain("--bare", args);
        Assert.Equal(0, seen["files"]!.GetValue<int>()); // empty working folder
        Assert.Equal((1502, 300, 500), (response.PromptTokens, response.CompletionTokens, response.CachedTokens));
        Assert.Null(response.CostUsd);
        Assert.Empty(Directory.GetFiles(_tmp.Combine("work"))); // the prompt file is gone
    }

    [Fact]
    public async Task Variables_that_would_be_billed_elsewhere_do_not_reach_the_program()
    {
        var info = new ProcessRequest(_settings.Path, ["-p", "--model", "siker", "--system-prompt-file", _settings.Path], _tmp.Path, "x", TimeSpan.FromSeconds(30))
        {
            RemoveVariables = ClaudeCli.RemovedVariables,
        };
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "sk-ant-teszt");
        try
        {
            var lines = new List<string>();
            await new ProcessRunner().RunAsync(info, line => { lines.Add(line); return true; }, CancellationToken.None);
            Assert.Contains(lines, l => l.Contains("\"apiKeySource\":\"none\""));
            Assert.DoesNotContain(lines, l => l.Contains("sk-ant-teszt") || l.Contains("\"ANTHROPIC_API_KEY\""));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        }
    }

    [Theory]
    [InlineData("lejart", LlmErrorKind.AuthRequired)]
    [InlineData("rossz-belepes", LlmErrorKind.AuthRequired)]
    [InlineData("kulcs", LlmErrorKind.AuthRequired)]
    [InlineData("keret-idopont-nelkul", LlmErrorKind.UsageLimit)]
    [InlineData("nincs-kredit", LlmErrorKind.Billing)]
    [InlineData("429", LlmErrorKind.RateLimited)]
    [InlineData("529", LlmErrorKind.ServerError)]
    [InlineData("nincs-modell", LlmErrorKind.Configuration)]
    [InlineData("nincs-eredmeny", LlmErrorKind.Other)]
    [InlineData("visszautasitas", LlmErrorKind.Refused)]
    [InlineData("osszeomlas", LlmErrorKind.Other)]
    public async Task Failures_become_typed_errors_at_once(string scenario, LlmErrorKind kind)
    {
        var watch = Stopwatch.StartNew();
        var error = await FailAsync(scenario);
        Assert.Equal(kind, error.Kind);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "a hívás nem állt le azonnal");
    }

    [Fact]
    public async Task Used_up_allowance_tells_when_to_go_on()
    {
        var error = await FailAsync("keret");
        Assert.Equal(LlmErrorKind.UsageLimit, error.Kind);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), error.ResumeAt);
    }

    [Fact]
    public async Task Paid_extra_usage_stops_after_the_first_sign_unless_allowed()
    {
        var client = Client();
        await client.CompleteAsync(Request("tobblet"), CancellationToken.None); // this answer is already paid, so it is used
        var error = await Assert.ThrowsAsync<LlmTransportException>(() => client.CompleteAsync(Request("siker"), CancellationToken.None));
        Assert.Equal(LlmErrorKind.UsageLimit, error.Kind);

        _settings.AllowExtraUsage = true;
        await client.CompleteAsync(Request("siker"), CancellationToken.None);
    }

    [Fact]
    public async Task Timeout_stops_the_whole_process_tree()
    {
        var error = await FailAsync("lassu", timeoutSeconds: 4);
        Assert.Equal(LlmErrorKind.Timeout, error.Kind);

        var child = int.Parse(File.ReadAllText(Path.Combine(_bin, "child.pid")));
        for (var i = 0; i < 50 && IsRunning(child); i++)
            await Task.Delay(100);
        Assert.False(IsRunning(child), "a gyermekfolyamat tovább fut");

        static bool IsRunning(int id)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task Service_stop_cancels_the_call()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().CompleteAsync(Request("lassu"), stop.Token));
    }

    [Fact]
    public async Task Empty_and_very_long_letters()
    {
        var empty = await Assert.ThrowsAsync<LlmTransportException>(() => Client().CompleteAsync(Request("siker", ""), CancellationToken.None));
        Assert.Contains("válasz nélkül", empty.Message);

        var text = string.Concat(Enumerable.Repeat("hosszú levél őű\n", 60_000));
        var response = await Client().CompleteAsync(Request("siker", text), CancellationToken.None);
        Assert.Equal(text, JsonNode.Parse(response.Content)!["input"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calls_run_one_after_the_other()
    {
        var runner = new CountingRunner();
        var clients = Enumerable.Range(0, 4).Select(_ => Client(runner)).ToList();
        await Task.WhenAll(clients.Select(c => Assert.ThrowsAsync<LlmTransportException>(() => c.CompleteAsync(Request("siker"), CancellationToken.None))));
        Assert.Equal((4, 1), (runner.Calls, runner.MostAtOnce));
    }

    private sealed class CountingRunner : IProcessRunner
    {
        private int _running;
        public int Calls;
        public int MostAtOnce;

        public async Task<ProcessExit> RunAsync(ProcessRequest request, Func<string, bool> onLine, CancellationToken cancellationToken)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _running));
            Interlocked.Increment(ref Calls);
            await Task.Delay(50, cancellationToken);
            Interlocked.Decrement(ref _running);
            return new ProcessExit(1, "", false);
        }
    }

    [Fact]
    public void Repair_call_carries_the_wrong_answer_and_the_errors()
    {
        var input = ClaudeCliClient.BuildInput([new(LlmRoles.System, "s"), new(LlmRoles.User, "levél"), new(LlmRoles.Assistant, "{}"), new(LlmRoles.User, "hibák")]);
        Assert.Equal("levél\n\nAz előző válaszod:\n{}\n\nhibák", input);
    }

    [Theory]
    [InlineData("""{"loggedIn": true, "authMethod": "claude.ai", "loginExpiresAt": null}""", true, null)]
    [InlineData("""{"loggedIn": false, "authMethod": "none"}""", false, "nincs bejelentkezve")]
    [InlineData("""{"loggedIn": true, "authMethod": "api_key"}""", false, "nem előfizetéssel")]
    [InlineData("""{"loggedIn": true, "authMethod": "third_party"}""", false, "nem előfizetéssel")]
    [InlineData("nem json", false, "nem olvasható")]
    public async Task Sign_in_status(string json, bool usable, string? error)
    {
        File.WriteAllText(Path.Combine(_bin, "auth.json"), json);
        var status = await Cli().GetStatusAsync(TimeSpan.FromHours(1), CancellationToken.None);
        Assert.Equal(usable, status.Usable);
        Assert.Contains(error ?? "", status.Error ?? "");
    }

    [Fact]
    public async Task Ending_sign_in_is_announced_a_week_before_and_old_versions_are_refused()
    {
        File.WriteAllText(Path.Combine(_bin, "auth.json"), $$"""{"loggedIn": true, "authMethod": "claude.ai", "loginExpiresAt": "{{_clock.GetUtcNow().AddDays(6):O}}"}""");
        Assert.Contains("lejár", (await Cli().GetStatusAsync(TimeSpan.Zero, CancellationToken.None)).Warning);
        File.WriteAllText(Path.Combine(_bin, "auth.json"), $$"""{"loggedIn": true, "authMethod": "claude.ai", "loginExpiresAt": "{{_clock.GetUtcNow().AddDays(8):O}}"}""");
        Assert.Null((await Cli().GetStatusAsync(TimeSpan.Zero, CancellationToken.None)).Warning);

        File.WriteAllText(Path.Combine(_bin, "version.txt"), "2.1.100 (Claude Code)");
        Assert.Contains("túl régi", (await Cli().GetStatusAsync(TimeSpan.Zero, CancellationToken.None)).Error);
    }

    [Fact]
    public async Task Missing_program_is_a_clear_configuration_error()
    {
        _settings.Path = _tmp.Combine("nincs.exe");
        var health = await Client().CheckHealthAsync(CancellationToken.None);
        Assert.False(health.Reachable);
        Assert.Contains("nem található", health.Error);
    }

    [Fact]
    public async Task Used_up_allowance_pauses_the_queue_and_a_new_sign_in_resumes_it()
    {
        using var harness = new PipelineHarness(s =>
        {
            s.Llm.Provider = LlmProviders.ClaudeCli;
            s.Llm.Model = "helyi-modell";
            s.Llm.ClaudeCli.Path = _settings.Path;
            s.Llm.ClaudeCli.Model = "keret";
        });
        harness.Enqueue();
        var (result, job) = await harness.ProcessNextAsync();
        Assert.Equal((AttemptResult.PausedByProvider, JobStatus.Queued), (result.Result, job.Status));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), harness.Processor.ActivePause()!.Until);

        harness.Processor.Pauses.Set(new ProviderPause(LlmProviders.ClaudeCli, LlmErrorKind.AuthRequired, "lejárt", harness.Clock.GetUtcNow(), null));
        File.WriteAllText(Path.Combine(_bin, "auth.json"), """{"loggedIn": false, "authMethod": "none"}""");
        var llm = new ReloadableLlmClient(harness.Settings);
        var monitor = new ClaudeAuthMonitor(llm, harness.Processor.Pauses, harness.Queue, harness.Clock, NullLogger<ClaudeAuthMonitor>.Instance);
        await monitor.CheckAsync(CancellationToken.None);
        Assert.NotNull(harness.Processor.ActivePause());

        File.WriteAllText(Path.Combine(_bin, "auth.json"), """{"loggedIn": true, "authMethod": "claude.ai"}""");
        ((ClaudeCliClient)llm.Current).Cli.Forget(); // instead of waiting for the one-minute cache
        await monitor.CheckAsync(CancellationToken.None);
        Assert.Null(harness.Processor.ActivePause());
    }

    [Fact]
    public async Task Child_left_behind_does_not_hold_up_the_answer()
    {
        if (OperatingSystem.IsWindows())
            return;
        var watch = Stopwatch.StartNew();
        var lines = new List<string>();
        var exit = await new ProcessRunner().RunAsync(new ProcessRequest("/bin/sh", ["-c", "echo kesz; sleep 30 & exit 0"], _tmp.Path, null, TimeSpan.FromSeconds(20)),
            line => { lines.Add(line); return true; }, CancellationToken.None);
        Assert.Equal((0, false, "kesz"), (exit.ExitCode, exit.TimedOut, Assert.Single(lines)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task Failed_preparation_does_not_block_the_next_call()
    {
        File.WriteAllText(_tmp.Combine("work"), "nem mappa");
        await Assert.ThrowsAnyAsync<IOException>(() => Client().CompleteAsync(Request("siker"), CancellationToken.None));
        File.Delete(_tmp.Combine("work"));
        Assert.NotEmpty((await Client().CompleteAsync(Request("siker"), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20))).Content);
    }
}
