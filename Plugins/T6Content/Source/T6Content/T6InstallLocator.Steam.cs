using System.Runtime.InteropServices;
using System.Text;

namespace T6.Content;

public static partial class T6InstallLocator
{
    const string SteamCommonFolderName = "Call of Duty Black Ops II";
    static readonly string[] SteamManifestNames =
    [
        "appmanifest_202990.acf", // Multiplayer
        "appmanifest_212910.acf", // Zombies
        "appmanifest_202970.acf", // Singleplayer
    ];

    static readonly nint HkeyCurrentUser = unchecked((nint)(int)0x80000001);
    static readonly nint HkeyLocalMachine = unchecked((nint)(int)0x80000002);
    const uint RrfRtRegSz = 0x00000002;

    /// <summary>
    /// Test seam overriding Steam auto-detection when non-null. Returning null/whitespace simulates no Steam install found.
    /// </summary>
    internal static Func<string?>? TestSteamOverride;

    /// <summary>
    /// Attempts to locate a retail Steam installation of Call of Duty: Black Ops II by inspecting Steam's root
    /// directory and <c>steamapps/libraryfolders.vdf</c>. Never throws.
    /// </summary>
    public static bool TryDetectSteamInstall(out string? install)
    {
        if (TestSteamOverride is { } testOverride)
        {
            string? overridden = testOverride();
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                install = Path.GetFullPath(overridden);
                return true;
            }
            install = null;
            return false;
        }

