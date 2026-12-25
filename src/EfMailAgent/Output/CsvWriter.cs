using System.Globalization;
using System.Text;
using EfMailAgent.Configuration;
using EfMailAgent.Jobs;
using EfMailAgent.Processing;
using EfMailAgent.Rules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfMailAgent.Output;

public sealed record CsvWriteResult(string FilePath, int RowCount, bool IsPending, bool CreatedFile);

public sealed class CsvWriteException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Appends result rows to the rule's CSV file (CLAUDE.md section 8): UTF-8 (BOM by default), ';', CRLF, RFC 4180
/// quoting, meta columns first, header on creation. The file is opened exclusively; while it is locked (e.g. open in
/// Excel) writing is retried, finally rows go to &lt;name&gt;_pending_&lt;jobId&gt;.csv. A changed column list never
/// corrupts an existing file: a new &lt;name&gt;_v2.csv (v3, ...) is started instead.
/// </summary>
public sealed class CsvWriter
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private readonly CsvSettings _settings;
    private readonly Func<string> _outputDirProvider;
    private readonly TimeZoneInfo _timeZone;
    private readonly ILogger _logger;
    private string _outputDir = "";
    private CsvFormatter _formatter = new(';', ",");
    private TimeSpan _lockRetry;
    private TimeSpan _lockRetryInterval;
    private readonly TimeSpan? _lockRetryOverride;
    private readonly TimeSpan? _lockRetryIntervalOverride;

    public CsvWriter(CsvSettings settings, string outputDir, TimeZoneInfo timeZone, ILogger<CsvWriter>? logger = null,
        TimeSpan? lockRetry = null, TimeSpan? lockRetryInterval = null)
        : this(settings, () => outputDir, timeZone, logger, lockRetry, lockRetryInterval)
    {
    }

    /// <summary>Settings are read on every write, so changes made in the admin UI apply without a restart.</summary>
    public CsvWriter(EffectiveSettings settings, TimeZoneInfo timeZone, ILogger<CsvWriter>? logger = null)
        : this(settings.Settings.Csv, () => settings.OutputDir, timeZone, logger, null, null)
    {
    }

    private CsvWriter(CsvSettings settings, Func<string> outputDirProvider, TimeZoneInfo timeZone, ILogger<CsvWriter>? logger,
        TimeSpan? lockRetry, TimeSpan? lockRetryInterval)
    {
        _settings = settings;
        _outputDirProvider = outputDirProvider;
        _timeZone = timeZone;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _lockRetryOverride = lockRetry;
        _lockRetryIntervalOverride = lockRetryInterval;
    }

    public static IReadOnlyList<string> HeaderColumns(RuleOutput output) =>
        [.. RuleLoader.MetaColumns, .. output.Columns.Select(c => c.Name)];

    private readonly HashSet<string> _stillLocked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when the output folder exists (or could be made) and can be written, otherwise the reason in Hungarian.</summary>
    public string? CheckFolder() => CheckFolder(_outputDirProvider());

    private static string? CheckFolder(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            using (new FileStream(Path.Combine(dir, $".efmailagent-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"A CSV kimeneti mappája most nem érhető el vagy nem írható: {dir} ({ex.Message})";
        }
    }

    /// <summary>The file a letter goes to, before looking at locks and versions.</summary>
    public string TargetOf(Rule rule, Job job, DateTimeOffset processedAt) => Path.Combine(_outputDirProvider(), ResolveFileName(rule, job, processedAt));

    public async Task<CsvWriteResult?> WriteAsync(Rule rule, Job job, IReadOnlyList<ExtractedRow> rows, DateTimeOffset processedAt,
        string? originalSender, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return null;

        // One consistent snapshot of the (live editable) settings per write.
        _outputDir = _outputDirProvider();
        _formatter = new CsvFormatter(_settings.Delimiter[0], _settings.DecimalSeparator, _settings.EscapeFormulas);
        _lockRetry = _lockRetryOverride ?? TimeSpan.FromSeconds(_settings.LockRetrySeconds);
        _lockRetryInterval = _lockRetryIntervalOverride ?? TimeSpan.FromSeconds(_settings.LockRetryIntervalSeconds);
        if (CheckFolder(_outputDir) is { } problem)
            throw new CsvWriteException(problem, new IOException(problem));
        var header = _formatter.FormatLine(HeaderColumns(rule.Output));
        var body = new StringBuilder();
        foreach (var row in rows)
            body.Append(_formatter.FormatLine(BuildCells(rule.Output, job, row, processedAt, originalSender)));

        var fileName = ResolveFileName(rule, job, processedAt);
        var started = DateTimeOffset.UtcNow;

        while (true)
        {
            try
            {
                var result = rule.Output.Mode == OutputMode.PerJob
                    ? WritePerJob(fileName, header, body.ToString(), rows.Count)
                    : WriteAppend(fileName, header, body.ToString(), rows.Count);
                _stillLocked.Remove(Path.Combine(_outputDir, fileName));
                return result;
            }
            catch (IOException ex) when (IsLockViolation(ex))
            {
                // The full time is waited out once; while the file stays open, the next letters do not wait again.
                if (DateTimeOffset.UtcNow - started >= _lockRetry || _stillLocked.Contains(Path.Combine(_outputDir, fileName)))
                {
                    _stillLocked.Add(Path.Combine(_outputDir, fileName));
                    var pending = WritePending(fileName, job.Id, header, body.ToString(), rows.Count);
                    _logger.LogWarning(
                        "A CSV fájl zárolva van (pl. meg van nyitva Excelben): {File}. A sorok ide kerültek: {Pending}",
                        Path.Combine(_outputDir, fileName), pending.FilePath);
                    return pending;
                }

                _logger.LogInformation("A CSV fájl zárolva van, újrapróbálás {Interval} másodperc múlva: {File}",
                    _lockRetryInterval.TotalSeconds, fileName);
                await Task.Delay(_lockRetryInterval, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CsvWriteException($"A CSV fájl nem írható ({Path.Combine(_outputDir, fileName)}): {ex.Message}", ex);
            }
        }
    }

    /// <summary>
    /// The CSV file that already holds all rows of the job (every row starts with the job id), or null. A block that was cut
    /// off by a crash is removed, so that the rows can be written again without doubling. Waits for locked files; when a
    /// file that may hold the rows stays locked, it throws instead of risking a second copy.
    /// </summary>
    /// <param name="target">Where the write was going (<see cref="TargetOf"/>); the output folder may have been changed since.</param>
    public async Task<string?> FindExportedAsync(string jobId, int? expectedRows, DateTimeOffset startedAt, CancellationToken cancellationToken, string? target = null)
    {
        string[] dirs = [.. new[] { Path.GetDirectoryName(target), _outputDirProvider() }.OfType<string>().Distinct().Where(Directory.Exists)];
        string[] extensions = [.. new[] { Path.GetExtension(target), ".csv" }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        var limit = _lockRetryOverride ?? TimeSpan.FromSeconds(_settings.LockRetrySeconds);
        var interval = _lockRetryIntervalOverride ?? TimeSpan.FromSeconds(_settings.LockRetryIntervalSeconds);
        var since = DateTimeOffset.UtcNow;
        foreach (var file in dirs.SelectMany(d => Directory.EnumerateFiles(d)).Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            while (true)
            {
                try
                {
                    if (HoldsRows(file, jobId, expectedRows))
                        return file;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (File.GetLastWriteTimeUtc(file) < startedAt.UtcDateTime.AddMinutes(-5))
                        break; // not written since: the rows cannot be in it
                    if (DateTimeOffset.UtcNow - since >= limit)
                        throw new CsvWriteException($"Nem ellenőrizhető, hogy a sorok bekerültek-e már ebbe a fájlba: {file}. Zárd be (pl. az Excelben), majd futtasd újra a levelet.", ex);
                    _logger.LogInformation("A CSV fájl zárolva van, az ellenőrzés vár: {File}", file);
                    await Task.Delay(interval, cancellationToken);
                }
            }
        }
        return null;
    }

    private bool HoldsRows(string file, string jobId, int? expectedRows)
    {
        var bytes = ReadShared(file);
        var id = Encoding.UTF8.GetBytes(jobId);
        var (count, first, othersAfter) = (0, -1, false);
        for (var start = 0; start < bytes.Length;)
        {
            var line = bytes.AsSpan(start);
            if (line.StartsWith(id))
            {
                count++;
                first = first < 0 ? start : first;
            }
            else if (first >= 0 && line.Length > 36 && Guid.TryParse(Encoding.UTF8.GetString(line[..36]), out _))
                othersAfter = true;
            var next = line.IndexOf((byte)'\n');
            if (next < 0)
                break;
            start += next + 1;
        }
        if (count == 0)
            return false;
        if (expectedRows is null || count >= expectedRows && bytes[^1] == (byte)'\n')
            return true;
        if (othersAfter)
            throw new CsvWriteException($"A levél sorainak csak egy része van ebben a fájlban, és más levelek is következnek utána: {file}. Töröld a(z) {jobId} kezdetű sorokat, majd futtasd újra a levelet.", new IOException("partial block"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        stream.SetLength(first);
        stream.Flush(flushToDisk: true);
        _logger.LogWarning("Félbeszakadt írás maradéka eltávolítva: {File}, {Count} / {Expected} sor.", file, count, expectedRows);
        return false;
    }

    private static byte[] ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public string ResolveFileName(Rule rule, Job job, DateTimeOffset processedAt)
    {
        var local = TimeZoneInfo.ConvertTime(processedAt, _timeZone);
        return rule.Output.FilePattern
            .Replace("{yyyy}", local.ToString("yyyy", CultureInfo.InvariantCulture))
            .Replace("{MM}", local.ToString("MM", CultureInfo.InvariantCulture))
            .Replace("{dd}", local.ToString("dd", CultureInfo.InvariantCulture))
            .Replace("{ruleId}", rule.Id)
            .Replace("{jobId}", job.Id);
    }

    private IEnumerable<string> BuildCells(RuleOutput output, Job job, ExtractedRow row, DateTimeOffset processedAt, string? originalSender)
    {
        yield return job.Id;
        yield return FormatLocal(processedAt);
        yield return job.ReceivedAt is { } received ? FormatLocal(received) : "";
        yield return _formatter.ProtectText(job.Sender ?? "");
        yield return _formatter.ProtectText(originalSender ?? "");
        yield return _formatter.ProtectText(job.Subject ?? "");
        yield return _formatter.ProtectText(job.MessageId);
        yield return row.Status;
        foreach (var column in output.Columns)
            yield return _formatter.FormatValue(row.Values[column.Name], column.Type);
    }

    private string FormatLocal(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, _timeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private CsvWriteResult WriteAppend(string fileName, string header, string body, int rowCount)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var expected = header.TrimEnd('\r', '\n');
        IOException? locked = null;

        for (var version = 1; ; version++)
        {
            var candidate = Path.Combine(_outputDir, version == 1 ? fileName : $"{baseName}_v{version}{extension}");
            if (File.Exists(candidate))
            {
                string existing;
                try
                {
                    existing = ReadHeader(candidate);
                }
                catch (IOException ex) when (IsLockViolation(ex))
                {
                    // Opened exclusively by another program. It only matters if no later version has our columns.
                    locked ??= ex;
                    continue;
                }
                if (existing.Length > 0 && existing != expected)
                {
                    _logger.LogDebug("A(z) {File} fejléce eltér a szabály jelenlegi oszlopaitól.", Path.GetFileName(candidate));
                    continue;
                }
            }
            else if (locked is not null)
                throw locked;
            else if (version > 1)
                _logger.LogWarning("A(z) {Old} oszlopai mások, ezért új fájlba írok: {File}", fileName, Path.GetFileName(candidate));

            using var stream = new FileStream(candidate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var created = stream.Length == 0;
            WriteBlock(stream, created, header, body);
            return new CsvWriteResult(candidate, rowCount, false, created);
        }
    }

    private static string ReadHeader(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadFirstLine(stream);
    }

    private CsvWriteResult WritePerJob(string fileName, string header, string body, int rowCount)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var n = 1; ; n++)
        {
            // per_job never appends to an existing file; the next free name is used.
            var candidate = Path.Combine(_outputDir, n == 1 ? fileName : $"{baseName}_{n}{extension}");
            if (File.Exists(candidate))
                continue;
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                try
                {
                    WriteBlock(stream, true, header, body);
                    return new CsvWriteResult(candidate, rowCount, false, true);
                }
                catch (IOException)
                {
                    stream.Dispose();
                    File.Delete(candidate);
                    throw;
                }
            }
        }
    }

    private CsvWriteResult WritePending(string fileName, string jobId, string header, string body, int rowCount)
    {
        var path = Path.Combine(_outputDir, $"{Path.GetFileNameWithoutExtension(fileName)}_pending_{jobId}{Path.GetExtension(fileName)}");
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            WriteBlock(stream, true, header, body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CsvWriteException($"A CSV fájl zárolva volt, és a tartalék fájl sem írható ({path}): {ex.Message}", ex);
        }
        return new CsvWriteResult(path, rowCount, true, true);
    }

    private void WriteBlock(FileStream stream, bool newFile, string header, string body)
    {
        var encoding = CsvFormatter.CreateEncoding(_settings.Encoding);
        var bytes = new List<byte>();
        if (newFile)
        {
            if (CsvFormatter.WritesBom(_settings.Encoding))
                bytes.AddRange(Bom);
            bytes.AddRange(encoding.GetBytes(header));
        }
        else
        {
            // Make sure we start on a new line even if someone saved the file without a final line break.
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
                bytes.AddRange("\r\n"u8.ToArray());
        }

        bytes.AddRange(encoding.GetBytes(body));
        var length = stream.Seek(0, SeekOrigin.End);
        try
        {
            stream.Write(bytes.ToArray());
            stream.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
            // Disk full or a broken share: all rows or none, otherwise the next run would take the letter for exported.
            stream.SetLength(length);
            throw;
        }
    }

    private static string ReadFirstLine(FileStream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        var buffer = new List<byte>();
        int b;
        while ((b = stream.ReadByte()) >= 0 && b != '\n' && buffer.Count < 1024 * 1024)
            buffer.Add((byte)b);
        var bytes = buffer.ToArray().AsSpan();
        if (bytes.StartsWith(Bom))
            bytes = bytes[3..];
        return Encoding.UTF8.GetString(bytes).TrimEnd('\r');
    }

    /// <summary>Sharing/lock violations (Windows: HRESULT 0x80070020 / 0x80070021; Unix: the flock-based emulation).</summary>
    private static bool IsLockViolation(IOException ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException or PathTooLongException)
            return false;
        var code = ex.HResult & 0xFFFF;
        // Elsewhere .NET reports its emulated share mode as EWOULDBLOCK (11 on Linux, 35 on macOS).
        return OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35;
    }
}
