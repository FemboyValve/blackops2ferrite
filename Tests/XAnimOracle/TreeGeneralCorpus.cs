using System.Text;
using System.Text.Json;
using T6.Content;

/// <summary>
/// The general XAnim tree against the retail client: Data/xanim_tree.json.gz (tree_oracle.py) holds random XAnim_s
/// (nested blend nodes, sync / loopsync / additive / separate / complete flags, notetracks) built by the client's own
/// XAnimCreate / XAnimBlend / XAnimSetupSyncNodes_r, and operation sequences its own setters (plain, complete, knob,
/// knob-all), clears (single, tree, strict), XAnimSetTime / XAnimSetAnimRate, XAnimCloneAnimTree, XAnimFreeTree and the
/// per-frame update with notify flags 0..3 ran over them. Every case is replayed on the port and compared after EVERY
/// operation, bit for bit and with no normalisation: the whole instance tree (pool node, animation, XAnimState, notify
/// child / index / name / type, each leaf's animToModel string and the references on it), the setter's return value, the
/// allocator's free list, the client notify list (notetrack, type or name, frame fraction, in list order), the server
/// notify list or the direct script notifies, the reference count of every notetrack and notify string, and the
/// XAnimHasFinished / XAnimGetWeight / XAnimGetTime answers. An XAnim_s the client refuses (Com_Error in XAnimBlend or
/// XAnimSetupSyncNodes_r) must be refused with the same message.
/// </summary>
static class TreeGeneralCorpus
{
    static float F(JsonElement e) => TreeViewHarness.F(e);
    static uint B(float f) => TreeViewHarness.B(f);

    internal sealed class World
    {
        public readonly T6XAnimStringTable Strings = new();
        public readonly T6XAnimInfoPool Pool;
        public readonly uint[] Notes;
        public readonly uint[] Notifies;
        public T6XAnims Anims = null!;
        public readonly List<(T6XAnimTree Tree, T6XAnimDObj Obj)> Trees = [];
        public readonly List<(int Ent, uint Notify, uint Note)> Direct = [];

        public World(JsonElement root)
        {
            Pool = new T6XAnimInfoPool(Strings);
            // The oracle makes each name once with SL_GetString; "end" is the string g_endNotetrackName holds.
            // "jumpcut" likewise is the string scr_const.jumpcut names.
            Notes = [.. root.GetProperty("note_names").EnumerateArray().Select((n, i) =>
                i == 0 ? Strings.EndNotetrackName : n.GetString() == "jumpcut" ? Strings.JumpcutName :
                Strings.GetStringOfSize(Encoding.Latin1.GetBytes(n.GetString() + "\0")))];
            Notifies = [.. root.GetProperty("notify_names").EnumerateArray().Select(n =>
                Strings.GetStringOfSize(Encoding.Latin1.GetBytes(n.GetString() + "\0")))];
            Pool.ServerNotify = (ent, notify, note) => Direct.Add((ent, notify, note));
        }

