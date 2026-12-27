using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using T6.Content.Gsc;

/// <summary>
/// T6ContentTests gsc-vars: GSC VM lane B (Docs/T6GscVmContract.md, variables) against t6mp itself.
/// Tools/gsc_vars_oracle.py runs t6mp's own variable code (Scr_InitVariables, the allocators, the bucket lookups,
/// SetVariableValue / RemoveVariable / RemoveRefToObject, arrays with their copy-on-write, entities, the operators and
/// casts) over a fixed LCG workload in unicorn; this command runs the same workload through the C# port and compares the
/// transcript (one line per step: results, script errors, key orders) and the sha1s of the retail pools, the memory
/// tree and the string hash table every 50 steps.
///   gsc-vars [--steps N] [--dump]      the port's transcript against the pinned digest
///   gsc-vars --oracle [python]         run the oracle too and diff line by line
/// </summary>
internal static class GscVarsCommand
{
    // python Tools/gsc_vars_oracle.py (t6mp.exe, 3000 steps, 2026-09-26): line count and sha1 of the transcript.
    const int GoldenSteps = 3000;
    const int GoldenLines = 3062;
    const string GoldenSha1 = "c9a9825173a0beec5ec949d2a62f6c8c01c634b1";

    public static int Run(string[] args)
    {
        int steps = GoldenSteps;
        bool dump = false;
        string? oracle = null;
        for (int i = 0; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--steps":
                    steps = int.Parse(args[++i]);
                    break;
                case "--dump":
                    dump = true;
                    break;
                case "--oracle":
                    oracle = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "python";
                    break;
                default:
                    Console.Error.WriteLine("usage: T6ContentTests gsc-vars [--steps N] [--dump] [--oracle [python]]");
                    return 2;
            }
        }
        List<string> transcript = Transcript(steps);
        if (dump)
            foreach (string line in transcript)
                Console.WriteLine(line);
        string text = string.Join('\n', transcript) + "\n";
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(Encoding.Latin1.GetBytes(text)));
        Console.WriteLine($"port:   {transcript.Count} lines, sha1 {sha1}");
        Console.WriteLine($"        {transcript[^1]}");
        int failures = 0;
        if (oracle != null)
        {
            string[] reference = RunOracle(oracle, steps);
            int n = Math.Min(reference.Length, transcript.Count);
            int first = -1;
            for (int i = 0; i < n && first < 0; ++i)
            {
                if (reference[i] != transcript[i])
                    first = i;
            }
            if (first < 0 && reference.Length != transcript.Count)
                first = n;
            if (first >= 0)
            {
                ++failures;
                Console.WriteLine($"FAIL first difference at line {first + 1}:");
                for (int i = Math.Max(0, first - 3); i <= first; ++i)
                {
                    Console.WriteLine($"  t6mp: {(i < reference.Length ? reference[i] : "<end>")}");
                    Console.WriteLine($"  port: {(i < transcript.Count ? transcript[i] : "<end>")}");
                }
            }
            else
                Console.WriteLine($"ok   oracle: {reference.Length} lines, every line equal");
        }
        if (steps == GoldenSteps)
        {
            if (transcript.Count != GoldenLines || sha1 != GoldenSha1)
            {
                ++failures;
                Console.WriteLine($"FAIL golden: {GoldenLines} lines, sha1 {GoldenSha1}");
            }
            else
                Console.WriteLine("ok   golden digest");
        }
        Console.WriteLine(failures == 0 ? "gsc-vars checks passed" : $"gsc-vars: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    static string[] RunOracle(string python, int steps)
    {
        string script = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Plugins", "T6Content",
            "Tools", "gsc_vars_oracle.py");
        if (!File.Exists(script))
            script = Path.Combine("projects", "BlackOps2CSharp", "Plugins", "T6Content", "Tools", "gsc_vars_oracle.py");
        if (!File.Exists(script))
            script = Path.Combine("Tools", "gsc_vars_oracle.py");
        var psi = new ProcessStartInfo(python, $"\"{script}\" --steps {steps}")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.Latin1,
        };
        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("cannot start the oracle");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"the oracle ({script}) exited with {process.ExitCode}");
        return output.Replace("\r", "").TrimEnd('\n').Split('\n');
    }

    // ---- the workload (Tools/gsc_vars_oracle.py Workload; every draw and call in the same order) ----

    static readonly int[] Ops = [0, 0, 1, 2, 2, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 13, 14, 15, 16, 17];

    static List<string> Transcript(int steps)
    {
        var sl = new GscStringList(new GscMemoryTree());
        sl.SL_Init();
        var inst = new GscInstance(ScriptInstance.SCRIPTINSTANCE_SERVER, sl);
        var events = new List<string>();
        inst.Scr_ErrorHook = (_, msg, _) => events.Add("E:" + (msg ?? "(null)"));
        inst.Scr_ParamErrorHook = (_, _, msg) => events.Add("P:" + msg);
        inst.Scr_TerminalErrorHook = (_, msg) => events.Add("T:" + msg);
        inst.Scr_CancelNotifyListHook = (_, id) => events.Add("C" + id);
        // The VM's stack pushes (lane D), recorded as the oracle records its stubs.
        inst.Scr_AddValueHook = (i, v) => events.Add(v.type == 4
            ? $"V4({VecBits(i, v.u, 0)},{VecBits(i, v.u, 1)},{VecBits(i, v.u, 2)})"
            : $"V{v.type}:{v.u:x}");
        inst.Scr_MakeArrayHook = _ => events.Add("M");
        inst.Scr_AddArrayHook = _ => events.Add("A");
        inst.Scr_AddArrayStringIndexedHook = (_, s) => events.Add($"S{s:x}");
        inst.Scr_AddConstStringHook = (_, s) => events.Add($"K{s:x}");
        inst.Scr_AddIntHook = (_, n) => events.Add($"I{(uint)n:x}");
        GscVariable.Scr_InitVariables(inst);
        inst.gScrVarPub.bInited = true;
        inst.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(inst);
        inst.gScrClassMap[0].id = GscVariable.Scr_AllocArray(inst);
        var w = new Workload(inst, events);
        var output = new List<string>();
        for (int step = 0; step < steps; ++step)
        {
            uint x = w.Draw();
            int op = Ops[x % (uint)Ops.Length];
            x /= (uint)Ops.Length;
            string text = w.Step(op, x);
            string ev = string.Join(' ', events);
            events.Clear();
            output.Add($"{step} {op} {text}{(ev.Length > 0 ? " | " + ev : "")}");
            if (step % 50 == 49)
                output.Add($"hash {step} {Hashes(inst)}");
        }
        output.Add($"final {Hashes(inst)}");
        // Exhaustion (the oracle's tail): int keys into one array until the terminal error.
        uint array = GscVariable.Scr_AllocArray(inst);
        int n = 0;
        while (events.Count == 0)
        {
            GscVariable.GetVariable(inst, array, ((uint)n + 0x800000) & 0xffffff);
            ++n;
        }
        output.Add($"exhausted after {n} children: {string.Join(' ', events)}");
        return output;
    }

    static string VecBits(GscInstance inst, uint v, int i) =>
        BitConverter.SingleToUInt32Bits(GscVariable.VectorComponent(inst, v, i)).ToString("x8");

    sealed class Workload(GscInstance inst, List<string> events)
    {
        uint x_ = 20260926;
        readonly List<(uint id, bool isArray)> owned_ = [];
        readonly byte[][] keys_ = KeyPool();
        readonly List<string> events_ = events;

        static byte[][] KeyPool()
        {
            var pool = new byte[31][];
            for (int i = 0; i < 31; ++i)
                pool[i] = Encoding.Latin1.GetBytes(i % 4 != 0 ? $"key_{i}" : $"Name{i}_x");
            return pool;
        }

        public uint Draw() => (x_ = (x_ * 1103515245 + 12345) & 0x7fffffff) >> 8;

        ObjectVariableValue[] Obj => inst.gScrVarGlob.objectVariableValue;
        ChildVariableValue[] Child => inst.gScrVarGlob.childVariableValue;
        uint W(uint id) => Obj[id].w;

        uint Str(byte[] s)
        {
            var buffer = new byte[s.Length + 1];
            s.CopyTo(buffer, 0);
            return inst.sl.SL_GetStringOfSize(buffer, 0, (uint)s.Length + 1, 0xf);
        }

        static string Hex(uint v) => v.ToString("x");

        string Show(VariableValue value)
        {
            int t = value.type;
            uint u = value.u;
            if (t == 0)
                return "0";
            if (t == 4)
                return $"4({Bits(0)},{Bits(1)},{Bits(2)})";
            if (t is 2 or 3)
            {
                string s = u == 0 ? "<null>" : Encoding.Latin1.GetString(CStr(u));
                return $"{t}\"{s}\"";
            }
            return $"{t}:{Hex(u)}";

            string Bits(int i) => BitConverter.SingleToUInt32Bits(GscVariable.VectorComponent(inst, u, i)).ToString("x8");
        }

        byte[] CStr(uint stringValue)
        {
            ReadOnlySpan<byte> chars = inst.sl.Chars(stringValue);
            return chars[..GscStringList.CLen(chars)].ToArray();
        }

        void Release(VariableValue value) => GscVariable.RemoveRefToValue(inst, value.type, value.u);

        VariableValue MakeValue()
        {
            uint x = Draw();
            uint kind = x % 7;
            switch (kind)
            {
                case 0:
                    return new VariableValue(7, (uint)((int)((x >> 3) % 100) - 50));
                case 1:
                    return new VariableValue(6, BitConverter.SingleToUInt32Bits(((int)((x >> 3) % 2001) - 1000) / 8.0f));
                case 2:
                    return new VariableValue(2, Str(keys_[(x >> 3) % (uint)keys_.Length]));
                case 3:
                    return new VariableValue(4, GscVariable.Scr_AllocVector(inst, (x >> 3) % 5 * 0.5f,
                        (float)((x >> 6) % 7) - 3.0f, (x >> 9) % 3 * 0.25f));
                case 4 when owned_.Count > 0:
                {
                    uint id = owned_[(int)((x >> 3) % (uint)owned_.Count)].id;
                    GscVariable.AddRefToObject(inst, id);
                    return new VariableValue(1, id);
                }
                case 5:
                    return new VariableValue(0, 0);
            }
            return new VariableValue(7, (x >> 3) % 4);
        }

        uint? Pick(bool arraysOnly)
        {
            List<(uint id, bool isArray)> pool = arraysOnly ? owned_.FindAll(e => e.isArray) : owned_;
            if (pool.Count == 0)
                return null;
            return pool[(int)(Draw() % (uint)pool.Count)].id;
        }

        uint NthChild(uint parent)
        {
            int n = 0;
            for (uint c = inst.gScrVarGlob.objectVariableChildren[parent].firstChild; c != 0; c = Child[c].nextSibling)
                ++n;
            if (n == 0)
                return 0;
            uint k = Draw() % (uint)n;
            uint child = inst.gScrVarGlob.objectVariableChildren[parent].firstChild;
            for (uint i = 0; i < k; ++i)
                child = Child[child].nextSibling;
            return child;
        }

        bool Cyclic(uint a, List<uint>? path = null)
        {
            path ??= [];
            if (path.Contains(a))
                return true;
            path.Add(a);
            for (uint c = inst.gScrVarGlob.objectVariableChildren[a].firstChild; c != 0; c = Child[c].nextSibling)
            {
                if (Child[c].type == 1)
                {
                    uint v = Child[c].u;
                    if ((W(v) & 0x7f) == 0x15 && Cyclic(v, path))
                        return true;
                }
            }
            path.RemoveAt(path.Count - 1);
            return false;
        }

        public string Step(int op, uint x)
        {
            switch (op)
            {
                case 0:
                {
                    uint id = GscVariable.Scr_AllocArray(inst);
                    owned_.Add((id, true));
                    return $"array {id}";
                }
                case 1:
                {
                    uint id = GscVariable.AllocVariable(inst);
                    Obj[id].w = 0x12;
                    Obj[id].u_f_prev = 0;
                    owned_.Add((id, false));
                    return $"struct {id}";
                }
                case 2:
                case 3:
                {
                    uint? p = Pick(false);
                    if (p == null)
                        return "-";
                    uint parent = p.Value;
                    bool isArray = (W(parent) & 0x7f) == 0x15;
                    uint y = Draw();
                    uint? temp = null;
                    uint name;
                    if (isArray && y % 3 == 0)
                        name = ((y >> 2) % 12 + 0x800000) & 0xffffff;
                    else if (isArray && y % 3 == 1 && owned_.Count > 0)
                        name = 0x10000 + owned_[(int)((y >> 2) % (uint)owned_.Count)].id;
                    else
                    {
                        temp = Str(keys_[(y >> 2) % (uint)keys_.Length]);
                        name = temp.Value;
                    }
                    uint idx = GscVariable.GetVariable(inst, parent, name);
                    if (temp != null)
                        Release(new VariableValue(2, temp.Value));
                    VariableValue value = MakeValue();
                    GscVariable.SetVariableValue(inst, idx, value);
                    return $"set {parent} {Hex(name)} -> {idx} {Show(value)}";
                }
                case 4:
                {
                    uint? p = Pick(false);
                    if (p == null)
                        return "-";
                    uint c = NthChild(p.Value);
                    if (c == 0)
                        return "empty";
                    uint name = Child[c].name;
                    GscVariable.RemoveVariable(inst, p.Value, name);
                    return $"remove {p.Value} {Hex(name)}";
                }
                case 5:
                {
                    if (owned_.Count == 0)
                        return "-";
                    int k = (int)(Draw() % (uint)owned_.Count);
                    uint id = owned_[k].id;
                    owned_.RemoveAt(k);
                    GscVariable.RemoveRefToObject(inst, id);
                    return $"release {id}";
                }
                case 6:
                case 7:
                {
                    uint? p = Pick(true);
                    if (p == null)
                        return "-";
                    uint c = NthChild(p.Value);
                    if (c == 0)
                        return "empty";
                    if (Child[c].type == 1 && (W(Child[c].u) & 0x7f) == 0x15 && Cyclic(Child[c].u))
                        return "cyclic";
                    if (op == 6)
                        return $"ref {c} -> {GscVariable.Scr_EvalArrayRef(inst, c)}";
                    uint y = Draw();
                    VariableValue index = (y & 1) != 0
                        ? new VariableValue(7, (y >> 1) % 14)
                        : new VariableValue(2, Str(keys_[(y >> 1) % (uint)keys_.Length]));
                    string shown = index.type == 7 ? Show(index) : "str";
                    GscVariable.ClearArray(inst, c, index);
                    return $"clear {c} {shown}";
                }
                case 16:
                {
                    uint? p = Pick(true);
                    if (p == null)
                        return "-";
                    uint a = p.Value;
                    GscVariable.Scr_AddArrayKeys(inst, a);
                    uint c = inst.gScrVarGlob.objectVariableChildren[a].lastChild;
                    if (c != 0)
                    {
                        VariableValue key = GscVariable.Scr_GetArrayValue(inst, c);
                        GscVariable.Scr_AddNextArrayKey(inst, a, key);
                        GscVariable.Scr_AddPrevArrayKey(inst, a, key);
                    }
                    return $"arraykeys {a}";
                }
                case 17:
                {
                    uint? p1 = Pick(true);
                    if (p1 == null)
                        return "-";
                    uint a2 = Pick(true)!.Value;
                    uint y = Draw();
                    GscVariable.ArrayCombine(inst, p1.Value, a2, (y & 1) != 0, ((y >> 1) & 1) != 0);
                    return $"combine {p1.Value} {a2} {y & 1} {(y >> 1) & 1}";
                }
                case 8:
                case 9:
                case 10:
                case 11:
                case 12:
                case 15:
                {
                    uint? p = Pick(true);
                    if (p == null)
                        return "-";
                    uint a = p.Value;
                    switch (op)
                    {
                        case 8:
                        {
                            uint size = Obj[a].u_f_next;
                            uint index = Draw() % (size + 3);
                            VariableValue value = MakeValue();
                            GscVariable.ArrayInsertVariable(inst, a, index, value);
                            Release(value);
                            return $"insert {a} {index} {(value.type != 2 ? Show(value) : "str")}";
                        }
                        case 9:
                        {
                            VariableValue value = MakeValue();
                            uint preserve = Draw() & 1;
                            GscVariable.ArrayRemoveVariable(inst, a, value, preserve != 0);
                            string shown = value.type is 2 or 4 ? value.type.ToString() : Show(value);
                            Release(value);
                            return $"aremove {a} {shown} {preserve}";
                        }
                        case 10:
                        {
                            VariableValue value = MakeValue();
                            bool r = GscVariable.IsInArray(inst, a, value);
                            string shown = value.type is 2 or 4 ? value.type.ToString() : Show(value);
                            Release(value);
                            return $"isin {a} {shown} {(r ? 1 : 0)}";
                        }
                        case 11:
                            if (Cyclic(a))
                                return "cyclic";
                            return $"primitive {a} {GscVariable.Scr_MakeValuePrimitive(inst, a)}";
                        case 12:
                        {
                            var keys = new List<string>();
                            for (uint c = inst.gScrVarGlob.objectVariableChildren[a].lastChild; c != 0; c = Child[c].prevSibling)
                            {
                                VariableValue k = GscVariable.Scr_GetArrayValue(inst, c);
                                keys.Add($"{k.type}:{Hex(k.u)}");
                            }
                            string text = $"keys {a} [{string.Join(' ', keys)}]";
                            uint last = inst.gScrVarGlob.objectVariableChildren[a].lastChild;
                            if (last != 0)
                            {
                                VariableValue key = GscVariable.Scr_GetArrayValue(inst, last);
                                text += $" next {Show(GscVariable.Scr_NextArrayKey(inst, a, key))}";
                            }
                            return text;
                        }
                        default:
                        {
                            GscVariable.AddRefToObject(inst, a);
                            uint y = Draw();
                            VariableValue index = (y & 1) != 0
                                ? new VariableValue(7, (y >> 1) % 14)
                                : new VariableValue(2, Str(keys_[(y >> 1) % (uint)keys_.Length]));
                            var value = new VariableValue(1, a);
                            GscVariable.Scr_EvalArray(inst, ref value, ref index);
                            string text = $"eval {a} -> {Show(index)}";
                            Release(index);
                            return text;
                        }
                    }
                }
                case 13:
                {
                    VariableValue a = MakeValue();
                    VariableValue b = MakeValue();
                    uint kind = Draw() % 10;
                    string sa = Show(a), sb = Show(b);
                    switch (kind)
                    {
                        case 0: GscVariable.Scr_EvalEquality(inst, ref a, ref b); break;
                        case 1: GscVariable.Scr_EvalLess(inst, ref a, ref b); break;
                        case 2: GscVariable.Scr_EvalGreater(inst, ref a, ref b); break;
                        case 3: GscVariable.Scr_EvalPlus(inst, ref a, ref b); break;
                        case 4: GscVariable.Scr_EvalMinus(inst, ref a, ref b); break;
                        case 5: GscVariable.Scr_EvalMultiply(inst, ref a, ref b); break;
                        case 6: GscVariable.Scr_EvalDivide(inst, ref a, ref b); break;
                        case 7: GscVariable.Scr_EvalSizeValue(inst, ref a); Release(b); break;
                        case 8: GscVariable.Scr_CastString(inst, ref a); Release(b); break;
                        default: GscVariable.Scr_CastBool_NonInteger(inst, ref a); Release(b); break;
                    }
                    string text = $"op {kind} {sa} {sb} -> {Show(a)}";
                    Release(a);
                    return text;
                }
                case 14:
                {
                    int e = (int)((x >> 8) % 24);
                    uint sub = (x >> 13) % 4;
                    switch (sub)
                    {
                        case 0:
                        {
                            uint id = GscVariable.Scr_GetEntityId(inst, e, 0, 0);
                            uint? target = Pick(true);
                            if (target != null)
                            {
                                uint idx = GscVariable.GetVariable(inst, target.Value, (uint)(100 + e + 0x800000) & 0xffffff);
                                GscVariable.AddRefToObject(inst, id);
                                GscVariable.SetVariableValue(inst, idx, new VariableValue(1, id));
                            }
                            return $"entity {e} -> {id} in {(target == null ? "None" : target.Value.ToString())}";
                        }
                        case 1:
                            GscVariable.Scr_FreeEntityNum(inst, e, 0);
                            return $"freeent {e}";
                        case 2:
                            return $"findent {e} -> {GscVariable.FindEntityId(inst, e, 0, 0)}";
                        default:
                            GscVariable.Scr_FreeEntityList(inst);
                            return "freelist";
                    }
                }
            }
            return "?";
        }
    }

    // ---- the retail bytes of the pools ----

    static string Sha1(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));

    /// <summary>t6mp's gScrMemTreePub.mt_buffer: allocated vector pointers hash as retail's (node array 02c22f80).</summary>
    const uint RetailMtBuffer = 0x02c22f80;

    static string Hashes(GscInstance inst)
    {
        scrVarGlob_t g = inst.gScrVarGlob;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var obj = new byte[g.objectVariableValue.Length * 8];
        for (int i = 0; i < g.objectVariableValue.Length; ++i)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(i * 8), g.objectVariableValue[i].u_f_prev);
            BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(i * 8 + 2), g.objectVariableValue[i].u_f_next);
            BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(i * 8 + 4), g.objectVariableValue[i].w);
        }
        sha.AppendData(obj);
        var children = new byte[g.objectVariableChildren.Length * 8];
        for (int i = 0; i < g.objectVariableChildren.Length; ++i)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(children.AsSpan(i * 8), g.objectVariableChildren[i].firstChild);
            BinaryPrimitives.WriteUInt32LittleEndian(children.AsSpan(i * 8 + 4), g.objectVariableChildren[i].lastChild);
        }
        sha.AppendData(children);
        var bucket = new byte[g.childVariableBucket.Length * 4];
        for (int i = 0; i < g.childVariableBucket.Length; ++i)
            BinaryPrimitives.WriteUInt32LittleEndian(bucket.AsSpan(i * 4), g.childVariableBucket[i]);
        sha.AppendData(bucket);
        var values = new byte[g.childVariableValue.Length * 0x1c];
        for (int i = 0; i < g.childVariableValue.Length; ++i)
        {
            ref ChildVariableValue c = ref g.childVariableValue[i];
            Span<byte> b = values.AsSpan(i * 0x1c, 0x1c);
            uint u = c.u;
            if (c.type == 4 && u - GscVariable.MT_BUFFER_ADDRESS < GscMemoryTree.MEMORY_NODE_COUNT * GscMemoryTree.NODE_SIZE)
                u = u - GscVariable.MT_BUFFER_ADDRESS + RetailMtBuffer;
            BinaryPrimitives.WriteUInt32LittleEndian(b, u);
            BinaryPrimitives.WriteUInt32LittleEndian(b[4..], c.u_f_next);
            BinaryPrimitives.WriteUInt32LittleEndian(b[8..], c.next);
            b[0xc] = c.type;
            b[0xd] = c.name_lo;
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x10..], c.k_match);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x14..], c.nextSibling);
            BinaryPrimitives.WriteUInt32LittleEndian(b[0x18..], c.prevSibling);
        }
        sha.AppendData(values);
        var last = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(last, inst.lastAllocations);
        BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(4), inst.lastAllocation);
        sha.AppendData(last);
        string pools = Convert.ToHexStringLower(sha.GetHashAndReset());
        var table = new byte[GscStringList.HASH_TABLE_SIZE * 8];
        for (int i = 0; i < GscStringList.HASH_TABLE_SIZE; ++i)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 8), inst.sl.status_next[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 8 + 4), inst.sl.u[i]);
        }
        return $"{pools} {Sha1(inst.sl.mt.nodes)} {Sha1(table)}";
    }
}
