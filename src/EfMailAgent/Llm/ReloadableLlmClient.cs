using EfMailAgent.Configuration;

namespace EfMailAgent.Llm;

/// <summary>A client that also knows the substitute to use while the chosen provider cannot work.</summary>
public interface ILlmRouter : ILlmClient
{
    ILlmClient? Fallback { get; }
}

/// <summary>
/// Wraps the configured clients and recreates them when their settings change (admin UI), so LLM settings apply without a
/// restart. Model, temperature, timeout and num_ctx are read per request anyway.
/// </summary>
public sealed class ReloadableLlmClient(EffectiveSettings settings) : ILlmRouter
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ILlmClient> _clients = [];
    private string _key = "";

    public string Provider => Current.Provider;

    public ILlmClient Current => Get(settings.Settings.Llm.Provider);

    public ILlmClient? Fallback => settings.Settings.Llm.FallbackProvider is { } provider ? Get(provider) : null;

    private ILlmClient Get(string provider)
    {
        var llm = settings.Settings.Llm;
        var key = $"{llm.BaseUrl}|{llm.MockDir}|{llm.MockDelayMs}|{llm.ClaudeCli.Path}|{llm.ClaudeCli.Model}|{llm.ClaudeApi.Model}|{llm.ZaiApi.BaseUrl}|{llm.ZaiApi.Model}|{llm.AlibabaApi.BaseUrl}|{llm.AlibabaApi.Model}|{llm.MistralApi.BaseUrl}|{llm.MistralApi.Model}";
        lock (_lock)
        {
            if (key != _key)
                _clients.Clear();
            _key = key;
            return _clients.TryGetValue(provider, out var client) ? client : _clients[provider] = LlmClientFactory.Create(settings, provider: provider);
        }
    }

    /// <summary>Drops the clients with everything they remember (sign-in and key checks), e.g. after a new key was saved.</summary>
    public void Reset()
    {
        lock (_lock)
            _clients.Clear();
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) =>
        Current.CompleteAsync(request, cancellationToken);

    public Task<LlmHealth> CheckHealthAsync(CancellationToken cancellationToken) => Current.CheckHealthAsync(cancellationToken);
}
