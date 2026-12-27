namespace T6.Content;

/// <summary>Where a GAME root's install redirect came from.</summary>
public enum T6InstallRedirectKind
{
    /// <summary>The <c>T6_GAME_DIR</c> environment variable.</summary>
    EnvironmentVariable,
    /// <summary><c>&lt;gameRoot&gt;/GameDirectory.txt</c>.</summary>
    GameRootFile,
    /// <summary><c>GameDirectory.txt</c> beside the GAME root.</summary>
    ParentFile,
    /// <summary>Per-user redirect file (<c>%LOCALAPPDATA%\BlackOps2CSharp\GameDirectory.txt</c>).</summary>
    UserConfigFile,
    /// <summary>Automatically detected Steam library install.</summary>
    SteamAutoDetected,
    /// <summary>No redirect: the GAME root itself.</summary>
    GameRoot,
}

/// <summary>The install directory a GAME root redirects to.</summary>
/// <param name="Install">The absolute install directory, or null when the winning redirect names no directory
/// (an empty file) or could not be read (<see cref="Error"/>).</param>
/// <param name="Source">What was consulted: <c>T6_GAME_DIR=value</c>, the redirect file's path, or <c>GAME root</c>.</param>
/// <param name="Kind">Which redirect won.</param>
public sealed record T6InstallRedirect(string? Install, string Source, T6InstallRedirectKind Kind)
{
    /// <summary>The I/O failure that stopped the redirect from being read (<c>Type: message</c>); empty when none.</summary>
    public string Error { get; init; } = "";
}

