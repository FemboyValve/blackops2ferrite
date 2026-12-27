using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// Source admission only. This does not link or execute instance 1, create a
// cgame world, or establish that an actor has reached a rendered snapshot.
internal static class T6ZombiesClientScriptPreflight
{
    internal sealed record Source(string Name, string? DefiningZone, int? ZoneIndex, bool IsDefault,
        int Length, string? ObjectName, string? Failure);
    internal sealed record Export(string Source, string Name, bool NativeCallerFlag, bool Found, uint? Address);
    internal sealed record Edge(string Source, string Target, string Kind);
    internal sealed record Result(Source[] Sources, Export[] CallbackExports, Edge[] IncludeEdges,
        string[] MissingExports, string[] MissingSources, string[] DefaultSources,
        string[] ParseFailures, bool ClosureComplete);

    const string Callbacks = "clientscripts/mp/zombies/_callbacks";

    // t6zm CGScr_LoadClientScriptsZombies 005fe3f0 and CScr_LoadGameTypeScript
    // 007a8b40: the third caller argument is retained here for provenance.
    // Direct sub_6F0310 at006f0310 ignores it and always allows a default handle.
    // Missing exports are source coverage findings, not inferred fatal callbacks.
    // The actual client gametype folder remains gametypes.
    static readonly (string File, string Label, bool CallerFlag)[] NativeExports =
    [
        ("codescripts/delete", "main", true),
        ("codescripts/struct", "initstructs", true),
        ("codescripts/struct", "createstruct", true),
        ("codescripts/struct", "findstruct", true),
        (Callbacks, "statechange", true),
        (Callbacks, "maprestart", true),
        (Callbacks, "localclientconnect", true),
        (Callbacks, "localclientdisconnect", true),
        (Callbacks, "entityspawned", true),
        (Callbacks, "playerspawned", true),
        (Callbacks, "client_flag_callback", true),
        (Callbacks, "client_flagasval_callback", true),
        (Callbacks, "CodeCallback_CreatingCorpse", true),
        (Callbacks, "CodeCallback_PlayerJump", true),
        (Callbacks, "CodeCallback_PlayerLand", true),
        (Callbacks, "CodeCallback_PlayerFoliage", true),
        (Callbacks, "callback_activate_exploder", false),
        (Callbacks, "callback_deactivate_exploder", false),
        ("clientscripts/mp/_dogs", "soundNotify", true),
        ("clientscripts/mp/_fx", "playLightLoopExploder", false),
        ("clientscripts/mp/_fx", "stopLightLoopExploder", false),
        (Callbacks, "airsupport", true),
        (Callbacks, "demo_jump", true),
        (Callbacks, "player_switch", true),
        (Callbacks, "killcam_begin", true),
        (Callbacks, "killcam_end", true),
        (Callbacks, "chargeshotWeaponSoundNotify", false),
        (Callbacks, "entityshutdown_callback", true),
        (Callbacks, "localClientChanged_callback", true),
        (Callbacks, "glass_smash", false),
        (Callbacks, "CodeCallback_FinalizeInitialization", true),
        (Callbacks, "CodeCallback_GibEvent", false),
        ("clientscripts/mp/_footsteps", "playAIFootstep", true),
        (Callbacks, "soundsetambientstate", false),
        (Callbacks, "soundsetaiambientstate", false),
        (Callbacks, "CodeCallback_HostMigration", false),
        (Callbacks, "CodeCallback_StartGameType", true),
        (Callbacks, "CodeCallback_PrecacheGameType", false),
        ("clientscripts/mp/zm_transit", "main", true),
    ];

