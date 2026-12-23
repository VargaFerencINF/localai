using System.CommandLine;
using EfMailAgent.Admin;
using EfMailAgent.Rules;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace EfMailAgent.Cli;

/// <summary>export-prompts / import-prompts: the prompt package from the command line. A running service picks up the change by itself.</summary>
public static class PromptPackageCommands
{
    public static void Add(RootCommand root, Option<string?> dataDirOption, TextWriter output, TextWriter error)
    {
        var target = new Argument<string>("fajl") { Description = "A készülő .zip fájl." };
        var export = new Command("export-prompts", "Promptcsomag mentése: minden, amit a levél mellett az AI megkap (rendszerprompt, szabályok, skillek).");
        export.Arguments.Add(target);
        export.SetAction(parse => Run(parse.GetValue(dataDirOption), error, service =>
        {
            var file = Path.GetFullPath(parse.GetValue(target)!);
            File.WriteAllBytes(file, service.Export());
            output.WriteLine($"Promptcsomag mentve: {file}");
            return ExitCodes.Ok;
        }));
        root.Subcommands.Add(export);

        var source = new Argument<string>("fajl") { Description = "A betöltendő .zip fájl." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Csak ellenőrzi a csomagot és kiírja a változásokat, nem tölti be." };
        var import = new Command("import-prompts", "Promptcsomag betöltése. Előtte ellenőrzi a csomagot, és menti a jelenlegi állapotot.");
        import.Arguments.Add(source);
        import.Options.Add(dryRun);
        import.SetAction(parse => Run(parse.GetValue(dataDirOption), error, service =>
        {
            var result = service.Import(File.ReadAllBytes(parse.GetValue(source)!), apply: !parse.GetValue(dryRun));
            foreach (var change in result.Changes)
                output.WriteLine($"  {change.Kind,-9} {change.Path}");
            foreach (var warning in result.Warnings)
                output.WriteLine($"Figyelmeztetés: {warning}");
            foreach (var message in result.Errors)
                error.WriteLine($"Hiba: {message}");
            output.WriteLine(result.Applied ? $"Betöltve. A korábbi állapot mentése: {result.Backup}"
                : !result.Valid || result.Errors.Count > 0 ? "Nem töltöttem be."
                : result.Changes.Count == 0 ? "A csomag megegyezik a jelenlegi állapottal." : "A csomag rendben van (nem töltöttem be).");
            return result.Valid && result.Errors.Count == 0 ? ExitCodes.Ok : ExitCodes.InvalidRules;
        }));
        root.Subcommands.Add(import);
    }

    private static int Run(string? dataDir, TextWriter error, Func<PromptPackageService, int> action)
    {
        using var context = AgentContextFactory.Create(dataDir, error, LogEventLevel.Warning);
        if (context is null)
            return ExitCodes.ConfigurationError;
        using var repository = new RuleRepository(context.Settings.RulesDir, context.LoggerFactory.CreateLogger<RuleRepository>());
        try
        {
            return action(new PromptPackageService(repository, context.Settings, TimeProvider.System, context.LoggerFactory.CreateLogger<PromptPackageService>()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Hiba: {ex.Message}");
            return ExitCodes.UsageError;
        }
    }
}
