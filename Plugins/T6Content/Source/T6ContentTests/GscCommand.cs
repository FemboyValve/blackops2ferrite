using System.Diagnostics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests gsc: the GSC foundation data (Docs/T6GameplayScope.md, milestone G0).
///   gsc &lt;install&gt; [map] [--standin &lt;file&gt;] [--verbose]
///       Loads the MP resident zones (and the map's level zones, default mp_raid), reads every ScriptParseTree as a
///       GSC_OBJ (Source/T6Content/Gsc/GscObj.cs) and checks the generated builtin tables (GscBuiltins.g.cs). Then, per
///       import, the builtin arm of the linker's resolver as t6mp runs it (GscObjResolve 004c4bd0): a function reference
///       / call (flags &amp; 0xf 1, 2) or method call (4) with an empty namespace asks Scr_GetFunction / Scr_GetMethod
///       (server objects, .gsc) or CScr_GetFunction / CScr_GetMethod (client objects, .csc); a hit is refused as
///       "**** Dev only calls must be wrapped in a devblock /#...#/ : " when the builtin's type is 1 and the call is
///       not a developer call, reports "**** Too many parameters: ..." when the call passes more than max_args (the
///       link goes on), and is an "**** Unresolved external : " when it passes fewer than min_args. Every other import
///       goes to the script arm (00570760, the G1 linker, not ported): the report lists the namespaced imports whose
///       "&lt;namespace&gt;.gsc|csc" (00570760's "%s.%s" by script instance) is not a loaded ScriptParseTree. Last,
///       the import closure of TDM on the map (tdm + _callbacksetup + the map script) with the builtins it uses.
///       Expected on the retail PC install (pinned): every object parses; one developer builtin outside a devblock
///       (line in maps/mp/_teargrenades.gsc) and two calls over max_args; maps/mp/gametypes/_globallogic is a missing
///       namespace, and the only file the TDM closure misses (Docs/T6GameplayScope.md §1.4).
/// </summary>
internal static class GscCommand
{
    static int failures_;
    static bool verbose_;

