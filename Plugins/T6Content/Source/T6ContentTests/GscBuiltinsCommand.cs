using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using static T6.Content.Gsc.VarType;

/// <summary>
/// T6ContentTests gsc-builtins: GSC VM lane E (Docs/T6GscVmContract.md, "Builtin interface") against t6mp itself.
///   gsc-builtins &lt;install&gt; [--verbose] [--dump-tables=&lt;path&gt;]
///       Runs every case of GscBuiltinsOracle.g.cs (Tools/gsc_builtins_oracle.py --emit-cs: t6mp's own handlers in
///       unicorn) through the registered C# transcription: the parameters are pushed as the VM pushes a builtin call's
///       (parameter 0 on top, outparamcount = the count), the handler runs, and the value it pushed (or the script error
///       it raised) is printed in the oracle's format and compared. Handlers whose retail body runs x87
///       transcendentals (fsin / fcos / fsincos / fpatan / fyl2x, the CRT's asinf / acosf / pow) may differ by one ulp
///       (unicorn computes those with the host's libm, the port with .NET's): counted apart, not failures. Cases whose
///       handler is not registered yet are listed as not ported.
/// </summary>
internal static class GscBuiltinsCommand
{
    static readonly HashSet<string> s_x87Transcendental = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "asin", "acos", "atan", "pow", "log",
    };

    sealed class Host(T6.Content.Ui.T6UiAssets assets) : IGscHost
    {
        readonly T6.Content.Ui.T6StringTable?[] coreAssets_ = new T6.Content.Ui.T6StringTable?[17];
        public T6.Content.Ui.T6StringTable StringTable_GetAsset(string name) => assets.GetStringTable(name);
        // The game module's Scr_ConstructMessageString (00475cb0) needs player entities and the loc_warnings dvars; this
        // headless host answers the istring and string arms (the loc dvars are unset, as in the oracle): an istring is
        // validated (00847ca0) and joined with 0x14, a string is checked for the escape characters 0x14..0x16 and
        // prefixed with 0x15 when non-empty; 0x14..0x16 in copied text become '.'. A player entity is a loud trap.
        public string Scr_ConstructMessageString(int first, int last, string errorContext, uint stringLimit)
        {
            GscInstance inst = Instance ?? throw new GscTrapException(0x00475cb0, "test host without an instance");
            var result = new List<byte>();
            for (int index = first; index <= last; ++index)
            {
                uint parm = (uint)index;
                int type = GscVm.Scr_GetType(inst, parm);
                byte[] text;
                bool prefix15;
                if (type == VAR_ISTRING)
                {
                    text = GscVm.Scr_GetIString(inst, parm).ToArray();
                    if (text.Length > 1)
                    {
                        foreach (byte c in text)
                        {
                            bool alnum = c < 0x80 && char.IsAsciiLetterOrDigit((char)c);
                            if (!alnum && c != '_')
                                GscVm.Scr_ParamError(inst, parm, "Illegal localized string reference: " +
                                    Encoding.Latin1.GetString(text) + " must contain only alpha-numeric characters and underscores");
                        }
                    }
                    prefix15 = false;
                }
                else if (type == VAR_POINTER)
                {
                    throw new GscTrapException(0x00475d6a, "Scr_ConstructMessageString: a player entity needs the game module");
                }
                else
                {
                    text = GscVm.Scr_GetString(inst, parm).ToArray();
                    // The escape check stops at the first letter (the loc_warnings dvars are unset: nothing else happens).
                    foreach (byte c in text)
                    {
                        if (c is 0x14 or 0x15 or 0x16)
                            GscVm.Scr_ParamError(inst, parm, $"bad escape character ({(int)(sbyte)c}) present in string");
                        if (c < 0x80 && char.IsAsciiLetter((char)c))
                            break;
                    }
                    prefix15 = true;
                }
                if ((uint)(result.Count + text.Length + 1) >= stringLimit)
                    GscVm.Scr_ParamError(inst, parm, $"{errorContext} is too long. Max length is {stringLimit}\n");
                if (prefix15)
                {
                    if (text.Length != 0)
                        result.Add(0x15);
                }
                else if (result.Count != 0)
                {
                    result.Add(0x14);
                }
                foreach (byte c in text)
                    result.Add(c is 0x14 or 0x15 or 0x16 ? (byte)0x2e : c);
            }
            return Encoding.Latin1.GetString(result.ToArray());
        }
        public GscInstance? Instance;
        public T6.Content.Ui.T6StringTable BG_GetCoreAsset(int index) =>
            coreAssets_[index] ??= assets.GetStringTable(BgUnlockables.s_coreAssetNames[index]);
        public int Sys_Milliseconds() => 0;
        public uint timeGetTime() => 0;
        public int levelTime { get; set; }
        public bool com_sv_running => true;
        public bool Demo_IsPlaying() => false;
        public void Com_PrintMessage(int channel, string text, int type) { }
        public string XAnimGetAnimName(uint anims, int index) =>
            throw new GscTrapException(0x004d1120, "XAnimGetAnimName: no animation lane in a headless run");
        public int primaryLocalClient => 0;
        public uint sSessionModeState { get; set; }
        public uint sGameModeState { get; set; }
        public ComGametypeSettings GametypeSettings =>
            throw new GscTrapException(0x0061dae0, "gametype settings: no gametype_settings.ddl in a headless run");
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

    public static int Run(string[] args)
    {
        bool verbose = args.Contains("--verbose");
        string[] positional = [.. args.Where(a => !a.StartsWith("--", StringComparison.Ordinal))];
        if (positional.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests gsc-builtins <install> [--verbose] [--dump-tables=<path>]");
            return 2;
        }
        string install = positional[0];
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();

        var mt = new GscMemoryTree();
        mt.MT_Init();
        var sl = new GscStringList(mt);
        sl.SL_Init();
        var consts = new GscScrConst();
        GscConsts.GScr_LoadConsts(sl, consts);
        var memory = new GscScriptMemory(database, null);
        var inst = new GscInstance(ScriptInstance.SCRIPTINSTANCE_SERVER, sl);
        GscVariable.Scr_InitVariables(inst);
        inst.scriptMemory = memory;
        inst.canonicalStrings = new GscCanonicalStrings();
        inst.scr_const = consts;
        inst.com_sv_running = () => true;
        var host = new Host(new T6.Content.Ui.T6UiAssets(database, images));
        host.Instance = inst;
        GscVm.Attach(inst, host);
        GscVm.Scr_InitSystem(inst);
        // A builtin called outside a running thread: debugCode makes Scr_ErrorInternal longjmp (throw) back here, as it
        // does for the debugger's evaluations, so an error case reports its message.
        inst.gScrVmPub.debugCode = true;
        GscBuiltinsCommon.Register();
        CheckProductSessionLinking(inst, sl, host);
        CheckClientStructLifecycle(inst, sl);
        GscClientMathTests.Run(inst, sl);
        GscClientStartupBuiltinTests.Run(inst, sl);
        GscClientSurfaceBuiltinTests.Run(inst, sl);

        // --dump-tables=<path>: the string tables the oracle's tablelookup cases read, as this install's zones load
        // them (StringTable_GetAsset_FastFile by name: a missing name is the default stub), for
        // Tools/gsc_builtins_oracle.py --tables to place in t6mp's memory. Nothing else runs.
        string? dumpTables = args.FirstOrDefault(a => a.StartsWith("--dump-tables=", StringComparison.Ordinal))?["--dump-tables=".Length..];
        if (dumpTables != null)
        {
            DumpTables(database, host, dumpTables);
            return 0;
        }

        var handlers = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (GscBuiltinDef[] table in new[] { GscBuiltins.common_functions, GscBuiltins.functions })
        {
            foreach (GscBuiltinDef def in table)
                handlers.TryAdd(def.ActionString, def.ActionFunc);
        }

        int exact = 0, ulp = 0, hardware = 0, failures = 0;
        var notPorted = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, caseArgs, state, expected) in GscBuiltinsOracle.Cases)
        {
            uint handler = handlers[name];
            if (!GscNatives.IsRegistered(handler, method: false))
            {
                notPorted[name] = notPorted.GetValueOrDefault(name) + 1;
                continue;
            }
            SetEngineState(host, state);
            string actual = RunCase(inst, handler, caseArgs);
            if (s_dvarBuiltins.Contains(name))
                actual += " dvar:" + DvarState(host.Dvars, caseArgs[0][1..]);
            string line = $"{name}({string.Join(", ", caseArgs)}){(state.Length != 0 ? $" [{state}]" : "")}";
            if (actual == expected)
            {
                ++exact;
                if (verbose)
                    Console.WriteLine($"ok   {line} -> {actual}");
            }
            else if (name == "log" && UnicornFyl2xArtifact(caseArgs[0], actual, expected))
            {
                ++hardware;
                Console.WriteLine($"x87  {line} -> {actual} (unicorn {expected}: its fyl2x returns the operand for x <= 0)");
            }
            else if (name == "tan" && actual == "float:ffc00000" && TanOutOfRange(caseArgs[0]))
            {
                ++hardware;
                Console.WriteLine($"x87  {line} -> {actual} (unicorn {expected}: fsincos out of range leaves the stack below it empty; the silicon's fstp of it stores the indefinite NaN)");
            }
            else if (s_x87Transcendental.Contains(name) && WithinOneUlp(actual, expected))
            {
                ++ulp;
                Console.WriteLine($"ulp  {line} -> {actual} (t6mp {expected})");
            }
            else
            {
                ++failures;
                Console.WriteLine($"FAIL {line} -> {actual} (t6mp {expected})");
            }
        }
        Console.WriteLine($"{GscBuiltinsOracle.Cases.Length} oracle cases (t6mp sha1 {GscBuiltinsOracle.Sha1}): {exact} exact, " +
            $"{ulp} within one ulp (x87 transcendentals), {hardware} x87 edge cases unicorn cannot model, {failures} failed, " +
            $"{notPorted.Values.Sum()} not ported ({string.Join(", ", notPorted.Keys)})");
        Console.WriteLine(failures == 0 ? "gsc-builtins checks passed" : $"{failures} gsc-builtins check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    // The tables --dump-tables writes: every core asset, the tables the MP scripts look up by name, and a name no zone
    // defines (the default stub).
    static readonly string[] s_dumpTableNames =
    [
        .. BgUnlockables.s_coreAssetNames, "mp/mapsTable.csv", "mp/rankTable.csv", "mp/attachmentTable.csv",
        "mp/lanee_missing.csv",
    ];

    // One JSON object per name: {"columns", "rows", "cells": [[text or null, hash], ...] (row-major), "cellIndex"}.
    static void DumpTables(XAssetDatabase database, Host host, string path)
    {
        XMemory memory = database.Memory;
        var json = new StringBuilder("{\n");
        for (int t = 0; t < s_dumpTableNames.Length; ++t)
        {
            string name = s_dumpTableNames[t];
            uint header = host.StringTable_GetAsset(name).Header;
            int columns = memory.I32(header + 4), rows = memory.I32(header + 8);
            uint values = memory.U32(header + 12), cellIndex = memory.U32(header + 16);
            var cells = new List<string>();
            for (int i = 0; i < rows * columns; ++i)
            {
                uint text = memory.U32(values + (uint)i * 8);
                int hash = memory.I32(values + (uint)i * 8 + 4);
                cells.Add($"[{(text == 0 ? "null" : JsonString(memory.CString(text)))}, {hash}]");
            }
            var index = new List<string>();
            for (int i = 0; i < rows * columns; ++i)
                index.Add(memory.I16(cellIndex + (uint)i * 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
            json.Append($"  {JsonString(name)}: {{\"columns\": {columns}, \"rows\": {rows}, \"cells\": [{string.Join(", ", cells)}], " +
                $"\"cellIndex\": [{string.Join(", ", index)}]}}{(t + 1 < s_dumpTableNames.Length ? "," : "")}\n");
        }
        json.Append("}\n");
        File.WriteAllText(path, json.ToString());
        Console.WriteLine($"wrote {s_dumpTableNames.Length} string tables to {path}");
    }

    static string JsonString(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s)
            b.Append(c is '"' or '\\' ? "\\" + c : c < 0x20 || c > 0x7e ? $"\\u{(int)c:x4}" : c.ToString());
        return b.Append('"').ToString();
    }

    static void CheckClientStructLifecycle(GscInstance server, GscStringList strings)
    {
        var client = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, strings);
        GscVariable.Scr_InitVariables(client);
        client.scriptMemory = server.scriptMemory;
        GscVm.Attach(client, server.host!);
        GscVm.Scr_InitSystem(client);
        int baseline = client.gScrVmPub.top;
        var serverObjects = server.gScrVarGlob.objectVariableValue.ToArray();
        int serverTop = server.gScrVmPub.top;
        for (int n = 0; n < 64; ++n)
        {
            GscNatives.Function(0x004c6930)(client);
            var value = client.vmValues[client.gScrVmPub.top];
            if (client.gScrVmPub.inparamcount != 1 || value.type != VAR_POINTER
                || (client.gScrVarGlob.objectVariableValue[value.u].w & VAR_MASK) != VAR_OBJECT
                || client.gScrVarGlob.objectVariableValue[value.u].u_f_prev != 0)
                throw new InvalidOperationException("Client spawnstruct failed its allocation/stack-reference transaction.");
            // Passing the result to the next call releases the VM's last ref.
            client.gScrVmPub.outparamcount = client.gScrVmPub.inparamcount;
            client.gScrVmPub.inparamcount = 0;
            GscVm.Scr_ClearOutParams(client);
            if (client.gScrVmPub.top != baseline)
                throw new InvalidOperationException("Client spawnstruct stack did not retire.");
        }
        if (server.gScrVmPub.top != serverTop || !serverObjects.SequenceEqual(server.gScrVarGlob.objectVariableValue))
            throw new InvalidOperationException("Client spawnstruct mutated the server VM or object pool.");
        Console.WriteLine("ok   client spawnstruct: 64 allocation/stack-release transactions; server pool untouched");
    }

    static readonly HashSet<string> s_dvarBuiltins = new(StringComparer.Ordinal) { "setdvar", "setdvarint", "makedvarserverinfo" };

    // Real import linking followed by calling the linked native address, with no
    // global resolver mode. Product authority is consumed when the object links.
    static void CheckProductSessionLinking(GscInstance original, GscStringList strings, Host host)
    {
        const uint region = 0xf0300000;
        GscScriptMemory memory = original.scriptMemory!;
        uint savedSession = host.sSessionModeState;
        int originalTop = original.gScrVmPub.top;
        var originalObjects = original.gScrVarGlob.objectVariableValue.ToArray();
        memory.Memory.Map(region, 0x8000, "product session builtin link tests");
        var linked = new List<(GscInstance instance, uint site, int expected, string name)>();
        int objects = 0;
        try
        {
            foreach (bool zombies in new[] { true, false, true, false })
            foreach (ScriptInstance which in new[] { ScriptInstance.SCRIPTINSTANCE_SERVER, ScriptInstance.SCRIPTINSTANCE_CLIENT })
            {
                bool client = which == ScriptInstance.SCRIPTINSTANCE_CLIENT;
                host.sSessionModeState = zombies ? 0x10u : 0u;
                var instance = new GscInstance(which, strings);
                GscVariable.Scr_InitVariables(instance);
                instance.scriptMemory = memory;
                instance.canonicalStrings = new GscCanonicalStrings();
                GscVm.Attach(instance, host);
                GscVm.Scr_InitSystem(instance);
                string[] names = client
                    ? ["sessionmodeiszombiesgame", "isps3", "isxenon", "ispc"]
                    : ["sessionmodeiszombiesgame", "is_ps3", "is_xenon", "is_pc", "ismp"];
                uint obj = region + (uint)objects++ * 0x1000;
                GscObj.Magic.CopyTo(memory.Memory.Span(obj, 8));
                memory.W32(obj + GSC_OBJ.imports_offset, 0x40);
                memory.W16(obj + GSC_OBJ.imports_count, (ushort)(names.Length * 2));
                memory.W32(obj + GSC_OBJ.cseg_offset, 0x200);
                memory.W32(obj + GSC_OBJ.cseg_size, 0x100);
                memory.W16(obj + GSC_OBJ.name, 0x1e0);
                Encoding.Latin1.GetBytes(client ? "product_session.csc\0" : "product_session.gsc\0")
                    .CopyTo(memory.Memory.Span(obj + 0x1e0, 20));
                uint text = 0x100;
                for (int n = 0; n < names.Length; ++n)
                {
                    string name = names[n];
                    byte[] bytes = Encoding.Latin1.GetBytes(name + "\0");
                    bytes.CopyTo(memory.Memory.Span(obj + text, bytes.Length));
                    int type = -1, min = -1, max = -1;
                    string lookup = name;
                    uint expectedAddress = client
                        ? GscBuiltins.CScr_GetFunction(instance, ref lookup, ref type, ref min, ref max)
                        : GscBuiltins.Scr_GetFunction(instance, ref lookup, ref type, ref min, ref max);
                    if (type != 0 || min != 0 || max != 0)
                        throw new InvalidOperationException($"Product lookup changed {name} argument/type metadata.");
                    if (n == 0 && expectedAddress != (zombies ? (client ? 0x007c1060u : 0x0083bd30u)
                            : (client ? 0x007c0fa0u : 0x0083dbc0u)))
                        throw new InvalidOperationException("Product lookup did not select the authenticated retail handler.");
                    for (int kind = 0; kind < 2; ++kind)
                    {
                        uint import = obj + 0x40 + (uint)(n * 2 + kind) * 12;
                        uint site = 0x200 + (uint)(n * 2 + kind) * 8;
                        memory.W16(import + GSC_OBJ.import_name, (ushort)text);
                        memory.W16(import + GSC_OBJ.import_name_space, 0x1df); // empty string
                        memory.W16(import + GSC_OBJ.import_num_address, 1);
                        memory.W8(import + GSC_OBJ.import_flags, (byte)(kind == 0 ? 2 : 1));
                        memory.W32(import + GSC_OBJ.IMPORT_SIZE, site);
                        int expected = n == 0 ? (zombies ? 1 : 0) : n >= 3 ? 1 : 0;
                        linked.Add((instance, obj + site, expected, name));
                    }
                    text += (uint)bytes.Length;
                }
                if (GscObjCompiler.GscObjLink(instance, obj) != 0)
                    throw new InvalidOperationException("Product session test object did not link.");
                foreach (var binding in linked.Where(b => b.instance == instance))
                {
                    string name = binding.name;
                    int type = 0, min = 0, max = 0;
                    uint expectedAddress = client
                        ? GscBuiltins.CScr_GetFunction(instance, ref name, ref type, ref min, ref max)
                        : GscBuiltins.Scr_GetFunction(instance, ref name, ref type, ref min, ref max);
                    if (memory.U32(binding.site + 4) != expectedAddress)
                        throw new InvalidOperationException($"Linked product import {name} has the wrong handler.");
                }
            }
            // Change the authority after every binding exists, and call every
            // MP/ZM server/client binding under both states. Retail bodies stay constant.
            foreach (uint state in new[] { 0u, 0x10u })
            {
                host.sSessionModeState = state;
                foreach (var (instance, site, expected, name) in linked)
                {
                    int baseline = instance.gScrVmPub.top;
                    GscNatives.Function(memory.U32(site + 4))(instance);
                    VariableValue result = instance.vmValues[instance.gScrVmPub.top];
                    if (instance.gScrVmPub.top != baseline + 1 || result.type != VAR_INTEGER || result.u != (uint)expected)
                        throw new InvalidOperationException($"Linked product {instance.inst} {name} returned the wrong constant.");
                    instance.gScrVmPub.outparamcount = instance.gScrVmPub.inparamcount;
                    instance.gScrVmPub.inparamcount = 0;
                    GscVm.Scr_ClearOutParams(instance);
                    if (instance.gScrVmPub.top != baseline)
                        throw new InvalidOperationException("Product builtin left a VM stack entry.");
                }
            }
            string query = "sessionmodeiszombiesgame";
            int t = -1, lo = -1, hi = -1;
            if (GscBuiltins.Scr_GetFunction(ref query, ref t, ref lo, ref hi) != 0x0083dbc0
                || GscBuiltins.CScr_GetFunction(ref query, ref t, ref lo, ref hi) != 0x007c0fa0)
                throw new InvalidOperationException("Default builtin catalogs lost MP semantics.");
            var unhosted = new GscInstance(ScriptInstance.SCRIPTINSTANCE_SERVER, strings);
            if (GscBuiltins.Scr_GetFunction(unhosted, ref query, ref t, ref lo, ref hi) != 0x0083dbc0)
                throw new InvalidOperationException("An unhosted resolver must retain the default MP catalog.");
            if (original.gScrVmPub.top != originalTop || !originalObjects.SequenceEqual(original.gScrVarGlob.objectVariableValue))
                throw new InvalidOperationException("Product link/call tests changed the existing server VM.");
            Console.WriteLine($"ok   product session linking: {objects} alternating MP/ZM objects, {linked.Count} call/reference imports, {linked.Count * 2} constant dispatches; platform and VM isolation preserved");
        }
        finally
        {
            host.sSessionModeState = savedSession;
            memory.Memory.Unmap(region);
        }
    }

    // The case's engine state ("session=<n>;gamemode=<n>", empty: both 0), as the oracle writes 02562ac4 / 02560890.
    static void SetEngineState(Host host, string state)
    {
        host.sSessionModeState = 0;
        host.sGameModeState = 0;
        foreach (string part in state.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = part.Split('=');
            uint value = uint.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture);
            if (kv[0] == "session")
                host.sSessionModeState = value;
            else
                host.sGameModeState = value;
        }
    }

    // The named dvar after a dvar case, in the oracle's form: none, or flags, type and Dvar_GetVariantString.
    static string DvarState(Dvars dvars, string name)
    {
        Dvar? dvar = dvars.Dvar_FindVar(Encoding.Latin1.GetBytes(name));
        if (dvar == null)
            return "none";
        return $"flags={dvar.Flags:x},type={(int)dvar.Type},value={Encoding.Latin1.GetString(Dvars.Dvar_GetVariantString(dvar))}";
    }

    static string RunCase(GscInstance inst, uint handler, string[] caseArgs)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int bottom = vm.top;
        var values = caseArgs.Select(a => MakeValue(inst, a)).ToArray();
        uint[] arrays = [.. caseArgs.Zip(values).Where(p => p.First[0] == 'a').Select(p => p.Second.u)];
        // Parameter 0 on top: push the last parameter first.
        for (int i = values.Length - 1; i >= 0; --i)
            inst.vmValues[++vm.top] = values[i];
        vm.outparamcount = (uint)values.Length;
        vm.inparamcount = 0;
        string result;
        try
        {
            GscNatives.Function(handler)(inst);
            if (vm.inparamcount != 1)
            {
                result = "none";
            }
            else
            {
                VariableValue v = inst.vmValues[vm.top];
                result = Format(inst, v);
            }
        }
        catch (GscScriptErrorException)
        {
            result = "error:" + (inst.gScrVarPub.error_message ?? "");
        }
        // The array parameters as the handler left them (the in-place builtins push nothing).
        if (arrays.Length != 0)
            result += " after:" + string.Join(',', arrays.Select(id => FormatObject(inst, id)));
        // Back to the empty stack: the parameters still out, then whatever the handler pushed.
        if (vm.outparamcount != 0)
            GscVm.Scr_ClearOutParams(inst);
        while (vm.top > bottom)
        {
            GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
            --vm.top;
        }
        vm.inparamcount = 0;
        inst.gScrVarPub.error_message = null;
        inst.gScrVarPub.error_index = 0;
        vm.terminal_error = false;
        return result;
    }

    static VariableValue MakeValue(GscInstance inst, string token)
    {
        switch (token[0])
        {
            case 'f':
                return new VariableValue(VAR_FLOAT, Convert.ToUInt32(token[1..], 16));
            case 'i':
                return new VariableValue(VAR_INTEGER, unchecked((uint)int.Parse(token[1..], System.Globalization.CultureInfo.InvariantCulture)));
            case 's':
            {
                byte[] text = [.. Encoding.Latin1.GetBytes(token[1..]), 0];
                return new VariableValue(VAR_STRING, inst.sl.SL_GetString(text, 0, 0xe));
            }
            case 'v':
            {
                uint[] bits = [.. token[1..].Split(',').Select(b => Convert.ToUInt32(b, 16))];
                uint address = GscVariable.Scr_AllocVector(inst, BitConverter.UInt32BitsToSingle(bits[0]),
                    BitConverter.UInt32BitsToSingle(bits[1]), BitConverter.UInt32BitsToSingle(bits[2]));
                return new VariableValue(VAR_VECTOR, address);
            }
            case 'j':
            {
                byte[] text = [.. Encoding.Latin1.GetBytes(token[1..]), 0];
                return new VariableValue(VAR_ISTRING, inst.sl.SL_GetString(text, 0, 0xe));
            }
            case 'u':
                return new VariableValue(VAR_UNDEFINED, 0);
            case 'a':
                return MakeArray(inst, token[1..]);
            default:
                throw new InvalidDataException($"oracle argument '{token}'");
        }
    }

    // An array parameter built the way the oracle builds it in t6mp: Scr_MakeArray, then per element Scr_AddValue and
    // Scr_AddArray (or Scr_AddArrayStringIndexed for "@key=" elements); the pointer left on top becomes the parameter,
    // with one more reference so it outlives the handler clearing its parameters.
    static VariableValue MakeArray(GscInstance inst, string elements)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        GscVm.Scr_MakeArray(inst);
        foreach (string element in elements.Length == 0 ? [] : elements.Split('|'))
        {
            string token = element;
            string? key = null;
            if (element[0] == '@')
            {
                int equals = element.IndexOf('=');
                key = element[1..equals];
                token = element[(equals + 1)..];
            }
            GscVm.Scr_AddValue(inst, MakeValue(inst, token));
            if (key == null)
                GscVm.Scr_AddArray(inst);
            else
                GscVm.Scr_AddArrayStringIndexed(inst, inst.sl.SL_GetString([.. Encoding.Latin1.GetBytes(key), 0], 0, 0xe));
        }
        VariableValue array = inst.vmValues[vm.top--];
        vm.inparamcount = 0;
        GscVariable.AddRefToObject(inst, array.u);
        return array;
    }

    static string Format(GscInstance inst, VariableValue v)
    {
        switch (v.type)
        {
            case VAR_FLOAT:
                return $"float:{v.u:x8}";
            case VAR_INTEGER:
                return $"int:{unchecked((int)v.u)}";
            case VAR_STRING:
                return "string:" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(v.u));
            case VAR_ISTRING:
                return "istring:" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(v.u));
            case VAR_VECTOR:
            {
                Span<byte> bytes = inst.sl.mt.nodes.AsSpan((int)(v.u - GscVariable.MT_BUFFER_ADDRESS), 12);
                return $"vector:{BinaryPrimitives.ReadUInt32LittleEndian(bytes):x8},{BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]):x8},{BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]):x8}";
            }
            case VAR_POINTER:
                return FormatObject(inst, v.u);
            case VAR_UNDEFINED:
                return "undefined";   // its u is stale stack memory (Scr_AddUndefined writes the type)
            default:
                return $"type{v.type}:{v.u:x8}";
        }
    }

    // An object result in the oracle's form: an array as array:[key=value;...] in sibling order, else object<type>.
    static string FormatObject(GscInstance inst, uint id)
    {
        scrVarGlob_t g = inst.gScrVarGlob;
        uint kind = g.objectVariableValue[id].w & 0x7f;
        if (kind != VAR_ARRAY)
            return $"object{kind}";
        var parts = new List<string>();
        uint index = g.objectVariableChildren[id].firstChild;
        while (index != 0)
        {
            ChildVariableValue child = g.childVariableValue[index];
            uint name = child.name;
            string key = name < 0x10000 ? "s" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(name))
                : name < 0x18000 ? $"o{name - 0x10000}" : $"i{(int)(name - 0x800000)}";
            parts.Add($"{key}={Format(inst, new VariableValue(child.type, child.u))}");
            index = child.nextSibling;
        }
        return $"array:[{string.Join(';', parts)}]";
    }

    // log of a non-positive number: fyl2x(ln 2, x) on the silicon gives -inf for +-0 (divide-by-zero, masked) and the real
    // indefinite NaN (0xffc00000) for x < 0 (invalid, masked) — the Intel SDM's fyl2x table; unicorn's softfloat model
    // returns the operand instead. The port's Math.Log gives the silicon's answers.
    static bool UnicornFyl2xArtifact(string arg, string actual, string expected)
    {
        double x = arg[0] == 'f' ? BitConverter.UInt32BitsToSingle(Convert.ToUInt32(arg[1..], 16))
            : int.Parse(arg[1..], System.Globalization.CultureInfo.InvariantCulture);
        if (x > 0.0 || double.IsNaN(x))
            return false;
        string silicon = x == 0.0 ? "float:ff800000" : "float:ffc00000";
        return actual == silicon && expected == $"float:{(arg[0] == 'f' ? arg[1..] : BitConverter.SingleToUInt32Bits((float)x).ToString("x8"))}";
    }

    static bool TanOutOfRange(string arg)
    {
        double x = arg[0] == 'f' ? BitConverter.UInt32BitsToSingle(Convert.ToUInt32(arg[1..], 16))
            : int.Parse(arg[1..], System.Globalization.CultureInfo.InvariantCulture);
        return Math.Abs((float)(x * 0.0174532924f)) >= 9223372036854775808.0;
    }

    // Two "float:" results whose bit patterns are adjacent (same sign) count as one ulp apart.
    static bool WithinOneUlp(string actual, string expected)
    {
        if (!actual.StartsWith("float:", StringComparison.Ordinal) || !expected.StartsWith("float:", StringComparison.Ordinal))
            return false;
        uint a = Convert.ToUInt32(actual[6..], 16), e = Convert.ToUInt32(expected[6..], 16);
        if ((a ^ e) >> 31 != 0)
            return false;
        return Math.Abs((long)a - e) <= 1;
    }
}
