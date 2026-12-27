using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// Diagnostic: the unported builtins the mounted server scripts (.gsc parse trees) call, resolved as the server linker
// resolves them (Scr_GetFunction / Scr_GetMethod) and checked against the registered handlers. The flow harness writes
// it when T6_FLOW_SV_CENSUS names a file; T6_FLOW_SV_CENSUS_FILTER (comma-separated prefixes) restricts the scripts.
internal static class T6ServerBuiltinCensus
{
    internal static void Write(XAssetDatabase database, string path, string[] prefixes)
    {
        var lines = new List<string>();
        var groups = new Dictionary<(bool Method, string Name, uint Handler), SortedSet<string>>();
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            if (!entry.Name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase)) continue;
            if (prefixes.Length != 0 && !prefixes.Any(prefix => entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                continue;
            int length = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || length <= 0) continue;
            GscObj obj = GscObj.Parse(database.Memory.Span(buffer, length).ToArray());
            var exports = obj.Exports.OrderBy(export => export.Address).ToArray();
            foreach (GscImport import in obj.Imports)
            {
                if (import.Namespace.Length != 0) continue;
                if (import.Kind is not (GscImportKind.FunctionReference or GscImportKind.FunctionCall or GscImportKind.MethodCall))
                    continue;
                if (import.IsDevCall) continue;
                string name = import.Name;
                int type = 0, min = 0, max = 0;
                bool method = import.Kind == GscImportKind.MethodCall;
                uint handler = method ? GscBuiltins.Scr_GetMethod(ref name, ref type, ref min, ref max)
                    : GscBuiltins.Scr_GetFunction(ref name, ref type, ref min, ref max);
                if (handler == 0 || GscNatives.IsRegistered(handler, method)) continue;
                var key = (method, name, handler);
                if (!groups.TryGetValue(key, out var users)) groups[key] = users = [];
                foreach (uint address in import.Addresses)
                    users.Add(entry.Name + ":" + (exports.LastOrDefault(export => export.Address <= address).Name ?? "?"));
            }
        }
        foreach (var group in groups.OrderByDescending(group => group.Value.Count))
            lines.Add($"{(group.Key.Method ? "M" : "F")} {group.Key.Name} {group.Key.Handler:x8} sites={group.Value.Count}: " +
                string.Join(' ', group.Value.Take(12)));
        File.WriteAllLines(path, lines);
    }
}