    /// <summary>--dump-calls=&lt;path&gt;: one tab-separated line per builtin call site of the TDM closure (with the
    /// stand-in when --standin is given), for Tools/gsc_builtin_needs.py.</summary>
    static string? dumpCalls_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"FAIL {what}");
        }
        else if (verbose_)
        {
            Console.WriteLine($"ok   {what}");
        }
    }

    sealed record Script(string AssetName, GscObj Obj, int Instance);

    public static int Run(string[] args)
    {
        verbose_ = args.Contains("--verbose");
        string? standin = null;
        dumpCalls_ = null;
        var rest = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--standin" && i + 1 < args.Length)
                standin = args[++i];
            else if (args[i].StartsWith("--dump-calls=", StringComparison.Ordinal))
                dumpCalls_ = args[i]["--dump-calls=".Length..];
            else
                rest.Add(args[i]);
        }
        args = [.. rest];
        string[] positional = [.. args.Where(a => !a.StartsWith("--", StringComparison.Ordinal))];
        if (positional.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests gsc <install> [map] [--standin <_globallogic.gsc>] [--verbose]");
            return 2;
        }
        string install = positional[0];
        string map = positional.Length > 1 ? positional[1] : "mp_raid";
        failures_ = 0;

        CheckCatalog();

        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var watch = Stopwatch.StartNew();
        database.LoadMpResidentZones();
        database.LoadMpLevel(map);
        Console.WriteLine($"zones loaded in {watch.ElapsedMilliseconds} ms: {string.Join(", ", database.Zones.Select(z => z.Name))}");

        var scripts = ReadScripts(database);
        var byName = scripts.ToDictionary(s => s.AssetName, StringComparer.OrdinalIgnoreCase);
        Console.WriteLine($"{scripts.Count} script objects: {scripts.Count(s => s.Instance == 0)} server " +
            $"({scripts.Where(s => s.Instance == 0).Sum(s => s.Obj.Buffer.Length)} bytes, " +
            $"{scripts.Where(s => s.Instance == 0).Sum(s => (long)s.Obj.Header.CsegSize)} code, " +
            $"{scripts.Where(s => s.Instance == 0).Sum(s => s.Obj.Exports.Count)} exports), " +
            $"{scripts.Count(s => s.Instance == 1)} client (.csc)");

        ResolveBuiltins(scripts, byName);
        if (standin != null)
            CheckStandin(standin, scripts, byName);
        Closure(map, byName, standin != null ? GscObj.Parse(File.ReadAllBytes(standin)) : null);

        Console.WriteLine(failures_ == 0 ? "gsc checks passed" : $"{failures_} gsc check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }

    // The generated tables: sizes as t6mp's lookups bound them, and lookups through the chains.
    static void CheckCatalog()
    {
        (string Name, GscBuiltinDef[] Table, int Count)[] tables =
        [
            ("functions", GscBuiltins.functions, 334), ("common_functions", GscBuiltins.common_functions, 220),
            ("player_methods", GscBuiltins.player_methods, 278), ("scriptent_methods", GscBuiltins.scriptent_methods, 22),
            ("scriptvehicle_methods", GscBuiltins.scriptvehicle_methods, 114), ("hudelem_methods", GscBuiltins.hudelem_methods, 29),
            ("helicopter_methods", GscBuiltins.helicopter_methods, 29), ("actor_methods", GscBuiltins.actor_methods, 109),
            ("common_methods", GscBuiltins.common_methods, 95), ("builtin_methods", GscBuiltins.builtin_methods, 286),
            ("client_functions", GscBuiltins.client_functions, 250),
            ("client_project_functions", GscBuiltins.client_project_functions, 90),
            ("client_methods", GscBuiltins.client_methods, 166), ("client_project_methods", GscBuiltins.client_project_methods, 46),
        ];
        foreach (var (name, table, count) in tables)
            Check(table.Length == count, $"builtin table {name}: {table.Length} entries (t6mp bound {count})");
        Console.WriteLine($"builtin tables: {tables.Length}, {tables.Sum(t => t.Table.Length)} entries, " +
            $"{tables.Sum(t => t.Table.Count(d => d.Type == 1))} developer-only");

        string name1 = "setgameendtime";
        int type = -1, min = -1, max = -1;
        uint func = GscBuiltins.Scr_GetFunction(ref name1, ref type, ref min, ref max);
        Check(func != 0 && min == 1 && max == 1 && type == 0 && ReferenceEquals(name1, TableName(GscBuiltins.functions, "setgameendtime")),
            $"Scr_GetFunction(setgameendtime) = {func:x8} [{min}, {max}] type {type}");
        string name2 = "giveweapon";
        type = -1;
        func = GscBuiltins.Scr_GetMethod(ref name2, ref type, ref min, ref max);
        Check(func != 0 && type == 0 && GscBuiltins.player_methods.Any(d => d.ActionFunc == func),
            $"Scr_GetMethod(giveweapon) = {func:x8} from player_methods, type {type}");
        string name3 = "no_such_builtin";
        Check(GscBuiltins.Scr_GetFunction(ref name3, ref type, ref min, ref max) == 0 &&
            GscBuiltins.Scr_GetMethod(ref name3, ref type, ref min, ref max) == 0, "a miss returns 0");
    }

    static string TableName(GscBuiltinDef[] table, string name) => table.First(d => d.ActionString == name).ActionString;

    static List<Script> ReadScripts(XAssetDatabase database)
    {
        var scripts = new List<Script>();
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            int len = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || len <= 0)
            {
                Check(false, $"{entry.Name}: no buffer (len {len})");
                continue;
            }
            byte[] bytes = database.Memory.Span(buffer, len).ToArray();
            GscObj obj;
            try
            {
                obj = GscObj.Parse(bytes);
            }
            catch (InvalidDataException e)
            {
                Check(false, $"{entry.Name}: {e.Message}");
                continue;
            }
            Check(string.Equals(obj.Name, entry.Name, StringComparison.OrdinalIgnoreCase), $"{entry.Name}: object name '{obj.Name}'");
            // Client objects are .csc, server objects .gsc (00570760 formats "%s.%s" with "gsc" / "csc" by instance); the
            // zones also carry objects under other names (common_scripts/default, the .gsh headers), listed here.
            int instance = entry.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (instance == 0 && !entry.Name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"  object without a script extension: {entry.Name} ({obj.Exports.Count} exports, {obj.Imports.Count} imports)");
            scripts.Add(new Script(entry.Name, obj, instance));
        }
        return scripts;
    }

    // GscObjResolve 004c4bd0's builtin arm over every import; the rest is counted for the script arm (00570760).
    static void ResolveBuiltins(List<Script> scripts, Dictionary<string, Script> byName)
    {
        int builtinImports = 0, scriptArm = 0, devRefused = 0, unresolvedBuiltins = 0;
        var tooMany = new List<string>();
        var missingNamespaces = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (Script script in scripts)
        {
            foreach (GscImport import in script.Obj.Imports)
            {
                // Any other case is an unresolved external (004c4c39: flags & 0xf outside 1..5).
                if (import.Kind is < GscImportKind.FunctionReference or > GscImportKind.MethodThread)
                    Check(false, $"{script.AssetName}: import {import.Name} has resolver case {(int)import.Kind}");
                bool builtinCase = import.Kind is GscImportKind.FunctionReference or GscImportKind.FunctionCall or GscImportKind.MethodCall;
                uint func = 0;
                int type = 0, min = 0, max = 0;
                if (builtinCase && import.Namespace.Length == 0)
                {
                    string name = import.Name;
                    bool method = import.Kind == GscImportKind.MethodCall;
                    func = (script.Instance, method) switch
                    {
                        (0, false) => GscBuiltins.Scr_GetFunction(ref name, ref type, ref min, ref max),
                        (0, true) => GscBuiltins.Scr_GetMethod(ref name, ref type, ref min, ref max),
                        (_, false) => GscBuiltins.CScr_GetFunction(ref name, ref type, ref min, ref max),
                        (_, true) => GscBuiltins.CScr_GetMethod(ref name, ref type, ref min, ref max),
                    };
                }
                if (func != 0)
                {
                    ++builtinImports;
                    if (type == 1 && !import.IsDevCall)
                    {
                        ++devRefused;
                        Console.WriteLine($"  **** Dev only calls must be wrapped in a devblock /#...#/ : {import.Name} ({script.AssetName})");
                        continue;
                    }
                    if (import.ParamCount > max)
                        tooMany.Add($"**** Too many parameters: \"{import.Name}\" with {import.ParamCount} parameters in \"{script.Obj.Name}\"");
                    if (import.ParamCount < min)
                    {
                        ++unresolvedBuiltins;
                        Console.WriteLine($"  **** Unresolved external : {import.Name} with {import.ParamCount} parameters " +
                            $"(builtin min {min}) in {script.AssetName}");
                    }
                    continue;
                }
                ++scriptArm;
                if (import.Namespace.Length != 0)
                {
                    string target = $"{import.Namespace}.{(script.Instance == 1 ? "csc" : "gsc")}";
                    if (!byName.ContainsKey(target))
                    {
                        missingNamespaces.TryGetValue(target, out int n);
                        missingNamespaces[target] = n + import.Addresses.Length;
                    }
                }
            }
        }
        Console.WriteLine($"builtin arm: {builtinImports} imports resolved to builtins, {devRefused} refused (dev), " +
            $"{unresolvedBuiltins} below min_args, {tooMany.Count} over max_args (retail reports and links them):");
        foreach (string line in tooMany.Distinct())
            Console.WriteLine($"  {line}");
        Console.WriteLine($"script arm (00570760, not ported): {scriptArm} imports; namespaces that name no loaded script:");
        foreach (var (name, sites) in missingNamespaces)
            Console.WriteLine($"  {name}: {sites} call sites");
        // Retail data, pinned: the one developer builtin a shipped script calls outside a devblock (line, in
        // maps/mp/_teargrenades.gsc: retail's link of that script reports it), and the two calls over max_args (the zombies
        // run of the reference saw canplayerplaceturret's too, docs/ZOMBIES_CLIENT.md).
        Check(devRefused == 1, "one developer builtin called outside a devblock (line, maps/mp/_teargrenades.gsc)");
        Check(unresolvedBuiltins == 0, "every builtin call passes at least min_args");
        Check(tooMany.Distinct().Count() == 2, "two builtin calls over max_args");
        // Other maps' level scripts (<map>_fx / _amb / _doors, other factions' mpbody) are in their own level zones.
        Check(missingNamespaces.ContainsKey("maps/mp/gametypes/_globallogic.gsc"), "maps/mp/gametypes/_globallogic.gsc is missing");
    }

    // The files a TDM match on the map reaches: tdm.gsc, _callbacksetup.gsc and maps/mp/<map>.gsc, their includes and
    // the namespaces of their imports; the builtins the closure calls (the builtin arm's hits).
    // The NOT RETAIL stand-in for maps/mp/gametypes/_globallogic.gsc (Tools/build_globallogic_standin.py): it parses, and
    // every namespaced import of it in the loaded objects finds an export the way the script arm matches one (t6mp
    // 00570760, the part read for G0: same name, and for a call / thread the export takes at least the import's
    // parameter count; a function reference matches on the name). Its own imports resolve like any other object's.
    static void CheckStandin(string path, List<Script> scripts, Dictionary<string, Script> byName)
    {
        const string name = "maps/mp/gametypes/_globallogic.gsc";
        byte[] bytes = File.ReadAllBytes(path);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        GscObj obj = GscObj.Parse(bytes);
        Console.WriteLine($"NOT RETAIL stand-in {name}: {bytes.Length} bytes, sha256 {hash}, {obj.Exports.Count} exports, " +
            $"{obj.Imports.Count} imports, {obj.Includes.Count} includes");
        Check(obj.Name.Equals(name, StringComparison.OrdinalIgnoreCase), $"stand-in object name '{obj.Name}'");
        int sites = 0, unmatched = 0;
        foreach (Script script in scripts)
        {
            foreach (GscImport import in script.Obj.Imports)
            {
                if (script.Instance != 0 || !(import.Namespace + ".gsc").Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;
                sites += import.Addresses.Length;
                bool isRef = import.Kind == GscImportKind.FunctionReference;
                if (!obj.Exports.Any(e => e.Name.Equals(import.Name, StringComparison.Ordinal) && (isRef || e.ParamCount >= import.ParamCount)))
                {
                    ++unmatched;
                    Console.WriteLine($"  no export for {import.Namespace}::{import.Name} ({import.ParamCount} parameters) from {script.AssetName}");
                }
            }
        }
        Console.WriteLine($"stand-in: {sites} namespaced call sites, {unmatched} imports without a matching export");
        Check(sites > 0 && unmatched == 0, "every namespaced import of _globallogic finds a stand-in export");
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (GscImport import in obj.Imports)
        {
            if (import.Namespace.Length != 0 && !byName.ContainsKey(import.Namespace + ".gsc") &&
                !(import.Namespace + ".gsc").Equals(name, StringComparison.OrdinalIgnoreCase))
                missing.Add(import.Namespace);
            if (import.Namespace.Length == 0 && import.Kind is GscImportKind.FunctionCall or GscImportKind.FunctionReference or GscImportKind.MethodCall)
            {
                string n = import.Name;
                int type = 0, min = 0, max = 0;
                bool method = import.Kind == GscImportKind.MethodCall;
                uint func = method ? GscBuiltins.Scr_GetMethod(ref n, ref type, ref min, ref max)
                    : GscBuiltins.Scr_GetFunction(ref n, ref type, ref min, ref max);
                if (func != 0)
                    Check(type != 1 || import.IsDevCall, $"stand-in calls developer builtin {import.Name} inside a devblock");
            }
        }
        Check(missing.Count == 0, $"the stand-in's namespaces are loaded ({string.Join(", ", missing)})");
    }

    static void Closure(string map, Dictionary<string, Script> byName, GscObj? standin)
    {
        const string standinName = "maps/mp/gametypes/_globallogic.gsc";
        var calls = new List<string>();
        var seen = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(["maps/mp/gametypes/tdm.gsc", "maps/mp/gametypes/_callbacksetup.gsc", $"maps/mp/{map}.gsc"]);
        var functions = new SortedSet<string>(StringComparer.Ordinal);
        var methods = new SortedSet<string>(StringComparer.Ordinal);
        while (stack.Count > 0)
        {
            string file = stack.Pop();
            if (!seen.Add(file))
                continue;
            GscObj? obj = null;
            if (byName.TryGetValue(file, out Script? script))
                obj = script.Obj;
            else if (standin != null && file.Equals(standinName, StringComparison.OrdinalIgnoreCase))
                obj = standin;
            if (obj == null)
            {
                missing.Add(file);
                continue;
            }
            foreach (string include in obj.Includes)
                stack.Push(include + ".gsc");
            foreach (GscImport import in obj.Imports)
            {
                if (import.Namespace.Length != 0)
                {
                    stack.Push(import.Namespace + ".gsc");
                    continue;
                }
                if (import.Kind is not (GscImportKind.FunctionReference or GscImportKind.FunctionCall or GscImportKind.MethodCall))
                    continue;
                string name = import.Name;
                int type = 0, min = 0, max = 0;
                if (import.Kind == GscImportKind.MethodCall)
                {
                    uint handler = GscBuiltins.Scr_GetMethod(ref name, ref type, ref min, ref max);
                    if (handler != 0)
                    {
                        methods.Add(name);
                        calls.Add($"M	{name}	{handler:x8}	{type}	{min}	{max}	{file}	{import.ParamCount}	{(import.IsDevCall ? 1 : 0)}");
                    }
                }
                else
                {
                    uint handler = GscBuiltins.Scr_GetFunction(ref name, ref type, ref min, ref max);
                    if (handler != 0)
                    {
                        functions.Add(name);
                        calls.Add($"{(import.Kind == GscImportKind.FunctionReference ? "R" : "F")}	{name}	{handler:x8}	{type}	{min}	{max}	{file}	{import.ParamCount}	{(import.IsDevCall ? 1 : 0)}");
                    }
                }
            }
        }
        Console.WriteLine($"TDM closure on {map}: {seen.Count} files ({missing.Count} missing: {string.Join(", ", missing)}), " +
            $"builtins {functions.Count} functions + {methods.Count} methods");
        if (verbose_)
        {
            Console.WriteLine($"  functions: {string.Join(' ', functions)}");
            Console.WriteLine($"  methods: {string.Join(' ', methods)}");
        }
        if (dumpCalls_ != null)
        {
            File.WriteAllLines(dumpCalls_, calls);
            Console.WriteLine($"wrote {calls.Count} builtin call sites to {dumpCalls_}");
        }
        Check(standin != null ? missing.Count == 0 : missing.SetEquals([standinName]),
            standin != null ? "the TDM closure with the stand-in misses nothing" : "the TDM closure misses only _globallogic.gsc");
    }
}
