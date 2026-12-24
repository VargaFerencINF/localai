using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using EfMailAgent.Admin;
using EfMailAgent.Cli;
using EfMailAgent.Rules;
using EfMailAgent.Tests.Api;
using EfMailAgent.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfMailAgent.Tests.Admin;

public sealed class PromptPackageTests : IDisposable
{
    private readonly PipelineHarness _harness = new();
    private readonly PromptPackageService _service;

    public PromptPackageTests() =>
        _service = new PromptPackageService(_harness.Rules, _harness.Settings, _harness.Clock, NullLogger<PromptPackageService>.Instance);

    public void Dispose() => _harness.Dispose();

    private string RuleFile(string path) => Path.Combine(_harness.Settings.RulesDir, path);

    private static Dictionary<string, string> Unzip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return archive.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open(), Encoding.UTF8).ReadToEnd());
    }

    private static byte[] Zip(params (string Path, string Content)[] files) => ZipBytes([.. files.Select(f => (f.Path, Encoding.UTF8.GetBytes(f.Content)))]);

    private static byte[] ZipBytes(params (string Path, byte[] Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.Write(content);
            }
        }
        return buffer.ToArray();
    }

    private byte[] Changed(Action<Dictionary<string, string>> change)
    {
        var files = Unzip(_service.Export());
        change(files);
        return Zip([.. files.Select(f => (f.Key, f.Value))]);
    }

    private static byte[] NewRulePackage() => Zip([.. Directory.GetFiles(Path.Combine(TestPaths.SampleRules), "*", SearchOption.AllDirectories)
        .Select(f => ("rules/" + Path.GetRelativePath(TestPaths.SampleRules, f).Replace('\\', '/'), File.ReadAllText(f)))]);

    [Fact]
    public void Built_in_rule_replaces_an_older_one_after_a_backup_and_keeps_the_csv_name()
    {
        var before = _harness.Rules.Reload().FindById("eloreendeles")!;
        Assert.Equal(EfMailAgent.Rules.OutputKind.Rows, before.Output.Kind);

        Assert.False(_service.InstallBuiltIn(apply: false).Applied);
        Assert.Equal(EfMailAgent.Rules.OutputKind.Rows, _harness.Rules.Reload().FindById("eloreendeles")!.Output.Kind);

        var result = _service.InstallBuiltIn(apply: true);

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        var after = _harness.Rules.Reload().FindById("eloreendeles")!;
        Assert.Equal(EfMailAgent.Rules.OutputKind.Order, after.Output.Kind);
        Assert.Equal(before.Output.FilePattern, after.Output.FilePattern);
        Assert.True(_service.Restore(result.Backup!).Applied);
        Assert.Equal(EfMailAgent.Rules.OutputKind.Rows, _harness.Rules.Reload().FindById("eloreendeles")!.Output.Kind);
    }

    [Fact]
    public void Export_holds_every_rule_file_and_the_complete_prompt_but_no_secret()
    {
        File.WriteAllText(RuleFile("eloreendeles/prompt.md.bak"), "régi");
        var files = Unzip(_service.Export());

        foreach (var expected in new[] { "csomag.json", "rules/_base/system.md", "rules/eloreendeles/rule.yaml", "rules/eloreendeles/prompt.md", "rules/eloreendeles/skills/partnerek.md", "attekintes/eloreendeles-sema.json" })
            Assert.Contains(expected, files.Keys);
        Assert.Contains("### Skill: partnerek.md", files["attekintes/eloreendeles-teljes-prompt.txt"]);
        Assert.DoesNotContain(files.Keys, k => k.EndsWith(".bak"));
        Assert.DoesNotContain(files.Values, v => v.Contains(_harness.Settings.Settings.Server.Token));
    }

    [Fact]
    public void Unchanged_package_changes_nothing()
    {
        var version = _harness.Rules.Current.Version;
        var result = _service.Import(_service.Export(), apply: true);
        Assert.True(result.Valid);
        Assert.False(result.Applied);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Warnings);
        Assert.Equal(version, _harness.Rules.Reload().Version);
        Assert.Empty(_service.Backups());
    }

    [Fact]
    public void Preview_lists_the_changes_without_touching_the_files_and_apply_is_live_at_once()
    {
        var package = Changed(f =>
        {
            f["rules/eloreendeles/prompt.md"] = "Új prompt";
            f.Remove("rules/eloreendeles/skills/partnerek.md");
            f["rules/eloreendeles/skills/cikkszamok.md"] = "AB-123";
            f["rules/eloreendeles/rule.yaml"] = f["rules/eloreendeles/rule.yaml"].Replace("skills/partnerek.md", "skills/cikkszamok.md");
        });
        var before = File.ReadAllText(RuleFile("eloreendeles/prompt.md"));

        var preview = _service.Import(package, apply: false);
        Assert.Equal(["modosult eloreendeles/prompt.md", "modosult eloreendeles/rule.yaml", "uj eloreendeles/skills/cikkszamok.md", "torolve eloreendeles/skills/partnerek.md"],
            preview.Changes.Select(c => $"{c.Kind} {c.Path}"));
        Assert.Equal(before, File.ReadAllText(RuleFile("eloreendeles/prompt.md")));

        var result = _service.Import(package, apply: true);
        Assert.True(result.Applied, string.Join("\n", result.Errors));
        var rule = _harness.Rules.Current.FindById("eloreendeles")!;
        Assert.Equal("Új prompt", rule.PromptText);
        Assert.Equal(["mertekegysegek.md", "cikkszamok.md"], rule.Skills.Select(s => s.FileName));
        Assert.False(File.Exists(RuleFile("eloreendeles/skills/partnerek.md")));
    }

    [Fact]
    public void Old_rule_can_be_moved_to_the_common_order_schema_and_back()
    {
        Assert.Equal(OutputKind.Rows, _harness.Rules.Current.FindById("eloreendeles")!.Output.Kind);
        var result = _service.Import(NewRulePackage(), apply: true);
        Assert.True(result.Applied, string.Join("\n", result.Errors));
        Assert.Equal(OutputKind.Order, _harness.Rules.Current.FindById("eloreendeles")!.Output.Kind);

        var backup = Assert.Single(_service.Backups());
        Assert.True(_service.Restore(backup.Name).Applied);
        Assert.Equal(OutputKind.Rows, _harness.Rules.Current.FindById("eloreendeles")!.Output.Kind);
        Assert.True(File.Exists(RuleFile("eloreendeles/skills/partnerek.md")));
        Assert.Equal(2, _service.Backups().Count);
    }

    [Fact]
    public void Switch_and_csv_settings_of_the_operator_survive_the_import()
    {
        var files = new RuleFileService(_harness.Rules, _harness.Settings);
        Assert.True(files.SetOutput("eloreendeles", "per_job", "sajat_{jobId}.csv").Saved);
        Assert.True(files.SetEnabled("eloreendeles", false).Saved);

        var result = _service.Import(NewRulePackage(), apply: true);

        Assert.True(result.Applied, string.Join("\n", result.Errors));
        Assert.Contains(result.Warnings, w => w.Contains("CSV"));
        var rule = _harness.Rules.Current.FindById("eloreendeles")!;
        Assert.Equal((false, OutputMode.PerJob, "sajat_{jobId}.csv", OutputKind.Order), (rule.Enabled, rule.Output.Mode, rule.Output.FilePattern, rule.Output.Kind));
    }

    [Fact]
    public void Rules_missing_from_the_package_stay_and_restore_removes_a_rule_added_by_it()
    {
        new RuleFileService(_harness.Rules, _harness.Settings).Create("sajat", "Saját", null);
        var yaml = File.ReadAllText(RuleFile("sajat/rule.yaml")).Replace("id: sajat", "id: uj");
        Assert.True(_service.Import(Zip(("rules/uj/rule.yaml", yaml), ("rules/uj/prompt.md", "x")), apply: true).Applied);
        Assert.Equal(["eloreendeles", "sajat", "uj"], _harness.Rules.Current.Rules.Select(r => r.Id).Order());

        Assert.True(_service.Restore(_service.Backups()[0].Name).Applied);
        Assert.Equal(["eloreendeles", "sajat"], _harness.Rules.Current.Rules.Select(r => r.Id).Order());
        Assert.False(Directory.Exists(RuleFile("uj")));
    }

    [Fact]
    public void Faulty_rule_is_refused_and_the_old_one_stays()
    {
        var result = _service.Import(Changed(f => f["rules/eloreendeles/rule.yaml"] = f["rules/eloreendeles/rule.yaml"].Replace("type: number", "type: decimal")), apply: true);
        Assert.False(result.Valid);
        Assert.Contains(result.Errors, e => e.Contains("decimal"));
        Assert.NotNull(_harness.Rules.Reload().FindById("eloreendeles"));
        Assert.Empty(_service.Backups());
    }

    public static TheoryData<string, byte[]> BadPackages => new()
    {
        { "nem zip", "helló"u8.ToArray() },
        { "nincs rules", Zip(("valami.txt", "x")) },
        { "kilépés a mappából", Zip(("rules/../../kint.md", "x")) },
        { "kilépés fordított perjellel", Zip(("rules\\..\\..\\kint.md", "x")) },
        { "abszolút út", Zip(("rules//etc/kint.md", "x")) },
        { "meghajtó", Zip(("rules/C:/kint.md", "x")) },
        { "rejtett fájl", Zip(("rules/eloreendeles/.titok.md", "x")) },
        { "túl nagy fájl", Zip(("rules/eloreendeles/prompt.md", new string('a', RuleFileService.MaxFileBytes + 1))) },
        { "nem UTF-8", ZipBytes(("rules/eloreendeles/prompt.md", [0xE1, 0x72, 0xFA])) },
        { "kétszer szerepel", Zip(("rules/eloreendeles/prompt.md", "a"), ("rules/eloreendeles/Prompt.md", "b")) },
        { "újabb formátum", Zip(("csomag.json", """{"formatum": 2}"""), ("rules/eloreendeles/prompt.md", "x")) },
    };

    [Theory]
    [MemberData(nameof(BadPackages))]
    public void Bad_packages_are_refused(string name, byte[] package)
    {
        var version = _harness.Rules.Current.Version;
        var result = _service.Import(package, apply: true);
        Assert.False(result.Valid, name);
        Assert.NotEmpty(result.Errors);
        Assert.Equal(version, _harness.Rules.Reload().Version);
        Assert.False(File.Exists(Path.Combine(_harness.Temp.Path, "kint.md")));
    }

    [Fact]
    public void Repacked_zip_with_one_more_folder_bom_and_crlf_is_accepted()
    {
        var files = Unzip(_service.Export());
        var package = ZipBytes([.. files.Select(f => ("prompt-2026\\" + f.Key.Replace('/', '\\'),
            (byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(f.Value.Replace("\n", "\r\n"))]))]);
        var result = _service.Import(package, apply: false);
        Assert.True(result.Valid, string.Join("\n", result.Errors));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void Only_the_latest_backups_are_kept()
    {
        for (var i = 0; i < PromptPackageService.MaxBackups + 3; i++)
            Assert.True(_service.Import(Zip(("rules/_base/system.md", $"változat {i}")), apply: true).Applied);
        Assert.Equal(PromptPackageService.MaxBackups, _service.Backups().Count);
        Assert.Throws<AdminRequestException>(() => _service.Restore("../../appsettings"));
    }

    [Fact]
    public async Task Admin_api_exports_previews_and_applies()
    {
        await using var api = await ApiFixture.StartAsync();
        var admin = new AdminTestClient(api);
        await admin.LoginAsync();
        var download = await admin.SendAsync(HttpMethod.Get, "/admin/api/prompt-package");
        Assert.EndsWith(".zip", download.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var files = Unzip(await download.Content.ReadAsByteArrayAsync());
        files["rules/_base/system.md"] = "Új rendszerprompt";
        var package = Zip([.. files.Select(f => (f.Key, f.Value))]);

        Assert.False((await PostAsync("/admin/api/prompt-package"))["applied"]!.GetValue<bool>());
        Assert.True((await PostAsync("/admin/api/prompt-package?apply=true"))["applied"]!.GetValue<bool>());
        var backups = (await admin.GetJsonAsync("/admin/api/prompt-package/backups")).AsArray();
        Assert.Equal(200, (await admin.JsonAsync(HttpMethod.Post, $"/admin/api/prompt-package/backups/{backups[0]!["name"]}/restore")).Status);
        Assert.Equal(404, (await admin.JsonAsync(HttpMethod.Post, "/admin/api/prompt-package/backups/nincs/restore")).Status);
        Assert.Equal(401, (int)(await admin.SendAsync(HttpMethod.Get, "/admin/api/prompt-package", withCookie: false)).StatusCode);

        async Task<JsonNode> PostAsync(string path)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(package) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            request.Headers.Add(AdminGuardMiddleware.CsrfHeader, "1");
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("Cookie", $"{AdminSessions.CookieName}={admin.Cookie}");
            var response = await Microsoft.AspNetCore.TestHost.HostBuilderTestServerExtensions.GetTestClient(api.App).SendAsync(request);
            response.EnsureSuccessStatusCode();
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        }
    }

    [Fact]
    public async Task Command_line_exports_and_imports()
    {
        using var tmp = new TempDir();
        var data = tmp.Combine("data");
        var zip = tmp.Combine("p.zip");
        var output = new StringWriter();
        Assert.Equal(ExitCodes.Ok, await CliApp.RunAsync(["export-prompts", zip, "--data-dir", data], output, output));
        File.WriteAllText(Path.Combine(data, "rules", "_base", "system.md"), "elrontva");
        Assert.Equal(ExitCodes.Ok, await CliApp.RunAsync(["import-prompts", zip, "--dry-run", "--data-dir", data], output, output));
        Assert.Equal("elrontva", File.ReadAllText(Path.Combine(data, "rules", "_base", "system.md")));
        Assert.Equal(ExitCodes.Ok, await CliApp.RunAsync(["import-prompts", zip, "--data-dir", data], output, output));
        Assert.NotEqual("elrontva", File.ReadAllText(Path.Combine(data, "rules", "_base", "system.md")));
        Assert.Contains("_base/system.md", output.ToString());
    }
}
