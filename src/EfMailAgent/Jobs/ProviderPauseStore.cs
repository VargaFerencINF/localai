using System.Globalization;
using EfMailAgent.Llm;

namespace EfMailAgent.Jobs;

/// <summary>Why processing is paused for a provider. Until = null: until a person resumes it or changes the settings.</summary>
public sealed record ProviderPause(string Provider, LlmErrorKind Kind, string Message, DateTimeOffset Since, DateTimeOffset? Until);

/// <summary>The pause is stored in the database, so a restart does not call a provider whose allowance is still used up.</summary>
public sealed class ProviderPauseStore(JobDatabase database)
{
    public void Set(ProviderPause pause)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO provider_state (provider, kind, message, since, until) VALUES ($provider, $kind, $message, $since, $until)
            ON CONFLICT (provider) DO UPDATE SET kind = $kind, message = $message, since = $since, until = $until
            """;
        command.Parameters.AddWithValue("$provider", pause.Provider);
        command.Parameters.AddWithValue("$kind", pause.Kind.ToString());
        command.Parameters.AddWithValue("$message", pause.Message);
        command.Parameters.AddWithValue("$since", Format(pause.Since));
        command.Parameters.AddWithValue("$until", pause.Until is { } until ? Format(until) : DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>The pause of this provider if it has not ended yet; a pause of another provider does not count.</summary>
    public ProviderPause? Active(string provider, DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT provider, kind, message, since, until FROM provider_state WHERE provider = $provider";
        command.Parameters.AddWithValue("$provider", provider);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        DateTimeOffset? until = reader.IsDBNull(4) ? null : Parse(reader.GetString(4));
        if (until <= now)
            return null;
        return new ProviderPause(reader.GetString(0), Enum.TryParse<LlmErrorKind>(reader.GetString(1), out var kind) ? kind : LlmErrorKind.Other,
            reader.GetString(2), Parse(reader.GetString(3)), until);
    }

    public void Clear() => Execute("DELETE FROM provider_state");

    public void Clear(string provider)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM provider_state WHERE provider = $provider";
        command.Parameters.AddWithValue("$provider", provider);
        command.ExecuteNonQuery();
    }

    public void ClearOpenEnded() => Execute("DELETE FROM provider_state WHERE until IS NULL");

    public void ClearKind(LlmErrorKind kind) => Execute($"DELETE FROM provider_state WHERE kind = '{kind}'");

    private void Execute(string sql)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
