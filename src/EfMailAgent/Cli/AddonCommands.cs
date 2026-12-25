using EfMailAgent.Configuration;
using System.CommandLine;
using EfMailAgent.Addon;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace EfMailAgent.Cli;

/// <summary>install-addon, uninstall-addon, addon-status.</summary>
internal static class AddonCommands
{
    public static void Add(RootCommand root, Option<string?> dataDirOption, TextWriter output, TextWriter error)
    {
        var thunderbirdDir = new Option<string?>("--thunderbird-dir")
        {
            Description = "A Thunderbird telepítési mappája (alapból a registryből és a Program Files mappákból keresi).",
            HelpName = "mappa",
        };
        var xpi = new Option<string?>("--xpi") { Description = "A bővítmény XPI (alapból az exe melletti efmailagent.xpi).", HelpName = "fájl" };
        var profile = new Option<string?>("--profile") { Description = "Profil mód: a Thunderbird profil mappája.", HelpName = "mappa" };
        var profileRoot = new Option<string?>("--user-profile-root")
        {
            Description = "A profiles.ini helye (alapból %APPDATA%\\Thunderbird; szolgáltatásként a felhasználóét kell megadni).",
            HelpName = "mappa",
        };
        var mode = new Option<string>("--mode") { Description = "policy (alapértelmezés, rendszergazdai jog kell) vagy profile.", DefaultValueFactory = _ => "policy" };
        mode.AcceptOnlyFromAmong("policy", "profile");

        var install = new Command("install-addon", "Telepíti a Thunderbird bővítményt (policies.json vagy profil), és beállítja a szerver címét és a tokent.");
        install.Options.Add(mode);
        install.Options.Add(profile);
        install.Options.Add(xpi);
        install.Options.Add(thunderbirdDir);
        install.Options.Add(profileRoot);
        install.SetAction(parse =>
        {
            using var context = AgentContextFactory.Create(parse.GetValue(dataDirOption), error, LogEventLevel.Warning);
            if (context is null)
                return ExitCodes.ConfigurationError;
            var installer = CreateInstaller(context, parse.GetValue(thunderbirdDir));
            var result = installer.Install(new InstallOptions(parse.GetValue(mode) == "profile" ? InstallMode.Profile : InstallMode.Policy,
                parse.GetValue(xpi), parse.GetValue(profile), parse.GetValue(profileRoot)));
            return Report(context, "install-addon", result, output, error);
        });
        root.Subcommands.Add(install);

        var uninstall = new Command("uninstall-addon", "Eltávolítja az EfMailAgent bejegyzéseit a policies.json-ból (a többi beállítás megmarad) és a profilból.");
        uninstall.Options.Add(thunderbirdDir);
        uninstall.Options.Add(profile);
        uninstall.Options.Add(profileRoot);
        uninstall.SetAction(parse =>
        {
            var options = new UninstallOptions(parse.GetValue(profile), parse.GetValue(profileRoot));
            using var context = AgentContextFactory.Create(parse.GetValue(dataDirOption), TextWriter.Null, LogEventLevel.Warning);
            if (context is not null)
                return Report(context, "uninstall-addon", CreateInstaller(context, parse.GetValue(thunderbirdDir)).Uninstall(options), output, error);

            // Only the data folder is needed for this: broken settings must not leave the forced add-on in Thunderbird.
            var defaults = new EffectiveSettings(DataDirectory.Resolve(parse.GetValue(dataDirOption)), new AppSettings());
            var installer = parse.GetValue(thunderbirdDir) is { } dir ? new AddonInstaller(defaults, new FixedThunderbirdLocator(dir)) : AddonSelfHealService.CreateInstaller(defaults);
            var result = installer.Uninstall(options);
            foreach (var message in result.Messages)
                (result.Success ? output : error).WriteLine(message);
            return result.ExitCode;
        });
        root.Subcommands.Add(uninstall);

        var status = new Command("addon-status", "Megmutatja a Thunderbird és a bővítmény telepítésének állapotát.");
        status.Options.Add(thunderbirdDir);
        status.Options.Add(xpi);
        status.SetAction(parse =>
        {
            using var context = AgentContextFactory.Create(parse.GetValue(dataDirOption), error, LogEventLevel.Warning);
            if (context is null)
                return ExitCodes.ConfigurationError;
            var addonStatus = CreateInstaller(context, parse.GetValue(thunderbirdDir)).GetStatus(parse.GetValue(xpi));
            PrintStatus(addonStatus, output);
            return addonStatus.Ok ? ExitCodes.Ok : AddonExitCodes.NotOk;
        });
        root.Subcommands.Add(status);
    }

