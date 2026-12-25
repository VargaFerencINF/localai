using System.Text.Json.Nodes;
using EfMailAgent.Configuration;
using EfMailAgent.Email;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using EfMailAgent.Tests.Fakes;

namespace EfMailAgent.Tests.Processing;

/// <summary>Rules with "output.kind: order": the common order schema, the CSV built by the code and the export guard.</summary>
public class OrderPipelineTests
{
    private static readonly Rule OrderRule = RuleLoader.LoadAll(TestPaths.SampleRules).FindById("eloreendeles")!;

    private sealed class ScriptedLlm(params Func<LlmResponse>[] answers) : ILlmClient
    {
        private int _next;
        public int Calls => _next;
        public string Provider { get; set; } = "teszt";
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(answers[Math.Min(_next++, answers.Length - 1)]());
        public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new LlmHealth(true, Provider, null, [], TimeSpan.Zero));
    }

    private static PipelineHarness Harness(ILlmClient? llm = null)
    {
        var harness = new PipelineHarness(s => s.Llm.MockDir = Path.Combine(TestPaths.SamplesRoot, "mock-responses"), llm is null ? null : _ => llm);
        Directory.Delete(harness.Settings.RulesDir, true);
        SettingsBootstrapper.CopyDirectory(TestPaths.SampleRules, harness.Settings.RulesDir);
        harness.Rules.Reload(force: true);
        return harness;
    }

    private static string Item(string quantity = "10", string uncertain = "false", string date = "null", string? text = null) => $$"""
        {"eredeti_szoveg": "{{text ?? "10 db bot"}}", "cikk_leiras": "bot", "cikkszam_a_levelbol": "AB-1", "mennyiseg": {{quantity}}, "egyseg": "db",
         "egysegar": null, "penznem": null, "szallitasi_datum": {{date}}, "bizonytalan": {{uncertain}}, "megjegyzes": null}
        """;

    private static string Answer(string items, string partner = """{"nev": "Minta Bt.", "azonosito_a_levelbol": "P-1", "bizonytalan": false}""", string unread = "[]") =>
        $$"""{"partner": {{partner}}, "tetelek": [{{items}}], "nem_ertelmezett_sorok": {{unread}}}""";

    private static Func<LlmResponse> Reply(string content) => () => new LlmResponse(content, TimeSpan.Zero, "m", 100, 20, CostUsd: 0.001m);

    private static Func<LlmResponse> Fail(LlmErrorKind kind, DateTimeOffset? resumeAt = null, TimeSpan? retryAfter = null) =>
        () => throw new LlmTransportException(kind, "teszt hiba") { ResumeAt = resumeAt, RetryAfter = retryAfter };

    private static ValidationOutcome Validate(string content) => ResponseValidator.Validate(OrderRule, content);

    [Fact]
    public void Sample_rule_uses_the_common_schema_unchanged()
    {
        Assert.Equal(OutputKind.Order, OrderRule.Output.Kind);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(TestPaths.Shared("order.schema.json"))), RuleSchemaBuilder.Build(OrderRule)));
        Assert.Empty(RuleLoader.LoadAll(TestPaths.SampleRules).Issues);
    }

    [Fact]
    public void Item_types_match_the_schema()
    {
        var item = OrderSchema.Build(null)["properties"]!["tetelek"]!["items"]!["properties"]!.AsObject();
        Assert.Equal(item.Select(p => p.Key), OrderSchema.Items.Columns.Select(c => c.Name));
        Assert.All(OrderSchema.Items.Columns, c => Assert.Equal(!c.Required, item[c.Name]!["type"] is JsonArray));
    }

    [Fact]
    public async Task Demo_letter_gives_the_expected_csv()
    {
        using var harness = Harness();
        var mail = EmailFile.Load(Path.Combine(TestPaths.SamplesRoot, "emails", "demo_eloreendeles_01.eml"));
        harness.Queue.Enqueue(new NewJob { MessageId = mail.MessageId!, From = mail.From, Subject = mail.Subject, BodyText = mail.BodyText, ReceivedAt = mail.ReceivedAt, RuleId = "eloreendeles" });

        var (_, job) = await harness.ProcessNextAsync();

        Assert.Equal(JobStatus.NeedsReview, job.Status);
        Assert.Equal(MockPipelineTests.MaskVolatileColumns(File.ReadAllBytes(Path.Combine(TestPaths.SamplesRoot, "expected", "demo_eloreendeles_01.csv"))),
            MockPipelineTests.MaskVolatileColumns(File.ReadAllBytes(job.OutputFile!)));
    }

    public static TheoryData<string> GeneratedNames =>
        [.. Directory.GetFiles(Path.Combine(TestPaths.SamplesRoot, "generated"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    [Theory]
    [MemberData(nameof(GeneratedNames))]
    public void Every_expected_sample_answer_becomes_rows(string name)
    {
        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.SamplesRoot, "generated", name + ".json")))!["elvart"]!;

        var outcome = Validate(expected.ToJsonString());

        Assert.True(outcome.IsValid, string.Join("\n", outcome.Errors));
        Assert.Equal(expected["tetelek"]!.AsArray().Count + expected["nem_ertelmezett_sorok"]!.AsArray().Count, outcome.Rows.Count);
    }

    [Theory]
    [InlineData("null", "false", OrderExtraction.MissingQuantity)]
    [InlineData("0", "false", OrderExtraction.InvalidQuantity)]
    [InlineData("5", "true", OrderExtraction.UncertainItem)]
    public void Unclear_items_need_review_with_the_reason_in_the_csv_column(string quantity, string uncertain, string reason)
    {
        var row = Assert.Single(Validate(Answer(Item(quantity, uncertain))).Rows);
        Assert.Equal(RowStatus.NeedsReview, row.Status);
        Assert.Equal(reason, row.Values["ellenorzes_oka"]!.GetValue<string>());
    }

    [Fact]
    public void Codes_from_the_letter_are_kept_apart_from_the_master_data_codes()
    {
        var row = Assert.Single(Validate(Answer(Item())).Rows);
        Assert.Equal(RowStatus.Ok, row.Status);
        Assert.Equal("AB-1", row.Values["levelbeli_cikkszam"]!.GetValue<string>());
        Assert.Equal("P-1", row.Values["levelbeli_partnerkod"]!.GetValue<string>());
        Assert.Null(row.Values["cikkszam"]);
        Assert.Null(row.Values["partner_kod"]);
    }

    [Fact]
    public async Task Master_data_fills_the_codes_in_the_csv()
    {
        var answer = Answer(Item().Replace("\"bot\"", "\"feeder horog 12-es\"").Replace("\"AB-1\"", "null") + "," + Item().Replace("\"bot\"", "\"horog 12-es\"").Replace("\"AB-1\"", "null"),
            """{"nev": "Három Kárász Horgászbolt", "azonosito_a_levelbol": null, "bizonytalan": false}""");
        answer = answer.Replace("\"egyseg\": \"db\"", "\"egyseg\": \"csomag\"");
        using var harness = Harness(new ScriptedLlm(Reply(answer)));
        SettingsBootstrapper.CopyDirectory(Path.Combine(TestPaths.SamplesRoot, "generated", "torzs"), Path.Combine(harness.Settings.DataDirectory.Path, "torzs"));
        harness.Enqueue();

        var (_, job) = await harness.ProcessNextAsync();

        Assert.Equal(JobStatus.NeedsReview, job.Status);
        var lines = File.ReadAllLines(job.OutputFile!);
        Assert.Contains(";ok;Három Kárász Horgászbolt;P-001;feeder horog 12-es;HF-12;10;", lines[1]);
        Assert.Contains(";ellenorzendo;Három Kárász Horgászbolt;P-001;horog 12-es;;10;", lines[2]);
        Assert.Contains("HF-12 (Nádas feeder horog 12-es méret) | HS-12", lines[2]);
    }

    [Fact]
    public void Unknown_partner_marks_every_row_and_unread_lines_become_rows()
    {
        var outcome = Validate(Answer(Item() + "," + Item(), """{"nev": null, "azonosito_a_levelbol": null, "bizonytalan": true}""", """["az a múltkori izé is"]"""));
        Assert.Equal(3, outcome.Rows.Count);
        Assert.All(outcome.Rows, r => Assert.Equal(RowStatus.NeedsReview, r.Status));
        Assert.Equal("az a múltkori izé is", outcome.Rows[2].Values["eredeti_szoveg"]!.GetValue<string>());
        Assert.Equal(OrderExtraction.UnreadLine, outcome.Rows[2].Values["ellenorzes_oka"]!.GetValue<string>());
    }

    [Fact]
    public void Format_slips_are_repaired_and_unreadable_quantity_is_never_guessed()
    {
        var rows = Validate(Answer(Item("\"12 db\"", "\"nem\"", "\"2027. március 1.\"") + "," + Item("\"pár\"")).Replace("\"nem_ertelmezett_sorok\": []", "\"extra\": 1")).Rows;
        Assert.Equal(12, rows[0].Values["mennyiseg"]!.GetValue<double>());
        Assert.Equal("2027-03-01", rows[0].Values["kert_szallitasi_datum"]!.GetValue<string>());
        Assert.Equal(RowStatus.Ok, rows[0].Status);
        Assert.Null(rows[1].Values["mennyiseg"]);
        Assert.Contains("pár", rows[1].Values["megjegyzes"]!.GetValue<string>());
        Assert.Equal(RowStatus.NeedsReview, rows[1].Status);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"rows": []}""")]
    [InlineData("""{"partner": null, "tetelek": [], "nem_ertelmezett_sorok": []}""")]
    [InlineData("""{"partner": {"nev": "X", "azonosito_a_levelbol": null, "bizonytalan": false}, "tetelek": [{"cikk_leiras": "bot"}], "nem_ertelmezett_sorok": []}""")]
    public void Wrong_structure_is_an_error(string content) => Assert.False(Validate(content).IsValid);

    [Fact]
    public void Field_descriptions_change_schema_and_prompt_but_not_the_structure()
    {
        using var tmp = new TempDir();
        SettingsBootstrapper.CopyDirectory(TestPaths.SampleRules, tmp.Path);
        var file = Path.Combine(tmp.Path, "eloreendeles", "rule.yaml");
        var yaml = File.ReadAllText(file);

        File.WriteAllText(file, yaml.Replace("field_descriptions: {}", "field_descriptions: { tetel.mennyiseg: \"Saját leírás\" }"));
        var rule = RuleLoader.LoadAll(tmp.Path).FindById("eloreendeles")!;
        Assert.Equal("Saját leírás", RuleSchemaBuilder.Build(rule)["properties"]!["tetelek"]!["items"]!["properties"]!["mennyiseg"]!["description"]!.GetValue<string>());
        Assert.Contains("- mennyiseg (szám, ha nincs adat: null): Saját leírás", PromptBuilder.BuildFieldList(rule.Output));

        File.WriteAllText(file, yaml.Replace("field_descriptions: {}", "field_descriptions: { tetel.ismeretlen: x }"));
        Assert.Contains(RuleLoader.LoadAll(tmp.Path).Issues, i => i.Message.Contains("tetel.ismeretlen"));
        File.WriteAllText(file, yaml.Replace("kind: order ", "kind: masik "));
        Assert.Contains(RuleLoader.LoadAll(tmp.Path).Issues, i => i.Message.Contains("output.kind"));
    }

    [Fact]
    public async Task Retry_of_an_exported_letter_does_not_write_the_rows_again()
    {
        using var harness = Harness(new ScriptedLlm(Reply(Answer(Item(uncertain: "true"))), Reply(Answer(Item("20", "true")))));
        harness.Enqueue();
        var (_, first) = await harness.ProcessNextAsync();
        var csv = File.ReadAllBytes(first.OutputFile!);
        Assert.NotNull(first.ExportedAt);

        Assert.True(harness.Queue.Requeue(first.Id));
        var (_, second) = await harness.ProcessNextAsync();

        Assert.Equal(csv, File.ReadAllBytes(first.OutputFile!));
        Assert.Contains("már korábban", second.LastError);
        Assert.Contains("20", second.ParsedRows);
        Assert.Equal(first.OutputFile, second.OutputFile);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Crash_during_export_neither_loses_nor_doubles_the_rows(bool rowsWereWritten)
    {
        using var harness = Harness(new ScriptedLlm(Reply(Answer(Item()))));
        var job = harness.Enqueue();
        harness.Queue.DequeueNext();
        harness.Queue.MarkExportStarted(job.Id, 1);
        if (rowsWereWritten)
            await harness.Csv.WriteAsync(harness.Rules.Current.FindById("eloreendeles")!, job, Validate(Answer(Item())).Rows, harness.Clock.GetUtcNow(), null, default);
        harness.Queue.RecoverInterrupted();

        var (_, done) = await harness.ProcessNextAsync();

        Assert.Equal(JobStatus.Done, done.Status);
        Assert.NotNull(done.ExportedAt);
        Assert.Equal(2, File.ReadAllLines(done.OutputFile!).Length); // header + one row
    }

    [Theory]
    [InlineData(LlmErrorKind.AuthRequired)]
    [InlineData(LlmErrorKind.Billing)]
    [InlineData(LlmErrorKind.BudgetReached)]
    [InlineData(LlmErrorKind.UsageLimit)]
    public async Task Blocking_errors_pause_the_provider_and_keep_the_letter(LlmErrorKind kind)
    {
        var llm = new ScriptedLlm(Fail(kind, kind == LlmErrorKind.UsageLimit ? new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero) : null));
        using var harness = Harness(llm);
        harness.Enqueue();

        var (result, job) = await harness.ProcessNextAsync();

        Assert.Equal(AttemptResult.PausedByProvider, result.Result);
        Assert.Equal((JobStatus.Queued, 0), (job.Status, job.Attempts));
        Assert.Equal(kind, harness.Processor.ActivePause()!.Kind);
        harness.Processor.Pauses.ClearOpenEnded(); // what a restart does
        Assert.Equal(kind == LlmErrorKind.UsageLimit, harness.Processor.ActivePause() is not null);
        llm.Provider = "masik";
        Assert.Null(harness.Processor.ActivePause());
    }

    [Fact]
    public async Task Worker_waits_during_a_pause_and_continues_when_it_ends()
    {
        var llm = new ScriptedLlm(Fail(LlmErrorKind.AuthRequired), Reply(Answer(Item())));
        using var harness = Harness(llm);
        var job = harness.Enqueue();
        using var worker = new JobWorker(harness.Queue, harness.Processor, harness.Settings);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntil(() => harness.Processor.ActivePause() is not null);
            await Task.Delay(400);
            Assert.Equal(1, llm.Calls);

            harness.Processor.Pauses.Clear();
            harness.Queue.Wake();
            await WaitUntil(() => harness.Queue.Get(job.Id)!.Status == JobStatus.Done);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        static async Task WaitUntil(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++)
                await Task.Delay(50);
            Assert.True(condition());
        }
    }

    [Fact]
    public async Task Refusal_fails_at_once_and_retry_after_extends_the_backoff()
    {
        using var refused = Harness(new ScriptedLlm(Fail(LlmErrorKind.Refused)));
        refused.Enqueue();
        Assert.Equal(JobStatus.Failed, (await refused.ProcessNextAsync()).Job.Status);

        using var limited = Harness(new ScriptedLlm(Fail(LlmErrorKind.RateLimited, retryAfter: TimeSpan.FromMinutes(7))));
        limited.Enqueue();
        var (result, job) = await limited.ProcessNextAsync();
        Assert.Equal(AttemptResult.RetryScheduled, result.Result);
        Assert.Equal(limited.Clock.GetUtcNow().AddMinutes(7), job.NextAttemptAt);
    }

    [Fact]
    public async Task Calls_are_logged_with_tokens_and_cost()
    {
        using var harness = Harness(new ScriptedLlm(Reply("{}"), Reply(Answer(Item()))));
        harness.Enqueue();
        var (_, job) = await harness.ProcessNextAsync();

        var now = harness.Clock.GetUtcNow();
        Assert.Equal(0.002m, new LlmCallLog(harness.Database).CostBetween("teszt", now.AddDays(-1), now.AddDays(1)));
        Assert.Equal(("teszt", 0.002), (job.Provider, Math.Round(job.CostUsd!.Value, 6)));
    }

    [Fact]
    public async Task Cut_answer_fails_at_once_instead_of_being_billed_again()
    {
        var llm = new ScriptedLlm(Fail(LlmErrorKind.TooLong, null));
        using var harness = Harness(llm);
        harness.Enqueue();
        Assert.Equal((JobStatus.Failed, 1), ((await harness.ProcessNextAsync()).Job.Status, llm.Calls));
    }

    [Fact]
    public async Task Rows_can_be_written_again_on_request()
    {
        using var harness = Harness(new ScriptedLlm(Reply(Answer(Item()))));
        harness.Enqueue();
        var (_, first) = await harness.ProcessNextAsync();
        Assert.False(harness.Queue.Requeue(first.Id)); // done
        Assert.True(harness.Queue.Requeue(first.Id, writeAgain: true));

        var (_, second) = await harness.ProcessNextAsync();

        Assert.Null(second.LastError);
        Assert.Equal(3, File.ReadAllLines(second.OutputFile!).Length);
    }

    [Theory]
    [InlineData("karton", true)]
    [InlineData("dobozt", false)]
    [InlineData("dob.", false)]
    public void Other_unit_than_in_the_master_data_needs_review(string unit, bool review)
    {
        var rows = Validate(Answer(Item().Replace("\"bot\"", "\"wafter 8 mm sárga\"").Replace("\"AB-1\"", "null").Replace("\"egyseg\": \"db\"", $"\"egyseg\": \"{unit}\""),
            """{"nev": "Három Kárász Horgászbolt", "azonosito_a_levelbol": null, "bizonytalan": false}""")).Rows;
        var matcher = new EfMailAgent.MasterData.OrderMatcher(new(Path.Combine(TestPaths.SamplesRoot, "generated", "torzs")));

        var row = Assert.Single(matcher.Apply(rows, null, null));

        Assert.Equal("WP-08-S", row.Values["cikkszam"]!.GetValue<string>());
        Assert.Equal(review ? RowStatus.NeedsReview : RowStatus.Ok, row.Status);
    }

    [Theory]
    [InlineData("1.000 db bot", "1.000", "db", true)]
    [InlineData("2.500 db bot", "2.5", "db", true)]
    [InlineData("1.000 db bot", "1000", "db", false)]
    [InlineData("0,250 kg bot", "0.25", "kg", false)]
    [InlineData("2,5 kg bot", "2.5", "kg", false)]
    [InlineData("2,5 doboz bot", "2.5", "doboz", true)]
    public void Misread_thousands_need_review(string line, string quantity, string unit, bool review)
    {
        var item = JsonNode.Parse(Item())!.AsObject();
        (item["eredeti_szoveg"], item["mennyiseg"], item["egyseg"]) = (line, JsonNode.Parse(quantity), unit);
        Assert.Equal(review ? RowStatus.NeedsReview : RowStatus.Ok, Assert.Single(Validate(Answer(item.ToJsonString())).Rows).Status);
    }

    [Fact]
    public async Task Broken_connection_costs_attempts_and_ends()
    {
        var llm = new ScriptedLlm(Fail(LlmErrorKind.ConnectionLost, null));
        using var harness = Harness(llm);
        var job = harness.Enqueue();
        await harness.ProcessNextAsync();
        Assert.Equal(1, harness.Queue.Get(job.Id)!.Attempts);
    }

    [Fact]
    public async Task Half_written_rows_are_completed_even_after_a_failed_run_in_between()
    {
        using var harness = Harness(new ScriptedLlm(Reply(Answer(string.Join(",", Enumerable.Repeat(Item(), 3))))));
        var job = harness.Enqueue();
        harness.Queue.DequeueNext();
        harness.Queue.MarkExportStarted(job.Id, 3);
        var written = await harness.Csv.WriteAsync(harness.Rules.Current.FindById("eloreendeles")!, job, Validate(Answer(string.Join(",", Enumerable.Repeat(Item(), 3)))).Rows, harness.Clock.GetUtcNow(), null, default);
        var lines = File.ReadAllLines(written!.FilePath);
        File.WriteAllText(written.FilePath, string.Join("\r\n", lines[0], lines[1], lines[2][..60]));
        harness.Queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, "AI-hiba", null, null, null, null, null, null));
        harness.Queue.Requeue(job.Id);

        var (_, done) = await harness.ProcessNextAsync();

        Assert.Equal(4, File.ReadAllLines(done.OutputFile!).Length);
    }

    [Fact]
    public void Small_slips_do_not_cost_the_order()
    {
        var item = JsonNode.Parse(Item())!.AsObject();
        (item["szallitasi_datum"], item["egysegar"], item["bizonytalan"]) = ("", "null", 0);
        var outcome = Validate(Answer(item.ToJsonString(), """{"nev": "Minta Bt.", "azonosito_a_levelbol": 10234, "bizonytalan": "false", "varos": "x"}"""));
        Assert.True(outcome.IsValid, string.Join("; ", outcome.Errors));
        Assert.Equal((RowStatus.Ok, "10234"), (outcome.Rows[0].Status, outcome.Rows[0].Values["levelbeli_partnerkod"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Without_the_output_folder_nothing_is_paid_and_the_letter_waits()
    {
        var llm = new ScriptedLlm(Reply(Answer(Item())));
        using var harness = Harness(llm);
        File.WriteAllText(harness.Settings.OutputDir, "nem mappa");
        var job = harness.Enqueue();

        var (result, waiting) = await harness.ProcessNextAsync();
        Assert.Equal((AttemptResult.PausedForOutput, JobStatus.Queued, 0, 0), (result.Result, waiting.Status, waiting.Attempts, llm.Calls));

        File.Delete(harness.Settings.OutputDir);
        var again = harness.Queue.TryDequeue(job.Id)!;
        await harness.Processor.ProcessAsync(again, default);
        Assert.Equal((JobStatus.Done, 1), (harness.Queue.Get(job.Id)!.Status, llm.Calls));
    }

    [Fact]
    public async Task Failed_csv_write_is_repeated_from_the_stored_rows_without_a_new_call()
    {
        var llm = new ScriptedLlm(Reply(Answer(Item())));
        using var harness = Harness(llm);
        var job = harness.Enqueue();
        var target = harness.Csv.TargetOf(harness.Rules.Current.FindById("eloreendeles")!, job, harness.Clock.GetUtcNow());
        Directory.CreateDirectory(target); // cannot be opened as a file
        var (_, failed) = await harness.ProcessNextAsync();
        Assert.Equal((JobStatus.Failed, 0.001), (failed.Status, failed.CostUsd));

        Directory.Delete(target);
        Assert.True(harness.Queue.Requeue(job.Id));
        var (_, done) = await harness.ProcessNextAsync();

        Assert.Equal((JobStatus.Done, 1, 0.001), (done.Status, llm.Calls, done.CostUsd));
        Assert.Contains(";10;db;", File.ReadAllLines(done.OutputFile!)[1]);
    }

    [Fact]
    public async Task Failed_rerun_keeps_what_is_in_the_csv()
    {
        using var harness = Harness(new ScriptedLlm(Reply(Answer(Item(uncertain: "true"))), Fail(LlmErrorKind.TooLong)));
        harness.Enqueue();
        var (_, first) = await harness.ProcessNextAsync();
        harness.Queue.Requeue(first.Id);
        var (_, failed) = await harness.ProcessNextAsync();

        Assert.Equal((JobStatus.Failed, first.OutputFile, first.ParsedRows, first.RawResponse), (failed.Status, failed.OutputFile, failed.ParsedRows, failed.RawResponse));
        Assert.Contains("korábban kiírt sorai a CSV-ben vannak", failed.LastError);
    }

    [Fact]
    public async Task Rows_in_another_kind_of_file_or_folder_are_found_after_a_crash()
    {
        using var harness = Harness();
        var job = harness.Enqueue();
        var other = harness.Temp.Combine("regi");
        Directory.CreateDirectory(other);
        var file = Path.Combine(other, "elo.txt");
        File.WriteAllText(file, $"fejlec\r\n{job.Id};x\r\n");
        Assert.Equal(file, await harness.Csv.FindExportedAsync(job.Id, 1, DateTimeOffset.UtcNow, default, file));
        Assert.Null(await harness.Csv.FindExportedAsync(job.Id, 1, DateTimeOffset.UtcNow, default));
    }

    [Fact]
    public async Task Refused_letter_shows_its_cost()
    {
        using var harness = Harness(new ScriptedLlm(() => throw new LlmTransportException(LlmErrorKind.TooLong, "x") { Billed = new LlmResponse("", TimeSpan.Zero, "m", 5, 6, CostUsd: 0.01m) }));
        harness.Enqueue();
        var (_, job) = await harness.ProcessNextAsync();
        Assert.Equal((JobStatus.Failed, 0.01, "teszt"), (job.Status, job.CostUsd, job.Provider));
    }

    [Fact]
    public async Task Interrupted_paid_call_counts_in_the_monthly_cost()
    {
        using var stop = new CancellationTokenSource();
        var llm = new ScriptedLlm(() => { stop.Cancel(); throw new OperationCanceledException(stop.Token); }) { Provider = LlmProviders.MistralApi };
        using var harness = Harness(llm);
        harness.Settings.Settings.Llm.Provider = LlmProviders.MistralApi;
        harness.Enqueue();
        await harness.Processor.ProcessAsync(harness.Queue.DequeueNext()!, stop.Token);
        Assert.True(harness.Processor.MonthlyCost(LlmProviders.MistralApi).Spent > 0);
    }
}
