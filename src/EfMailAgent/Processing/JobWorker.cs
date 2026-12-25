using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Llm;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfMailAgent.Processing;

/// <summary>
/// The single background worker: strictly one job at a time, FIFO. Recovers interrupted jobs on start, wakes up on new
/// jobs, pauses (without using up attempts) while the LLM server is unreachable.
/// </summary>
public sealed class JobWorker(JobQueue queue, JobProcessor processor, EffectiveSettings settings, ILogger<JobWorker>? logger = null)
    : BackgroundService
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly SemaphoreSlim _signal = new(0);
    private bool _inOutage;

    /// <summary>True while the worker waits for the LLM server to come back.</summary>
    public bool InOutage => _inOutage;

    /// <summary>Set while the worker waits for the output folder.</summary>
    public string? OutputProblem { get; private set; }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        var recovered = queue.RecoverInterrupted();
        if (recovered > 0)
            _logger.LogWarning("{Count} megszakadt feladat visszakerült a sorba (a szolgáltatás nem szabályosan állt le).", recovered);
        // Reasons that waited for a person (sign-in, key, credit) are tried once more after a restart; a known reset time stays.
        processor.Pauses.ClearOpenEnded();
        // The monthly limit may have been raised in the file meanwhile; if not, the next call pauses again at once.
        processor.Pauses.ClearKind(LlmErrorKind.BudgetReached);
        queue.JobAvailable += OnJobAvailable;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.JobAvailable -= OnJobAvailable;
        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        _logger.LogInformation("A feldolgozó elindult (LLM: {Provider}).", processor.Llm.Provider);
        var idle = TimeSpan.FromMilliseconds(settings.Settings.Worker.IdlePollMilliseconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            Job? job;
            DateTimeOffset? next = null;
            try
            {
                if (processor.ActivePause() is { } pause)
                {
                    var left = pause.Until - DateTimeOffset.UtcNow;
                    await WaitAsync(left is { } l && l > TimeSpan.Zero && l < idle ? l : idle, stoppingToken);
                    continue;
                }
                job = queue.DequeueNext();
                if (job is null)
                    next = queue.NextScheduledAttempt();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A sor olvasása nem sikerült, újrapróbálás hamarosan.");
                await WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            if (job is null)
            {
                var wait = next is null ? idle : TimeSpan.FromTicks(Math.Clamp((next.Value - DateTimeOffset.UtcNow).Ticks, 0, idle.Ticks));
                await WaitAsync(wait, stoppingToken);
                continue;
            }

            ProcessResult result;
            try
            {
                result = await processor.ProcessAsync(job, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Váratlan hiba a(z) {JobId} feldolgozása közben.", job.Id);
                await StoreAsync(() => queue.Complete(job.Id, new JobCompletion(JobStatus.Failed, $"Váratlan hiba: {ex.Message}", null, null, null, null, null, null)), stoppingToken);
                continue;
            }
            catch (OperationCanceledException)
            {
                // If this fails, the job is put back at the next start (RecoverInterrupted).
                try
                {
                    queue.Release(job.Id, "A szolgáltatás leállt feldolgozás közben, a feladat visszakerült a sorba.", null);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "A leállás nem jegyezhető fel: {JobId}", job.Id);
                }
                break;
            }

            if (result.Result == AttemptResult.PausedForOutput)
            {
                if (OutputProblem is null)
                    _logger.LogWarning("A feldolgozás szünetel, a feladatok a sorban maradnak. {Error}", result.Error);
                OutputProblem = result.Error;
                await WaitAsync(TimeSpan.FromSeconds(settings.Settings.Worker.LlmOutagePauseSeconds), stoppingToken, wakeOnSignal: false);
                continue;
            }
            if (OutputProblem is not null)
            {
                OutputProblem = null;
                _logger.LogInformation("A CSV kimeneti mappája újra elérhető, a feldolgozás folytatódik.");
            }

            if (result.Result == AttemptResult.PausedForOutage)
            {
                if (!_inOutage)
                    _logger.LogWarning("Az LLM nem érhető el, a feldolgozás szünetel (a feladatok a sorban maradnak): {Error}", result.Error);
                else
                    _logger.LogDebug("Az LLM továbbra sem érhető el: {Error}", result.Error);
                _inOutage = true;
                await WaitAsync(TimeSpan.FromSeconds(settings.Settings.Worker.LlmOutagePauseSeconds), stoppingToken, wakeOnSignal: false);
            }
            else if (_inOutage && result.Transport is null)
            {
                _inOutage = false;
                _logger.LogInformation("Az LLM újra elérhető, a feldolgozás folytatódik.");
            }
        }
    }

    /// <summary>Repeats a database write until it works (full disk, locked file): the program must not stop because of it.</summary>
    private async Task StoreAsync(Action write, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                write();
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError("Az adatbázis nem írható (betelt a lemez?), újrapróbálás 10 másodperc múlva: {Error}", ex.Message);
                await WaitAsync(TimeSpan.FromSeconds(10), stoppingToken, wakeOnSignal: false);
            }
        }
    }

    private void OnJobAvailable(object? sender, EventArgs e)
    {
        if (_signal.CurrentCount == 0)
            _signal.Release();
    }

    private async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken, bool wakeOnSignal = true)
    {
        try
        {
            if (wakeOnSignal)
                await _signal.WaitAsync(delay, cancellationToken);
            else
                await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override void Dispose()
    {
        _signal.Dispose();
        base.Dispose();
    }
}
