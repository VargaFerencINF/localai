namespace EfMailAgent.Configuration;

public static class SettingsValidator
{
    /// <summary>Returns Hungarian error messages; empty when the settings are usable.</summary>
    public static IReadOnlyList<string> Validate(AppSettings s)
    {
        var errors = new List<string>();

        if (s.Server.Port is < 1 or > 65535)
            errors.Add($"Server.Port érvénytelen: {s.Server.Port} (1 és 65535 közötti szám kell).");
        if (string.IsNullOrWhiteSpace(s.Server.Token) || s.Server.Token.Length < 32)
            errors.Add("Server.Token hiányzik vagy túl rövid (legalább 32 karakter kell).");

        if (!LlmProviders.All.Contains(s.Llm.Provider))
            errors.Add($"Llm.Provider ismeretlen: '{s.Llm.Provider}' (megengedett: {string.Join(", ", LlmProviders.All)}).");
        if (s.Llm.Provider is LlmProviders.Ollama or LlmProviders.OpenAiCompatible
            && !(Uri.TryCreate(s.Llm.BaseUrl, UriKind.Absolute, out var local) && local.Scheme is ("http" or "https") && local.Host.Length > 0))
            errors.Add($"Llm.BaseUrl érvénytelen: '{s.Llm.BaseUrl}' (http:// kezdetű cím kell, pl. http://127.0.0.1:11434).");
        if (s.Llm.TimeoutSeconds is < 1 or > 3600)
            errors.Add($"Llm.TimeoutSeconds érvénytelen: {s.Llm.TimeoutSeconds} (1 és 3600 közötti szám kell).");
        if (s.Llm.Temperature is < 0 or > 2)
            errors.Add($"Llm.Temperature érvénytelen: {s.Llm.Temperature} (0 és 2 közötti szám kell).");
        if (s.Llm.Provider == LlmProviders.ClaudeCli && string.IsNullOrWhiteSpace(s.Llm.ClaudeCli.Model))
            errors.Add("Llm.ClaudeCli.Model megadása kötelező a 'claude_cli' szolgáltatónál.");
        if (!LlmFallbacks.All.Contains(s.Llm.Fallback))
            errors.Add($"Llm.Fallback ismeretlen: '{s.Llm.Fallback}' (megengedett: üres, {LlmFallbacks.Local}, {LlmFallbacks.ClaudeCli}).");
        if (s.Llm.LocalProvider is not (LlmProviders.Ollama or LlmProviders.OpenAiCompatible))
            errors.Add($"Llm.LocalProvider ismeretlen: '{s.Llm.LocalProvider}'.");
        if (s.Llm.ClaudeApi.QuickRetries is < 0 or > 10)
            errors.Add($"Llm.ClaudeApi.QuickRetries érvénytelen: {s.Llm.ClaudeApi.QuickRetries} (0 és 10 közötti szám kell).");
        foreach (var (provider, name) in new[] { (LlmProviders.ClaudeApi, "ClaudeApi"), (LlmProviders.ZaiApi, "ZaiApi"), (LlmProviders.AlibabaApi, "AlibabaApi"), (LlmProviders.MistralApi, "MistralApi") })
        {
            var api = s.Llm.PaidApi(provider)!;
            var active = s.Llm.Provider == provider;
            if (active && string.IsNullOrWhiteSpace(api.Model))
                errors.Add($"Llm.{name}.Model megadása kötelező a '{provider}' szolgáltatónál.");
            if (api.MaxOutputTokens is < 1000 or > 128000)
                errors.Add($"Llm.{name}.MaxOutputTokens érvénytelen: {api.MaxOutputTokens} (1000 és 128000 közötti szám kell).");
            if (api.MonthlyBudgetUsd < 0)
                errors.Add($"Llm.{name}.MonthlyBudgetUsd nem lehet negatív.");
            if (api.Prices.Any(p => p.Value is null || p.Value.Input < 0 || p.Value.Output < 0))
                errors.Add($"Llm.{name}.Prices: az egységár nem lehet üres vagy negatív.");
            else if (active && api.MonthlyBudgetUsd > 0 && api.PriceOf(api.Model) is null)
                errors.Add($"A havi költségplafonhoz egységár kell ehhez a modellhez: '{api.Model}' (Llm.{name}.Prices).");
            // The key and the letters go to this address, so it must be encrypted (plain http only on this machine).
            if (api is CloudApiSettings cloud && !(Uri.TryCreate(cloud.BaseUrl, UriKind.Absolute, out var url) && url.UserInfo.Length == 0
                                                   && (url.Scheme == Uri.UriSchemeHttps || url is { Scheme: "http", IsLoopback: true })))
                errors.Add($"Llm.{name}.BaseUrl érvénytelen: '{cloud.BaseUrl}' (https:// kezdetű cím kell).");
            else if (provider == LlmProviders.MistralApi && api is CloudApiSettings { BaseUrl: var address } && new Uri(address) is { IsLoopback: false } eu && eu.Host != new Uri(LlmSettings.MistralEuUrl).Host)
                errors.Add($"Llm.{name}.BaseUrl csak a Mistral uniós címe lehet: {LlmSettings.MistralEuUrl}");
        }
        if (s.Llm.NumCtx < 0)
            errors.Add($"Llm.NumCtx nem lehet negatív: {s.Llm.NumCtx}.");
        if (s.Llm.Provider == LlmProviders.Mock && string.IsNullOrWhiteSpace(s.Llm.MockDir))
            errors.Add("Llm.MockDir megadása kötelező a 'mock' szolgáltatónál.");
        if (s.Llm.MockDelayMs < 0)
            errors.Add($"Llm.MockDelayMs nem lehet negatív: {s.Llm.MockDelayMs}.");

        if (s.Csv.Delimiter.Length != 1 || s.Csv.Delimiter is "\"" or "\r" or "\n")
            errors.Add($"Csv.Delimiter egyetlen karakter legyen (nem idézőjel vagy sortörés): '{s.Csv.Delimiter}'.");
        if (s.Csv.DecimalSeparator is not ("," or "."))
            errors.Add($"Csv.DecimalSeparator csak ',' vagy '.' lehet: '{s.Csv.DecimalSeparator}'.");
        if (s.Csv.DecimalSeparator == s.Csv.Delimiter)
            errors.Add("Két beállítás nem lehet ugyanaz a jel: Csv.Delimiter, Csv.DecimalSeparator.");
        if (s.Csv.Encoding is not (CsvEncodings.Utf8Bom or CsvEncodings.Utf8))
            errors.Add($"Csv.Encoding ismeretlen: '{s.Csv.Encoding}' (megengedett: {CsvEncodings.Utf8Bom}, {CsvEncodings.Utf8}).");

        if (s.Csv.LockRetrySeconds < 0)
            errors.Add($"Csv.LockRetrySeconds nem lehet negatív: {s.Csv.LockRetrySeconds}.");
        if (s.Csv.LockRetryIntervalSeconds < 1)
            errors.Add($"Csv.LockRetryIntervalSeconds legalább 1 legyen: {s.Csv.LockRetryIntervalSeconds}.");

        if (s.Worker.RetryDelaysSeconds is { } delays && delays.Any(d => d < 0))
            errors.Add("Worker.RetryDelaysSeconds nem tartalmazhat negatív értéket.");
        if (s.Worker.LlmOutagePauseSeconds < 1)
            errors.Add($"Worker.LlmOutagePauseSeconds legalább 1 legyen: {s.Worker.LlmOutagePauseSeconds}.");
        if (s.Worker.IdlePollMilliseconds < 50)
            errors.Add($"Worker.IdlePollMilliseconds legalább 50 legyen: {s.Worker.IdlePollMilliseconds}.");

        foreach (var (name, value) in new[]
                 {
                     ("Paths.Rules", s.Paths.Rules), ("Paths.Output", s.Paths.Output),
                     ("Paths.Data", s.Paths.Data), ("Paths.Logs", s.Paths.Logs),
                 })
        {
            if (string.IsNullOrWhiteSpace(value))
                errors.Add($"{name} nem lehet üres.");
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(s.App.TimeZone);
        }
        catch (Exception)
        {
            errors.Add($"App.TimeZone ismeretlen időzóna: '{s.App.TimeZone}'.");
        }

        return errors;
    }

    /// <summary>"localhost:11434" is what people type; without the scheme it would be read as a scheme called "localhost".</summary>
    public static string CompleteUrl(string url)
    {
        url = url.Trim();
        return url.Length == 0 || url.Contains("://", StringComparison.Ordinal) ? url : "http://" + url;
    }
}