        // Returns the Com_Error text of a refused XAnim_s, or null.
        public string? Build(JsonElement spec)
        {
            JsonElement[] entries = [.. spec.GetProperty("entries").EnumerateArray()];
            Anims = new T6XAnims("TREE", entries.Length, developer: false);
            try
            {
                for (int i = 0; i < entries.Length; ++i)
                {
                    JsonElement e = entries[i];
                    if (e.GetProperty("kind").GetString() != "leaf")
                        continue;
                    bool channels = e.TryGetProperty("channels", out JsonElement ch);
                    bool delta = e.TryGetProperty("delta", out JsonElement d);
                    Anims.Create((uint)i, new T6XAnimParts
                    {
                        Delta = delta && d.GetProperty("kind").GetInt32() == 1,
                        Delta3D = delta && d.GetProperty("kind").GetInt32() == 2,
                        DeltaPart = delta ? TreeDeltaCorpus.DeltaPart(d) : null,
                        Data = channels ? new TreeChannels(ch) : null,
                        LeftHandGripIK = channels && ch.GetProperty("ik").GetBoolean(),
                        NumFrames = channels ? ch.GetProperty("numframes").GetInt32() : delta ? d.GetProperty("numframes").GetInt32() : 0,
                        Name = "anim" + i,
                        Frequency = F(e.GetProperty("freq")),
                        Loop = e.GetProperty("loop").GetBoolean(),
                        LoopEntryTime = F(e.GetProperty("entry")),
                        IsDefault = e.GetProperty("default").GetBoolean(),
                        BoneNames = [.. e.GetProperty("bones").EnumerateArray().Select(b => TreeViewHarness.BoneName(b.GetInt32()))],
                        Notify = [.. e.GetProperty("notes").EnumerateArray().Select(n => new T6XAnimNotifyInfo(Notes[n[0].GetInt32()], F(n[1])))],
                    });
                }
                for (int i = 0; i < entries.Length; ++i)
                {
                    JsonElement e = entries[i];
                    if (e.GetProperty("kind").GetString() == "blend")
                        Anims.Blend((uint)i, "node" + i, e.GetProperty("children").GetUInt32(), e.GetProperty("num").GetUInt32(), e.GetProperty("flags").GetUInt32());
                }
                Anims.SetupSyncNodes();
            }
            catch (T6XAnimError e)
            {
                return e.Message;
            }
            foreach (JsonElement entnum in spec.GetProperty("entnums").EnumerateArray())
            {
                var tree = new T6XAnimTree(Anims, Pool);
                T6XAnimDObj obj = TreeViewHarness.NewObject();
                if (spec.TryGetProperty("model_quats", out JsonElement quats))
                {
                    // The calc corpus's DObj: the 12-bone model and a second one whose bones continue the name sequence.
                    JsonElement roots = spec.GetProperty("model_roots");
                    int bone = 0;
                    var names = new List<uint[]>();
                    var models = new List<T6XAnimModel>();
                    for (int m = 0; m < quats.GetArrayLength(); ++m)
                    {
                        int count = quats[m].GetArrayLength();
                        names.Add([.. Enumerable.Range(bone, count).Select(TreeViewHarness.BoneName)]);
                        models.Add(new T6XAnimModel
                        {
                            NumBones = count,
                            NumRootBones = roots[m].GetInt32(),
                            LocalQuats = [.. quats[m].EnumerateArray().SelectMany(q => q.EnumerateArray().Select(v => (short)v.GetInt32()))],
                        });
                        bone += count;
                    }
                    obj.ModelBoneNames = [.. names];
                    obj.Models = [.. models];
                }
                obj.Tree = tree;
                obj.EntNum = entnum.GetInt32();
                Trees.Add((tree, obj));
            }
            return null;
        }

        public uint Notify(JsonElement index) => index.ValueKind == JsonValueKind.Null ? 0 : Notifies[index.GetInt32()];

        // The oracle names a string by its role and position.
        public bool SameString(uint handle, JsonElement expected)
        {
            if (expected.ValueKind == JsonValueKind.Null)
                return handle == 0;
            int index = expected[1].GetInt32();
            return expected[0].GetString() switch
            {
                "note" => handle == Notes[index],
                "notify" => handle == Notifies[index],
                _ => false,
            };
        }
    }

    internal sealed record Outcome(int? Ret, T6XAnimClientNotifyList? Client, T6XAnimServerNotifyList? Server);