    private static AddonInstaller CreateInstaller(AgentContext context, string? thunderbirdDir)
    {
        var logger = context.LoggerFactory.CreateLogger<AddonInstaller>();
        // Without the option also the folders given at an earlier install are looked at.
        return thunderbirdDir is not null ? new AddonInstaller(context.Settings, new FixedThunderbirdLocator(thunderbirdDir), logger: logger)
            : AddonSelfHealService.CreateInstaller(context.Settings, logger);
    }

    private static int Report(AgentContext context, string command, AddonOperationResult result, TextWriter output, TextWriter error)
    {
        var writer = result.Success ? output : error;
        foreach (var message in result.Messages)
            writer.WriteLine(message);
        if (result.Success)
            context.Log.Information("{Command} sikeres: {Messages}", command, string.Join(" | ", result.Messages));
        else
            context.Log.Warning("{Command} sikertelen ({ExitCode}): {Messages}", command, result.ExitCode, string.Join(" | ", result.Messages));
        return result.ExitCode;
    }

    internal static void PrintStatus(AddonStatus status, TextWriter output)
    {
        string Mark(bool ok) => ok ? "rendben" : "HIBA";

        output.WriteLine($"Beépített bővítmény (XPI):  {(status.Bundled is null ? status.BundledError : $"{status.Bundled.Version} ({status.Bundled.Path})")}");
        output.WriteLine($"Telepített XPI:          {(status.InstalledXpi is null ? "nincs" : $"{status.InstalledXpi.Version} ({status.InstalledXpi.Path})")}");
        output.WriteLine($"Telepítés módja:         {status.State?.Mode ?? "még nem futott install-addon"}");
        output.WriteLine($"Thunderbird fut:         {(status.ThunderbirdRunning ? "igen" : "nem")}");
        if (status.Installations.Count == 0)
            output.WriteLine("Thunderbird:             nem található");

        foreach (var i in status.Installations)
        {
            output.WriteLine();
            output.WriteLine($"Thunderbird:             {i.Installation.InstallDir} ({i.Installation.Version ?? "ismeretlen verzió"}, forrás: {i.Installation.Source})");
            output.WriteLine($"  policies.json:         {i.PolicyPath} ({i.FileState switch
            {
                PolicyFileState.Missing => "nincs",
                PolicyFileState.Empty => "üres",
                PolicyFileState.Malformed => "HIBÁS JSON: " + i.FileError,
                _ => "megvan",
            }})");
            output.WriteLine($"  EfMailAgent bejegyzés: {(i.Entry is null ? "HIÁNYZIK" : $"{i.InstallationMode}, {i.Entry.InstallUrl}")}");
            if (i.Entry is not null)
            {
                output.WriteLine($"  XPI útvonal:           {Mark(i.InstallUrlOk)}");
                output.WriteLine($"  Szerver cím:           {Mark(i.ServerUrlOk)} ({i.Entry.ServerUrl})");
                output.WriteLine($"  Token:                 {Mark(i.TokenOk)}");
            }
        }

        output.WriteLine();
        output.WriteLine(status.Ok ? "Állapot: RENDBEN" : "Állapot: JAVÍTANDÓ (EfMailAgent install-addon, rendszergazdaként)");
    }
}
