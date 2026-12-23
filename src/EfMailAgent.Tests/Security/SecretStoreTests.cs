using System.Text;
using EfMailAgent.Security;

namespace EfMailAgent.Tests.Security;

public sealed class SecretStoreTests
{
    private const string Key = "sk-ant-api03-teszt-kulcs-ABCD";

    [Fact]
    public void Save_read_replace_and_delete()
    {
        using var tmp = new TempDir();
        var store = SecretStore.Create(tmp.Path);
        Assert.Null(store.Read(SecretNames.ClaudeApiKey).Value);
        store.Save(SecretNames.ClaudeApiKey, "elso-kulcs-elso-kulcs");
        store.Save(SecretNames.ClaudeApiKey, Key);

        var secret = SecretStore.Create(tmp.Path).Read(SecretNames.ClaudeApiKey);
        Assert.Equal((Key, "ABCD"), (secret.Value, secret.Tail));
        Assert.DoesNotContain("teszt-kulcs", $"{secret}");

        store.Delete(SecretNames.ClaudeApiKey);
        Assert.Null(store.Read(SecretNames.ClaudeApiKey).Value);
    }

    [Fact]
    public void On_windows_the_file_is_encrypted_and_a_foreign_file_is_a_clear_error()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var tmp = new TempDir();
        var store = SecretStore.Create(tmp.Path);
        store.Save(SecretNames.ClaudeApiKey, Key);
        var file = Assert.Single(Directory.GetFiles(tmp.Path, "*", SearchOption.AllDirectories));
        Assert.DoesNotContain("teszt-kulcs", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        Assert.DoesNotContain("teszt-kulcs", Encoding.Unicode.GetString(File.ReadAllBytes(file)));

        File.WriteAllBytes(file, [1, 2, 3, 4]);
        Assert.Contains("Add meg újra", store.Read(SecretNames.ClaudeApiKey).Error);
    }
}