    internal static Outcome Apply(World world, JsonElement op)
    {
        var (tree, obj) = world.Trees[op.GetProperty("tree").GetInt32()];
        uint Anim() => op.GetProperty("anim").GetUInt32();
        float Gw() => F(op.GetProperty("gw"));
        float Gt() => F(op.GetProperty("gt"));
        float Rate() => F(op.GetProperty("rate"));
        bool Restart() => op.GetProperty("restart").GetBoolean();
        switch (op.GetProperty("op").GetString())
        {
            case "set":
                return new(tree.XAnimSetGoalWeight(obj, Anim(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "setc":
                return new(tree.XAnimSetCompleteGoalWeight(obj, Anim(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "knob":
                return new(tree.XAnimSetGoalWeightKnob(obj, Anim(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "cknob":
                return new(tree.XAnimSetCompleteGoalWeightKnob(obj, Anim(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "knoball":
                return new(tree.XAnimSetGoalWeightKnobAll(obj, Anim(), op.GetProperty("root").GetUInt32(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "cknoball":
                return new(tree.XAnimSetCompleteGoalWeightKnobAll(obj, Anim(), op.GetProperty("root").GetUInt32(), Gw(), Gt(), Rate(), world.Notify(op.GetProperty("nname")), op.GetProperty("ntype").GetUInt32(), Restart()), null, null);
            case "cleargoal":
                tree.XAnimClearGoalWeight(Anim(), F(op.GetProperty("blend")));
                return new(null, null, null);
            case "clear":
                tree.XAnimClearTreeGoalWeights(Anim(), F(op.GetProperty("blend")));
                return new(null, null, null);
            case "strict":
                tree.XAnimClearTreeGoalWeightsStrict(Anim(), F(op.GetProperty("blend")));
                return new(null, null, null);
            case "time":
                world.Pool.DemoPlaying = () => op.TryGetProperty("demo", out JsonElement demo) && demo.GetBoolean();
                tree.XAnimSetTime(Anim(), F(op.GetProperty("time")));
                world.Pool.DemoPlaying = null;
                return new(null, null, null);
            case "remap":
                obj.ModelBoneNames = [[.. op.GetProperty("bones").EnumerateArray().Select(b => TreeViewHarness.BoneName(b.GetInt32()))]];
                if (tree.Children != 0)
                    tree.XAnimResetAnimMap(obj, tree.Children);
                return new(null, null, null);
            case "rate":
                tree.XAnimSetAnimRate(Anim(), Rate());
                return new(null, null, null);
            case "clone":
                T6XAnimTree.XAnimCloneAnimTree(world.Trees[op.GetProperty("from").GetInt32()].Tree, tree);
                return new(null, null, null);
            case "free":
                tree.XAnimFreeTree();
                return new(null, null, null);
            case "update":
            {
                int flags = op.GetProperty("flags").GetInt32();
                // A fresh list per update on both sides, never cleared: the references its records took stay counted.
                var client = (flags & 2) != 0 ? new T6XAnimClientNotifyList(world.Strings) : null;
                var server = op.GetProperty("list").GetBoolean() ? new T6XAnimServerNotifyList(world.Strings) : null;
                world.Pool.ClientNotifyList = client;
                world.Pool.ServerNotifyList = server;
                world.Direct.Clear();
                tree.DObjUpdateClientInfo(obj, F(op.GetProperty("dtime")), flags);
                world.Pool.ClientNotifyList = null;
                world.Pool.ServerNotifyList = null;
                return new(null, client, server);
            }
            default:
                throw new InvalidOperationException("unknown operation " + op.GetProperty("op").GetString());
        }
    }

    static bool NodeSame(World world, T6XAnimTree tree, T6XAnimInfo info, JsonElement e)
    {
        if (!TreeViewHarness.Same(info, e, poolIndex: true))
            return false;
        if (info.NotifyChild != e.GetProperty("nchild").GetInt32() || info.NotifyIndex != e.GetProperty("nidx").GetInt32() ||
            info.NotifyType != e.GetProperty("ntype").GetInt32() || !world.SameString(info.NotifyName, e.GetProperty("nname")) ||
            (info.AnimToModel != 0) != (e.GetProperty("leaf").GetInt32() != 0))
            return false;
        if (info.AnimToModel != 0 && (world.Strings.References(info.AnimToModel) != e.GetProperty("refs").GetInt32() ||
            !Convert.ToHexString(world.Strings.Bytes(info.AnimToModel)).Equals(e.GetProperty("a2m").GetString(), StringComparison.OrdinalIgnoreCase)))
            return false;
        T6XAnimInfo[] kids = [.. tree.ChildrenOf(info)];
        JsonElement expected = e.GetProperty("kids");
        if (kids.Length != expected.GetArrayLength())
            return false;
        for (int i = 0; i < kids.Length; ++i)
            if (!NodeSame(world, tree, kids[i], expected[i]))
                return false;
        return true;
    }

    static bool OutcomeSame(World world, Outcome outcome, JsonElement expected)
    {
        if (expected.TryGetProperty("ret", out JsonElement ret) && outcome.Ret != ret.GetInt32())
            return false;
        if (!expected.TryGetProperty("client", out JsonElement client))
            return true;
        IReadOnlyList<T6XAnimClientNotify> have = outcome.Client?.Notifies ?? [];
        if (have.Count != client.GetArrayLength())
            return false;
        for (int i = 0; i < have.Count; ++i)
        {
            JsonElement want = client[i];
            if (!world.SameString(have[i].NotetrackName, want.GetProperty("note")) || have[i].NotifyType != want.GetProperty("type").GetUInt32() ||
                !world.SameString(have[i].NotifyName, want.GetProperty("name")) || B(have[i].TimeFrac) != want.GetProperty("frac").GetUInt32())
                return false;
        }
        JsonElement server = expected.GetProperty("server");
        IReadOnlyList<T6XAnimServerNotify> listed = outcome.Server?.Notifies ?? [];
        if (listed.Count != server.GetArrayLength())
            return false;
        for (int i = 0; i < listed.Count; ++i)
        {
            JsonElement want = server[i];
            if ((ushort)listed[i].EntNum != want.GetProperty("ent").GetInt32() || !world.SameString(listed[i].NotifyName, want.GetProperty("notify")) ||
                !world.SameString(listed[i].NotetrackName, want.GetProperty("note")) || B(listed[i].PercentTime) != want.GetProperty("percent").GetUInt32())
                return false;
        }
        JsonElement direct = expected.GetProperty("direct");
        if (world.Direct.Count != direct.GetArrayLength())
            return false;
        for (int i = 0; i < world.Direct.Count; ++i)
        {
            JsonElement want = direct[i];
            if (world.Direct[i].Ent != want.GetProperty("ent").GetInt32() || !world.SameString(world.Direct[i].Notify, want.GetProperty("notify")) ||
                !world.SameString(world.Direct[i].Note, want.GetProperty("note")))
                return false;
        }
        return true;
    }

    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, failures = 0, caseNumber = 0, refused = 0, clientNotifies = 0, serverNotifies = 0;
        void Fail(string text)
        {
            if (++failures <= 12)
                Console.WriteLine("  tree " + text);
        }
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var world = new World(document.RootElement);
            string? error = world.Build(c.GetProperty("spec"));
            JsonElement expectedSetup = c.GetProperty("setup_error");
            if (expectedSetup.ValueKind != JsonValueKind.Null || error is not null)
            {
                ++refused;
                if (error != (expectedSetup.ValueKind == JsonValueKind.Null ? null : expectedSetup.GetString()))
                    Fail($"case {caseNumber}: the client's XAnim_s outcome was {expectedSetup}, the port's was {error ?? "accepted"}");
                ++caseNumber;
                continue;
            }
            bool sameAnims = true;
            JsonElement flags = c.GetProperty("flags"), parents = c.GetProperty("parents");
            for (int i = 0; i < world.Anims.Size; ++i)
            {
                if (flags[i].ValueKind != JsonValueKind.Null)
                    sameAnims &= world.Anims.Entries[i].Flags == flags[i].GetInt32();
                sameAnims &= world.Anims.Entries[i].Parent == parents[i].GetInt32();
            }
            if (!sameAnims)
            {
                Fail($"case {caseNumber}: the XAnim_s flags / parents differ after XAnimSetupSyncNodes_r");
                ++caseNumber;
                continue;
            }
            int[] queries = [.. c.GetProperty("queries").EnumerateArray().Select(q => q.GetInt32())];
            int stepNumber = 0;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                JsonElement op = step.GetProperty("op");
                string label = $"case {caseNumber} step {stepNumber} ({op.GetProperty("op").GetString()})";
                JsonElement expectedError = step.GetProperty("error");
                Outcome outcome;
                try
                {
                    outcome = Apply(world, op);
                }
                catch (T6XAnimError e)
                {
                    if (expectedError.ValueKind == JsonValueKind.Null || expectedError.GetString() != e.Message)
                        Fail($"{label}: the port raised '{e.Message}', the client's outcome was {expectedError}");
                    break;
                }
                if (expectedError.ValueKind != JsonValueKind.Null)
                {
                    Fail($"{label}: the client raised {expectedError}, the port did not");
                    break;
                }
                ++steps;
                bool ok = OutcomeSame(world, outcome, step.GetProperty("out"));
                if (!ok)
                {
                    Fail($"{label}: the setter result or the notifies differ from the client");
                    break;
                }
                clientNotifies += outcome.Client?.Notifies.Count ?? 0;
                if (op.GetProperty("op").GetString() == "update")
                    serverNotifies += (outcome.Server?.Notifies.Count ?? 0) + world.Direct.Count;
                JsonElement expectedTrees = step.GetProperty("trees");
                for (int i = 0; i < world.Trees.Count; ++i)
                {
                    T6XAnimTree tree = world.Trees[i].Tree;
                    ok &= expectedTrees[i].ValueKind == JsonValueKind.Null ? tree.Root is null : tree.Root is { } root && NodeSame(world, tree, root, expectedTrees[i]);
                    int q = 0;
                    foreach (JsonElement query in step.GetProperty("queries")[i].EnumerateArray())
                    {
                        uint anim = (uint)queries[q++];
                        ok &= tree.XAnimHasFinished(anim) == (query.GetProperty("finished").GetInt32() != 0) &&
                            B(tree.XAnimGetWeight(anim)) == query.GetProperty("weight").GetUInt32() &&
                            B(tree.XAnimGetTime(anim)) == query.GetProperty("time").GetUInt32();
                    }
                }
                if (!ok)
                {
                    Fail($"{label}: the tree or its queries differ from the client");
                    break;
                }
                ok &= TreeSetterCorpus.PoolSame(world.Pool, step.GetProperty("pool"));
                JsonElement strings = step.GetProperty("strings");
                ok &= world.Notes.Select(world.Strings.References).SequenceEqual(strings.GetProperty("note").EnumerateArray().Select(e => e.GetInt32())) &&
                    world.Notifies.Select(world.Strings.References).SequenceEqual(strings.GetProperty("notify").EnumerateArray().Select(e => e.GetInt32()));
                if (!ok)
                {
                    Fail($"{label}: the free list or the string references differ from the client");
                    break;
                }
                ++stepNumber;
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim tree corpus: {steps} operations over {caseNumber} cases ({refused} refused XAnim_s, {clientNotifies} client and {serverNotifies} server notifies), {failures} mismatches");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim tree cases differ from the retail client");
        // The committed corpus's complete size: a reader that skips a case or a step cannot pass.
        if (caseNumber != 700 || steps != 22957 || refused != 17 || clientNotifies != 3581 || serverNotifies != 962)
            throw new InvalidOperationException("the complete committed XAnim tree corpus was not replayed");
    }
}
