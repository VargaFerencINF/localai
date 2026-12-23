using EfMailAgent.Jobs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EfMailAgent.Llm.Claude;

/// <summary>
/// While claude_cli is the active provider or the substitute: looks at the sign-in on start and every hour, warns before it ends, and lets the
/// queue go on by itself once somebody has signed in again.
/// </summary>
public sealed class ClaudeAuthMonitor(ReloadableLlmClient llm, ProviderPauseStore pauses, JobQueue queue, TimeProvider time, ILogger<ClaudeAuthMonitor> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    private string? _lastMessage;
    private (bool Missing, DateTimeOffset? Ends)? _lastSignIn;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "A Claude-belépés ellenőrzése nem sikerült.");
            }

            try
            {
                await Task.Delay(Tick, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One round; the status itself is cached for an hour (a minute while it is bad).</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        if ((llm.Current as ClaudeCliClient ?? llm.Fallback as ClaudeCliClient) is not { } client)
            return;
        var pause = pauses.Active(client.Provider, time.GetUtcNow());
        var waiting = pause?.Kind == LlmErrorKind.AuthRequired;
        var status = await client.Cli.GetStatusAsync(waiting ? Tick : Interval, cancellationToken);
        var message = status.Error ?? status.Warning;
        if (message != _lastMessage)
        {
            if (message is not null)
                logger.LogWarning("{Message}", message);
            else
                logger.LogInformation("A Claude Code használható ({Version}), a belépés rendben.", status.Version);
            _lastMessage = message;
        }

        // The status only says that a sign-in is stored, not that it works, so a waiting queue goes on only when the sign-in
        // has changed since the last look: it was missing before, or it ends at another time.
        var signIn = (Missing: status.SignInNeeded, Ends: status.LoginExpiresAt);
        if (waiting && status.Usable && _lastSignIn is { } last && last != signIn)
        {
            pauses.Clear(client.Provider);
            queue.Wake();
            logger.LogInformation("A Claude-belépés megújult, a feldolgozás folytatódik.");
        }
        _lastSignIn = signIn;
    }
}