    internal static Result Inspect(XAssetDatabase db, IEnumerable<string> actorTypeNames, string gametype)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actorTypeNames);
        // The caller authenticates this token against the mounted catalog.
        // Keep the native gametypes folder, but inspect the selected mode's
        // script rather than silently reporting Survival closure for Classic.
        ArgumentException.ThrowIfNullOrEmpty(gametype);
        if (gametype.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException("Gametype must be a catalog script token.", nameof(gametype));
        var requested = NativeExports.ToList();
        int startGameType = requested.FindIndex(item => item.Label == "CodeCallback_StartGameType");
        requested.Insert(startGameType, ($"clientscripts/mp/gametypes/{gametype}", "main", true));
        foreach (string actor in actorTypeNames.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            // Callers supply AI type names (the classname after actor_).
            if (string.IsNullOrWhiteSpace(actor) || actor.Contains('/') || actor.Contains('\\'))
                throw new ArgumentException("Actor type names must be nonempty AI type names.", nameof(actorTypeNames));
            requested.Add(($"aitype/clientscripts/{actor}", "main", true));
            requested.Add(($"aitype/clientscripts/{actor}", "precache", true));
        }

        var sources = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        var objects = new Dictionary<string, GscObj>(StringComparer.OrdinalIgnoreCase);
        var edges = new List<Edge>();
        var pending = new Queue<string>(requested.Select(item => FileName(item.File)).Distinct(StringComparer.OrdinalIgnoreCase));
        while (pending.TryDequeue(out string? file))
        {
            if (sources.ContainsKey(file)) continue;
            XAssetEntry? entry = db.Find(XAssetType.ScriptParseTree, file);
            if (entry is null)
            {
                sources.Add(file, new(file, null, null, false, 0, null, "missing mounted source"));
                continue;
            }
            if (entry.IsDefault)
            {
                sources.Add(file, new(file, entry.DefiningZone, entry.ZoneIndex, true, 0, null, "default source"));
                continue;
            }

            int length = 0;
            GscObj obj;
            try
            {
                length = db.Memory.I32(entry.Header + L.ScriptParseTree.len);
                uint buffer = db.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
                if (buffer == 0 || length <= 0) throw new InvalidDataException("empty script buffer");
                obj = GscObj.Parse(db.Memory.Span(buffer, length).ToArray());
            }
            catch (Exception failure) when (failure is InvalidDataException or ZoneMemoryException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                sources.Add(file, new(file, entry.DefiningZone, entry.ZoneIndex, false, length, null, failure.Message));
                continue;
            }
            sources.Add(file, new(file, entry.DefiningZone, entry.ZoneIndex, false, length, obj.Name, null));
            objects.Add(file, obj);
            foreach (string include in obj.Includes)
            {
                string target = FileName(include);
                edges.Add(new(file, target, "include"));
                pending.Enqueue(target);
            }
            // Qualified script references also participate in the source closure;
            // a complete include list alone does not admit these dependencies.
            foreach (string dependency in obj.Imports.Select(import => import.Namespace)
                .Where(name => name.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string target = FileName(dependency);
                edges.Add(new(file, target, "qualified-import"));
                pending.Enqueue(target);
            }
        }

        var exports = requested.Select(item =>
        {
            string file = FileName(item.File);
            GscExport? export = objects.TryGetValue(file, out var obj)
                ? obj.Exports.Where(export => export.Name.Equals(item.Label, StringComparison.OrdinalIgnoreCase))
                    .Select(export => (GscExport?)export).FirstOrDefault()
                : null;
            return new Export(file, item.Label, item.CallerFlag, export.HasValue, export?.Address);
        }).ToArray();
        Source[] ordered = sources.Values.OrderBy(source => source.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] missingExports = exports.Where(export => !export.Found)
            .Select(export => $"{export.Source}::{export.Name}").ToArray();
        string[] missingSources = ordered.Where(source => source.ZoneIndex is null).Select(source => source.Name).ToArray();
        string[] defaults = ordered.Where(source => source.IsDefault).Select(source => source.Name).ToArray();
        string[] failures = ordered.Where(source => source.ZoneIndex is not null && !source.IsDefault && source.Failure is not null)
            .Select(source => $"{source.Name}: {source.Failure}").ToArray();
        return new(ordered, exports, edges.OrderBy(edge => edge.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(edge => edge.Target, StringComparer.OrdinalIgnoreCase).ThenBy(edge => edge.Kind, StringComparer.Ordinal).ToArray(),
            missingExports, missingSources, defaults, failures,
            missingExports.Length == 0 && missingSources.Length == 0 && defaults.Length == 0 && failures.Length == 0);
    }

    static string FileName(string name)
    {
        string normalized = name.Replace('\\', '/');
        return normalized.EndsWith(".csc", StringComparison.OrdinalIgnoreCase) ? normalized : normalized + ".csc";
    }
}
