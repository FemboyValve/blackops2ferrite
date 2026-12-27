using System.Security.Cryptography;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

/// <summary>
/// T6ContentTests gsc-link: the GSC loader and linker (Docs/T6GscVmContract.md, lane C: cscr_main, cscr_obj_compiler,
/// the link-time animtree half).
///   gsc-link &lt;install&gt; [map] [--standin &lt;root&gt;] [--dump-linked &lt;dir&gt;] [--verbose]
///       Loads the MP resident zones and the map's level zones (default mp_raid) and runs the retail load sessions over
///       them with the ported MT / SL / variable pools:
///       1. server (Scr_BeginLoadScripts(0, 1), com_sv_running): Scr_LoadScript of every server object (.gsc, name
///          order), includes first; a link whose errors are fatal (Com_Error "**** %d script error(s):") is recorded,
///          and the session is rerun without it; each such object is then linked alone to pin its message;
///       2. client (Scr_BeginLoadScripts(1, 0)): every .csc likewise, after a server session (the canonical table);
///       3. the TDM closure on the map: tdm, _callbacksetup and maps/mp/&lt;map&gt; in a fresh server session. Without a
///          stand-in maps/mp/gametypes/_globallogic.gsc is the database's default object and the link fails as retail
///          would; with --standin (the folder holding maps/mp/gametypes/_globallogic.gsc, Tools/build_globallogic_standin.py)
///          the NOT RETAIL stand-in is served, reported, and the closure links; the CodeCallback handles resolve.
///       After each session every linked import site is checked against the linked objects: a builtin's t6mp handler
///       address or the code position of an export of that name, with the resolver's opcode and parameter count.
///       Pinned (retail data): one fatal link, maps/mp/_teargrenades.gsc's developer builtin `line` outside a devblock;
///       two "Too many parameters" reports (not fatal); the TDM closure without the stand-in fails on _globallogic.
///       --dump-linked writes, for the t6mp oracle (Tools/gsc_link_oracle.py), &lt;dir&gt;/objects.txt (every script
///       object: asset, zone address, len), and per instance &lt;dir&gt;/&lt;server|client&gt;/load.txt (the scripts the
///       session loaded, in order), linked.txt (gObjFileInfo: address per object) and the linked bytes of each object
///       (&lt;dir&gt;/&lt;instance&gt;/&lt;address&gt;.bin).
/// </summary>
internal static class GscLinkCommand
{
    static int failures_;
    static bool verbose_;

    // The script objects' bytes as the zones loaded them. Linking patches the objects in place (as retail patches its
    // zone memory), so each session here starts by restoring them: the state of a fresh process.
    static readonly Dictionary<uint, byte[]> pristine_ = [];

    static void RestorePristine(GscScriptMemory memory)
    {
        foreach (var (obj, bytes) in pristine_)
            bytes.CopyTo(memory.Memory.Span(obj, bytes.Length));
    }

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

    /// <summary>One script VM: the shared memory tree / strings / canonical table and both instances.</summary>
    sealed class Session
    {
        public readonly GscStringList sl;
        public readonly GscInstance server, client;
        public readonly List<(GscInstance inst, uint obj, int errors, string text)> reports = [];

        public Session(GscScriptMemory memory)
        {
            RestorePristine(memory);
            var mt = new GscMemoryTree();
            mt.MT_Init();
            sl = new GscStringList(mt);
            sl.SL_Init();
            GscConsts.GScr_LoadConsts(sl, new GscScrConst());
            var canonical = new GscCanonicalStrings();
            server = Instance(ScriptInstance.SCRIPTINSTANCE_SERVER, memory, canonical);
            client = Instance(ScriptInstance.SCRIPTINSTANCE_CLIENT, memory, canonical);
        }

        GscInstance Instance(ScriptInstance which, GscScriptMemory memory, GscCanonicalStrings canonical)
        {
            var inst = new GscInstance(which, sl);
            GscVariable.Scr_InitVariables(inst);
            inst.scriptMemory = memory;
            inst.canonicalStrings = canonical;
            inst.zoneMemory = memory.Memory;
            // A server is running while the game's scripts load (SV_SpawnServer sets com_sv_running before G_InitGame).
            inst.com_sv_running = () => true;
            inst.LinkReportHook = (i, obj, errors, text) => reports.Add((i, obj, errors, text));
            return inst;
        }
    }

