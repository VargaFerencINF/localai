using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace EfMailAgent.Configuration;

public sealed class SettingsLoadException(IReadOnlyList<string> errors)
    : Exception("Hibás beállítások: " + string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>What happened during first-run initialization; logged by the caller once logging is up.</summary>
public sealed record BootstrapReport(bool SettingsCreated, bool TokenGenerated, string? SamplesCopiedFrom, string? OutputProblem = null);

/// <summary>
/// Creates the data folder structure and a default appsettings.json on first run, then loads and validates it.
/// An existing appsettings.json is never overwritten, except that an empty token is filled in.
/// </summary>
public static class SettingsBootstrapper
{
    public const string SettingsFileName = "appsettings.json";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static (EffectiveSettings Settings, BootstrapReport Report) Initialize(
        DataDirectory dataDirectory, string? samplesRoot = null, bool copySampleRules = true)
    {
        Directory.CreateDirectory(dataDirectory.Path);
        var settingsFile = Path.Combine(dataDirectory.Path, SettingsFileName);

        var created = false;
        var tokenGenerated = false;
        if (!File.Exists(settingsFile))
        {
            var defaults = CreateDefaults(dataDirectory, samplesRoot);
            created = tokenGenerated = WriteNew(settingsFile, JsonSerializer.Serialize(defaults, WriteOptions));
        }
        if (!created)
        {
            tokenGenerated = EnsureToken(settingsFile);
        }

        var settings = Load(settingsFile);
        var effective = new EffectiveSettings(dataDirectory, settings);

        foreach (var dir in new[] { effective.RulesDir, effective.DataDir, effective.LogsDir, effective.AddonDir })
            Directory.CreateDirectory(dir);

        // The output folder can be a share that is not there yet: the program starts, takes the letters and waits for it.
        string? outputProblem = null;
        try
        {
            Directory.CreateDirectory(effective.OutputDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            outputProblem = $"A CSV kimeneti mappája most nem érhető el: {effective.OutputDir} ({ex.Message})";
        }

        string? copiedFrom = null;
        if (copySampleRules)
            copiedFrom = CopySampleRulesIfEmpty(effective.RulesDir, samplesRoot);

        return (effective, new BootstrapReport(created, tokenGenerated, copiedFrom, outputProblem));
    }

    public static AppSettings Load(string settingsFile)
    {
        // Model names are keys of the price lists: the configuration system would split them at ':' and refuse two spellings.
        var root = ReadFile(settingsFile);
        var prices = new Dictionary<string, JsonObject>();
        if (Child(root, "Llm") is JsonObject llm)
        {
            foreach (var name in PaidSections)
            {
                if (Child(llm, name) is JsonObject section && Child(section, "Prices") is JsonObject list)
                {
                    prices[name] = list;
                    section.Remove(section.First(p => p.Value == list).Key);
                }
            }
        }
        var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()))).Build();

        var settings = new AppSettings();
        try
        {
            config.Bind(settings);
        }
        catch (InvalidOperationException ex)
        {
            throw new SettingsLoadException([$"Az {SettingsFileName} egy értéke nem megfelelő típusú: {ex.Message}"]);
        }

        try
        {
            foreach (var (name, list) in prices)
            {
                var api = settings.Llm.PaidApi(PaidProviders[Array.IndexOf(PaidSections, name)])!;
                foreach (var (model, price) in list)
                    api.SetPrice(model, price.Deserialize<ModelPrice>(ReadOptions)!);
            }
        }
        catch (JsonException ex)
        {
            throw new SettingsLoadException([$"Az {SettingsFileName} árlistája hibás: {ex.Message}"]);
        }
        settings.Llm.BaseUrl = SettingsValidator.CompleteUrl(settings.Llm.BaseUrl);
        if (settings.Llm.Provider is LlmProviders.Ollama or LlmProviders.OpenAiCompatible)
            settings.Llm.LocalProvider = settings.Llm.Provider;

        var errors = SettingsValidator.Validate(settings);
        if (errors.Count > 0)
            throw new SettingsLoadException(errors);
        return settings;
    }

    private static readonly string[] PaidSections = ["ClaudeApi", "ZaiApi", "AlibabaApi", "MistralApi"];
    private static readonly string[] PaidProviders = [LlmProviders.ClaudeApi, LlmProviders.ZaiApi, LlmProviders.AlibabaApi, LlmProviders.MistralApi];
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The settings file as JSON. Errors name the line and the backup, because people edit this file by hand.</summary>
    public static JsonObject ReadFile(string settingsFile)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(settingsFile),
                       documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false }) as JsonObject
                   ?? throw new SettingsLoadException([$"Az {SettingsFileName} nem beállításokat tartalmaz.{BackupHint(settingsFile)}"]);
        }
        catch (JsonException ex)
        {
            var twice = ex.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ? " Egy kulcs kétszer szerepel." : "";
            throw new SettingsLoadException([$"Az {SettingsFileName} nem érvényes JSON, hiba a(z) {ex.LineNumber + 1}. sor környékén (hiányzó vessző vagy idézőjel?).{twice}{BackupHint(settingsFile)}"]);
        }
    }

    private static string BackupHint(string settingsFile) =>
        File.Exists(settingsFile + ".bak") ? $" Az előző, jó állapot itt van: {settingsFile}.bak" : "";

    /// <summary>The configuration system does not care about the case of names, so neither does this.</summary>
    public static JsonNode? Child(JsonObject parent, string name) =>
        parent.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    public static AppSettings CreateDefaults(DataDirectory dataDirectory, string? samplesRoot)
    {
        var settings = new AppSettings();
        settings.Server.Token = TokenGenerator.NewToken();

        // Development data folders use the mock LLM (docs/DEV_MODE.md); production stays on Ollama.
        if (dataDirectory.IsDevelopment)
        {
            var mockDir = samplesRoot is not null
                ? Path.Combine(samplesRoot, "mock-responses")
                : SampleLocator.FindSamplesSubfolder("mock-responses");
            if (mockDir is not null && Directory.Exists(mockDir))
            {
                settings.Llm.Provider = LlmProviders.Mock;
                settings.Llm.MockDir = Path.GetFullPath(mockDir);
            }
        }
        return settings;
    }

    /// <summary>False if another instance was faster: then its file (and token) is the valid one.</summary>
    private static bool WriteNew(string path, string text)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, text);
        try
        {
            File.Move(temp, path, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(temp);
            return false;
        }
    }

    /// <summary>The installer may write a settings file without a token; generate one and keep everything else.</summary>
    private static bool EnsureToken(string settingsFile)
    {
        var obj = ReadFile(settingsFile);
        var server = Child(obj, "Server") as JsonObject;
        var token = server is null ? null : Child(server, "Token");
        if (token?.GetValueKind() == JsonValueKind.String && !string.IsNullOrWhiteSpace(token.GetValue<string>()))
            return false;

        if (server is null)
            obj["Server"] = server = new JsonObject();
        var key = server.FirstOrDefault(p => string.Equals(p.Key, "Token", StringComparison.OrdinalIgnoreCase)).Key ?? "Token";
        server[key] = TokenGenerator.NewToken();
        WriteAtomic(settingsFile, obj.ToJsonString(WriteOptions));
        return true;
    }

    /// <summary>Shown as the source when the sample rules came from the exe itself.</summary>
    public const string EmbeddedSamplesLabel = "a programba beépített minták";

    private static string? CopySampleRulesIfEmpty(string rulesDir, string? samplesRoot)
    {
        if (Directory.EnumerateFileSystemEntries(rulesDir).Any())
            return null;

        var source = samplesRoot is not null ? Path.Combine(samplesRoot, "rules") : SampleLocator.FindSamplesSubfolder("rules");
        if (source is null || !Directory.Exists(source))
        {
            // EfMailAgent.exe run on its own (no installer, no samples folder): use the samples compiled into the exe.
            return EmbeddedSamples.ExtractTo("rules", rulesDir) > 0 ? EmbeddedSamplesLabel : null;
        }

        CopyDirectory(source, rulesDir);
        return Path.GetFullPath(source);
    }

    internal static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: false);
        }
    }

    /// <summary>UTF-8 without BOM, temp file + rename so a crash never leaves a half-written settings file.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }
}
