using T6.Content.Gsc;

namespace T6.Game;

// This is game content discovery, not an engine search path or script substitute.
// Native-hosted .NET uses the engine executable directory as AppContext.BaseDirectory;
// the loaded gameplay assembly is the authoritative fallback for its project-local main/.
internal static class T6ScriptAssetDiscovery
{
    internal static string? StandinRoot(string? explicitRoot, string? gameRoot, string gameAssembly,
        string applicationDirectory, Action<string>? log = null)
    {
        string Asset(string root) => Path.Combine(root, GscScriptMemory.StandinAssetName.Replace('/', Path.DirectorySeparatorChar));
        string Selected(string root, string owner)
        {
            root = Path.GetFullPath(root);
            log?.Invoke($"script content: NOT RETAIL stand-in root {root} ({owner}); expected asset {Asset(root)}");
            return root;
        }
        // An explicitly configured path is authoritative, including errors. Never silently
        // replace a missing explicit asset with another project's stand-in.
        if (!string.IsNullOrWhiteSpace(explicitRoot))
            return Selected(explicitRoot, "T6_STANDIN");
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            string root = Path.Combine(gameRoot, "standin");
            if (File.Exists(Asset(root))) return Selected(root, "mounted GAME root");
        }
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new (string? Directory, string Owner)[]
        {
            (string.IsNullOrWhiteSpace(gameAssembly) ? null : Path.GetDirectoryName(gameAssembly), "loaded gameplay assembly/project ancestry"),
            (applicationDirectory, "application directory ancestry"),
        })
        {
            for (string? directory = candidate.Directory; !string.IsNullOrWhiteSpace(directory); directory = Path.GetDirectoryName(directory))
            {
                directory = Path.GetFullPath(directory);
                if (!visited.Add(directory)) break;
                string root = Path.Combine(directory, "main", "standin");
                if (File.Exists(Asset(root))) return Selected(root, candidate.Owner);
            }
        }
        log?.Invoke($"script content: no NOT RETAIL {GscScriptMemory.StandinAssetName} found in the mounted GAME root or loaded gameplay assembly ancestry; prepare required content with projects/BlackOps2CSharp/Tools/PrepareScriptContent.ps1 and deploy main/standin through the current project descriptor, or set T6_STANDIN to an existing script root");
        return null;
    }
}
