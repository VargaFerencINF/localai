using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace EfMailAgent.Llm.Claude;

public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory, string? StandardInput, TimeSpan Timeout)
{
    /// <summary>Variables that must not reach the child process.</summary>
    public IReadOnlyList<string> RemoveVariables { get; init; } = [];
}

/// <summary>ExitCode is null when the process was stopped by us (timeout, or the line handler asked for it).</summary>
public sealed record ProcessExit(int? ExitCode, string Errors, bool TimedOut);

public interface IProcessRunner
{
    /// <summary>
    /// Runs a program without a shell and passes every output line to <paramref name="onLine"/>; when that returns false the
    /// program is stopped. Stopping always covers the whole process tree. Throws <see cref="Win32Exception"/> if it cannot start.
    /// </summary>
    Task<ProcessExit> RunAsync(ProcessRequest request, Func<string, bool> onLine, CancellationToken cancellationToken);
}

public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxErrorChars = 8000;

    /// <summary>A child left behind can hold the pipes open after the program has ended; its output is not waited for.</summary>
    private static readonly TimeSpan PipeLimit = TimeSpan.FromSeconds(2);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<ProcessExit> RunAsync(ProcessRequest request, Func<string, bool> onLine, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(request.FileName)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var argument in request.Arguments)
            info.ArgumentList.Add(argument);
        foreach (var name in request.RemoveVariables)
            info.Environment.Remove(name);

        using var process = Process.Start(info) ?? throw new Win32Exception($"A program nem indult el: {request.FileName}");
        using var timeout = new CancellationTokenSource(request.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var errors = ReadErrorsAsync(process.StandardError);
        try
        {
            // Reading starts before the input is written, so neither side can block on a full pipe.
            var output = ReadLinesAsync(process.StandardOutput, onLine, linked.Token);
            await WriteInputAsync(process, request.StandardInput, linked.Token);
            var exit = process.WaitForExitAsync(linked.Token);
            if (await Task.WhenAny(output, exit) == exit)
                await exit; // cancelled or timed out
            else if (!await output)
            {
                Kill(process);
                return new ProcessExit(null, await RestAsync(errors, ""), false);
            }
            await exit;
            if (!await RestAsync(output, true))
                return new ProcessExit(null, await RestAsync(errors, ""), false);
            return new ProcessExit(process.ExitCode, await RestAsync(errors, ""), false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessExit(null, await RestAsync(errors, ""), true);
        }
        catch
        {
            Kill(process);
            throw;
        }
    }

    private static async Task<T> RestAsync<T>(Task<T> reading, T otherwise)
    {
        try
        {
            return await reading.WaitAsync(PipeLimit);
        }
        catch (TimeoutException)
        {
            _ = reading.ContinueWith(t => t.Exception, TaskScheduler.Default); // ends when the pipe is closed below
            return otherwise;
        }
    }

    private static async Task WriteInputAsync(Process process, string? input, CancellationToken cancellationToken)
    {
        try
        {
            if (input is not null)
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program ended before reading everything; its output and exit code tell why.
        }
    }

    private static async Task<bool> ReadLinesAsync(StreamReader reader, Func<string, bool> onLine, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!onLine(line))
                return false;
        }
        return true;
    }

    private static async Task<string> ReadErrorsAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        while (await reader.ReadLineAsync() is { } line)
        {
            if (text.Length < MaxErrorChars)
                text.AppendLine(line);
        }
        return text.ToString().Trim();
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Already gone.
        }
    }
}
