using System.Globalization;

namespace EfMailAgent.Jobs;

public sealed record LlmCall(string? JobId, string Provider, string? Model, int? InputTokens, int? CachedTokens, int? OutputTokens, decimal? CostUsd,
    long DurationMs, string? ErrorKind, DateTimeOffset At);

/// <summary>One row per provider call: tokens, cost, duration. Holds no letter content.</summary>
public sealed class LlmCallLog(JobDatabase database)
{
    public void Add(LlmCall call)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO llm_calls (job_id, provider, model, input_tokens, cached_tokens, output_tokens, cost_usd, duration_ms, error_kind, created_at)
            VALUES ($job, $provider, $model, $input, $cached, $output, $cost, $duration, $error, $at)
            """;
        void Add(string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        Add("$job", call.JobId);
        Add("$provider", call.Provider);
        Add("$model", call.Model);
        Add("$input", call.InputTokens);
        Add("$cached", call.CachedTokens);
        Add("$output", call.OutputTokens);
        Add("$cost", call.CostUsd is { } cost ? (double)cost : null);
        Add("$duration", call.DurationMs);
        Add("$error", call.ErrorKind);
        Add("$at", Format(call.At));
        command.ExecuteNonQuery();
    }

    /// <summary>Cost of a provider's calls in [from, to).</summary>
    public decimal CostBetween(string provider, DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(cost_usd), 0) FROM llm_calls WHERE provider = $provider AND created_at >= $from AND created_at < $to";
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$from", Format(from));
        command.Parameters.AddWithValue("$to", Format(to));
        return Convert.ToDecimal(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}
