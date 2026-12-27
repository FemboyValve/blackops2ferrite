using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Spawn system oracle replay (Docs/T6SpawnSystem.md "Verification"): `BlackOps2CSharpTests hud <install> mp_raid spawn`.
// Each Tools/SpawnOracle/*.case file (Tools/spawn_oracle.py) holds a generated game state, a list of operations and what
// t6mp's own functions produced running them in unicorn. The port runs the same operations on the same state; every
// return value and the sha1 of the compared memory must be equal.
// ============================================================================

internal static class GSpawnTests
{
    sealed class CaseData
    {
        public string Name = "";
        public List<(uint addr, byte[] data)> Memory = [];
        public Dictionary<string, double> Dvars = [];
        public uint HoldRand;
        public List<(string name, object[] args)> Ops = [];
        public List<(char kind, uint bits)> Results = [];
        public List<(uint addr, int len, byte[] sha1)> Snaps = [];
    }

    static string FindCaseDir()
    {
        if (Environment.GetEnvironmentVariable("SPAWN_ORACLE_DIR") is { Length: > 0 } fromEnv)
            return fromEnv;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string candidate = Path.Combine(d, "Plugins", "T6Content", "Tools", "SpawnOracle");
            if (Directory.Exists(candidate))
                return candidate;
        }
        throw new DirectoryNotFoundException("Plugins/T6Content/Tools/SpawnOracle (run Tools/spawn_oracle.py)");
    }

    static CaseData Load(string path)
    {
        using var file = File.OpenRead(path);
        using var z = new ZLibStream(file, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        var r = new BinaryReader(new MemoryStream(ms.ToArray()));
        if (new string(r.ReadChars(4)) != "SPC1")
            throw new InvalidDataException(path);
        var c = new CaseData { Name = Path.GetFileNameWithoutExtension(path) };
        int n = r.ReadInt32();
        for (int i = 0; i < n; ++i)
        {
            uint a = r.ReadUInt32();
            int len = r.ReadInt32();
            c.Memory.Add((a, r.ReadBytes(len)));
        }
        n = r.ReadInt32();
        for (int i = 0; i < n; ++i)
        {
            string name = new string(r.ReadChars(r.ReadByte()));
            byte kind = r.ReadByte();
            c.Dvars[name] = kind == 2 ? r.ReadSingle() : r.ReadInt32();
        }
        c.HoldRand = r.ReadUInt32();
        n = r.ReadInt32();
        for (int i = 0; i < n; ++i)
        {
            string name = new string(r.ReadChars(r.ReadByte()));
            var args = new object[r.ReadByte()];
            for (int k = 0; k < args.Length; ++k)
            {
                char t = (char)r.ReadByte();
                args[k] = t switch
                {
                    'f' => r.ReadSingle(),
                    's' => new string(r.ReadChars(r.ReadByte())),
                    _ => (object)r.ReadInt32(),
                };
            }
            c.Ops.Add((name, args));
        }
        n = r.ReadInt32();
        for (int i = 0; i < n; ++i)
            c.Results.Add(((char)r.ReadByte(), r.ReadUInt32()));
        n = r.ReadInt32();
        for (int i = 0; i < n; ++i)
            c.Snaps.Add((r.ReadUInt32(), r.ReadInt32(), r.ReadBytes(20)));
        return c;
    }

    const uint SS_SIZE = SS.Size;
    const int ENTS = 64, CLIENTS = 6;

    // The clipMap_t blob of the contact cases (spawn_oracle.py CLIP): mapped as zone memory, the level's clipMap_t for the suite.
    const uint ClipBase = 0x210A0000, ClipSize = 0x10000;
    // The pathnode blob (a GameWorldMp, its nodes and node tree).
    const uint PathBase = 0x210B0000, PathSize = 0x20000;

    /// <summary>ent_set's classname kinds (spawn_oracle.py CLASS_KINDS); 0 is a class the contact code does not know.</summary>
    static readonly string[] ContactClassNames = ["", "trigger_box", "trigger_use", "trigger_use_touch", "trigger_radius", "trigger_radius_use"];

    /// <summary>The touch callbacks that fired, in order: (function, self, other, touched = 1) hashed as spawn_oracle.py touch_hash.</summary>
    static uint TouchHash(List<(uint touch, int self, int other)> log)
    {
        uint h = 2166136261;
        foreach ((uint touch, int self, int other) in log)
            foreach (uint v in new[] { touch, (uint)self, (uint)other, 1u })
                h = (h ^ v) * 16777619;
        return h ^ ((uint)log.Count * 0x9e3779b1u);
    }

    [HudSuite("spawn")]
    static void Spawn(T6HudRig rig)
    {
        string dir = FindCaseDir();
        var files = Directory.GetFiles(dir, "*.case").OrderBy(f => f, StringComparer.Ordinal).ToList();
        rig.Check(files.Count > 0, "SpawnOracle cases present");
        (uint grenade, uint other) = DamageWeapons(rig, out _);
        RunCases(rig, files.Select(f => (Load(f), (Func<int, uint>)(w => (w & 1) != 0 ? grenade : other))).ToList());
    }

    // ===== SpawnSystem_RegisterPlayerDamage over every weapon of the level (P-13) =====
    // spawn_oracle.py runs t6mp's 004cc900 with 005846f0 hooked: an odd Weapon has weapClass 5 (WEAPCLASS_GRENADE), an even
    // one 0. The routine reads nothing of the weapon but that class (004ccaca), so the retail result of a damage op is the
    // same for every real weapon of the same side of the test. Each registered weapon index of the level replaces one
    // side of the damage_* cases (the other side keeps a fixed weapon of the other kind), so every weapon's real
    // definition goes through the port's BG_GetWeaponDef and is compared against the oracle's memory.
    [HudSuite("spawn-damage-weapclass")]
    static void SpawnDamageWeapClass(T6HudRig rig)
    {
        string dir = FindCaseDir();
        var cases = Directory.GetFiles(dir, "damage_*.case").OrderBy(f => f, StringComparer.Ordinal).Select(Load).ToList();
        rig.Check(cases.Count > 0, "SpawnOracle damage cases present");
        (uint grenade, uint other) = DamageWeapons(rig, out List<(uint index, int weapClass)> all);
        var runs = new List<(CaseData, Func<int, uint>)>();
        var classes = new SortedSet<int>();
        foreach ((uint index, int weapClass) in all)
        {
            classes.Add(weapClass);
            CaseData c = cases[runs.Count % cases.Count];
            // the zone's weapClass (+0x20 of the weapDef the variant points to), independently of the generated reader
            uint variant = rig.Game.WeaponRegistry.bg_weaponVariantDefs[index];
            int zoneClass = variant == 0 ? -1 : rig.Game.Database.Memory.I32(rig.Game.Database.Memory.U32(variant + 8) + 0x20);
            rig.CheckEqual(zoneClass, weapClass, $"weapon {index}: weapClass read by BG_GetWeaponDef");
            bool isGrenade = weapClass == T6WeapClass.WEAPCLASS_GRENADE;
            runs.Add((c, w => ((w & 1) != 0) == isGrenade ? index : (isGrenade ? other : grenade)));
        }
        rig.Check(classes.Contains(T6WeapClass.WEAPCLASS_GRENADE) && classes.Count > 1,
            $"the level's weapons cover the grenade arm and the other arm (classes {string.Join(",", classes)})");
        Console.WriteLine($"spawn-damage-weapclass: {all.Count} weapons, classes {string.Join(",", classes)}, {cases.Count} damage cases");
        RunCases(rig, runs);
    }

    /// <summary>The level's weapon table registered (G_SetupWeaponDef: defaultweapon_mp and the "_mp" weapon table), then every
    /// weapon index 1..bg_lastParsedWeaponIndex with a definition, and the first grenade-class / other-class one.</summary>
    static (uint grenade, uint other) DamageWeapons(T6HudRig rig, out List<(uint index, int weapClass)> all)
    {
        T6ServerGame.SpawnTestsSetupWeaponDef(rig.Game);
        IT6WeaponDefs defs = rig.Game.WeaponDefs;
        all = [];
        for (uint k = 1; k <= (uint)defs.LastParsedWeaponIndex && k < 0x100; ++k)
            if (defs.VariantOrNull(k)?.WeapDef is { } def)
                all.Add((k, def.weapClass));
        uint grenade = all.FirstOrDefault(x => x.weapClass == T6WeapClass.WEAPCLASS_GRENADE).index;
        uint other = all.FirstOrDefault(x => x.weapClass != T6WeapClass.WEAPCLASS_GRENADE).index;
        rig.Check(grenade != 0 && other != 0, $"the level registers a grenade-class weapon ({grenade}) and another ({other})");
        return (grenade, other);
    }

    /// <summary>The Weapon a damage op passes to SpawnSystem_RegisterPlayerDamage for the oracle's weapon argument.</summary>
    static Func<int, uint> damageWeapon_ = w => (uint)w;

    static void RunCases(T6HudRig rig, List<(CaseData data, Func<int, uint> weapon)> cases)
    {
        T6ServerGame g = rig.Game;
        bool mapped = false;
        bool clipMapped = false, pathMapped = false;
        foreach ((CaseData c, Func<int, uint> weapon) in cases)
        {
            damageWeapon_ = weapon;
            g.SpawnTestDvars = c.Dvars;
            if (!mapped)
            {
                g.SpawnSystem_Init(false);
                mapped = true;
            }
            // the regions the generator owns: zero, then the case's pieces
            g.EnsureWorldSectorsMapped();
            g.mem.Clear(SS.Base, SS.Size);
            g.mem.Clear(0x02532b30, 0x601c);
            g.mem.Clear(0x028e7d98, 0x8000);
            g.mem.Clear(T6GameMemory.Ent(0), ENTS * T6GameMemory.GENTITY_SIZE);
            g.mem.Clear(T6GameMemory.Client(0), CLIENTS * T6GameMemory.GCLIENT_SIZE);
            g.TestClipMapHeader = null;
            g.TestGameWorldMpHeader = null;
            if (pathMapped)
                g.Database.Memory.Span(PathBase, (int)PathSize).Clear();
            if (clipMapped)
                g.Database.Memory.Span(ClipBase, (int)ClipSize).Clear();
            foreach ((uint addr, byte[] data) in c.Memory)
            {
                if (addr == PathBase)
                {
                    if (!pathMapped)
                    {
                        g.Database.Memory.Map(PathBase, PathSize, "spawn oracle GameWorldMp");
                        pathMapped = true;
                    }
                    data.CopyTo(g.Database.Memory.Span(addr, data.Length));
                    g.TestGameWorldMpHeader = PathBase;
                }
                else if (addr >= ClipBase && addr < ClipBase + ClipSize)
                {
                    if (!clipMapped)
                    {
                        g.Database.Memory.Map(ClipBase, ClipSize, "spawn oracle clipMap_t");
                        clipMapped = true;
                    }
                    data.CopyTo(g.Database.Memory.Span(addr, data.Length));
                    g.TestClipMapHeader = ClipBase;
                }
                else
                    data.CopyTo(g.mem.Bytes(addr, data.Length));
            }
            GscRandom.G_srand(c.HoldRand);

            var results = new List<(char, uint)>();
            foreach ((string name, object[] a) in c.Ops)
            {
                results.Add(RunOp(g, name, a));
                if (Environment.GetEnvironmentVariable("SPAWN_TRACE") == c.Name)
                    Console.WriteLine("trace " + name + " " + string.Join(",", Enumerable.Range(0, 8).Select(i => BitConverter.ToString(g.mem.Bytes(SS.Base + (uint)(SS.Influencers + i * SS.InfluencerStride + SS.IN_lastScore), 4).ToArray()).Replace("-", ""))));
            }

            for (int i = 0; i < c.Results.Count; ++i)
            {
                (char kind, uint bits) = c.Results[i];
                if (kind == 'n')
                    continue;
                (char gk, uint gb) = results[i];
                bool equal = kind == 'f' ? gk == 'f' && BitConverter.SingleToUInt32Bits(BitConverter.UInt32BitsToSingle(gb)) == bits || (gk == 'f' && float.IsNaN(BitConverter.UInt32BitsToSingle(gb)) && float.IsNaN(BitConverter.UInt32BitsToSingle(bits))) : gb == bits;
                rig.Check(equal, $"{c.Name} op {i} ({c.Ops[i].name}) result: port {Describe(gk, gb)} vs t6mp {Describe(kind, bits)}");
            }
            foreach ((uint addr, int len, byte[] sha) in c.Snaps)
            {
                byte[] got = SHA1.HashData(g.mem.Bytes(addr, len));
                bool ok = got.AsSpan().SequenceEqual(sha);
                rig.Check(ok, $"{c.Name} memory {addr:x8}+{len:x}" + (ok ? "" : " differs: " + FirstDiff(c, g, addr, len)));
            }
        }
        g.SpawnTestDvars = null;
        g.TestClipMapHeader = null;
        g.TestGameWorldMpHeader = null;
        if (clipMapped)
            g.Database.Memory.Unmap(ClipBase);
        if (pathMapped)
            g.Database.Memory.Unmap(PathBase);
    }

    static uint PathHash(T6ServerGame g, PathSortEntry[] buf, int n)
    {
        uint nodes = g.Database.Memory.U32(PathBase + 4 + 8);
        uint h = 2166136261;
        for (int i = 0; i < n; ++i)
        {
            foreach (uint v in new[] { (buf[i].Node - nodes) / 0x90, BitConverter.SingleToUInt32Bits(buf[i].Metric) })
                h = (h ^ v) * 16777619;
        }
        return h ^ ((uint)n * 0x9e3779b1u);
    }

    static string Describe(char kind, uint bits) =>
        kind == 'f' ? $"{BitConverter.UInt32BitsToSingle(bits):R} ({bits:x8})" : $"{bits:x8}";

    /// <summary>With a `&lt;case&gt;.final` dump next to the case (spawn_oracle.py --dump): the first differing offsets inside SpawnSystem_t.</summary>
    static string FirstDiff(CaseData c, T6ServerGame g, uint addr, int len)
    {
        string path = Path.Combine(FindCaseDir(), c.Name + ".final");
        if (!File.Exists(path) || addr != SS.Base)
            return "(no .final dump)";
        byte[] expected = File.ReadAllBytes(path);
        var sb = new System.Text.StringBuilder();
        int shown = 0;
        for (int i = 0; i < len && shown < 10; ++i)
        {
            byte got = g.mem.Bytes(addr, len)[i];
            if (got != expected[i])
            {
                sb.Append($" +0x{i:x}: port {got:x2} t6mp {expected[i]:x2};");
                shown++;
            }
        }
        return sb.ToString();
    }

    static (char, uint) RunOp(T6ServerGame g, string name, object[] a)
    {
        int I(int i) => (int)a[i];
        float F(int i) => (float)a[i];
        string? S(int i) => a.Length > i && a[i] is string s ? s : null;
        byte[]? Desc(int i) => S(i) is { } s ? System.Text.Encoding.Latin1.GetBytes(s) : null;
        switch (name)
        {
            case "sort_points":
            {
                int n = I(0);
                Span<SpawnPointRec> pts = MemoryMarshal.Cast<byte, SpawnPointRec>(g.mem.Bytes(SS.Base + (uint)SS.SpawnPoints, SS.MAX_SPAWN_POINTS * SS.SpawnPointStride));
                MsvcSort.Sort(pts, 0, n, n, new SpawnPointLess());
                return ('n', 0);
            }
            case "sortpoints_fn":
                g.SpawnSystem_SortPoints();
                return ('n', 0);
            case "set_base":
                g.SpawnSystem_SetPointsBaseWeight(I(0), [F(1), F(2), F(3)], F(4), F(5));
                return ('n', 0);
            case "clear_base":
                g.SpawnSystem_ClearPointsBaseWeight(I(0));
                return ('n', 0);
            case "cosf":
                return ('f', BitConverter.SingleToUInt32Bits(SpawnLibm.cosf(F(0))));
            case "add_point":
                return ('i', g.SpawnSystem_AddPoint(I(0), T6GameMemory.Ent(I(1))) ? 1u : 0u);
            case "update_player":
                return ('i', (uint)g.SpawnSystem_UpdateSpawnPointsForPlayer(I(0) >= 0 ? T6GameMemory.Ent(I(0)) : 0, I(1), I(2), I(3), I(4) != 0));
            case "add_sphere":
                return ('i', (uint)g.SpawnSystem_AddSphereInfluencer(I(0), [F(1), F(2), F(3)], F(4), F(5), I(6), I(7), I(8), I(9), Desc(10)));
            case "add_cylinder":
                return ('i', (uint)g.SpawnSystem_AddCylinderInfluencer(I(0), [F(1), F(2), F(3)], [F(4), F(5), F(6)], [F(7), F(8), F(9)], F(10), F(11), F(12), I(13), I(14), I(15), I(16), Desc(17)));
            case "remove_sorted":
                g.SpawnSystem_RemoveSortedInfluencer(SS.Base + (uint)(SS.Influencers + I(0) * SS.InfluencerStride));
                return ('n', 0);
            case "damage":
                g.SpawnSystem_RegisterPlayerDamage(T6GameMemory.Ent(I(0)), I(1) >= 0 ? T6GameMemory.Ent(I(1)) : 0, damageWeapon_(I(2)));
                return ('n', 0);
            case "cw_clear":
                g.CM_ClearWorldSectors([F(0), F(1), F(2)], [F(3), F(4), F(5)]);
                return ('n', 0);
            case "cw_link":
            {
                uint e = T6GameMemory.Ent(I(0));
                g.mem.I32(e + GE.r_contents) = I(1);
                for (int k = 0; k < 6; ++k)
                    g.mem.F32(e + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin) + (uint)(k * 4)) = F(3 + k);
                g.CM_LinkEntity(I(0), [F(3), F(4), F(5)], [F(6), F(7), F(8)], (uint)I(2));
                return ('n', 0);
            }
            case "cw_unlink":
                g.CM_UnlinkEntity(I(0));
                return ('n', 0);
            case "cw_area":
            {
                List<int> ids = g.SV_AreaEntities([F(0), F(1), F(2)], [F(3), F(4), F(5)], I(6), I(7));
                uint h = 2166136261;
                foreach (int id in ids)
                    h = (h ^ (uint)id) * 16777619;
                return ('i', h ^ ((uint)ids.Count * 0x9e3779b1u));
            }
            case "ent_set":
            {
                // ent, svFlags, bmodel, index, kind, contents, handler, eType, then mins3 maxs3 origin3 angles3 absmin3 absmax3
                uint e = T6GameMemory.Ent(I(0));
                g.mem.U8(e + GE.r_svFlags) = (byte)I(1);
                g.mem.U8(e + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) = (byte)I(2);
                g.mem.I16(e + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = (short)I(3);
                g.mem.U16(e + GE.classname) = I(4) == 0 ? (ushort)0x1ff : (ushort)g.scr_const[ContactClassNames[I(4)]];
                g.mem.I32(e + GE.r_contents) = I(5);
                g.mem.U8(e + GE.handler) = (byte)I(6);
                g.mem.U16(e + GE.s_eType) = (ushort)I(7);
                for (int k = 0; k < 3; ++k)
                {
                    g.mem.F32(e + GE.r_mins + (uint)(k * 4)) = F(8 + k);
                    g.mem.F32(e + GE.r_maxs + (uint)(k * 4)) = F(11 + k);
                    g.mem.F32(e + GE.r_currentOrigin + (uint)(k * 4)) = F(14 + k);
                    g.mem.F32(e + GE.r_currentAngles + (uint)(k * 4)) = F(17 + k);
                    g.mem.F32(e + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin) + (uint)(k * 4)) = F(20 + k);
                    g.mem.F32(e + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax) + (uint)(k * 4)) = F(23 + k);
                }
                return ('n', 0);
            }
            case "ent_ptrs":
            {
                uint e = T6GameMemory.Ent(I(0));
                g.mem.U32(e + (uint)GL.gentity_t.actor) = (uint)I(1);
                g.mem.U32(e + (uint)GL.gentity_t.sentient) = (uint)I(2);
                g.mem.U32(e + (uint)GL.gentity_t.vehicle) = (uint)I(3);
                g.mem.U8(e + (uint)(GL.gentity_t.field36_0x22c + 19)) = (byte)I(4);
                g.mem.U8(e + (uint)GL.gentity_t.team) = (byte)I(5);
                g.mem.U32(e + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) = (uint)I(6);
                return ('n', 0);
            }
            case "poke32":
                g.mem.U32((uint)I(0)) = (uint)I(1);
                return ('n', 0);
            case "client_set":
            {
                uint c = T6GameMemory.Client(I(0));
                g.mem.I32(c + (uint)GL.playerState_s.pm_type) = I(1);
                g.mem.I32(c + (uint)GL.playerState_s.clientNum) = I(2);
                for (int k = 0; k < 3; ++k)
                    g.mem.F32(c + (uint)GL.playerState_s.origin + (uint)(k * 4)) = F(3 + k);
                return ('n', 0);
            }
            case "class_reset":
                for (int k = 0; k < ENTS; ++k)
                    g.mem.U16(T6GameMemory.Ent(k) + GE.classname) = 0;
                return ('n', 0);
            case "item_set":
            {
                uint e = T6GameMemory.Ent(I(0));
                g.mem.U8(e + 0xc) = (byte)I(1);
                for (int k = 0; k < 3; ++k)
                    g.mem.F32(e + 0x18 + (uint)(k * 4)) = F(2 + k);
                return ('n', 0);
            }
            case "contact":
                return ('i', g.SV_EntityContact([F(1), F(2), F(3)], [F(4), F(5), F(6)], T6GameMemory.Ent(I(0))) ? 1u : 0u);
            case "touches_item":
                return ('i', g.BG_PlayerTouchesItem(T6GameMemory.Client(I(0)), T6GameMemory.Ent(I(1)), I(2)) ? 1u : 0u);
            case "nodes_cyl":
            {
                var buf = new PathSortEntry[0x400];
                int n = I(11) == 0
                    ? g.Path_NodesInCylinder([F(0), F(1), F(2)], [F(4), F(5)], I(3) != 0, F(6), F(7), buf, I(8), (uint)I(9), (uint)I(10))
                    : g.Path_NodesInCylinderUnbounded([F(0), F(1), F(2)], F(6), buf, I(8), (uint)I(9), (uint)I(10));
                return ('i', PathHash(g, buf, n));
            }
            case "nearest_node":
            {
                var buf = new PathSortEntry[0x400];
                T6ServerGame.PathBlockPlanes? planes = null;
                int np = I(11);
                if (np != 0)
                {
                    float[] nx = new float[np], ny = new float[np], dist = new float[np];
                    for (int k = 0; k < np; ++k)
                    {
                        nx[k] = F(12 + k * 3);
                        ny[k] = F(13 + k * 3);
                        dist[k] = F(14 + k * 3);
                    }
                    planes = new T6ServerGame.PathBlockPlanes(nx, ny, dist);
                }
                uint node = g.Path_NearestNodeNotCrossPlanes([F(0), F(1), F(2)], buf, (uint)I(3), F(4), planes, out int n, I(10), I(5) == 0, I(6), F(7), F(8), (uint)I(9));
                uint nodes = g.Database.Memory.U32(PathBase + 4 + 8);
                uint idx = node == 0 ? 0xffffffffu : (node - nodes) / 0x90;
                return ('i', PathHash(g, buf, n) ^ ((idx + 1) * 0x9e3779b1u));
            }
            case "traj":
            {
                uint tr = T6GameMemory.Ent(8) + 0xc;
                g.mem.U8(tr) = (byte)I(0);
                g.mem.I32(tr + 4) = I(1);
                g.mem.I32(tr + 8) = I(2);
                for (int k = 0; k < 3; ++k)
                {
                    g.mem.F32(tr + 0xc + (uint)(k * 4)) = F(4 + k);
                    g.mem.F32(tr + 0x18 + (uint)(k * 4)) = F(7 + k);
                }
                Span<float> res = stackalloc float[3];
                g.BG_EvaluateTrajectory(tr, I(3), res);
                uint h = 2166136261;
                for (int k = 0; k < 3; ++k)
                    h = (h ^ BitConverter.SingleToUInt32Bits(res[k])) * 16777619;
                return ('i', h);
            }
            case "sight":
                return ('i', (uint)g.CM_SightTracePoint(I(0), [F(1), F(2), F(3)], [F(4), F(5), F(6)], new T6ServerGame.SightContext((uint)I(7))));
            case "sight_full":
            {
                int hit = I(0);
                bool visible = g.SV_SightTracePoint(ref hit, [F(1), F(2), F(3)], [F(4), F(5), F(6)], new T6ServerGame.SightContext((uint)I(7)));
                return ('i', (uint)hit ^ ((visible ? 1u : 0u) << 31));
            }
            case "touch_run":
            {
                var log = new List<(uint, int, int)>();
                g.TouchTestHook = (touch, self, other) => log.Add((touch, T6GameMemory.EntNum(self), T6GameMemory.EntNum(other)));
                try { g.G_DoTouchTriggers(T6GameMemory.Ent(I(0))); }
                finally { g.TouchTestHook = null; }
                return ('i', TouchHash(log));
            }
            case "touch_ents":
            {
                var log = new List<(uint, int, int)>();
                int[] list = new int[a.Length - 1];
                for (int k = 0; k < list.Length; ++k)
                    list[k] = I(1 + k);
                g.TouchTestHook = (touch, self, other) => log.Add((touch, T6GameMemory.EntNum(self), T6GameMemory.EntNum(other)));
                try { g.G_TouchEnts(T6GameMemory.Ent(I(0)), list.Length, list); }
                finally { g.TouchTestHook = null; }
                return ('i', TouchHash(log));
            }
            case "cyl_axis":
                g.SpawnSystem_CalculateCylinderAxis(SS.Base + (uint)(SS.Influencers + I(0) * SS.InfluencerStride));
                return ('n', 0);
            case "cyl_length":
                g.SpawnSystem_CalculateCylinderLength(SS.Base + (uint)(SS.Influencers + I(0) * SS.InfluencerStride));
                return ('n', 0);
            case "clear_entity":
                g.SpawnSystem_ClearEntityInfluencers(T6GameMemory.Ent(I(0)));
                return ('n', 0);
            case "init":
                g.SpawnSystem_Init(I(0) == 1);
                return ('n', 0);
            case "sort_influencers":
            {
                int n = I(0);
                Span<uint> list = MemoryMarshal.Cast<byte, uint>(g.mem.Bytes(SS.Base + (uint)SS.sortedInfluencers, SS.MAX_INFLUENCERS * 4));
                MsvcSort.Sort(list, 0, n, n, new SpawnInfluencerLess(g.mem));
                return ('n', 0);
            }
            case "sort_scores":
            {
                int team = I(0), n = I(1);
                Span<int> list = MemoryMarshal.Cast<byte, int>(g.mem.Bytes(SS.Base + (uint)(team * SS.SortedStride), SS.Sorted_count));
                MsvcSort.Sort(list, 0, n, n, new SpawnPointScoreLess(g.mem, team));
                return ('n', 0);
            }
            case "run_frame":
                g.SpawnSystem_RunFrame();
                return ('n', 0);
            default:
                throw new InvalidOperationException("unknown spawn oracle op " + name);
        }
    }
}

internal sealed partial class T6ServerGame
{
    /// <summary>G_SetupWeaponDef for the spawn-damage-weapclass suite (GSpawnTests is not a member of the game).</summary>
    internal static void SpawnTestsSetupWeaponDef(T6ServerGame g) => g.G_SetupWeaponDef();
}
