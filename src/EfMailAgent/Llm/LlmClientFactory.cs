using EfMailAgent.Configuration;

namespace EfMailAgent.Llm;

public static class LlmClientFactory
{
    public static ILlmClient Create(EffectiveSettings settings, HttpClient? httpClient = null, string? provider = null)
    {
        var llm = settings.Settings.Llm;
        httpClient ??= new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        return (provider ?? llm.Provider) switch
        {
            LlmProviders.Ollama => new OllamaClient(httpClient, llm.BaseUrl),
            LlmProviders.OpenAiCompatible => new OpenAiCompatibleClient(httpClient, llm.BaseUrl),
            LlmProviders.ClaudeCli => new Claude.ClaudeCliClient(new Claude.ClaudeCli(new Claude.ProcessRunner(), () => llm.ClaudeCli.Path,
                Path.Combine(settings.DataDir, "claude"), TimeProvider.System), llm.ClaudeCli, TimeProvider.System),
            LlmProviders.ClaudeApi => new Claude.ClaudeApiClient(llm.ClaudeApi, Security.SecretStore.Create(settings.DataDir), TimeProvider.System),
            LlmProviders.ZaiApi or LlmProviders.AlibabaApi or LlmProviders.MistralApi => new CloudApiClient((provider ?? llm.Provider), (CloudApiSettings)llm.PaidApi(provider ?? llm.Provider)!,
                Security.SecretStore.Create(settings.DataDir), TimeProvider.System),
            LlmProviders.Mock => new MockLlmClient(llm.MockDir, llm.MockDelayMs, Path.Combine(settings.DataDir, "mock-prompts")),
            _ => throw new InvalidOperationException($"Ismeretlen LLM szolgáltató: {provider ?? llm.Provider}"),
        };
    }
}