/// <summary>The outcome of validating a candidate install directory.</summary>
/// <param name="Path">The probed directory ("" when none was given).</param>
/// <param name="IsValid">True when <c>zone/all</c> exists and the localization rule yields one language.</param>
/// <param name="HasZoneAll">True when <c>zone/all</c> exists.</param>
/// <param name="Language">The localized zone directory name, or "" when unknown.</param>
/// <param name="LanguageSource">The localization file the language was read from.</param>
/// <param name="MapCount">Published multiplayer maps (<c>zone/all/mp_*.ff</c> without <c>*_load</c>).</param>
/// <param name="ZombiesMapCount">Physical Zombies levels in <c>zone/all</c>.</param>
/// <param name="Message">A human-readable summary (the diagnostic text when invalid).</param>
public sealed record T6InstallProbe(string Path, bool IsValid, bool HasZoneAll, string Language, string LanguageSource,
    int MapCount, int ZombiesMapCount, string Message)
{
    static readonly IReadOnlyDictionary<string, string> NoFiles = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Every <c>zone/all/*.ff</c> by canonical name (fast file path as value); empty when invalid.</summary>
    public IReadOnlyDictionary<string, string> FastFiles { get; init; } = NoFiles;
    /// <summary>The multiplayer maps of <see cref="FastFiles"/>.</summary>
    public IReadOnlyDictionary<string, string> Maps { get; init; } = NoFiles;
    /// <summary>The physical Zombies levels of <see cref="FastFiles"/>.</summary>
    public IReadOnlyDictionary<string, string> ZombiesMaps { get; init; } = NoFiles;
    /// <summary>The I/O failure that stopped the probe (<c>Type: message</c>); empty when none.</summary>
    public string Error { get; init; } = "";
}

/// <summary>
/// The one place that knows how a project's GAME root (its <c>main/</c> directory) redirects to the retail
/// Black Ops II install and what makes a directory an install. <see cref="T6ContentPlugin"/> mounts through it at
/// runtime and the editor plugin (T6Editor) locates, validates and writes the redirect through it.
/// </summary>
public static partial class T6InstallLocator
{
    /// <summary>The environment variable that overrides every redirect file.</summary>
    public const string GameDirectoryVariable = "T6_GAME_DIR";
    /// <summary>The redirect file name (in the GAME root, else beside it).</summary>
    public const string GameDirectoryFile = "GameDirectory.txt";

    /// <summary>Test seam overriding <see cref="UserConfigPath"/> when non-null (empty string disables user config lookup).</summary>
    internal static string? TestUserConfigPathOverride;

    /// <summary>Per-user redirect file path (<c>%LOCALAPPDATA%\BlackOps2CSharp\GameDirectory.txt</c>).</summary>
    public static string UserConfigPath
    {
        get
        {
            if (TestUserConfigPathOverride is not null)
                return TestUserConfigPathOverride;
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
                baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
            return baseDir.Length == 0 ? "" : Path.Combine(baseDir, "BlackOps2CSharp", GameDirectoryFile);
        }
    }

    /// <summary>
    /// Resolves the install a GAME root redirects to. Precedence: <see cref="GameDirectoryVariable"/>, then
    /// <c>&lt;gameRoot&gt;/GameDirectory.txt</c>, then <c>GameDirectory.txt</c> beside the root, then
    /// <see cref="UserConfigPath"/> (when it exists and is non-empty), then the root itself (when it contains
    /// <c>zone/all</c>), then Steam library auto-detection (when <paramref name="allowAutoDetect"/> is true),
    /// otherwise the root itself. The first explicit redirect that is specified wins (a misconfigured explicit
    /// redirect is reported, not skipped). A relative redirect is relative to the file that states it; surrounding
    /// quotes are stripped. Never throws on I/O.
    /// </summary>
    /// <param name="gameRoot">The project's GAME root (its <c>main/</c> directory).</param>
    /// <param name="allowAutoDetect">Whether to fall back to Steam library auto-detection when no install is configured.</param>
    public static T6InstallRedirect Resolve(string gameRoot, bool allowAutoDetect = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameRoot);
        string main = Path.GetFullPath(gameRoot);
        string variable = Unquote(Environment.GetEnvironmentVariable(GameDirectoryVariable));
        string mainFile = Path.Combine(main, GameDirectoryFile);
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(main));
        string parentFile = parent is null ? "" : Path.Combine(parent, GameDirectoryFile);
        string userFile = UserConfigPath;
        string activeSource = "GAME root";
        var activeKind = T6InstallRedirectKind.GameRoot;
        try
        {
            if (variable.Length != 0)
            {
                activeSource = $"{GameDirectoryVariable}={variable}";
                activeKind = T6InstallRedirectKind.EnvironmentVariable;
                return new T6InstallRedirect(Path.GetFullPath(variable), activeSource, activeKind);
            }
            if (File.Exists(mainFile))
            {
                activeSource = mainFile;
                activeKind = T6InstallRedirectKind.GameRootFile;
                return new T6InstallRedirect(Redirect(mainFile), activeSource, activeKind);
            }
            if (parentFile.Length != 0 && File.Exists(parentFile))
            {
                activeSource = parentFile;
                activeKind = T6InstallRedirectKind.ParentFile;
                return new T6InstallRedirect(Redirect(parentFile), activeSource, activeKind);
            }
            if (userFile.Length != 0 && File.Exists(userFile))
            {
                activeSource = userFile;
                activeKind = T6InstallRedirectKind.UserConfigFile;
                string? userInstall = Redirect(userFile);
                if (userInstall is not null)
                    return new T6InstallRedirect(userInstall, activeSource, activeKind);
            }
            if (Directory.Exists(Path.Combine(main, "zone", "all")))
                return new T6InstallRedirect(main, "GAME root", T6InstallRedirectKind.GameRoot);
            if (allowAutoDetect && TryDetectSteamInstall(out string? steamInstall) && steamInstall is not null)
                return new T6InstallRedirect(steamInstall, "Steam auto-detected", T6InstallRedirectKind.SteamAutoDetected);
            return new T6InstallRedirect(main, "GAME root", T6InstallRedirectKind.GameRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            // The redirect that won is still named by Source; the failure travels in Error.
            return new T6InstallRedirect(null, activeSource, activeKind) { Error = Describe(error) };
        }
    }

    /// <summary>
    /// Validates an install directory: <c>zone/all</c> must exist and the localization rule of
    /// <paramref name="profile"/> must yield a single language; then every <c>zone/all/*.ff</c> is classified into
    /// multiplayer maps and physical Zombies levels. Never throws.
    /// </summary>
    /// <param name="install">The candidate directory; null or blank probes as "nothing selected".</param>
    /// <param name="profile">The mode whose localization file is read first.</param>
    public static T6InstallProbe Probe(string? install, T6ModeProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(install))
            return new T6InstallProbe("", false, false, "", "", 0, 0, "No Black Ops II directory selected.");
        string path;
        try { path = Path.GetFullPath(install); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new T6InstallProbe(install, false, false, "", "", 0, 0, $"Not a directory path: {error.Message}");
        }
        try
        {
            string zoneAll = Path.Combine(path, "zone", "all");
            if (!Directory.Exists(zoneAll))
                return new T6InstallProbe(path, false, false, "", "", 0, 0, "Not a Black Ops II install (no zone/all)");
            string? language = T6ContentPlugin.LocalizationLanguage(path, profile, out string languageSource);
            if (language is null)
                return new T6InstallProbe(path, false, true, "", languageSource, 0, 0,
                    $"'{languageSource}' does not name a single zone language directory");
            var fastFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            var maps = new Dictionary<string, string>(StringComparer.Ordinal);
            var zombiesMaps = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(zoneAll))
            {
                if (!Path.GetExtension(file).Equals(".ff", StringComparison.OrdinalIgnoreCase))
                    continue;
                string name = T6ContentPlugin.CanonicalIdentity(Path.GetFileNameWithoutExtension(file));
                fastFiles.TryAdd(name, file);
                if (T6ContentPlugin.IsMapName(name))
                    maps.TryAdd(name, file);
                else if (Loader.XAssetDatabase.IsPhysicalZombiesMap(name))
                    zombiesMaps.TryAdd(name, file);
            }
            return new T6InstallProbe(path, true, true, language, languageSource, maps.Count, zombiesMaps.Count,
                $"{language}, {maps.Count} multiplayer maps, {zombiesMaps.Count} zombies maps")
            {
                FastFiles = fastFiles,
                Maps = maps,
                ZombiesMaps = zombiesMaps,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return new T6InstallProbe(path, false, false, "", "", 0, 0, $"Cannot read the directory: {error.Message}")
            {
                Error = Describe(error),
            };
        }
    }

    /// <summary>
    /// Writes <c>&lt;gameRoot&gt;/GameDirectory.txt</c> naming <paramref name="install"/> (the GAME root is created
    /// when missing) and returns the file's path. I/O failures propagate to the caller.
    /// </summary>
    /// <param name="gameRoot">The project's GAME root (its <c>main/</c> directory).</param>
    /// <param name="install">The absolute install directory.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file or directory is not writable.</exception>
    public static string WriteRedirect(string gameRoot, string install)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameRoot);
        ArgumentException.ThrowIfNullOrEmpty(install);
        string main = Path.GetFullPath(gameRoot);
        Directory.CreateDirectory(main);
        string file = Path.Combine(main, GameDirectoryFile);
        File.WriteAllText(file, Path.GetFullPath(install) + Environment.NewLine);
        return file;
    }

    /// <summary>
    /// Writes <see cref="UserConfigPath"/> naming <paramref name="install"/> (creating parent directories when
    /// missing) and returns the file's path. I/O failures propagate to the caller.
    /// </summary>
    /// <param name="install">The absolute install directory.</param>
    /// <exception cref="IOException">The file could not be written or LocalApplicationData is unavailable.</exception>
    /// <exception cref="UnauthorizedAccessException">The file or directory is not writable.</exception>
    public static string WriteUserRedirect(string install)
    {
        ArgumentException.ThrowIfNullOrEmpty(install);
        string file = UserConfigPath;
        if (string.IsNullOrEmpty(file))
            throw new IOException("LocalApplicationData directory is unavailable.");
        string? dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(file, Path.GetFullPath(install) + Environment.NewLine);
        return file;
    }

    /// <summary>
    /// Persists <paramref name="install"/> to <c>&lt;gameRoot&gt;/GameDirectory.txt</c>, falling back to
    /// <see cref="WriteUserRedirect"/> if <paramref name="gameRoot"/> is read-only or not writable.
    /// </summary>
    public static string WriteBestRedirect(string gameRoot, string install)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameRoot);
        ArgumentException.ThrowIfNullOrEmpty(install);
        try
        {
            return WriteRedirect(gameRoot, install);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            return WriteUserRedirect(install);
        }
    }

    static string? Redirect(string file)
    {
        using var reader = File.OpenText(file);
        string value = Unquote(reader.ReadLine());
        // A relative redirect is relative to the file that states it, not to the process directory.
        return value.Length == 0 ? null : Path.GetFullPath(value, Path.GetDirectoryName(file)!);
    }

    static string Unquote(string? value)
    {
        string text = value?.Trim() ?? "";
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1].Trim() : text;
    }

    static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";
}