    public static int Run(string[] args)
    {
        verbose_ = args.Contains("--verbose");
        string? standin = null, dump = null;
        var positional = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--standin" && i + 1 < args.Length)
                standin = args[++i];
            else if (args[i] == "--dump-linked" && i + 1 < args.Length)
                dump = args[++i];
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
                positional.Add(args[i]);
        }
        if (positional.Count < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests gsc-link <install> [map] [--standin <root>] [--dump-linked <dir>] [--verbose]");
            return 2;
        }
        string install = positional[0];
        string map = positional.Count > 1 ? positional[1] : "mp_raid";
        failures_ = 0;

        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        database.LoadMpLevel(map);
        var names = database.AssetsOfType(XAssetType.ScriptParseTree).Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var serverScripts = names.Where(n => n.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase)).ToList();
        var clientScripts = names.Where(n => n.EndsWith(".csc", StringComparison.OrdinalIgnoreCase)).ToList();
        var other = names.Except(serverScripts).Except(clientScripts).ToList();
        Console.WriteLine($"{names.Count} script objects: {serverScripts.Count} .gsc, {clientScripts.Count} .csc, " +
            $"{other.Count} others (not loadable by name: {string.Join(", ", other)})");

        // Sessions 1 and 2 need maps/mp/gametypes/_globallogic.gsc: most MP scripts import from it, and no zone of the
        // install ships it (Docs/T6GameplayScope.md §1.4). They run over the stand-in when one is given; without it the
        // TDM closure alone runs, showing the failure retail would have.
        var printed = new List<string>();
        var memory = new GscScriptMemory(database, null) { Print = printed.Add };
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            pristine_[buffer] = database.Memory.Span(buffer, database.Memory.I32(entry.Header + L.ScriptParseTree.len)).ToArray();
        }
        var lengths = new Dictionary<uint, int>();
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
            lengths[database.Memory.U32(entry.Header + L.ScriptParseTree.buffer)] = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
        TdmClosure(memory, database, map, standin: false);
        if (standin != null)
        {
            memory.StandinRoot = standin;
            GscScriptMemory withStandin = memory;
            TdmClosure(withStandin, database, map, standin: true);
            uint standinHeader = withStandin.DB_FindXAssetHeader(GscScriptMemory.StandinAssetName, true);
            uint standinObj = withStandin.ScriptParseTreeBuffer(standinHeader);
            lengths[standinObj] = (int)withStandin.U32(standinHeader + (uint)L.ScriptParseTree.len);
            pristine_[standinObj] = File.ReadAllBytes(Path.Combine(standin, GscScriptMemory.StandinAssetName.Replace('/', Path.DirectorySeparatorChar)));
            serverScripts.Add(GscScriptMemory.StandinAssetName);
            serverScripts.Sort(StringComparer.Ordinal);
            if (dump != null)
            {
                Directory.CreateDirectory(dump);
                File.WriteAllLines(Path.Combine(dump, "objects.txt"), lengths.OrderBy(kv => kv.Key).Select(kv =>
                    $"{withStandin.CStringText(kv.Key + withStandin.U16(kv.Key + GSC_OBJ.name))} {kv.Key:x8} {kv.Value}"));
            }
            LinkAll(withStandin, database, serverScripts, clientScripts, lengths, dump);
            Check(printed.Count(p => p.StartsWith("NOT RETAIL: maps/mp/gametypes/_globallogic.gsc served from the stand-in (sha256 ", StringComparison.Ordinal)) == 1,
                "the stand-in is announced once: " + string.Join("", printed).TrimEnd());
            Check(withStandin.StandinServedSha256 == GscScriptMemory.StandinSha256,
                $"the stand-in served is the pinned build ({withStandin.StandinServedSha256})");
        }
        else
        {
            Console.WriteLine("no --standin: the all-objects sessions are skipped (they need maps/mp/gametypes/_globallogic.gsc)");
        }

        Console.WriteLine(failures_ == 0 ? "gsc-link checks passed" : $"{failures_} gsc-link check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }

    static string Script(string asset) => asset[..asset.LastIndexOf('.')];

    // Sessions 1 and 2: every object of each instance.
    static void LinkAll(GscScriptMemory memory, XAssetDatabase database, List<string> serverScripts, List<string> clientScripts,
        Dictionary<uint, int> lengths, string? dump)
    {
        var tooMany = new List<string>();
        var serverFatal = LinkInstance(memory, database, ScriptInstance.SCRIPTINSTANCE_SERVER, serverScripts, lengths, dump, tooMany);
        var clientFatal = LinkInstance(memory, database, ScriptInstance.SCRIPTINSTANCE_CLIENT, clientScripts, lengths, dump, tooMany);

        // Pinned retail data: the one developer builtin outside a devblock is in maps/mp/_teargrenades.gsc, whose link
        // also misses mayapplyscreeneffect (no object exports it); both errors come out in one Com_Error.
        Check(serverFatal.TryGetValue("maps/mp/_teargrenades.gsc", out string? tear) &&
            tear.StartsWith("**** 2 script error(s):\n**** Unresolved external :  \"mayapplyscreeneffect\" with 0 parameters in \"maps/mp/_teargrenades.gsc\" at lines 1,1 ****\n", StringComparison.Ordinal) &&
            tear.EndsWith("**** Dev only calls must be wrapped in a devblock /#...#/ :  \"line\" with 2 parameters in \"maps/mp/_teargrenades.gsc\" at lines 1,1,1 ****\n", StringComparison.Ordinal),
            "maps/mp/_teargrenades.gsc: retail's Com_Error (mayapplyscreeneffect unresolved, the dev refusal of line; no GDB: line 1)");
        int devRefusals = serverFatal.Values.Concat(clientFatal.Values).Sum(t => CountOf(t, "**** Dev only calls must be wrapped in a devblock /#...#/ : "));
        Check(devRefusals == 1, $"one developer builtin called outside a devblock ({devRefusals})");
        var distinct = tooMany.Distinct().ToList();
        foreach (string line in distinct)
            Console.WriteLine($"  {line}");
        // The getstance report is cut short: mp_hydro.csc's 0x100-byte error buffer is full (I_strncat).
        Check(distinct.Count == 2 && distinct.Any(t => t.StartsWith("**** Too many parameters: \"getstance\" with 1 para", StringComparison.Ordinal)) &&
            distinct.Any(t => t.Contains("\"canplayerplaceturret\" with 1 parameters in \"maps/mp/killstreaks/_turret_killstreak.gsc\"")),
            "two over-max_args reports from the linker (getstance, canplayerplaceturret)");
    }

    // One instance's session over every object: a fatal link is recorded and the session rerun without that object until
    // every remaining object links; then each fatal object alone, for its Com_Error text, and why it cannot link.
    static SortedDictionary<string, string> LinkInstance(GscScriptMemory memory, XAssetDatabase database, ScriptInstance which,
        List<string> scripts, Dictionary<uint, int> lengths, string? dump, List<string> tooMany)
    {
        int user = which == ScriptInstance.SCRIPTINSTANCE_SERVER ? 1 : 0;
        string label = which == ScriptInstance.SCRIPTINSTANCE_SERVER ? "server" : "client";
        var fatal = new SortedDictionary<string, string>(StringComparer.Ordinal);
        Session session;
        GscInstance inst;
        while (true)
        {
            session = new Session(memory);
            inst = Begin(session, which, user);
            string? failed = null;
            foreach (string asset in scripts.Where(a => !fatal.ContainsKey(a)))
            {
                try
                {
                    Check(GscMain.Scr_LoadScript(inst, Script(asset)) == 1, $"Scr_LoadScript({(int)which}, {Script(asset)}) = 1");
                }
                catch (GscComErrorException e)
                {
                    failed = asset;
                    fatal[asset] = e.Text;
                    break;
                }
            }
            if (failed == null)
                break;
            if (verbose_)
                Console.WriteLine($"  fatal link while loading {failed}: rerunning the {label} session without it");
        }
        var linked = new HashSet<uint>();
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
            linked.Add(inst.gObjFileInfo[i].activeVersion);
        int missing = 0;
        foreach (string asset in scripts.Where(a => !fatal.ContainsKey(a)))
        {
            uint obj = memory.ScriptParseTreeBuffer(memory.DB_FindXAssetHeader(asset, true));
            if (!linked.Contains(obj))
            {
                ++missing;
                Console.WriteLine($"  {asset} is not among the linked objects");
            }
        }
        Console.WriteLine($"{label} session: {scripts.Count} objects, {scripts.Count - fatal.Count} linked, {fatal.Count} cannot link; " +
            $"{inst.gObjFileInfoCount} linked objects in all, canonical strings {inst.canonicalStrings!.gCanonicalStringTableCount}, " +
            $"script strings in use {CountStrings(session.sl)}");
        Check(missing == 0, $"every {label} object that links is in gObjFileInfo");
        VerifySites(memory, inst);
        foreach (var (_, _, errors, text) in session.reports)
        {
            if (errors > 0)
                tooMany.AddRange(text.Split('\n').Where(l => l.StartsWith("**** Too many parameters: ", StringComparison.Ordinal)));
        }
        if (dump != null)
            DumpLinked(memory, inst, lengths, Path.Combine(dump, label), scripts.Where(a => !fatal.ContainsKey(a)).Select(Script));
        GscMain.Scr_EndLoadScripts(inst);
        GscAnimTree.Scr_EndLoadAnimTrees(inst);
        Check(!inst.gScrCompilePub.script_loading && inst.gScrCompilePub.loadedscripts == 0 && inst.gScrAnimPub.animtrees == 0,
            $"Scr_EndLoadScripts / Scr_EndLoadAnimTrees close the {label} session");
        Check(inst.gScrVarPub.endScriptBuffer == inst.gScrVarPub.programBuffer, "no program is compiled into the hunk");

        // Each fatal object alone: its message, and whether every unresolved external is explained by the data (the
        // import's script, or an include, is in no loaded zone; or no loaded object exports that name at all).
        int unexplained = 0;
        foreach (string asset in fatal.Keys.ToList())
        {
            var alone = new Session(memory);
            GscInstance one = Begin(alone, which, user);
            string text = "";
            try
            {
                GscMain.Scr_LoadScript(one, Script(asset));
            }
            catch (GscComErrorException e)
            {
                text = e.Text;
            }
            foreach (var (_, _, errors, report) in alone.reports)
            {
                if (errors > 0)
                    tooMany.AddRange(report.Split('\n').Where(l => l.StartsWith("**** Too many parameters: ", StringComparison.Ordinal)));
            }
            fatal[asset] = text;
            string why = Explain(memory, database, which, text, out bool explained);
            if (!explained)
                ++unexplained;
            Console.WriteLine($"  cannot link: {asset}: {why}{(verbose_ ? "\n    Com_Error(ERR_FATAL, " + Quote(text) + ")" : "")}");
        }
        Check(unexplained == 0, $"every {label} object that cannot link fails for a reason in the data ({unexplained} unexplained)");
        if (dump != null)
        {
            // Each fatal object alone: the Com_Error text ('\n' escaped), for the oracle.
            File.WriteAllLines(Path.Combine(dump, label, "fatal.txt"), fatal.Select(kv => $"{Script(kv.Key)}\t{kv.Value.Replace("\\", "\\\\").Replace("\n", "\\n")}"));
        }
        return fatal;
    }

    static GscInstance Begin(Session session, ScriptInstance which, int user)
    {
        if (which == ScriptInstance.SCRIPTINSTANCE_SERVER)
        {
            GscMain.Scr_BeginLoadScripts(session.server, user);
            return session.server;
        }
        // The client instance loads after a server session reset the shared canonical string table.
        GscMain.Scr_BeginLoadScripts(session.server, 1);
        GscMain.Scr_EndLoadScripts(session.server);
        GscMain.Scr_BeginLoadScripts(session.client, user);
        return session.client;
    }

    // The unresolved externals of a Com_Error text (" "name" with N parameters in "object" at ...") and the data reason
    // for each: the import's namespace script, or an include of the reporting object, is in no loaded zone; or no loaded
    // object exports the name (a dead reference).
    static string Explain(GscScriptMemory memory, XAssetDatabase database, ScriptInstance which, string text, out bool explained)
    {
        explained = true;
        string ext = which == ScriptInstance.SCRIPTINSTANCE_SERVER ? ".gsc" : ".csc";
        var reasons = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            int start = line.IndexOf(":  \"", StringComparison.Ordinal);
            if (!line.StartsWith("**** ", StringComparison.Ordinal) || start < 0)
                continue;
            // The buffer is 0x100 bytes (I_strncat): a report cut short names no object; it is left out.
            string rest = line[(start + 4)..];
            int nameEnd = rest.IndexOf('"');
            int inAt = rest.IndexOf(" in \"", StringComparison.Ordinal);
            if (nameEnd < 0 || inAt < 0 || rest.IndexOf('"', inAt + 5) < 0)
                continue;
            string name = rest[..nameEnd];
            string obj = rest[(inAt + 5)..];
            obj = obj[..obj.IndexOf('"')];
            if (line.Contains("Dev only calls", StringComparison.Ordinal))
            {
                reasons.Add($"{name}: developer builtin outside a devblock");
                continue;
            }
            uint o = memory.ScriptParseTreeBuffer(memory.DB_FindXAssetHeader(obj, true));
            string reason = "";
            uint import = o + memory.U32(o + GSC_OBJ.imports_offset);
            for (uint n = 0; n < memory.U16(o + GSC_OBJ.imports_count) && reason.Length == 0; ++n)
            {
                if (memory.CStringText(o + memory.U16(import + GSC_OBJ.import_name)) == name)
                {
                    string ns = memory.CStringText(o + memory.U16(import + GSC_OBJ.import_name_space));
                    if (ns.Length != 0 && Absent(memory, database, ns + ext))
                        reason = $"{name}: {ns}{ext} is in no loaded zone";
                }
                import += GSC_OBJ.IMPORT_SIZE + 4u * memory.U16(import + GSC_OBJ.import_num_address);
            }
            if (reason.Length == 0)
            {
                uint includes = o + memory.U32(o + GSC_OBJ.include_offset);
                for (uint i = 0; i < memory.U8(o + GSC_OBJ.include_count) && reason.Length == 0; ++i)
                {
                    string include = memory.CStringText(o + memory.U32(includes + 4 * i));
                    if (Absent(memory, database, include + ext))
                        reason = $"{name}: include {include}{ext} is in no loaded zone";
                }
            }
            if (reason.Length == 0 && !ExportedAnywhere(memory, database, name, ext))
                reason = $"{name}: no loaded object exports it";
            if (reason.Length == 0 && IsBareImport(memory, o, name) && !ExportedByObjectOrIncludes(memory, o, name, ext))
                reason = $"{name}: neither the object nor its includes export it";
            if (reason.Length == 0)
            {
                reason = $"{name}: UNEXPLAINED";
                explained = false;
            }
            reasons.Add(reason);
        }
        if (reasons.Count == 0)
            explained = false;
        return string.Join("; ", reasons.Distinct());
    }

    static bool Absent(GscScriptMemory memory, XAssetDatabase database, string asset) =>
        !(memory.StandinRoot != null && asset.Equals(GscScriptMemory.StandinAssetName, StringComparison.OrdinalIgnoreCase)) &&
        (database.Find(XAssetType.ScriptParseTree, asset) == null || database.IsDefault(XAssetType.ScriptParseTree, asset));

    static bool ExportedAnywhere(GscScriptMemory memory, XAssetDatabase database, string name, string ext)
    {
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            if (!entry.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) || database.IsDefault(XAssetType.ScriptParseTree, entry.Name))
                continue;
            uint o = memory.ScriptParseTreeBuffer(entry.Header);
            uint table = o + memory.U32(o + GSC_OBJ.exports_offset);
            for (uint k = 0; k < memory.U16(o + GSC_OBJ.exports_count); ++k)
            {
                if (memory.CStringText(o + memory.U16(table + k * GSC_OBJ.EXPORT_SIZE + GSC_OBJ.export_name)) == name)
                    return true;
            }
        }
        return false;
    }

    static bool IsBareImport(GscScriptMemory memory, uint o, string name)
    {
        uint import = o + memory.U32(o + GSC_OBJ.imports_offset);
        for (uint n = 0; n < memory.U16(o + GSC_OBJ.imports_count); ++n)
        {
            if (memory.CStringText(o + memory.U16(import + GSC_OBJ.import_name)) == name &&
                memory.U8(o + memory.U16(import + GSC_OBJ.import_name_space)) == 0)
                return true;
            import += GSC_OBJ.IMPORT_SIZE + 4u * memory.U16(import + GSC_OBJ.import_num_address);
        }
        return false;
    }

    static bool ExportedByObjectOrIncludes(GscScriptMemory memory, uint o, string name, string ext)
    {
        var objects = new List<uint> { o };
        uint includes = o + memory.U32(o + GSC_OBJ.include_offset);
        for (uint i = 0; i < memory.U8(o + GSC_OBJ.include_count); ++i)
            objects.Add(memory.ScriptParseTreeBuffer(memory.DB_FindXAssetHeader(memory.CStringText(o + memory.U32(includes + 4 * i)) + ext, true)));
        foreach (uint obj in objects)
        {
            uint table = obj + memory.U32(obj + GSC_OBJ.exports_offset);
            for (uint k = 0; k < memory.U16(obj + GSC_OBJ.exports_count); ++k)
            {
                if (memory.CStringText(obj + memory.U16(table + k * GSC_OBJ.EXPORT_SIZE + GSC_OBJ.export_name)) == name)
                    return true;
            }
        }
        return false;
    }

    static int CountOf(string text, string what)
    {
        int n = 0;
        for (int i = text.IndexOf(what, StringComparison.Ordinal); i >= 0; i = text.IndexOf(what, i + what.Length, StringComparison.Ordinal))
            ++n;
        return n;
    }

    // Session 3: the TDM closure.
    static void TdmClosure(GscScriptMemory memory, XAssetDatabase database, string map, bool standin)
    {
        var session = new Session(memory);
        GscInstance server = session.server;
        GscMain.Scr_BeginLoadScripts(server, 1);
        string? error = null;
        try
        {
            foreach (string script in new[] { "maps/mp/gametypes/_callbacksetup", "maps/mp/gametypes/tdm", $"maps/mp/{map}" })
                Check(GscMain.Scr_LoadScript(server, script) == 1, $"TDM closure: Scr_LoadScript({script}) = 1");
        }
        catch (GscComErrorException e)
        {
            error = e.Text;
        }
        string label = standin ? "with the stand-in" : "without the stand-in";
        Console.WriteLine($"TDM closure on {map} {label}: {server.gObjFileInfoCount} objects linked" +
            (error != null ? $", Com_Error(ERR_FATAL, {Quote(error)})" : ""));
        if (!standin)
        {
            Check(error != null && error.Contains("**** Unresolved external : ", StringComparison.Ordinal) &&
                Explain(memory, database, ScriptInstance.SCRIPTINSTANCE_SERVER, error, out _).Contains("maps/mp/gametypes/_globallogic.gsc is in no loaded zone", StringComparison.Ordinal),
                "without the stand-in the TDM closure fails on an import from _globallogic (retail: no zone ships it)");
            return;
        }
        Check(error == null, "the TDM closure links with the stand-in");
        VerifySites(memory, server);
        uint globallogic = 0;
        for (uint i = 0; i < server.gObjFileInfoCount; ++i)
        {
            uint obj = server.gObjFileInfo[i].activeVersion;
            if (memory.IsStandin(obj))
                globallogic = obj;
        }
        Check(globallogic != 0, "the stand-in object is among the linked objects (its provenance is known)");
        foreach (string callback in new[] { "codecallback_startgametype", "codecallback_playerconnect", "codecallback_playerdamage", "codecallback_playerkilled" })
        {
            uint handle = GscObjCompiler.Scr_GetFunctionHandle(server, "maps/mp/gametypes/_callbacksetup", callback, out uint checksum, true);
            Check(handle != memory.gServerScriptStubFunction && GscObjCompiler.Scr_FindObjFileInfo(server, handle) >= 0,
                $"Scr_GetFunctionHandle(_callbacksetup, {callback}) = {handle:x8} (checksum {checksum:x8})");
        }
        uint start = GscObjCompiler.Scr_GetFunctionHandle(server, "maps/mp/gametypes/_callbacksetup", "CodeCallback_StartGameType", out _, true);
        GscObjCompiler.Scr_GetFileAndLineNum(server, start, out string file, out int line, out string source);
        string? offsetFile = null;
        int offset = -1;
        uint crc = 0, version = 0;
        GscObjCompiler.Scr_GetFileAndOffset(server, start, ref offsetFile, ref offset, ref crc, ref version);
        uint callbacksetup = memory.ScriptParseTreeBuffer(memory.DB_FindXAssetHeader("maps/mp/gametypes/_callbacksetup.gsc", true));
        Check(file == "maps/mp/gametypes/_callbacksetup.gsc" && line == 0 && source == "\n" && offsetFile == file &&
            offset == (int)(start - callbacksetup) && version == 6 && crc == memory.U32(callbacksetup + GSC_OBJ.source_crc),
            $"Scr_GetFileAndLineNum / Scr_GetFileAndOffset of codecallback_startgametype: '{file}' line {line} (no GDB), offset {offset:x}");
        uint missing = GscObjCompiler.Scr_GetFunctionHandle(server, "maps/mp/gametypes/_callbacksetup", "no_such_function", out _, true);
        Check(missing == memory.gServerScriptStubFunction, "a missing function handle is the server stub's code position");
        Check(memory.U32(memory.gServerStubFunction + GscLinkData.StubHandlerOffset) == GscLinkData.Scr_ServerStubFunctionUseError,
            "Scr_ResetObjCompile wrote the server stub's handler");
    }

    // Every import site of every linked object: the pointer the resolver wrote, and the opcode / parameter count.
    static void VerifySites(GscScriptMemory memory, GscInstance inst)
    {
        var exports = new Dictionary<uint, string>();
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            uint obj = inst.gObjFileInfo[i].activeVersion;
            uint table = obj + memory.U32(obj + GSC_OBJ.exports_offset);
            for (uint k = 0; k < memory.U16(obj + GSC_OBJ.exports_count); ++k)
            {
                uint e = table + k * GSC_OBJ.EXPORT_SIZE;
                exports[obj + memory.U32(e + GSC_OBJ.export_address)] = memory.CStringText(obj + memory.U16(e + GSC_OBJ.export_name));
            }
        }
        var builtins = BuiltinTables(inst.inst);
        int sites = 0, bad = 0, builtinSites = 0;
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            uint obj = inst.gObjFileInfo[i].activeVersion;
            uint import = obj + memory.U32(obj + GSC_OBJ.imports_offset);
            for (uint n = 0; n < memory.U16(obj + GSC_OBJ.imports_count); ++n)
            {
                string name = memory.CStringText(obj + memory.U16(import + GSC_OBJ.import_name));
                int kind = memory.U8(import + GSC_OBJ.import_flags) & 0xf;
                byte paramCount = memory.U8(import + GSC_OBJ.import_param_count);
                ushort count = memory.U16(import + GSC_OBJ.import_num_address);
                for (uint k = 0; k < count; ++k)
                {
                    uint site = obj + memory.U32(import + GSC_OBJ.IMPORT_SIZE + 4 * k);
                    uint slot = kind == 1 ? (site + 4) & ~3u : (site + 5) & ~3u;
                    uint target = memory.U32(slot);
                    bool isBuiltin = builtins.TryGetValue(target, out HashSet<string>? builtinNames);
                    bool ok = isBuiltin ? builtinNames!.Contains(name) : exports.TryGetValue(target, out string? exportName) && exportName == name;
                    if (kind != 1)
                    {
                        byte op = memory.U8(site);
                        byte expected = kind switch
                        {
                            2 => isBuiltin ? (byte)')' : (byte)'.',
                            3 => (byte)'2',
                            4 => isBuiltin ? (byte)'*' : (byte)'0',
                            _ => (byte)'4',
                        };
                        ok &= op == expected && memory.U8(site + 1) == paramCount;
                    }
                    ++sites;
                    if (isBuiltin)
                        ++builtinSites;
                    if (!ok)
                    {
                        if (++bad <= 10)
                            Console.WriteLine($"  bad site {site:x8} in {memory.CStringText(obj + memory.U16(obj + GSC_OBJ.name))}: {name} kind {kind} -> {target:x8}");
                    }
                }
                import += GSC_OBJ.IMPORT_SIZE + 4u * count;
            }
        }
        Console.WriteLine($"  {sites} import sites checked ({builtinSites} builtin), {bad} wrong");
        Check(sites > 0 && bad == 0, $"every import site of instance {(int)inst.inst} holds its resolution");
    }

    // Handler address -> the builtin names bound to it (several names share a handler, e.g. the stubs of removed
    // developer builtins).
    static Dictionary<uint, HashSet<string>> BuiltinTables(ScriptInstance which)
    {
        GscBuiltinDef[][] tables = which == ScriptInstance.SCRIPTINSTANCE_SERVER
            ? [GscBuiltins.functions, GscBuiltins.common_functions, GscBuiltins.player_methods, GscBuiltins.scriptent_methods,
                GscBuiltins.scriptvehicle_methods, GscBuiltins.hudelem_methods, GscBuiltins.helicopter_methods,
                GscBuiltins.actor_methods, GscBuiltins.common_methods, GscBuiltins.builtin_methods]
            : [GscBuiltins.client_functions, GscBuiltins.client_project_functions, GscBuiltins.client_methods,
                GscBuiltins.client_project_methods];
        var map = new Dictionary<uint, HashSet<string>>();
        foreach (GscBuiltinDef[] table in tables)
        {
            foreach (GscBuiltinDef def in table)
            {
                if (!map.TryGetValue(def.ActionFunc, out HashSet<string>? names))
                    map[def.ActionFunc] = names = new HashSet<string>(StringComparer.Ordinal);
                names.Add(def.ActionString);
            }
        }
        return map;
    }

    // The session for the oracle: the load order, gObjFileInfo, and each linked object's bytes.
    static void DumpLinked(GscScriptMemory memory, GscInstance inst, Dictionary<uint, int> lengths, string dir, IEnumerable<string> loads)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, "load.txt"), loads);
        var linked = new List<string>();
        for (uint i = 0; i < inst.gObjFileInfoCount; ++i)
        {
            uint obj = inst.gObjFileInfo[i].activeVersion;
            linked.Add($"{obj:x8}");
            File.WriteAllBytes(Path.Combine(dir, $"{obj:x8}.bin"), memory.Memory.Span(obj, lengths[obj]).ToArray());
        }
        File.WriteAllLines(Path.Combine(dir, "linked.txt"), linked);
        GscCanonicalStrings canonical = inst.canonicalStrings!;
        File.WriteAllLines(Path.Combine(dir, "canonical.txt"),
            Enumerable.Range(1, (int)canonical.gCanonicalStringTableCount - 1).Select(i => canonical.gCanonicalStringTable[i]!));
        Console.WriteLine($"  {linked.Count} linked objects written to {dir}");
    }

    static int CountStrings(GscStringList sl) => sl.status_next.Count(s => (s & 0x30000) != 0);

    static string Quote(string s) => "\"" + s.Replace("\n", "\\n") + "\"";
}
