using System.Globalization;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

/// <summary>
/// T6ContentTests gsc-vm: the GSC interpreter (Docs/T6GscVmContract.md, lane D).
///   gsc-vm lifecycle
///       Exercises active-frame shutdown/reset/restart without loading map assets.
///   gsc-vm dump &lt;install&gt; &lt;outdir&gt; [map]
///       Writes every ScriptParseTree the MP resident zones (+ the map's level zones, default mp_raid) carry as
///       &lt;outdir&gt;/&lt;asset name&gt; (the GSC_OBJ bytes, ScriptParseTree.buffer / len), and &lt;outdir&gt;/objects.txt
///       (asset name, zone address, length per object): the input of the t6mp oracle (Tools/gsc_vm_oracle.py), which
///       maps the same objects at the same addresses (+ 0x40000000) into t6mp's own VM.
///   gsc-vm run &lt;install&gt; &lt;scenario&gt; &lt;transcript&gt; [map]
///       Runs a scenario (Tools/GscVmOracle/scenarios/*.txt) on the server instance and writes its transcript: one line
///       per opcode VM_Execute dispatches (code position, opcode, stack top index, the top value's type and u) and one
///       per scenario event (thread ids, prints, script errors, traps). Tools/gsc_vm_oracle.py runs the same scenario in
///       t6mp and compares the transcripts line by line; `run` itself fails only on a trap or a Com_Error.
///   gsc-vm coverage &lt;install&gt; [map]
///       Decodes every function of every server object with the operand sizes VM_Execute consumes and checks that each
///       opcode byte met is one the interpreter's table dispatches (0x00..0x7b), printing the per-opcode counts.
///
/// Scenario lines (both sides): `load &lt;script&gt; ...` (one load session: Scr_BeginLoadScripts(0, 1), Scr_LoadScript of
/// each, Scr_EndLoadScripts); `exec &lt;script&gt; &lt;function&gt; [i:&lt;int&gt; | f:&lt;float&gt; | s:&lt;string&gt; ...]` (the
/// arguments in parameter order, pushed last first; v:x,y,z a vector, o:level the level object; Scr_ExecThread on level, Scr_FreeThread); `notify &lt;string&gt;
/// [args]` (Scr_NotifyLevel with the arguments as its parameters); `frame [n]` (n frames: the clock and level.time
/// advance 50 ms, Scr_IncTime); `execall <script> [args] [-function ...]` (every export of the script that runs without a builtin or a function pointer, expanded
/// into exec lines, written to &lt;transcript&gt;.scenario for the oracle); `mtdigest` (from then on, the memory tree's free-tree heads
/// and null leaf after every step, and the first opcode reached with the null leaf damaged); `developer 0|1`
/// (gScrVarPub.developer: RuntimeError walks the call stack through Scr_PrintPrevCodePos); `#` comments.
/// GSCVM_TRACE_STRING=&lt;hex string value&gt; adds that script string's RefString word after every opcode (the oracle
/// honours the same variable): reference-count bugs show up line by line.
/// </summary>
internal static class GscVmCommand
{
    public static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] == "lifecycle")
            return Lifecycle();
        if (args.Length >= 3 && args[0] == "dump")
            return Dump(args[1], args[2], args.Length > 3 ? args[3] : "mp_raid");
        if (args.Length >= 4 && args[0] == "run")
            return RunScenario(args[1], args[2], args[3], args.Length > 4 ? args[4] : "mp_raid");
        if (args.Length >= 2 && args[0] == "coverage")
            return Coverage(args[1], args.Length > 2 ? args[2] : "mp_raid");
        Console.Error.WriteLine("usage: T6ContentTests gsc-vm dump <install> <outdir> [map]\n" +
            "       T6ContentTests gsc-vm run <install> <scenario> <transcript> [map]\n" +
            "       T6ContentTests gsc-vm coverage <install> [map]\n" +
            "       T6ContentTests gsc-vm lifecycle");
        return 2;
    }

    // No map is needed: exercise the active-frame shutdown branch and prove
    // that its reset permits another system lifetime on the same variable pool.
    static int Lifecycle()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException("GSC lifecycle: " + message);
        }
        var mt = new GscMemoryTree();
        mt.MT_Init();
        var sl = new GscStringList(mt);
        sl.SL_Init();
        var inst = new GscInstance(ScriptInstance.SCRIPTINSTANCE_SERVER, sl);
        GscVariable.Scr_InitVariables(inst);
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        inst.zoneMemory = inst.scriptMemory.Memory;
        var host = new TestHost(new List<string>()) { ms = 1234 };
        GscVm.Attach(inst, host);
        inst.gScrCompilePub.programLen = 345;
        inst.gScrAnimPub.xanim_lookup[1][3] = 456;
        inst.gScrAnimPub.animtree_node = 567;
        for (int lifetime = 0; lifetime < 3; ++lifetime)
        {
            GscVm.Scr_InitSystem(inst);
            Check(inst.gScrVarPub.timeArrayId != 0 && inst.gScrVarPub.levelId != 0,
                "system objects allocated after reset");
            inst.gScrVarPub.bInited = true;
            inst.gScrCompilePub.script_loading = true;
            inst.gScrAnimPub.animtree_loading = true;
            inst.gScrCompilePub.loadedscripts = GscVariable.Scr_AllocArray(inst);
            inst.gScrCompilePub.scriptsPos = GscVariable.Scr_AllocArray(inst);
            inst.gScrCompilePub.scriptsCount = GscVariable.Scr_AllocArray(inst);
            inst.gScrCompilePub.builtinFunc = GscVariable.Scr_AllocArray(inst);
            inst.gScrCompilePub.builtinMeth = GscVariable.Scr_AllocArray(inst);
            inst.gScrAnimPub.animtrees = GscVariable.Scr_AllocArray(inst);
            inst.gScrVmPub.function_count = 1;
            inst.gScrVmPub.inparamcount = 2;
            inst.gScrVarPub.error_message = "previous frame";
            GscVm.Scr_ShutdownSystem(inst, true);
            Check(inst.gScrVarPub.bInited && inst.gScrVarPub.timeArrayId == 0 &&
                inst.gScrVarPub.levelId == 0 && inst.gScrVarPub.pauseArrayId == 0 && inst.gScrVarPub.animId == 0,
                "active shutdown reinitializes without starting a new system");
            Check(inst.gScrVmPub.function_count == 0 && inst.gScrVmPub.inparamcount == 0 &&
                inst.gScrVmPub.top == GscInstance.VM_STACK && inst.gScrVarPub.error_message == null,
                "VM frame and error state reset");
            Check(!inst.gScrCompilePub.script_loading && !inst.gScrAnimPub.animtree_loading &&
                inst.gScrCompilePub.loadedscripts == 0 && inst.gScrCompilePub.scriptsPos == 0 &&
                inst.gScrCompilePub.scriptsCount == 0 && inst.gScrCompilePub.builtinFunc == 0 &&
                inst.gScrCompilePub.builtinMeth == 0 && inst.gScrAnimPub.animtrees == 0,
                "published load handles reset after object cleanup");
            Check(inst.gScrCompilePub.programLen == 345 && inst.gScrAnimPub.xanim_lookup[1][3] == 456 &&
                inst.gScrAnimPub.animtree_node == 567, "separately owned program and animation state preserved");
            Check(inst.gScrNextElapsedTime == 1234 && inst.gScrVarPub.tempVariable != 0,
                "VM clock and temporary value initialized");
        }
        GscVm.Scr_InitSystem(inst);
        GscVm.Scr_ShutdownSystem(inst, true);
        Check(inst.gScrVarPub.timeArrayId == 0 && inst.gScrVmPub.function_count == 0,
            "ordinary shutdown remains usable after repeated active resets");
        Console.WriteLine($"GSC lifecycle: {checks} checks passed.");
        return 0;
    }

    static XAssetDatabase OpenDatabase(string install, string map, out T6ImageSource images)
    {
        string language = TestInstall.Language(install);
        images = new T6ImageSource(install, language);
        var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        database.LoadMpLevel(map);
        return database;
    }

    static IEnumerable<(string name, uint buffer, int len)> ScriptObjects(XAssetDatabase database)
    {
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree))
        {
            int len = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer != 0 && len > 0)
                yield return (entry.Name, buffer, len);
        }
    }

    static int Dump(string install, string outDir, string map)
    {
        using XAssetDatabase database = OpenDatabase(install, map, out T6ImageSource images);
        using T6ImageSource imagesScope = images;
        var lines = new List<string>();
        foreach (var (name, buffer, len) in ScriptObjects(database))
        {
            string path = Path.Combine(outDir, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, database.Memory.Span(buffer, len).ToArray());
            lines.Add($"{name} {buffer:x8} {len}");
        }
        lines.Sort(StringComparer.Ordinal);
        File.WriteAllLines(Path.Combine(outDir, "objects.txt"), lines);
        Console.WriteLine($"{lines.Count} script objects written to {outDir}");
        return 0;
    }

    // ---- run ----

    /// <summary>The engine seam of a headless run: a clock the scenario advances, level.time, no dvars registered
    /// beyond the VM's own, and the prints collected.</summary>
    sealed class TestHost(List<string> events) : IGscHost
    {
        public int ms;
        public int Sys_Milliseconds() => ms;
        public uint timeGetTime() => (uint)ms;
        public int levelTime { get; set; }
        public bool com_sv_running => true;
        public bool Demo_IsPlaying() => false;
        public void Com_PrintMessage(int channel, string text, int type) => events.Add($"print {channel} {text}");
        public string XAnimGetAnimName(uint anims, int index) =>
            throw new GscTrapException(0x004d1120, "XAnimGetAnimName: no animation lane in a headless run");
        public int primaryLocalClient => 0;
        public uint sSessionModeState { get; set; }
        public uint sGameModeState { get; set; }
        public ComGametypeSettings GametypeSettings =>
            throw new GscTrapException(0x0061dae0, "gametype settings: no gametype_settings.ddl in a headless run");
        public T6.Content.Ui.T6StringTable StringTable_GetAsset(string name) =>
            throw new GscTrapException(0x00519f20, "StringTable_GetAsset_FastFile: no string tables in a scenario run");
        public string Scr_ConstructMessageString(int first, int last, string errorContext, uint stringLimit) =>
            throw new GscTrapException(0x00475cb0, "Scr_ConstructMessageString: the game module's (no game in a scenario run)");
        public T6.Content.Ui.T6StringTable BG_GetCoreAsset(int index) =>
            throw new GscTrapException(0x00519f20, "the core asset cache: no string tables in a scenario run");
        public Dvars Dvars { get; } = new();
        public void Scr_GetObjectField(GscInstance inst, uint classnum, int entnum, int offset) =>
            throw new GscTrapException(0x0053d270, "Scr_GetObjectField: no game in a headless run");
        public void CScr_GetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset) =>
            throw new GscTrapException(0x0042f170, "CScr_GetEntityField: no game in a headless run");
        public bool Scr_SetObjectField(GscInstance inst, uint classnum, int entnum, int offset) =>
            throw new GscTrapException(0x0054e280, "Scr_SetObjectField: no game in a headless run");
        public bool CScr_SetEntityField(GscInstance inst, uint classnum, int entnum, int clientNum, int offset) =>
            throw new GscTrapException(0x005e6610, "CScr_SetEntityField: no game in a headless run");
    }

    static int RunScenario(string install, string scenarioPath, string transcriptPath, string map)
    {
        using XAssetDatabase database = OpenDatabase(install, map, out T6ImageSource images);
        using T6ImageSource imagesScope = images;
        var events = new List<string>();
        var memory = new GscScriptMemory(database, null) { Print = s => events.Add("print " + s.TrimEnd('\n')) };

        // The session in the oracle's order: MT_Init / SL_Init, GScr_LoadConsts, Scr_InitVariables of both instances,
        // then the server's Scr_VM_Init (GscVm.Attach) and Scr_InitSystem.
        var mt = new GscMemoryTree();
        mt.MT_Init();
        var sl = new GscStringList(mt);
        sl.SL_Init();
        var consts = new GscScrConst();
        GscConsts.GScr_LoadConsts(sl, consts);
        var canonical = new GscCanonicalStrings();
        GscInstance Instance(ScriptInstance which)
        {
            var inst = new GscInstance(which, sl);
            GscVariable.Scr_InitVariables(inst);
            inst.scriptMemory = memory;
            inst.canonicalStrings = canonical;
            inst.zoneMemory = memory.Memory;
            inst.scr_const = consts;
            inst.com_sv_running = () => true;
            inst.LinkReportHook = (i, obj, errors, text) => events.Add($"link {obj:x8} {errors} {text.TrimEnd('\n')}");
            return inst;
        }
        GscInstance server = Instance(ScriptInstance.SCRIPTINSTANCE_SERVER);
        Instance(ScriptInstance.SCRIPTINSTANCE_CLIENT);
        var host = new TestHost(events);
        GscVm.Attach(server, host);
        GscVm.Scr_InitSystem(server);

        int opsThisStep = 0;
        bool mtDigest = false, nullReported = false;
        Action? flushHook = null;
        server.OpcodeObserver = (inst, pos, opcode, top) =>
        {
            VariableValue value = inst.vmValues[top];
            // An undefined value's u is whatever its slot held last (stale code positions, float bits): printed as '-'.
            events.Add($"op {pos:x8} {opcode:x2} {top} {value.type}:{(value.type == 0 ? "-" : value.u.ToString("x8"))}");
            if (Environment.GetEnvironmentVariable("GSCVM_TRACE_STRING") is string ts && ts.Length > 0)
                events.Add($"  ref {ts} {inst.sl.RefData(Convert.ToUInt32(ts, 16)):x8}");
            // mtdigest: the first opcode reached with the null leaf damaged (the step before it damaged it).
            if (mtDigest && !nullReported && BitConverter.ToUInt32(mt.nodes, 0) != 0)
            {
                nullReported = true;
                events.Add($"null leaf {BitConverter.ToUInt32(mt.nodes, 0):x8} at {pos:x8}");
            }
            // A script loop with no wait never returns (retail has no loop guard either): the run stops loudly.
            if ((opsThisStep & 0x3ff) == 0)
                flushHook?.Invoke();
            if (++opsThisStep > OpBudget)
                throw new OpBudgetException(pos);
        };

        bool ok = true;
        int lineNo = 0;
        // The transcript is written as it grows (a hang leaves the steps before it on disk).
        using var transcript = new StreamWriter(transcriptPath);
        int written = 0;
        void Flush()
        {
            for (; written < events.Count; ++written)
                transcript.WriteLine(events[written]);
            transcript.Flush();
        }
        flushHook = Flush;
        var pending = new List<string>(File.ReadAllLines(scenarioPath));
        var expanded = new List<string>();
        for (int next = 0; next < pending.Count; ++next)
        {
            ++lineNo;
            string line = pending[next].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            string[] words = Words(line);
            if (words[0] == "execall")
            {
                // Every export of the script whose reachable code calls no builtin and no function pointer, directly
                // or through the script functions it calls (the linked bytecode: builtin calls are OP_CallBuiltin*),
                // with the given arguments; the expansion goes to <transcript>.scenario for the oracle.
                // -name excludes a function (one that loops without waiting on these arguments).
                var skip = words.Skip(2).Where(w => w.StartsWith('-')).Select(w => w[1..]).ToHashSet();
                string args = string.Join(' ', words.Skip(2).Where(w => !w.StartsWith('-')));
                pending.InsertRange(next + 1, PureExports(server, memory, words[1]).Where(f => !skip.Contains(f))
                    .Select(f => $"exec {words[1]} {f} {args}".TrimEnd()));
                continue;
            }
            expanded.Add(line);
            File.WriteAllLines(transcriptPath + ".scenario", expanded);
            events.Add("> " + line);
            opsThisStep = 0;
            try
            {
                switch (words[0])
                {
                    case "load":
                        GscMain.Scr_BeginLoadScripts(server, 1);
                        foreach (string script in words.Skip(1))
                            events.Add($"loaded {script} {GscMain.Scr_LoadScript(server, script)}");
                        GscMain.Scr_EndLoadScripts(server);
                        break;
                    case "exec":
                    {
                        uint handle = GscObjCompiler.Scr_GetFunctionHandle(server, words[1], words[2], out _, true);
                        events.Add($"handle {handle:x8}");
                        for (int i = words.Length - 1; i >= 3; --i)
                            PushArg(server, words[i]);
                        ushort thread = GscVm.Scr_ExecThread(server, handle, (uint)(words.Length - 3));
                        events.Add($"thread {thread}");
                        GscVm.Scr_FreeThread(server, thread);
                        break;
                    }
                    case "notify":
                        for (int i = words.Length - 1; i >= 2; --i)
                            PushArg(server, words[i]);
                        GscVm.Scr_NotifyLevel(server, Encoding.Latin1.GetBytes(words[1]));
                        break;
                    case "developer":
                        server.gScrVarPub.developer = words[1] != "0";
                        break;
                    case "frame":
                    {
                        int n = words.Length > 1 ? int.Parse(words[1], CultureInfo.InvariantCulture) : 1;
                        for (int i = 0; i < n; ++i)
                        {
                            host.ms += 50;
                            host.levelTime += 50;
                            GscVm.Scr_IncTime(server);
                            events.Add($"time {server.gScrVarPub.time}");
                        }
                        break;
                    }
                    case "mtdigest":
                        mtDigest = true;
                        break;
                    default:
                        throw new FormatException($"{scenarioPath}:{lineNo}: unknown step '{words[0]}'");
                }
                if (mtDigest)
                    events.Add("mt " + MtDigest(mt));
                Flush();
            }
            catch (OpBudgetException e)
            {
                events.Add($"budget {e.Pos:x8}");
                ok = false;
                break;
            }
            catch (GscComErrorException e)
            {
                events.Add($"Com_Error {e.Text.TrimEnd('\n')}");
                ok = false;
                break;
            }
            catch (GscTrapException e)
            {
                events.Add($"TRAP {e.Message}");
                ok = false;
                break;
            }
            catch (IndexOutOfRangeException e)
            {
                // The evaluation stack or a VM array overrun: retail writes past the array (undefined behaviour).
                events.Add($"OVERRUN {e.Message}");
                ok = false;
                break;
            }
        }
        Flush();
        int ops = events.Count(e => e.StartsWith("op ", StringComparison.Ordinal));
        Console.WriteLine($"{Path.GetFileName(scenarioPath)}: {ops} opcodes, {events.Count - ops} events -> {transcriptPath}");
        foreach (string e in events.Where(e => e.StartsWith("TRAP", StringComparison.Ordinal) || e.StartsWith("Com_Error", StringComparison.Ordinal)))
            Console.WriteLine("  " + e);
        return ok ? 0 : 1;
    }

    /// <summary>Opcodes one scenario step may run: a script loop with no wait never returns (retail has no loop
    /// guard either), so both sides stop the run at the same opcode (Tools/gsc_vm_oracle.py OP_BUDGET).</summary>
    const int OpBudget = 200000;

    sealed class OpBudgetException(uint pos) : Exception("opcode budget")
    {
        public readonly uint Pos = pos;
    }

    /// <summary>The memory tree's free-tree heads (t6mp gScrMemTreeGlob.head 02c22a80, 17 u16) and its null leaf
    /// nodes[0] (prev / next; also script string 0's RefString, so an unmatched release of string 0 shows here and later
    /// spins MT_AddMemoryNode, a retail defect) as hex: the allocation state both sides must share (`mtdigest`).</summary>
    static string MtDigest(GscMemoryTree mt) =>
        string.Concat(mt.head.Select(h => h.ToString("x4"))) + " null " + BitConverter.ToUInt32(mt.nodes, 0).ToString("x8");

    static string[] Words(string line)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"')
                quoted = !quoted;
            else if (c == ' ' && !quoted)
            {
                if (sb.Length > 0)
                    words.Add(sb.ToString());
                sb.Clear();
            }
            else
                sb.Append(c);
        }
        if (sb.Length > 0)
            words.Add(sb.ToString());
        return [.. words];
    }

    /// <summary>The exports of a loaded script that run without a builtin: the reachable linked bytecode of each (the
    /// jumps followed, a developer block skipped as VM_Execute skips it) and of every script function it calls or
    /// threads holds no OP_CallBuiltin / OP_CallBuiltinMethod and no call through a function pointer.</summary>
    static List<string> PureExports(GscInstance inst, GscScriptMemory memory, string script)
    {
        uint buffer = memory.ScriptParseTreeBuffer(memory.DB_FindXAssetHeader(script + ".gsc", false));
        XMemory m = memory.Memory;
        int len = (int)memory.U32(memory.DB_FindXAssetHeader(script + ".gsc", false) + (uint)L.ScriptParseTree.len);
        GscObj obj = GscObj.Parse(m.Span(buffer, len).ToArray());
        var verdict = new Dictionary<uint, bool>();
        bool Pure(uint entry)
        {
            if (verdict.TryGetValue(entry, out bool known))
                return known;
            verdict[entry] = true;   // a recursive call does not decide
            var seen = new HashSet<uint>();
            var work = new Stack<uint>();
            work.Push(entry);
            while (work.Count != 0)
            {
                for (uint pos = work.Pop(); seen.Add(pos);)
                {
                    byte op = m.U8(pos);
                    uint next = Operands(m, op, pos + 1);
                    if (op is GscOp.OP_CallBuiltin or GscOp.OP_CallBuiltinMethod or GscOp.OP_ScriptFunctionCallPointer
                        or GscOp.OP_ScriptMethodCallPointer or GscOp.OP_ScriptThreadCallPointer or GscOp.OP_ScriptMethodThreadCallPointer)
                        return verdict[entry] = false;
                    if (op is GscOp.OP_ScriptFunctionCall or GscOp.OP_ScriptMethodCall or GscOp.OP_ScriptThreadCall
                        or GscOp.OP_ScriptMethodThreadCall && !Pure(m.U32(next - 4)))
                        return verdict[entry] = false;
                    if (op is GscOp.OP_End or GscOp.OP_Return)
                        break;
                    if (op is >= GscOp.OP_JumpOnFalse and <= GscOp.OP_Jump or GscOp.OP_DevblockBegin)
                    {
                        uint target = (uint)(next + m.I16(next - 2));
                        if (op is GscOp.OP_Jump or GscOp.OP_DevblockBegin)
                        {
                            next = target;
                        }
                        else
                        {
                            work.Push(target);
                        }
                    }
                    if (op == GscOp.OP_Switch)
                    {
                        uint at = next - 4;
                        uint table = (uint)(m.I32(at) + (int)at + 7) & ~3u;
                        int caseCount = m.I32(table);
                        for (int k = 0; k < caseCount; ++k)
                        {
                            uint e = table + 4 + (uint)k * 8;
                            work.Push(e + 8 + m.U32(e + 4));
                        }
                        next = table + 4 + (uint)caseCount * 8;
                    }
                    pos = next;
                }
            }
            return true;
        }
        _ = inst;
        return [.. obj.Exports.Where(e => Pure(buffer + e.Address)).Select(e => e.Name)];
    }

    static void PushArg(GscInstance inst, string arg)
    {
        string value = arg[2..];
        switch (arg[..2])
        {
            case "i:":
                GscVm.Scr_AddInt(inst, int.Parse(value, CultureInfo.InvariantCulture));
                break;
            case "f:":
                GscVm.Scr_AddFloat(inst, float.Parse(value, CultureInfo.InvariantCulture));
                break;
            case "s:":
                GscVm.Scr_AddString(inst, Encoding.Latin1.GetBytes(value));
                break;
            case "v:":
            {
                float[] v = [.. value.Split(',').Select(c => float.Parse(c, CultureInfo.InvariantCulture))];
                GscVm.Scr_AddVector(inst, v);
                break;
            }
            case "o:" when value == "level":
                GscVm.Scr_AddObject(inst, inst.gScrVarPub.levelId);
                break;
            default:
                throw new FormatException($"argument '{arg}': expected i:, f:, s:, v:x,y,z or o:level");
        }
    }

    // ---- coverage ----

    // The operand bytes VM_Execute consumes after each opcode (GscVm.Execute.cs, the t6mp case bodies): a2 / a4 align
    // the position to 2 / 4 (the zone address), then the operand. 0x40 (OP_JumpBack) and 0x75 (OP_Nop) dispatch to the
    // loop itself in t6mp (no operand); bytes above 0x7b are skipped as one byte.
    static uint Operands(XMemory m, byte op, uint pos)
    {
        static uint A2(uint p) => (p + 1) & ~1u;
        static uint A4(uint p) => (p + 3) & ~3u;
        switch (op)
        {
            case GscOp.OP_GetByte:
            case GscOp.OP_GetNegByte:
            case GscOp.OP_RemoveLocalVariables:
            case GscOp.OP_EvalLocalVariableCached:
            case GscOp.OP_EvalLocalArrayRefCached:
            case GscOp.OP_SafeSetVariableFieldCached:
            case GscOp.OP_SafeSetWaittillVariableFieldCached:
            case GscOp.OP_EvalLocalVariableRefCached:
            case GscOp.OP_ScriptFunctionCallPointer:
            case GscOp.OP_ScriptMethodCallPointer:
            case GscOp.OP_ScriptThreadCallPointer:
            case GscOp.OP_ScriptMethodThreadCallPointer:
            case GscOp.OP_WaitTillMatch:
            case GscOp.OP_VectorConstant:
                return pos + 1;
            case GscOp.OP_GetUnsignedShort:
            case GscOp.OP_GetNegUnsignedShort:
            case GscOp.OP_GetString:
            case GscOp.OP_GetIString:
            case GscOp.OP_CreateLocalVariable:
            case GscOp.OP_EvalFieldVariable:
            case GscOp.OP_EvalFieldVariableRef:
            case GscOp.OP_ClearFieldVariable:
            case GscOp.OP_JumpOnFalse:
            case GscOp.OP_JumpOnTrue:
            case GscOp.OP_JumpOnFalseExpr:
            case GscOp.OP_JumpOnTrueExpr:
            case GscOp.OP_Jump:
            case GscOp.OP_DevblockBegin:
            case GscOp.OP_ThreadObject:
            case GscOp.OP_EvalLocalVariable:
            case GscOp.OP_EvalLocalVariableRef:
                return A2(pos) + 2;
            case GscOp.OP_GetInteger:
            case GscOp.OP_GetFloat:
            case GscOp.OP_GetAnimation:
            case GscOp.OP_GetFunction:
            case GscOp.OP_GetHash:
            case GscOp.OP_ProfileStart:
            case GscOp.OP_Switch:
                return A4(pos) + 4;
            case GscOp.OP_GetVector:
                return A4(pos) + 12;
            case GscOp.OP_SafeCreateLocalVariables:
            {
                uint count = m.U8(pos);
                ++pos;
                for (uint i = 0; i < count; ++i)
                    pos = A2(pos) + 2;
                return pos;
            }
            case GscOp.OP_CallBuiltin:
            case GscOp.OP_CallBuiltinMethod:
            case GscOp.OP_ScriptFunctionCall:
            case GscOp.OP_ScriptMethodCall:
            case GscOp.OP_ScriptThreadCall:
            case GscOp.OP_ScriptMethodThreadCall:
                return A4(pos + 1) + 4;
            case GscOp.OP_EndSwitch:
            {
                uint at = A4(pos);
                return at + 4 + (uint)m.I32(at) * 8;
            }
            case GscOp.OP_Object:
                return A4(A4(pos) + 4) + 4;
            default:
                return pos;
        }
    }

    static int Coverage(string install, string map)
    {
        using XAssetDatabase database = OpenDatabase(install, map, out T6ImageSource images);
        using T6ImageSource imagesScope = images;
        XMemory m = database.Memory;
        var counts = new long[256];
        int objects = 0, functions = 0, bad = 0;
        foreach (var (name, buffer, len) in ScriptObjects(database).OrderBy(o => o.name, StringComparer.Ordinal))
        {
            if (!name.EndsWith(".gsc", StringComparison.OrdinalIgnoreCase))
                continue;
            ++objects;
            GscObj obj = GscObj.Parse(m.Span(buffer, len).ToArray());
            uint csegEnd = obj.Header.CsegOffset + obj.Header.CsegSize;
            uint[] starts = [.. obj.Exports.Select(e => e.Address).Distinct().OrderBy(a => a)];
            for (int i = 0; i < starts.Length; ++i)
            {
                ++functions;
                uint end = buffer + (i + 1 < starts.Length ? starts[i + 1] : csegEnd);
                uint entry = buffer + starts[i];
                // The instructions reachable from the entry: End / Return stop a path, Jump goes to its target only,
                // the conditional jumps and OP_DevblockBegin (the developer code it skips is compiled code too) go on
                // both ways, OP_Switch to every case of its table (at its OP_EndSwitch) and past the table.
                var starts2 = new SortedDictionary<uint, uint>();
                var work = new Stack<uint>();
                work.Push(entry);
                while (work.Count != 0)
                {
                    uint pos = work.Pop();
                    while (true)
                    {
                        if (pos < entry || pos >= end)
                        {
                            ++bad;
                            Console.WriteLine($"FAIL {name}: the function at +{starts[i]:x} reaches +{pos - buffer:x}, outside it");
                            break;
                        }
                        if (starts2.ContainsKey(pos))
                            break;
                        byte op = m.U8(pos);
                        uint next = Operands(m, op, pos + 1);
                        starts2[pos] = next;
                        ++counts[op];
                        if (op is GscOp.OP_End or GscOp.OP_Return)
                            break;
                        if (op is >= GscOp.OP_JumpOnFalse and <= GscOp.OP_Jump or GscOp.OP_DevblockBegin)
                        {
                            work.Push((uint)(next + m.I16(next - 2)));
                            if (op == GscOp.OP_Jump)
                                break;
                        }
                        if (op == GscOp.OP_Switch)
                        {
                            uint at = next - 4;
                            uint table = (uint)(m.I32(at) + (int)at + 7) & ~3u;
                            int caseCount = m.I32(table);
                            for (int k = 0; k < caseCount; ++k)
                            {
                                uint e = table + 4 + (uint)k * 8;
                                work.Push(e + 8 + m.U32(e + 4));
                            }
                            next = table + 4 + (uint)caseCount * 8;
                        }
                        pos = next;
                    }
                }
                // No instruction overlaps another.
                uint last = 0;
                foreach (var (at, next) in starts2)
                {
                    if (at < last)
                    {
                        ++bad;
                        Console.WriteLine($"FAIL {name}: the function at +{starts[i]:x} has overlapping instructions at +{at - buffer:x}");
                    }
                    last = next;
                }
            }
        }
        Console.WriteLine($"{objects} server objects, {functions} functions decoded");
        var line = new StringBuilder();
        for (int op = 0; op < 256; ++op)
        {
            if (counts[op] == 0)
                continue;
            string opName = op < GscOp.Names.Length ? GscOp.Names[op] : $"0x{op:x2}";
            line.Append($" {opName}={counts[op]}");
        }
        Console.WriteLine("opcodes:" + line);
        long above = counts.Skip(0x7c).Sum();
        Console.WriteLine($"opcode bytes above 0x7b (skipped by VM_Execute): {above}");
        int unseen = Enumerable.Range(0, 0x7c).Count(op => counts[op] == 0);
        Console.WriteLine($"dispatched opcodes never met in the server objects: {unseen} " +
            $"({string.Join(", ", Enumerable.Range(0, 0x7c).Where(op => counts[op] == 0).Select(op => GscOp.Names[op]))})");
        Console.WriteLine(bad == 0 ? "gsc-vm coverage: every reachable instruction decodes inside its function, none overlapping" : $"gsc-vm coverage: {bad} function(s) failed");
        return bad == 0 ? 0 : 1;
    }
}
