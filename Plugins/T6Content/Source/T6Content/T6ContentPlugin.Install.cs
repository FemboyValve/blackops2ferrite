using System.Text;
using Ferrite.Managed;

namespace T6.Content;

// Locating the retail install behind the project's GAME root.
public sealed partial class T6ContentPlugin
{
    // The redirect contract lives in T6InstallLocator (shared with the editor plugin); these aliases keep the
    // T6ContentTests / BlackOps2CSharp call sites.
    internal const string GameDirectoryVariable = T6InstallLocator.GameDirectoryVariable;
    internal const string GameDirectoryFile = T6InstallLocator.GameDirectoryFile;

    readonly Dictionary<string, string> maps_ = new(StringComparer.Ordinal);
    // The installed physical Zombies levels: worlds only while the Zombies frontend runs (MapName), since their zones
    // compose from the client's level request (LoadZone), never from the map alone.
    readonly Dictionary<string, string> zombiesMaps_ = new(StringComparer.Ordinal);

    /// <summary>Retail install root (contains zone/), or null when none is mounted.</summary>
    internal string? InstallRoot { get; private set; }

    /// <summary>Localized zone directory name read by the install's localization rule.</summary>
    internal string Language { get; private set; } = "";

    /// <summary>Why no install is mounted, or where the mounted one came from.</summary>
    internal string InstallDiagnostic { get; private set; } = "";

    internal IReadOnlyCollection<string> MapNames => maps_.Keys;

    /// <summary>The worlds the provider publishes now: the MP maps, plus the physical Zombies levels while the Zombies
    /// frontend runs.</summary>
    IEnumerable<string> WorldNames => ZombiesWorldsAdmitted ? maps_.Keys.Concat(zombiesMaps_.Keys) : maps_.Keys;

    bool ZombiesWorldsAdmitted => !IsStaticInspection && frontendProfile_.IsZombies;

    /// <summary>The fast file of a published world.</summary>
    string MapFile(string map) => maps_.TryGetValue(map, out string? path) ? path :
        ZombiesWorldsAdmitted && zombiesMaps_.TryGetValue(map, out path) ? path :
        throw new KeyNotFoundException($"'{map}' is not a published world");

    /// <summary>The project's GAME root (its main/ directory) as the engine mounted it, or null before Start.</summary>
    internal string? GameRoot { get; private set; }

    /// <summary>The running plugin's GAME root (null without a started plugin).</summary>
    internal static string? CurrentGameRoot => current_?.GameRoot;

    /// <summary>Test seam overriding <see cref="Engine.IsAvailable"/> in <see cref="ShouldPromptForInstall"/>.</summary>
    internal static Func<bool>? TestEngineAvailableOverride;

    /// <summary>Test seam overriding <see cref="Environment.UserInteractive"/> in <see cref="ShouldPromptForInstall"/>.</summary>
    internal static Func<bool>? TestUserInteractiveOverride;

