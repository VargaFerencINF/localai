using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EfMailAgent.Configuration;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using Microsoft.Extensions.Logging;

namespace EfMailAgent.Admin;

public sealed record PackageChange(string Path, string Kind);

public sealed record PackageResult(bool Valid, bool Applied, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings,
    IReadOnlyList<PackageChange> Changes, string? Note = null, string? Backup = null);

public sealed record PackageBackup(string Name, DateTimeOffset CreatedAt);

/// <summary>
/// The prompt package: one .zip with everything the model gets besides the letter (system prompt, rules with prompts,
/// skills and field descriptions). It can be exported, changed anywhere and imported again without a new release.
/// Import checks the package with the real rule loader first, and every import or restore saves the current state.
/// </summary>
public sealed partial class PromptPackageService(RuleRepository repository, EffectiveSettings settings, TimeProvider time,
    ILogger<PromptPackageService> logger)
{
    public const string ManifestFile = "csomag.json";
    public const string RulesRoot = "rules/";
    public const string PreviewRoot = "attekintes/";
    public const int FormatVersion = 1;
    public const int MaxBackups = 30;
    private const int MaxFiles = 500;
    private const int MaxTotalBytes = 10 * 1024 * 1024;
    private const string BackupSuffix = ".zip";

    private static readonly string[] Extensions = [".yaml", ".yml", ".md", ".txt"];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object _lock = new();

    // No spaces, control or reserved characters, no leading dot (this also excludes "." and "..").
    [GeneratedRegex(@"^[\p{L}\p{N}_(-](?:[\p{L}\p{N} ._()+,&-]*[\p{L}\p{N}_()-])?$")]
    private static partial Regex SafeSegment();

    [GeneratedRegex(@"^\d{8}-\d{6}-\d{3}$")]
    private static partial Regex BackupName();

    private string RulesDir => settings.RulesDir;

    public string BackupDir => Path.Combine(settings.DataDir, "prompt-mentesek");

    public byte[] Export(string? note = null)
    {
        lock (_lock)
        {
            var set = repository.Reload();
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var manifest = new JsonObject
                {
                    ["formatum"] = FormatVersion,
                    ["program"] = VersionInfo.Current,
                    ["keszult"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                    ["szabalyok_verzioja"] = set.Version,
                    ["megjegyzes"] = note ?? "",
                };
                Write(zip, ManifestFile, manifest.ToJsonString(Json));
                foreach (var (path, content) in ReadCurrent())
                    Write(zip, RulesRoot + path, content);

                // For reading only: exactly what the model gets. Ignored by the import.
                foreach (var rule in set.Rules)
                {
                    var prompt = PromptBuilder.Build(rule, set.BaseSystemPrompt, new PromptInput("{feladó}", "{tárgy}", null, "{a levél szövege}", []),
                        time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(settings.Settings.App.TimeZone));
                    Write(zip, $"{PreviewRoot}{rule.Id}-teljes-prompt.txt", prompt.ToDisplayString());
                    Write(zip, $"{PreviewRoot}{rule.Id}-sema.json", RuleSchemaBuilder.Build(rule).ToJsonString(Json));
                }
            }
            return buffer.ToArray();
        }
    }

    /// <summary>
    /// Checks a package and, if <paramref name="apply"/>, installs it. A rule in the package replaces the whole folder of the
    /// same name; rules that are not in the package stay. The on/off switch and the CSV output of an existing rule are
    /// operator settings and stay as they are.
    /// </summary>
    public PackageResult Import(byte[] package, bool apply)
    {
        lock (_lock)
        {
            repository.Reload();
            var warnings = new List<string>();
            if (Read(package, warnings, out var note) is not { } files)
                return new PackageResult(false, false, [note!], [], []);

            PackageResult result;
            try
            {
                result = Install(KeepOperatorSettings(SameFolderNames(files), warnings), replaceEverything: false, apply, warnings);
            }
            catch (FormatException)
            {
                return new PackageResult(false, false, ["Egy szabályban az „output:” rész egy sorba van írva, ezért nem tölthető be. Írd több sorba, mezőnként egy sorba."], warnings, []);
            }
            if (result.Applied)
                logger.LogInformation("Promptcsomag betöltve: {Changes} fájl változott, mentés: {Backup}", result.Changes.Count, result.Backup);
            return result with { Note = note };
        }
    }

    /// <summary>
    /// The rules that this version of the program brings. An upgrade never touches the rules folder, so this is how an
    /// existing installation gets the new built-in rule; same checks, preview and backup as for a package.
    /// </summary>
    public PackageResult InstallBuiltIn(bool apply)
    {
        lock (_lock)
        {
            repository.Reload();
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var folder = Path.Combine(Path.GetTempPath(), "efmailagent-builtin-" + Guid.NewGuid().ToString("N"));
            try
            {
                EmbeddedSamples.ExtractTo("rules", folder);
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    files[Path.GetRelativePath(folder, file).Replace('\\', '/')] = Normalize(File.ReadAllText(file));
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
            var warnings = new List<string>();
            var result = Install(KeepOperatorSettings(files, warnings), replaceEverything: false, apply, warnings);
            if (result.Applied)
                logger.LogInformation("Gyári szabály betöltve: {Changes} fájl változott, mentés: {Backup}", result.Changes.Count, result.Backup);
            return result with { Note = "A gyári előrendelés szabály és rendszerprompt a mostani helyére kerül, a saját kulcsszavaid és skilljeid is cserélődnek benne. Előtte mentés készül." };
        }
    }

    public IReadOnlyList<PackageBackup> Backups() =>
        !Directory.Exists(BackupDir) ? [] : Directory.EnumerateFiles(BackupDir, "*" + BackupSuffix)
            .Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(n => BackupName().IsMatch(n))
            .OrderDescending(StringComparer.Ordinal)
            .Select(n => new PackageBackup(n, new DateTimeOffset(DateTime.ParseExact(n, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture), TimeSpan.Zero)))
            .ToArray();

    /// <summary>Puts back exactly the saved state (rules added since are removed; they are in the backup made now).</summary>
    public PackageResult Restore(string name)
    {
        lock (_lock)
        {
            var file = Path.Combine(BackupDir, name + BackupSuffix);
            if (!BackupName().IsMatch(name) || !File.Exists(file))
                throw new AdminRequestException("Nincs ilyen mentés.", 404);
            var warnings = new List<string>();
            if (Read(File.ReadAllBytes(file), warnings, out var note) is not { } files)
                return new PackageResult(false, false, [note!], [], []);
            // A saved state may contain a rule that was already faulty then; it must still be possible to go back to it.
            var result = Install(files, replaceEverything: true, apply: true, warnings, allowErrors: true);
            logger.LogInformation("Korábbi prompt visszaállítva: {Name}, mentés a cserélt állapotról: {Backup}", name, result.Backup);
            return result;
        }
    }

    private PackageResult Install(SortedDictionary<string, string> files, bool replaceEverything, bool apply, List<string> warnings, bool allowErrors = false)
    {
        var current = ReadCurrent();
        var folders = files.Keys.Select(FolderOf).ToHashSet(StringComparer.Ordinal);
        var target = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, content) in current.Where(f => !replaceEverything && !folders.Contains(FolderOf(f.Key))))
            target[path] = content;
        foreach (var (path, content) in files)
            target[path] = content;

        var changes = target.Where(f => !current.ContainsKey(f.Key)).Select(f => new PackageChange(f.Key, "uj"))
            .Concat(target.Where(f => current.TryGetValue(f.Key, out var old) && old != f.Value).Select(f => new PackageChange(f.Key, "modosult")))
            .Concat(current.Keys.Where(p => !target.ContainsKey(p)).Select(p => new PackageChange(p, "torolve")))
            .OrderBy(c => c.Path, StringComparer.Ordinal).ToArray();

        var errors = new List<string>();
        foreach (var issue in LoadIssues(target).Where(i => replaceEverything || folders.Contains(i.Folder) || i.Folder.Length == 0))
            (issue.IsWarning ? warnings : errors).Add(issue.Folder.Length == 0 ? issue.Message : $"{issue.Folder}: {issue.Message}");
        if (errors.Count > 0 && !allowErrors)
            return new PackageResult(false, false, errors, warnings, changes);
        if (!apply || changes.Length == 0)
            return new PackageResult(true, false, errors, warnings, changes);

        var state = Export("Automatikus mentés csere előtt");
        if (current.Count > 0 && Read(state, [], out var unreadable) is null)
            return new PackageResult(false, false, [$"A mostani állapotról készült mentés nem olvasható vissza, ezért semmit nem cseréltem. {unreadable}"], warnings, changes);
        var backup = SaveBackup(state);
        try
        {
            WriteFiles(target, current.Keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "A promptcsomag írása nem sikerült, az előző állapot visszaállítása következik.");
            try
            {
                WriteFiles(current, target.Keys);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                logger.LogError(again, "Az előző állapot sem írható vissza, a mentés: {Backup}", backup);
                return new PackageResult(true, false, [$"A fájlok írása megszakadt ({ex.Message}). Az előző állapot mentése: {backup}."], warnings, changes, Backup: backup);
            }
            return new PackageResult(true, false, [$"A fájlok nem írhatók ({ex.Message}). A korábbi prompt maradt érvényben."], warnings, changes, Backup: backup);
        }
        finally
        {
            repository.Reload();
        }
        return new PackageResult(true, true, errors, warnings, changes, Backup: backup);
    }

    /// <summary>Windows does not tell "Eloreendeles" from "eloreendeles": an existing folder keeps its own spelling.</summary>
    private SortedDictionary<string, string> SameFolderNames(SortedDictionary<string, string> files)
    {
        var existing = Directory.Exists(RulesDir) ? Directory.GetDirectories(RulesDir).Select(Path.GetFileName).OfType<string>().ToList() : [];
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, content) in files)
        {
            var folder = FolderOf(path);
            var own = existing.Contains(folder) ? folder : existing.FirstOrDefault(e => string.Equals(e, folder, StringComparison.OrdinalIgnoreCase)) ?? folder;
            result[own + path[folder.Length..]] = content;
        }
        return result;
    }

    private SortedDictionary<string, string> KeepOperatorSettings(SortedDictionary<string, string> files, List<string> warnings)
    {
        var result = new SortedDictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var rule in repository.Current.Rules)
        {
            var path = $"{Path.GetFileName(rule.FolderPath)}/{RuleLoader.RuleFileName}";
            if (!files.TryGetValue(path, out var yaml))
                continue;
            try
            {
                var mode = rule.Output.Mode == OutputMode.PerJob ? "per_job" : "append";
                var kept = RuleYamlEditor.SetTopLevel(yaml, "enabled", rule.Enabled ? "true" : "false");
                kept = RuleYamlEditor.SetOutputScalar(kept, "mode", mode);
                kept = RuleYamlEditor.SetOutputScalar(kept, "file", RuleYamlEditor.QuoteAlways(rule.Output.FilePattern));
                if (SameSettings(yaml, rule, mode))
                    continue; // nothing to keep: the file stays byte for byte as it is in the package
                result[path] = kept;
                warnings.Add($"{rule.Id}: a bekapcsolás és a CSV fájl beállítása a jelenlegi maradt.");
            }
            catch (Exception ex) when (ex is YamlDotNet.Core.YamlException or InvalidOperationException or ArgumentException)
            {
                // Broken YAML: the check below reports the exact error.
            }
        }
        return result;
    }

    private bool SameSettings(string yaml, Rule rule, string mode)
    {
        var doc = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build().Deserialize<RuleDocument>(yaml);
        return (doc?.Enabled ?? true) == rule.Enabled && (doc?.Output?.Mode ?? "append") == mode && doc?.Output?.File?.Trim() == rule.Output.FilePattern;
    }

    /// <summary>Loads the would-be rules folder from a temporary copy with the same loader the service uses.</summary>
    private static IReadOnlyList<RuleIssue> LoadIssues(SortedDictionary<string, string> files)
    {
        var temp = Path.Combine(Path.GetTempPath(), "efmailagent-package-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            foreach (var (path, content) in files)
                WriteFile(Path.Combine(temp, path), content);
            return RuleLoader.LoadAll(temp).Issues;
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Text files of the rules folder by relative path ('/'), without backups and hidden files.</summary>
    private SortedDictionary<string, string> ReadCurrent()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(RulesDir))
            return result;
        foreach (var file in Directory.EnumerateFiles(RulesDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RulesDir, file).Replace('\\', '/');
            if (relative.Contains('/') && RulesVersion.IsRelevant(RulesDir, file) && Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                result[relative] = Normalize(File.ReadAllText(file));
        }
        return result;
    }

    private void WriteFiles(SortedDictionary<string, string> files, IEnumerable<string> previous)
    {
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(RulesDir, path);
            if (!File.Exists(full) || Normalize(File.ReadAllText(full)) != content)
                WriteFile(full, content);
        }
        foreach (var path in previous.Where(p => !files.ContainsKey(p)))
        {
            var full = Path.Combine(RulesDir, path);
            File.Delete(full);
            for (var dir = Path.GetDirectoryName(full)!; dir != Path.GetFullPath(RulesDir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any();
                 dir = Path.GetDirectoryName(dir)!)
                Directory.Delete(dir);
        }
    }

    private static void WriteFile(string full, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        File.WriteAllText(temp, content, StrictUtf8);
        File.Move(temp, full, overwrite: true);
    }

    private string SaveBackup(byte[] state)
    {
        Directory.CreateDirectory(BackupDir);
        var at = time.GetUtcNow();
        string name;
        while (File.Exists(Path.Combine(BackupDir, (name = at.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)) + BackupSuffix)))
            at = at.AddMilliseconds(1);
        File.WriteAllBytes(Path.Combine(BackupDir, name + BackupSuffix), state);
        foreach (var old in Backups().Skip(MaxBackups))
            File.Delete(Path.Combine(BackupDir, old.Name + BackupSuffix));
        return name;
    }

    /// <summary>Reads and checks the archive. Returns null with the error in <paramref name="note"/>.</summary>
    private static SortedDictionary<string, string>? Read(byte[] package, List<string> warnings, out string? note)
    {
        note = null;
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
            var entries = zip.Entries.Select(e => (Entry: e, Path: e.FullName.Replace('\\', '/'))).Where(e => !e.Path.EndsWith('/')).ToList();
            if (entries.Count > MaxFiles)
                return Fail($"A csomagban túl sok fájl van (legfeljebb {MaxFiles}).", out note);

            // Windows "Send to > Compressed folder" puts everything into one more folder; that is accepted.
            var prefix = "";
            if (!entries.Any(e => e.Path.StartsWith(RulesRoot, StringComparison.Ordinal))
                && entries.Select(e => e.Path.Split('/')[0] + "/").Distinct().ToList() is [var top]
                && entries.Any(e => e.Path.StartsWith(top + RulesRoot, StringComparison.Ordinal)))
                prefix = top;

            var budget = MaxTotalBytes;
            foreach (var (entry, fullPath) in entries)
            {
                var path = fullPath[prefix.Length..];
                if (path == ManifestFile)
                {
                    if (ReadText(entry, ref budget) is not { } json || JsonNode.Parse(json) is not JsonObject manifest)
                        return Fail($"A {ManifestFile} hibás.", out note);
                    if (manifest["formatum"]?.GetValue<int>() is not (null or <= FormatVersion))
                        return Fail("Ezt a csomagot újabb programverzió készítette. Előbb frissítsd a programot.", out note);
                    note = manifest["megjegyzes"]?.GetValue<string>();
                    continue;
                }
                if (path.StartsWith(PreviewRoot, StringComparison.Ordinal))
                    continue;
                if (!path.StartsWith(RulesRoot, StringComparison.Ordinal))
                {
                    warnings.Add($"Figyelmen kívül hagyott fájl: {path}");
                    continue;
                }

                path = path[RulesRoot.Length..];
                var segments = path.Split('/');
                if (segments.Length < 2 || !segments.All(s => SafeSegment().IsMatch(s)))
                    return Fail($"Nem megengedett fájlnév a csomagban: {fullPath}", out note);
                if (!Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
                {
                    warnings.Add($"Figyelmen kívül hagyott fájl: {fullPath}");
                    continue;
                }
                if (ReadText(entry, ref budget) is not { } text)
                    return Fail($"A fájl túl nagy, vagy nem UTF-8 kódolású: {fullPath}", out note);
                if (!files.TryAdd(path, text) || files.Keys.Count(k => string.Equals(k, path, StringComparison.OrdinalIgnoreCase)) > 1)
                    return Fail($"A csomagban kétszer szerepel: {fullPath}", out note);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException or FormatException)
        {
            return Fail("A fájl nem érvényes promptcsomag (.zip).", out note);
        }
        return files.Count > 0 ? files : Fail("A csomagban nincs „rules” mappa szabályokkal.", out note);
    }

    private static SortedDictionary<string, string>? Fail(string message, out string? note)
    {
        note = message;
        return null;
    }

    /// <summary>Decompresses at most the allowed size, whatever the archive claims.</summary>
    private static string? ReadText(ZipArchiveEntry entry, ref int budget)
    {
        var limit = Math.Min(budget, RuleFileService.MaxFileBytes);
        using var source = entry.Open();
        var buffer = new byte[limit + 1];
        var length = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > limit)
            return null;
        budget -= length;
        try
        {
            return Normalize(StrictUtf8.GetString(buffer, 0, length));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string Normalize(string text) => text.TrimStart('\uFEFF').Replace("\r\n", "\n");

    private static string FolderOf(string path) => path[..path.IndexOf('/')];

    private static void Write(ZipArchive zip, string path, string content)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        stream.Write(StrictUtf8.GetBytes(content));
    }
}
