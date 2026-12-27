using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The client-script (CSC) builtin census: the import closure of the client scripts CGScr_LoadClientScripts (t6mp
// 004859c0) loads for a gametype on a map, with every builtin call site resolved as the linker resolves it
// (CScr_GetFunction 005dd610 / CScr_GetMethod 00604cf0) and checked against the registered handlers. It prints the
// unported builtins ranked by the number of scripts that call them; a call site is named by the exported function
// that contains it. T6_CSC_CENSUS_GAMETYPE picks the gametype (default tdm), T6_CSC_CENSUS_OUT a file for the full
// tab-separated call-site list (and <file>.skeleton, the per-function reference lists).
internal static class T6ClientScriptBuiltinCensusTests
{
    internal sealed record Site(bool Method, string Name, uint Handler, string File, string Function, bool Dev);

    // The address-ordered references of every exported function: literal strings ("..."), canonical names (.name), builtin
    // calls (name()) and script calls (namespace::name()). A reading aid for the compiled objects; it decodes no opcode.
    internal static IEnumerable<string> Skeleton(string file, GscObj obj)
    {
        ReadOnlySpan<byte> b = obj.Buffer;
        var events = new List<(uint Address, string Text)>();
        int entry = (int)obj.Header.StringTableFixupOffset;
        for (int index = 0; index < obj.Header.StringTableFixupCount; ++index)
        {
            int text = BitConverter.ToUInt16(b.Slice(entry, 2)), count = b[entry + 2], type = b[entry + 3];
            string value = System.Text.Encoding.Latin1.GetString(b[text..(text + b[text..].IndexOf((byte)0))]);
            for (int site = 0; site < count; ++site)
                events.Add((BitConverter.ToUInt32(b.Slice(entry + 4 + 4 * site, 4)), type == 0 ? $"\"{value}\"" : $".{value}"));
            entry += 4 + 4 * count;
        }
        foreach (GscImport import in obj.Imports)
            foreach (uint address in import.Addresses)
                events.Add((address, (import.Namespace.Length != 0 ? import.Namespace[(import.Namespace.LastIndexOf('/') + 1)..] + "::" : "") +
                    import.Name + (import.Kind == GscImportKind.FunctionReference ? "&" : $"({import.ParamCount})") +
                    (import.Kind is GscImportKind.FunctionCall or GscImportKind.MethodCall or GscImportKind.FunctionReference ? "" : $"[{import.Kind}]")));
        var exports = obj.Exports.OrderBy(export => export.Address).ToArray();
        for (int index = 0; index < exports.Length; ++index)
        {
            uint begin = exports[index].Address, end = index + 1 < exports.Length ? exports[index + 1].Address : uint.MaxValue;
            yield return $"{file}	{exports[index].Name}({exports[index].ParamCount})	" + string.Join(' ',
                events.Where(item => item.Address >= begin && item.Address < end).OrderBy(item => item.Address).Select(item => item.Text));
        }
    }

    internal static List<Site> Closure(XAssetDatabase database, string map, string gametype, out List<string> missing) =>
        Closure(database, map, gametype, out missing, out _);

    internal static List<Site> Closure(XAssetDatabase database, string map, string gametype, out List<string> missing,
        out List<string> skeleton) => Closure(database, out missing, out skeleton,
        "codescripts/delete", "codescripts/struct", "clientscripts/mp/_callbacks", "clientscripts/mp/_dogs",
        "clientscripts/mp/_fx", "clientscripts/mp/_footsteps", $"clientscripts/mp/gametypes/{gametype}", $"clientscripts/mp/{map}");

    // The roots of CGScr_LoadClientScriptsZombies (t6zm 005fe3f0) plus every mounted aitype client script
    // (CScr_LoadEntityScripts loads those the map's actor_ entities name).
    internal static List<Site> ZombiesClosure(XAssetDatabase database, string map, string gametype, out List<string> missing,
        out List<string> skeleton) => Closure(database, out missing, out skeleton, [
            "codescripts/delete", "codescripts/struct", "clientscripts/mp/zombies/_callbacks", "clientscripts/mp/_dogs",
            "clientscripts/mp/_fx", "clientscripts/mp/_footsteps", $"clientscripts/mp/gametypes/{gametype}", $"clientscripts/mp/{map}",
            .. database.AssetsOfType(XAssetType.ScriptParseTree).Select(entry => entry.Name)
                .Where(name => name.StartsWith("aitype/clientscripts/", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase)).Select(name => name[..^4])]);

    static List<Site> Closure(XAssetDatabase database, out List<string> missing, out List<string> skeleton, params string[] roots)
    {
        skeleton = [];
        var objects = new Dictionary<string, GscObj>(StringComparer.OrdinalIgnoreCase);
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            if (!entry.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase)) continue;
            int length = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || length <= 0) continue;
            objects[entry.Name] = GscObj.Parse(database.Memory.Span(buffer, length).ToArray());
        }
        // The roots of T6ClientScriptRuntime.Load (CGScr_LoadClientScripts 004859c0).
        var stack = new Stack<string>(roots.Select(name => name + ".csc"));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sites = new List<Site>();
        missing = [];
        while (stack.Count > 0)
        {
            string file = stack.Pop();
            if (!seen.Add(file)) continue;
            if (!objects.TryGetValue(file, out var obj)) { missing.Add(file); continue; }
            foreach (string include in obj.Includes) stack.Push(include + ".csc");
            skeleton.AddRange(Skeleton(file, obj));
            var exports = obj.Exports.OrderBy(export => export.Address).ToArray();
            foreach (GscImport import in obj.Imports)
            {
                if (import.Namespace.Length != 0) { stack.Push(import.Namespace + ".csc"); continue; }
                if (import.Kind is not (GscImportKind.FunctionReference or GscImportKind.FunctionCall or GscImportKind.MethodCall))
                    continue;
                string name = import.Name;
                int type = 0, min = 0, max = 0;
                bool method = import.Kind == GscImportKind.MethodCall;
                uint handler = method ? GscBuiltins.CScr_GetMethod(ref name, ref type, ref min, ref max)
                    : GscBuiltins.CScr_GetFunction(ref name, ref type, ref min, ref max);
                if (handler == 0) continue;
                foreach (uint address in import.Addresses)
                {
                    string function = exports.LastOrDefault(export => export.Address <= address).Name ?? "?";
                    sites.Add(new(method, name, handler, file, function, import.IsDevCall));
                }
            }
        }
        return sites;
    }

    // Diagnostic: the linked object and exported function that hold a code position (a zone address inside a GSC
    // object the instance linked), as "name:function+offset".
    internal static string DescribeCodePos(GscInstance instance, XAssetDatabase database, uint pos)
    {
        uint best = 0;
        for (int index = 0; index < instance.gObjFileInfoCount; ++index)
        {
            uint obj = instance.gObjFileInfo[index].activeVersion;
            if (obj <= pos && obj > best) best = obj;
        }
        if (best == 0) return $"{pos:x8}";
        var memory = database.Memory;
        string name = memory.CString(best + memory.U16(best + (uint)GSC_OBJ.name));
        uint exports = best + memory.U32(best + (uint)GSC_OBJ.exports_offset), offset = pos - best;
        string function = "?"; uint start = 0;
        for (uint index = 0; index < memory.U16(best + (uint)GSC_OBJ.exports_count); ++index)
        {
            uint entry = exports + index * (uint)GSC_OBJ.EXPORT_SIZE, address = memory.U32(entry + (uint)GSC_OBJ.export_address);
            if (address > offset || address < start) continue;
            start = address; function = memory.CString(best + memory.U16(entry + (uint)GSC_OBJ.export_name));
        }
        return $"{name}:{function}+0x{offset - start:x}";
    }

    [HudSuite("csc-builtin-census")]
    static void Census(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
        // Constructing the runtime registers the game's client builtins (T6ClientScriptRuntime.RegisterBuiltins).
        using (new T6ClientScriptRuntime(rig.Game.clientInst, rig.Game.ClientScriptEnvironment, world, _ => 0)) { }
        T6ClientScriptWorld.RegisterFieldBuiltins();
        string gametype = Environment.GetEnvironmentVariable("T6_CSC_CENSUS_GAMETYPE") ?? "tdm";
        string map = rig.Game.Database.LevelZone?.Name ?? "mp_raid";
        var sites = Closure(rig.Game.Database, map, gametype, out var missing, out var skeleton);
        rig.Check(sites.Count > 0, "the client script closure has builtin call sites");
        rig.Check(missing.Count == 0, $"the client script closure misses no file ({string.Join(", ", missing)})");
        var live = sites.Where(site => !site.Dev).ToList();
        var groups = live.GroupBy(site => (site.Method, site.Name, site.Handler))
            .Select(group => (group.Key, Sites: group.Count(), Files: group.Select(site => site.File).Distinct().Count(),
                Ported: GscNatives.IsRegistered(group.Key.Handler, group.Key.Method), Group: group))
            .OrderBy(group => group.Ported).ThenByDescending(group => group.Files).ThenByDescending(group => group.Sites)
            .ThenBy(group => group.Key.Name, StringComparer.Ordinal).ToList();
        Console.WriteLine($"csc census {gametype} on {map}: {live.Select(site => site.File).Distinct().Count()} files, " +
            $"{live.Count} builtin call sites, {groups.Count} builtins ({groups.Count(group => group.Key.Method)} methods), " +
            $"unported {groups.Count(group => !group.Ported)} ({groups.Count(group => !group.Ported && group.Key.Method)} methods)");
        foreach (var group in groups.Where(group => !group.Ported))
            Console.WriteLine($"  {(group.Key.Method ? "M" : "F")} {group.Key.Name} {group.Key.Handler:x8} files={group.Files} sites={group.Sites}: " +
                string.Join(' ', group.Group.Select(site => $"{Path.GetFileNameWithoutExtension(site.File)}:{site.Function}").Distinct().Take(8)));
        if (Environment.GetEnvironmentVariable("T6_CSC_CENSUS_OUT") is { Length: > 0 } path)
        {
            File.WriteAllLines(path, sites.Select(site => string.Join('\t', site.Method ? "M" : "F", site.Name,
                site.Handler.ToString("x8"), GscNatives.IsRegistered(site.Handler, site.Method) ? "ported" : "missing",
                site.File, site.Function, site.Dev ? "dev" : "")));
            File.WriteAllLines(path + ".skeleton", skeleton);
        }
    }
}
