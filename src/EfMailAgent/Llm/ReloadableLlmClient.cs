using EfMailAgent.Configuration;

namespace EfMailAgent.Llm;

/// <summary>
/// Wraps the configured client and recreates it when the provider, base URL or mock settings change (admin UI), so
/// LLM settings apply without a restart. Model, temperature, timeout and num_ctx are read per request anyway.
/// </summary>
public sealed class ReloadableLlmClient(EffectiveSettings settings) : ILlmClient
{
    private readonly object _lock = new();
    private (string Provider, string BaseUrl, string MockDir, int MockDelayMs, string CliPath, string ClaudeModels) _key;
    private ILlmClient? _current;

    public string Provider => Current.Provider;

    public ILlmClient Current
    {
        get
        {
            var llm = settings.Settings.Llm;
            var key = (llm.Provider, llm.BaseUrl, llm.MockDir, llm.MockDelayMs, llm.ClaudeCli.Path, $"{llm.ClaudeCli.Model}/{llm.ClaudeApi.Model}");
            lock (_lock)
            {
                if (_current is null || key != _key)
                {
                    _current = LlmClientFactory.Create(settings);
                    _key = key;
                }
                return _current;
            }
        }
    }

    /// <summary>Drops the client with everything it remembers (sign-in and key checks), e.g. after a new key was saved.</summary>
    public void Reset()
    {
        lock (_lock)
            _current = null;
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) =>
        Current.CompleteAsync(request, cancellationToken);

    public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) => Current.CheckHealthAsync(cancellationToken);
}
