using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EfMailAgent.Configuration;

/// <summary>Edits individual keys of appsettings.json (installer, admin UI): other keys stay, the result is validated.</summary>
public static class SettingsEditor
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Applies the edits, validates the result and writes it (keeping appsettings.json.bak). Returns Hungarian errors.</summary>
    public static IReadOnlyList<string> Update(string settingsFile, Action<JsonObject> edit)
    {
        JsonObject root;
        try
        {
            root = File.Exists(settingsFile) ? SettingsBootstrapper.ReadFile(settingsFile) : new JsonObject();
        }
        catch (SettingsLoadException ex)
        {
            return ex.Errors;
        }
        edit(root);
        var text = root.ToJsonString(WriteOptions);

        var probe = settingsFile + ".check";
        File.WriteAllText(probe, text);
        try
        {
            SettingsBootstrapper.Load(probe);
        }
        catch (SettingsLoadException ex)
        {
            return ex.Errors;
        }
        finally
        {
            File.Delete(probe);
        }

        if (File.Exists(settingsFile))
            File.Copy(settingsFile, settingsFile + ".bak", overwrite: true);
        SettingsBootstrapper.WriteAtomic(settingsFile, text);
        return [];
    }

    public static JsonObject Section(JsonObject root, string name) => SettingsBootstrapper.Child(root, name) as JsonObject ?? (JsonObject)(root[name] = new JsonObject());

    /// <summary>Sets a key whatever its case is in the file.</summary>
    public static void Set(JsonObject section, string name, JsonNode? value) =>
        section[section.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Key ?? name] = value;
}
