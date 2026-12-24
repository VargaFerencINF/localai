using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace EfMailAgent.Security;

public static class SecretNames
{
    public const string ClaudeApiKey = "claude-api-key";

    public static string For(string provider) => provider switch
    {
        Configuration.LlmProviders.ClaudeApi => ClaudeApiKey,
        Configuration.LlmProviders.ZaiApi => "zai-api-key",
        Configuration.LlmProviders.MistralApi => "mistral-api-key",
        Configuration.LlmProviders.AlibabaApi => "alibaba-api-key",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "This provider has no key."),
    };
}

/// <summary>A stored secret. Value is null when nothing is stored, or when it cannot be opened (then Error says why).</summary>
public sealed record StoredSecret(string? Value, string? Error)
{
    /// <summary>The only part that may be shown.</summary>
    public string? Tail => Value is { Length: >= 12 } ? Value[^4..] : null;

    /// <summary>Keeps the value out of logs and debugger output.</summary>
    public override string ToString() => Value is null ? "(nincs)" : "(titkos)";
}

public interface ISecretStore
{
    StoredSecret Read(string name);
    void Save(string name, string value);
    void Delete(string name);
}

public static class SecretStore
{
    public static ISecretStore Create(string dataDir)
    {
        var folder = Path.Combine(dataDir, "titkok");
        return OperatingSystem.IsWindows() ? new DpapiSecretStore(folder) : new DevelopmentSecretStore(folder);
    }
}

/// <summary>Files encrypted with Windows DPAPI for the Windows user that runs the program: nobody else can open them.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore(string folder) : SecretFiles(folder)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("EfMailAgent/titkok/1");

    protected override byte[] Protect(byte[] value) => ProtectedData.Protect(value, Entropy, DataProtectionScope.CurrentUser);

    protected override byte[] Unprotect(byte[] value) => ProtectedData.Unprotect(value, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>For development on other systems only (the product runs on Windows): not encrypted, readable by the owner.</summary>
public sealed class DevelopmentSecretStore(string folder) : SecretFiles(folder)
{
    protected override byte[] Protect(byte[] value) => value;

    protected override byte[] Unprotect(byte[] value) => value;
}

public abstract class SecretFiles(string folder) : ISecretStore
{
    protected abstract byte[] Protect(byte[] value);

    protected abstract byte[] Unprotect(byte[] value);

    public StoredSecret Read(string name)
    {
        try
        {
            var file = PathOf(name);
            return File.Exists(file) ? new StoredSecret(Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(file))), null) : new StoredSecret(null, null);
        }
        catch (CryptographicException)
        {
            return new StoredSecret(null, $"A mentett kulcsot a(z) {Environment.UserName} Windows-felhasználó nem tudja megnyitni, mert egy másik felhasználó mentette. Add meg újra.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StoredSecret(null, $"A mentett kulcs nem olvasható: {ex.Message}");
        }
    }

    public void Save(string name, string value)
    {
        Directory.CreateDirectory(folder);
        var file = PathOf(name);
        var temp = file + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options))
            stream.Write(Protect(Encoding.UTF8.GetBytes(value)));
        File.Move(temp, file, overwrite: true);
    }

    public void Delete(string name) => File.Delete(PathOf(name));

    private string PathOf(string name) => Path.Combine(folder, name + ".bin");
}
