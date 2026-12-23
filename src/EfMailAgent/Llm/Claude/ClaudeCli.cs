using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EfMailAgent.Llm.Claude;

/// <summary>What is known about the installed Claude Code and its sign-in. Holds no account data and no token.</summary>
public sealed record ClaudeCliStatus(bool Usable, string? Version, string? AuthMethod, DateTimeOffset? LoginExpiresAt, string? Error, bool SignInNeeded,
    string? Warning, DateTimeOffset CheckedAt);

/// <summary>
/// Finds and starts the unmodified claude program. The sign-in belongs to Claude Code: it is done by a person with
/// "claude auth login"; this program never asks for, reads, stores or logs a credential.
/// </summary>
public sealed partial class ClaudeCli(IProcessRunner runner, Func<string> configuredPath, string workRoot, TimeProvider time)
{
    /// <summary>First version whose "auth status" tells when the login ends.</summary>
    public static readonly Version MinimumVersion = new(2, 1, 318);

    public static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(7);
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Everything that would outrank the subscription sign-in, or send the letter somewhere else.</summary>
    public static readonly IReadOnlyList<string> RemovedVariables =
    [
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_PROFILE", "ANTHROPIC_BASE_URL", "ANTHROPIC_FEDERATION_RULE_ID",
        "ANTHROPIC_ORGANIZATION_ID", "ANTHROPIC_IDENTITY_TOKEN", "ANTHROPIC_IDENTITY_TOKEN_FILE", "ANTHROPIC_CUSTOM_HEADERS", "ANTHROPIC_MODEL",
        "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY",
    ];

    /// <summary>Sign-in methods paid by a subscription.</summary>
    private static readonly string[] SubscriptionMethods = ["claude.ai", "oauth_token"];

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionNumber();

    private readonly SemaphoreSlim _statusLock = new(1, 1);
    private ClaudeCliStatus? _status;

    public ClaudeCliStatus? LastStatus => _status;

    /// <summary>The next status question asks the program again.</summary>
    public void Forget() => _status = null;

    /// <summary>Folder for the files of the calls; the child process runs in an empty subfolder of it.</summary>
    public string WorkRoot { get; } = workRoot;

    public async Task<ProcessExit> RunAsync(IReadOnlyList<string> arguments, string? input, TimeSpan timeout, Func<string, bool> onLine,
        CancellationToken cancellationToken)
    {
        var program = Locate();
        var directory = Path.Combine(WorkRoot, "ures");
        Directory.CreateDirectory(directory);
        try
        {
            return await runner.RunAsync(new ProcessRequest(program, arguments, directory, input, timeout) { RemoveVariables = RemovedVariables },
                onLine, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new LlmTransportException(LlmErrorKind.Configuration, $"A Claude Code nem indítható ({program}): {ex.Message}", ex);
        }
    }

    /// <summary>The configured program, or the default install place, or the PATH.</summary>
    public string Locate()
    {
        var configured = configuredPath().Trim();
        if (configured.Length > 0)
        {
            if (!File.Exists(configured))
                throw new LlmTransportException(LlmErrorKind.Configuration, $"A beállított Claude Code program nem található: {configured}");
            return OperatingSystem.IsWindows() && !configured.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? throw NotNative(configured)
                : configured;
        }

        var name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        var folders = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin") };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('"')));
        if (folders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists) is { } found)
            return found;
        if (OperatingSystem.IsWindows() && folders.Select(f => Path.Combine(f, "claude.cmd")).FirstOrDefault(File.Exists) is { } script)
            throw NotNative(script);
        throw new LlmTransportException(LlmErrorKind.Configuration,
            $"A Claude Code nincs telepítve a(z) {Environment.UserName} Windows-felhasználónál. Telepítsd, vagy add meg a claude.exe helyét a Beállításokban.");
    }

    private static LlmTransportException NotNative(string path) => new(LlmErrorKind.Configuration,
        $"A megtalált Claude Code nem az önálló claude.exe ({path}). Telepítsd a natív változatot, vagy add meg a claude.exe helyét a Beállításokban.");

    /// <summary>Version and sign-in, at most <paramref name="maxAge"/> old. A bad result is looked at again after a minute.</summary>
    public async Task<ClaudeCliStatus> GetStatusAsync(TimeSpan maxAge, CancellationToken cancellationToken)
    {
        await _statusLock.WaitAsync(cancellationToken);
        try
        {
            var limit = _status is { Usable: true } ? maxAge : TimeSpan.FromTicks(Math.Min(maxAge.Ticks, TimeSpan.TicksPerMinute));
            if (_status is not null && time.GetUtcNow() - _status.CheckedAt < limit)
                return _status;
            return _status = await CheckAsync(cancellationToken);
        }
        finally
        {
            _statusLock.Release();
        }
    }

    private async Task<ClaudeCliStatus> CheckAsync(CancellationToken cancellationToken)
    {
        string? version = null;
        ClaudeCliStatus Bad(string error, bool signIn = false, string? method = null) => new(false, version, method, null, error, signIn, null, time.GetUtcNow());
        try
        {
            var (_, versionText) = await ReadAsync(["--version"], cancellationToken);
            if (!VersionNumber().Match(versionText).Success)
                return Bad("A Claude Code verziója nem állapítható meg.");
            version = VersionNumber().Match(versionText).Value;
            if (Version.Parse(version) < MinimumVersion)
                return Bad($"A Claude Code {version} túl régi, legalább {MinimumVersion} kell. Frissítés: claude update");

            var (_, json) = await ReadAsync(["auth", "status"], cancellationToken);
            if (ParseObject(json) is not { } status)
                return Bad("A Claude Code belépési állapota nem olvasható.");
            var method = Text(status, "authMethod");
            if (status["loggedIn"]?.GetValueKind() != JsonValueKind.True)
                return Bad($"A Claude Code nincs bejelentkezve a(z) {Environment.UserName} Windows-felhasználónál. Ezzel a felhasználóval futtasd: claude auth login", signIn: true, method);
            if (!SubscriptionMethods.Contains(method))
                return Bad($"A Claude Code nem előfizetéssel van bejelentkezve ({method ?? "ismeretlen"}), ezért a használat külön költséggel járna. Jelentkezz be az előfizetéses fiókkal: claude auth login", signIn: true, method);

            DateTimeOffset? expires = DateTimeOffset.TryParse(Text(status, "loginExpiresAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
            var warning = expires - time.GetUtcNow() < ExpiryWarning
                ? $"A Claude-belépés hamarosan lejár ({expires:yyyy-MM-dd}). Megújítás: claude auth login"
                : null;
            return new ClaudeCliStatus(true, version, method, expires, null, false, warning, time.GetUtcNow());
        }
        catch (LlmTransportException ex)
        {
            return Bad(ex.Message);
        }
    }

    private async Task<(int? ExitCode, string Output)> ReadAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var result = await RunAsync(arguments, null, StatusTimeout, line =>
        {
            lines.Add(line);
            return true;
        }, cancellationToken);
        if (result.TimedOut)
            throw new LlmTransportException(LlmErrorKind.Configuration, "A Claude Code nem válaszolt az állapotkérdésre.");
        return (result.ExitCode, string.Join('\n', lines));
    }

    internal static JsonObject? ParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? Text(JsonNode? node, string name) =>
        node is JsonObject obj && obj[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