    /// <summary>
    /// Returns true only when launching interactively with an attached engine and no headless, CI, automation,
    /// static-inspection, or map/connect flags that must never block on a modal OS folder picker.
    /// </summary>
    internal static bool ShouldPromptForInstall(GamePluginContext context, bool isStaticInspection)
    {
        bool engineAvailable = TestEngineAvailableOverride?.Invoke() ?? Engine.IsAvailable;
        if (!engineAvailable)
            return false;

        bool userInteractive = TestUserInteractiveOverride?.Invoke() ?? Environment.UserInteractive;
        if (!userInteractive)
            return false;

        if (isStaticInspection)
            return false;

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(StaticInspectionMapVariable)) ||
            Environment.GetEnvironmentVariable("T6_NO_INSTALL_PROMPT") == "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TF_BUILD")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("T6_UI_SCRIPT")) ||
            Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1")
            return false;

        if (context?.CommandLine is { Count: > 0 } commandLine)
        {
            foreach (string arg in commandLine)
            {
                if (string.IsNullOrEmpty(arg))
                    continue;
                if (MatchesOption(arg, "--frames") ||
                    MatchesOption(arg, "--screenshot") ||
                    arg.StartsWith("--screenshot-", StringComparison.OrdinalIgnoreCase) ||
                    MatchesOption(arg, "--ui-screenshot") ||
                    arg.StartsWith("--ui-screenshot-", StringComparison.OrdinalIgnoreCase) ||
                    MatchesOption(arg, "--input-script") ||
                    MatchesOption(arg, "--headless") ||
                    MatchesOption(arg, "--connect") ||
                    MatchesOption(arg, "+map") ||
                    MatchesOption(arg, "--map"))
                    return false;
            }
        }

        return true;
    }

    static bool MatchesOption(string arg, string option) =>
        arg.Equals(option, StringComparison.OrdinalIgnoreCase) ||
        (arg.StartsWith(option, StringComparison.OrdinalIgnoreCase) &&
         arg.Length > option.Length && arg[option.Length] == '=');

    // GAME is the project's main/ directory; it redirects to the retail install (T6InstallLocator.Resolve: the
    // T6_GAME_DIR environment variable, then main/GameDirectory.txt, then GameDirectory.txt beside main/, then
    // %LOCALAPPDATA%\BlackOps2CSharp\GameDirectory.txt, then main/ itself when it contains zone/all, then Steam
    // library auto-detection; the first explicit redirect that is specified wins, a misconfigured explicit redirect
    // is reported, not skipped). When no install is found and ShouldPromptForInstall is true, an interactive folder
    // picker prompts the user and persists the selection. T6InstallLocator.Probe validates it (zone/all, one
    // localization language) and classifies zone/all/*.ff. Mount failures leave the plugin started with no
    // content: Start must not fault the plugin over user configuration.
    void MountInstall(GamePluginContext context)
    {
        try
        {
            ExternalContentRoot? root = context.Roots?.FirstOrDefault(r => r?.PathId == GamePathId);
            if (root is null || string.IsNullOrWhiteSpace(root.AbsolutePath))
            {
                InstallDiagnostic = "no GAME root was declared";
                return;
            }
            string main = Path.GetFullPath(root.AbsolutePath);
            GameRoot = main;
            T6InstallRedirect redirect = T6InstallLocator.Resolve(main);
            if (redirect.Error.Length != 0)
            {
                InstallDiagnostic = $"install discovery failed: {redirect.Error}";
                return;
            }
            string source = redirect.Source;
            string? install = redirect.Install;
            if (install is null)
            {
                InstallDiagnostic = $"{source} names no directory";
                return;
            }
            T6ModeProfile profile = IsStaticInspection ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
            T6InstallProbe probe = T6InstallLocator.Probe(install, profile);
            if (probe.Error.Length != 0)
            {
                InstallDiagnostic = $"install discovery failed: {probe.Error}";
                return;
            }
            if (!probe.HasZoneAll && redirect.Kind == T6InstallRedirectKind.GameRoot &&
                ShouldPromptForInstall(context, IsStaticInspection))
            {
                while (true)
                {
                    if (!T6InstallFolderPicker.TryPickInstallFolder(
                            "Select Call of Duty: Black Ops II install folder (contains zone/all)", null, out string? chosen) ||
                        string.IsNullOrWhiteSpace(chosen))
                    {
                        InstallDiagnostic = "No Black Ops II install directory was selected (folder picker cancelled).";
                        return;
                    }
                    T6InstallProbe chosenProbe = T6InstallLocator.Probe(chosen, profile);
                    if (!chosenProbe.IsValid)
                    {
                        string message =
                            $"'{chosenProbe.Path}' is not a valid Call of Duty: Black Ops II install folder:\n{chosenProbe.Message}\n\n" +
                            "Select the folder that contains zone\\all, or Cancel to continue without mounting.";
                        if (T6InstallFolderPicker.ShowRetryInvalidFolderPrompt(message))
                            continue;
                        InstallDiagnostic = $"Selected folder '{chosenProbe.Path}' is not a valid Black Ops II install: {chosenProbe.Message}";
                        return;
                    }
                    string savedPath;
                    try
                    {
                        savedPath = T6InstallLocator.WriteBestRedirect(main, chosenProbe.Path);
                    }
                    catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
                    {
                        savedPath = "selected folder (not persisted)";
                        context.Log.Warning($"T6Content: could not persist selected install folder: {writeError.Message}");
                    }
                    source = savedPath;
                    install = chosenProbe.Path;
                    probe = chosenProbe;
                    break;
                }
            }
            if (!probe.HasZoneAll)
            {
                InstallDiagnostic = $"{source} -> '{install}' is not a Black Ops II install (no zone/all)";
                return;
            }
            if (!probe.IsValid)
            {
                InstallDiagnostic = $"'{probe.LanguageSource}' does not name a single zone language directory";
                return;
            }
            if (IsStaticInspection)
            {
                // A static inspection publishes exactly the inspected fast file, whatever its kind.
                if (probe.FastFiles.TryGetValue(inspectionMap_!, out string? inspected))
                    maps_.TryAdd(inspectionMap_!, inspected);
            }
            else
            {
                foreach (var (name, path) in probe.Maps)
                    maps_.TryAdd(name, path);
                foreach (var (name, path) in probe.ZombiesMaps)
                    zombiesMaps_.TryAdd(name, path);
            }
            InstallRoot = install;
            Language = probe.Language;
            InstallDiagnostic = $"{source} -> '{install}' ({probe.Language}, {maps_.Count} maps)";
        }
        catch (Exception error)
        {
            maps_.Clear();
            zombiesMaps_.Clear();
            InstallRoot = null;
            Language = "";
            InstallDiagnostic = $"install discovery failed: {Describe(error)}";
        }
    }

    void UnmountInstall()
    {
        maps_.Clear();
        zombiesMaps_.Clear();
        InstallRoot = null;
        GameRoot = null;
        Language = "";
        InstallDiagnostic = "";
    }

    // Win_GetLocalizationFile (0070e370) + Win_InitLocalization (0070e3e0), multiplayer: localization_mp.txt, else
    // localization.txt, opened in text mode ("rt"); the language is the text before the first '\n'. Without a
    // file (or with an empty first line) the language is English. The zombies rule reads localization_zm.txt
    // first; ZM maps are not published yet.
    internal static string? LocalizationLanguage(string install, out string source)
        => LocalizationLanguage(install, T6ModeProfile.Multiplayer, out source);

    internal static string? LocalizationLanguage(string install, T6ModeProfile profile, out string source)
    {
        source = Path.Combine(install, profile.LocalizationFile);
        if (!File.Exists(source))
            source = Path.Combine(install, "localization.txt");
        if (!File.Exists(source))
            return "english";
        byte[] bytes = File.ReadAllBytes(source);
        int length = Math.Min(bytes.Length, 0xFFF);
        var text = new StringBuilder();
        for (int i = 0; i < length; ++i)
        {
            byte b = bytes[i];
            if (b == 0x1A) // text-mode end of file
                break;
            if (b == '\r' && i + 1 < length && bytes[i + 1] == '\n')
                continue; // text mode folds CRLF to LF
            if (b == '\n')
                break;
            text.Append((char)b);
        }
        string language = text.ToString();
        if (language.Length == 0)
            return "english";
        return language.All(ch => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
            ? language.ToLowerInvariant() : null;
    }
}