        install = DetectSteamInstallCore();
        return install is not null;
    }

    /// <summary>
    /// Parses a Steam <c>libraryfolders.vdf</c> file and extracts deduplicated <c>"path"</c> entries (unescaping
    /// VDF escape sequences such as <c>\\</c>).
    /// </summary>
    internal static IReadOnlyList<string> ParseLibraryFoldersVdf(string vdfText)
    {
        var results = new List<string>();
        if (string.IsNullOrEmpty(vdfText))
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? pendingKey = null;
        int i = 0;
        int length = vdfText.Length;

        while (i < length)
        {
            char c = vdfText[i];
            if (char.IsWhiteSpace(c))
            {
                ++i;
                continue;
            }
            if (c == '/' && i + 1 < length && vdfText[i + 1] == '/')
            {
                i += 2;
                while (i < length && vdfText[i] != '\n')
                    ++i;
                continue;
            }
            if (c is '{' or '}')
            {
                pendingKey = null;
                ++i;
                continue;
            }
            if (c == '"')
            {
                string token = ReadVdfQuotedString(vdfText, ref i);
                if (pendingKey is null)
                {
                    pendingKey = token;
                }
                else
                {
                    if (pendingKey.Equals("path", StringComparison.OrdinalIgnoreCase))
                    {
                        string trimmed = token.Trim();
                        if (trimmed.Length != 0 && seen.Add(trimmed))
                            results.Add(trimmed);
                    }
                    pendingKey = null;
                }
                continue;
            }

            // Unquoted token: advance until whitespace or structural character.
            int start = i;
            while (i < length && !char.IsWhiteSpace(vdfText[i]) && vdfText[i] is not ('"' or '{' or '}'))
                ++i;
            string word = vdfText[start..i];
            if (pendingKey is null)
                pendingKey = word;
            else
                pendingKey = null;
        }

        return results;
    }

    /// <summary>
    /// Probes the supplied Steam library roots for <c>steamapps/common/Call of Duty Black Ops II</c> containing
    /// <c>zone/all</c>. Libraries that also contain an official BO2 Steam app manifest (<c>202990</c>, <c>212910</c>,
    /// or <c>202970</c>) take priority over manifest-less copies.
    /// </summary>
    internal static string? FindInstallInLibraries(IEnumerable<string> libraryRoots)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? fallback = null;

        foreach (string rawRoot in libraryRoots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot))
                continue;

            string libraryRoot;
            try
            {
                libraryRoot = Path.GetFullPath(rawRoot.Trim());
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!seen.Add(libraryRoot))
                continue;

            string steamApps = Path.Combine(libraryRoot, "steamapps");
            string candidate = Path.Combine(steamApps, "common", SteamCommonFolderName);
            string zoneAll = Path.Combine(candidate, "zone", "all");

            try
            {
                if (!Directory.Exists(zoneAll))
                    continue;

                bool hasManifest = false;
                foreach (string manifest in SteamManifestNames)
                {
                    if (File.Exists(Path.Combine(steamApps, manifest)))
                    {
                        hasManifest = true;
                        break;
                    }
                }

                if (hasManifest)
                    return candidate;

                fallback ??= candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                // Ignore unreadable library folders and continue probing.
            }
        }

        return fallback;
    }

    static string? DetectSteamInstallCore()
    {
        var libraryRoots = new List<string>();
        var seenLibraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddLibrary(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            string trimmed = path.Trim();
            if (trimmed.Length != 0 && seenLibraries.Add(trimmed))
                libraryRoots.Add(trimmed);
        }

        foreach (string steamRoot in EnumerateSteamRoots())
        {
            try
            {
                if (!Directory.Exists(steamRoot))
                    continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                continue;
            }

            // Always include the Steam root itself.
            AddLibrary(steamRoot);

            string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(vdfPath))
                {
                    string vdfText = File.ReadAllText(vdfPath);
                    foreach (string parsed in ParseLibraryFoldersVdf(vdfText))
                        AddLibrary(parsed);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                // Ignore unreadable VDF and still probe steamRoot itself.
            }
        }

        return FindInstallInLibraries(libraryRoots);
    }

    static IEnumerable<string> EnumerateSteamRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();

        void AddCandidate(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                return;
            string trimmed = candidate.Trim();
            if (trimmed.Length != 0 && seen.Add(trimmed))
                roots.Add(trimmed);
        }

        if (OperatingSystem.IsWindows())
        {
            AddCandidate(ReadRegistryString(HkeyCurrentUser, @"Software\Valve\Steam", "SteamPath"));
            AddCandidate(ReadRegistryString(HkeyLocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
            AddCandidate(ReadRegistryString(HkeyLocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"));

            string? programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (string.IsNullOrEmpty(programFilesX86))
                programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86))
                AddCandidate(Path.Combine(programFilesX86, "Steam"));
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                AddCandidate(Path.Combine(home, ".steam", "steam"));
                AddCandidate(Path.Combine(home, ".local", "share", "Steam"));
                AddCandidate(Path.Combine(home, "Library", "Application Support", "Steam"));
            }
        }

        return roots;
    }

    static string ReadVdfQuotedString(string text, ref int index)
    {
        // Skip opening quote.
        ++index;
        var sb = new StringBuilder();
        int length = text.Length;
        while (index < length)
        {
            char c = text[index++];
            if (c == '"')
                break;
            if (c == '\\' && index < length)
            {
                char escaped = text[index++];
                sb.Append(escaped switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    _ => escaped,
                });
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    static string? ReadRegistryString(nint rootKey, string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            uint byteCount = 0;
            int status = RegGetValueW(rootKey, subKey, valueName, RrfRtRegSz, out _, null, ref byteCount);
            if (status != 0 || byteCount == 0 || byteCount > 65536)
                return null;

            char[] buffer = new char[(byteCount + 1) / 2];
            uint bufferBytes = (uint)(buffer.Length * sizeof(char));
            status = RegGetValueW(rootKey, subKey, valueName, RrfRtRegSz, out _, buffer, ref bufferBytes);
            if (status != 0)
                return null;

            int nul = Array.IndexOf(buffer, '\0');
            int len = nul >= 0 ? nul : buffer.Length;
            return len == 0 ? null : new string(buffer, 0, len);
        }
        catch
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegGetValueW(
        nint hkey,
        string? lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        [Out] char[]? pvData,
        ref uint pcbData);
}
