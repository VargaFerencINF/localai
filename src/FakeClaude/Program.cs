// Stand-in for Claude Code. The scenario is the model name; the sign-in state comes from auth.json next to the program.
using System.Diagnostics;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = new UTF8Encoding(false);
var here = AppContext.BaseDirectory;

if (args is ["child"])
{
    Thread.Sleep(60_000);
    return 0;
}
if (args is ["--version"])
{
    Console.WriteLine(File.Exists(Path.Combine(here, "version.txt")) ? File.ReadAllText(Path.Combine(here, "version.txt")) : "2.1.357 (Claude Code)");
    return 0;
}
if (args is ["auth", "status"])
{
    Console.WriteLine(File.Exists(Path.Combine(here, "auth.json")) ? File.ReadAllText(Path.Combine(here, "auth.json"))
        : """{"loggedIn": true, "authMethod": "claude.ai", "loginExpiresAt": null}""");
    return 0;
}

string Option(string name) => Array.IndexOf(args, name) is >= 0 and var i ? args[i + 1] : "";
void Line(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
void Limit(string status, bool overage = false) =>
    Line(new { type = "rate_limit_event", rate_limit_info = new { status, resetsAt = 1893456000, isUsingOverage = overage } });
int Error(int? code, string? errorType, string text)
{
    Line(new { type = "result", subtype = "success", is_error = true, api_error_status = code, api_error_type = errorType, result = text });
    return 1;
}

using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
var input = reader.ReadToEnd();
if (input.Length == 0)
{
    Console.Error.WriteLine("Error: Input must be provided either through stdin or as a prompt argument when using --print");
    return 1;
}
var scenario = Option("--model");
Line(new { type = "system", subtype = "init", apiKeySource = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") is not null || scenario == "kulcs" ? "ANTHROPIC_API_KEY" : "none" });
Console.WriteLine("nem json sor");

switch (scenario)
{
    case "lassu":
        using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "child") { UseShellExecute = false })!)
            File.WriteAllText(Path.Combine(here, "child.pid"), child.Id.ToString());
        Thread.Sleep(60_000);
        return 0;
    case "kulcs":
        Thread.Sleep(60_000);
        return 0;
    case "rossz-belepes":
        Line(new { type = "system", subtype = "api_retry", attempt = 1, error_status = 401, error = "authentication_failed" });
        Thread.Sleep(60_000);
        return 0;
    case "lejart":
        return Error(401, "authentication_error", "Login expired · Please run /login");
    case "keret":
        Limit("rejected");
        return Error(429, "rate_limit_error", "You've hit your session limit · resets 3:45pm");
    case "keret-idopont-nelkul":
        return Error(null, null, "You've hit your weekly limit · resets Mon 12:00am");
    case "429":
        return Error(429, "rate_limit_error", "Rate limited");
    case "529":
        return Error(529, "overloaded_error", "Overloaded");
    case "nincs-modell":
        return Error(404, "not_found_error", "There's an issue with the selected model");
    case "nincs-kredit":
        return Error(null, null, "Credit balance is too low");
    case "nincs-eredmeny":
        Line(new { type = "result", subtype = "success", is_error = false, stop_reason = "end_turn", result = "Nem tudom." });
        return 0;
    case "visszautasitas":
        Line(new { type = "result", subtype = "success", is_error = false, stop_reason = "refusal", result = "" });
        return 0;
    case "osszeomlas":
        Console.Error.WriteLine("valami elromlott");
        return 3;
}

if (scenario == "tobblet")
    Limit("allowed", overage: true);
else
    Limit("allowed");
Line(new
{
    type = "result", subtype = "success", is_error = false, stop_reason = "tool_use", total_cost_usd = 0.0011,
    usage = new { input_tokens = 2, cache_creation_input_tokens = 1000, cache_read_input_tokens = 500, output_tokens = 300 },
    // Echoes what arrived, so the tests can check the way in.
    structured_output = new
    {
        input, system = File.ReadAllText(Option("--system-prompt-file")), args, cwd = Environment.CurrentDirectory,
        files = Directory.GetFileSystemEntries(Environment.CurrentDirectory).Length,
        variables = Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(k => k.StartsWith("ANTHROPIC") || k.StartsWith("CLAUDE_CODE")).ToArray(),
    },
});
return 0;
