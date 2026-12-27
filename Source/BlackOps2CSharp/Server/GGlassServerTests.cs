using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// Z-12: the server glass (GGlassServer.cs) on the level's real Glasses asset (zm_transit: Town). A bullet fired at a window
// through Bullet_Fire cracks / shatters it (G_LocationalTrace's glass pass -> Bullet_Process -> GlassSv_Damage); the
// shattered record leaves the traces and the area query; the snapshot's glass section (GlassesServer::WriteSnapshotToClient)
// carries the state and the hit. Then the damage rules, the crack decay of GlassesServer::Update, the radius damage,
// MissileImpact's glass arm and GlassSv_Touch's dive-to-prone arm.
internal sealed partial class T6ServerGame
{
    [HudSuite("server-glass")]
    static void CheckServerGlass(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        try { RunServerGlass(rig, g); }
        finally { g.GlassesServer_Shutdown(); }
    }

    static void RunServerGlass(T6HudRig rig, T6ServerGame g)
    {
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.Dvars.Dvar_RegisterFloat("bulletrange"u8, 8192.0f, 0.0f, 65536.0f, 0x100, "");
        g.Dvars.Dvar_RegisterInt("penetrationCount"u8, 5, 0, 5, 0x100, "");
        g.Dvars.Dvar_RegisterBool("sv_clientSideBullets"u8, true, 0x100, "");
        XMemory m = g.Database.Memory;

        // ---- GlassesServer::Init over the level's Glasses asset ----
        g.GlassesServer_Init();
        uint count = g.svGlassCount;
        int assets = g.Database.AssetsOfType(XAssetType.Glasses).Count();
        uint assetCount = 0;
        foreach (var entry in g.Database.AssetsOfType(XAssetType.Glasses)) { assetCount = m.U32(entry.Header + L.Glasses.numGlasses); break; }
        rig.CheckEqual(count, assetCount, $"one record per glass of the first Glasses asset ({assets} Glasses assets)");
        if (count == 0)
        {
            // A level without glass (zm_transit: Town's windows are not glass): no records, no snapshot section.
            rig.Check(g.GlassSv_BuildSnapshot() is null && g.GlassSv_AreaGlasses(new(-1e9f), new(1e9f), 0x400).Count == 0,
                "no glass: no snapshot section (0061e26d), nothing in the area query");
            return;
        }
        rig.CheckEqual(g.DvarFloat("glassDamageMultiplier"), 1.0f, "glassDamageMultiplier registers at 1");
        bool initOk = true;
        for (uint i = 0; i < count; ++i)
        {
            ref T6GlassServer rec = ref g.svGlasses[i];
            float maxHealth = (float)m.I32(m.U32(rec.Glass + L.Glass.glassDef) + L.GlassDef.maxHealth);
            initOk &= rec.State == i << 4 && rec.Health == maxHealth && rec.StateChangeTime == 0;
        }
        rig.Check(initOk, "every record: intact, its index in bits 4..15, the definition's maxHealth, change time 0");
        byte[]? intactSnapshot = g.GlassSv_BuildSnapshot();
        rig.Check(intactSnapshot is not null && DecodeGlassSnapshot(intactSnapshot) is { Full: true } s0 && s0.States.Length == count &&
            s0.States.All(s => s.State == 0), "the snapshot section of an intact level: the full table, every state 0");

        // ---- a window the bullet mask's point trace hits: through its bounds' thinnest axis ----
        int target = -1;
        Vector3 start = default, end = default;
        for (uint i = 0; i < count && target < 0; ++i)
        {
            uint glass = g.svGlasses[i].Glass;
            Vector3 lo = g.GlassVec(glass + L.Glass.absmin), hi = g.GlassVec(glass + L.Glass.absmax);
            Vector3 size = hi - lo, center = (lo + hi) * 0.5f;
            Vector3 axis = size.X <= size.Y && size.X <= size.Z ? Vector3.UnitX : size.Y <= size.Z ? Vector3.UnitY : Vector3.UnitZ;
            Vector3 a = center + axis * 24f, b = center - axis * 24f;
            T6Trace t = g.G_LocationalTrace(a, b, 0x3ff, 0x280e833);
            if (t.HitType == T6TraceHitType.Glass && t.HitId == i)
            {
                target = (int)i;
                start = a;
                end = b;
            }
        }
        rig.Check(target >= 0, $"G_LocationalTrace's glass pass hits a window (record {target})");
        if (target < 0) return;
        uint id = (uint)target;
        T6Trace hit = g.G_LocationalTrace(start, end, 0x3ff, 0x280e833);
        rig.Check(hit.Cflags == 0x10 && hit.ModelIndex == 0 && hit.PartGroup == 0 && hit.BoneIndex == 0,
            "a glass hit: contents 0x10, no model / part / bone");
        rig.Check(g.G_LocationalTrace(start, end, 0x3ff, 0x280e833 & ~0x10u).HitType != T6TraceHitType.Glass,
            "a mask without glass (0x10) skips the glass pass");

        // ---- the bullet: Bullet_Fire from a connected player through the window ----
        uint weapon = 0;
        foreach (string name in new[] { "m1911_zm", "fiveseven_zm", "fiveseven_mp", "m14_zm" })
            if (((weapon = g.G_GetWeaponForFullName(name)) & 0xff) != 0) break;
        rig.Check((weapon & 0xff) != 0, "a bullet weapon is registered");
        rig.ConnectPlayer(0, 1);
        uint ent = T6GameMemory.Ent(0);
        Vector3 forward = Vector3.Normalize(end - start);
        Vector3 right = MathF.Abs(forward.Z) < 0.9f ? Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ)) : Vector3.UnitX;
        var wp = new T6WeaponParms
        {
            Weapon = weapon, Variant = g.WeaponDefs.Variant(weapon), Def = g.WeaponDefs.Def(weapon),
            Forward = forward, Right = right, Up = Vector3.Cross(right, forward), MuzzleTrace = start,
        };
        float before = g.svGlasses[id].Health;
        g.level_time = 5000;
        int shots = 0;
        while ((g.svGlasses[id].State & 0xf) != 2 && shots < 64)
        {
            g.Bullet_Fire(ent, 0.0f, wp, ent, g.level_time);
            ++shots;
            if (shots == 1)
                rig.Check(g.svGlasses[id].Health < before && (g.svGlasses[id].State & 0xf) != 0,
                    $"the first shot damages the window (health {before} -> {g.svGlasses[id].Health}, state {g.svGlasses[id].State & 0xf})");
        }
        T6GlassServer shot = g.svGlasses[id];
        rig.CheckEqual(shot.State & 0xf, 2u, $"the window shatters ({shots} shots)");
        rig.Check(shot.Health <= 0.0f && shot.StateChangeTime == 5000 && shot.HitDir == wp.Forward,
            "shattered: no health, change time level.time, hit direction the bullet's");
        float along = Vector3.Dot(shot.HitPos - start, forward);
        rig.Check(along > 0.0f && along < 48.0f && Vector3.Distance(start + forward * along, shot.HitPos) < 0.01f,
            "the hit position lies on the shot inside the window's span");
        rig.Check(g.G_LocationalTrace(start, end, 0x3ff, 0x280e833) is var after &&
            !(after.HitType == T6TraceHitType.Glass && after.HitId == target), "a shattered window leaves the point trace");
        uint shotGlass = shot.Glass;
        rig.Check(!g.GlassSv_AreaGlasses(g.GlassVec(shotGlass + L.Glass.absmin), g.GlassVec(shotGlass + L.Glass.absmax), 0x400).Contains(shotGlass),
            "a shattered window leaves GlassSv_AreaGlasses (the GJK glass domain)");

        // ---- the snapshot section ----
        byte[]? section = g.GlassSv_BuildSnapshot();
        var full = section is null ? null : DecodeGlassSnapshot(section);
        rig.Check(full is { Full: true } && full.States.Length == count && full.States[id].State == 2 &&
            full.States[id].HitPos == shot.HitPos && full.States[id].HitDir == shot.HitDir &&
            full.States.Where((s, i) => i != id).All(s => s.State == (g.svGlasses[s.Index].State & 0xf)),
            "the full snapshot table carries the shattered window's state, hit position and direction");
        var none = DecodeGlassSnapshot(g.GlassSv_BuildSnapshot(sinceTime: 5001)!);
        rig.Check(none.NoChange, "with a delta base after the change: bit 0 and the marker only");
        var delta = DecodeGlassSnapshot(g.GlassSv_BuildSnapshot(sinceTime: 5000)!);
        uint changedCount = (uint)Enumerable.Range(0, (int)count).Count(i => g.svGlasses[i].StateChangeTime >= 5000);
        uint shatteredCount = (uint)Enumerable.Range(0, (int)count).Count(i => (g.svGlasses[i].State & 0xf) == 2);
        uint changedShattered = (uint)Enumerable.Range(0, (int)count).Count(i => g.svGlasses[i].StateChangeTime >= 5000 && (g.svGlasses[i].State & 0xf) == 2);
        bool expectFull = !((shatteredCount * 96 + count) * 2 > (changedCount + changedShattered * 16) * 12);
        rig.Check(delta.Full == expectFull && (expectFull || delta.States.Any(s => s.Index == id && s.State == 2 && s.HitPos == shot.HitPos)),
            $"with a delta base at the change: the smaller encoding (full {expectFull})");
        var snapshot = g.SV_BuildClientSnapshot(0);
        rig.Check(snapshot.Extensions.TryGetValue(GlassStateExtension, out var carried) && carried.AsSpan().SequenceEqual(section),
            "SV_BuildClientSnapshot carries the glass section as the t6.glass extension");

        // ---- GlassSv_Damage's rules ----
        uint[] intact = Enumerable.Range(0, (int)count).Select(i => (uint)i).Where(i => (g.svGlasses[i].State & 0xf) == 0).Take(4).ToArray();
        if (intact.Length >= 4)
        {
            uint a = intact[0], b = intact[1], c = intact[2], d = intact[3];
            float healthB = g.svGlasses[b].Health;
            g.GlassSv_Damage(b, 4, 1, Vector3.Zero, Vector3.UnitX);
            rig.Check(g.svGlasses[b].Health == healthB && (g.svGlasses[b].State & 0xf) == 0,
                "under 5 * multiplier with a non-shattering means: no effect");
            g.level_time = 6000;
            g.GlassSv_Damage(a, 1, 3, new Vector3(1, 2, 3), Vector3.UnitY);
            rig.Check((g.svGlasses[a].State & 0xf) == 2 && g.svGlasses[a].Health == 0.0f && g.svGlasses[a].HitPos == new Vector3(1, 2, 3) &&
                g.svGlasses[a].StateChangeTime == 6000, "means 3 (splash) shatters outright at any damage");
            if (healthB > 6.0f)
            {
                uint seed = g.SharedHoldrand;
                g.GlassSv_Damage(b, 5, 1, Vector3.Zero, Vector3.UnitX);
                float rate = (float)T6GrenadeMath.FlrandX87(ref seed, 1.0f, 10.0f);
                rig.Check((g.svGlasses[b].State & 0xf) == 1 && g.svGlasses[b].Health == healthB - 5.0f &&
                    g.svGlasses[b].CrackedDamageRate == rate && g.svGlasses[b].StateChangeTime == 6000,
                    "5 damage with means 1 cracks: health - (int)(5 * 1), the crack rate flrand(1, 10)");
                // GlassesServer::Update: the crack decays rate * multiplier * frametime / 1000 a frame, then shatters
                g.LevelI32(GL.level_locals_t.frametime) = 50;
                float h0 = g.svGlasses[b].Health;
                g.GlassesServer_Update();
                float loss = rate * 1.0f;
                loss *= 50.0f;
                loss *= 0.00100000005f;
                rig.CheckEqual(g.svGlasses[b].Health, h0 - loss, "one Update frame of crack decay");
                int frames = 1;
                g.level_time = 7000;
                while ((g.svGlasses[b].State & 0xf) == 1 && frames < 100000)
                {
                    g.GlassesServer_Update();
                    ++frames;
                }
                rig.Check((g.svGlasses[b].State & 0xf) == 2 && g.svGlasses[b].HitPos == Vector3.Zero && g.svGlasses[b].HitDir == Vector3.Zero &&
                    g.svGlasses[b].StateChangeTime == 7000, $"the crack shatters by itself with no hit ({frames} frames)");
            }
            // GlassSv_RadiusDamage at the glass origin: the direction is up, scaled by 1 + damage / maxHealth
            Vector3 originC = g.GlassVec(g.svGlasses[c].Glass + L.Glass.origin);
            float maxC = (float)m.I32(m.U32(g.svGlasses[c].Glass + L.Glass.glassDef) + L.GlassDef.maxHealth);
            g.GlassSv_RadiusDamage([originC.X, originC.Y, originC.Z], 4.0f, 1.0f, null, 1000.0f, 1000.0f, 3);
            rig.Check((g.svGlasses[c].State & 0xf) == 2 && g.svGlasses[c].HitDir == new Vector3(0, 0, 1000.0f / maxC + 1.0f) &&
                g.svGlasses[c].HitPos == originC, "radius damage at the glass origin shatters it along up * (1 + damage / maxHealth)");

            // GlassSv_Touch: a player diving to prone through the glass breaks it along its velocity, at its origin
            uint client = T6GameMemory.Client(0);
            g.mem.U32(client + GL.playerState_s.pm_flags) |= 0x200000;
            g.WriteVec(client + GL.playerState_s.velocity, [0f, 200f, 0f]);
            g.WriteVec(client + GL.playerState_s.origin, [10f, 20f, 30f]);
            var pm = new T6Pmove { NumGlassTouch = 1 };
            pm.TouchGlasses[0] = (int)d;
            g.ClientImpacts(ent, pm);
            rig.Check((g.svGlasses[d].State & 0xf) == 2 && g.svGlasses[d].HitDir == Vector3.UnitY &&
                g.svGlasses[d].HitPos == new Vector3(10f, 20f, 30f) && g.svGlasses[d].Health == 0.0f,
                "ClientImpacts -> GlassSv_Touch: dive-to-prone through the glass shatters it along the velocity");
        }

        // ---- MissileImpact's glass arm: the glass takes the weapon damage (MOD_IMPACT), the missile flies on ----
        uint next = Enumerable.Range(0, (int)count).Select(i => (uint)i).FirstOrDefault(i => (g.svGlasses[i].State & 0xf) == 0, uint.MaxValue);
        uint grenade = 0;
        foreach (string name in new[] { "frag_grenade_zm", "frag_grenade_mp" })
            if (((grenade = g.G_GetWeaponForFullName(name)) & 0xff) != 0) break;
        rig.Check(next != uint.MaxValue && (grenade & 0xff) != 0, "an intact glass and a grenade weapon remain for the missile arm");
        if (next != uint.MaxValue && (grenade & 0xff) != 0)
        {
            uint missile = g.G_Spawn();
            g.mem.U8(missile + GE.s_pos) = 3;
            g.mem.U32(missile + (uint)GL.entityState_s.weapon) = grenade;
            g.mem.F32(missile + GE.s_pos + TrajectoryDelta) = 0f;
            g.mem.F32(missile + GE.s_pos + TrajectoryDelta + 4) = 0f;
            g.mem.F32(missile + GE.s_pos + TrajectoryDelta + 8) = -300f;
            g.WriteVec(missile + GE.r_currentOrigin, [4f, 5f, 6f]);
            var tr = new T6MissileTrace { HitType = 4, HitId = (int)next, Fraction = .5f, Normal = Vector3.UnitZ };
            g.MissileImpact(missile, tr, -Vector3.UnitZ, new Vector3(4f, 5f, 6f));
            int damage = g.WeaponDefs.Def(grenade).damage[0];
            rig.Check(damage < 5 ? (g.svGlasses[next].State & 0xf) != 2 : (g.svGlasses[next].State & 0xf) == 2 &&
                g.svGlasses[next].HitPos == new Vector3(4f, 5f, 6f) && g.svGlasses[next].HitDir == -Vector3.UnitZ,
                $"a missile hitting glass shatters it (MOD_IMPACT, damage {damage}) along its unit velocity at its origin");
            rig.Check(g.mem.U8(missile + GE.r_inuse) != 0, "the missile is not freed by the glass");
        }
    }

    internal sealed record GlassSnapshotRecord(uint Index, uint State, Vector3 HitPos, Vector3 HitDir);
    internal sealed record GlassSnapshotSection(bool NoChange, bool Full, GlassSnapshotRecord[] States);

    /// <summary>Reads the bitstream GlassSv_BuildSnapshot writes (the inverse of the msg_t writes; test-side).</summary>
    internal static GlassSnapshotSection DecodeGlassSnapshot(byte[] data)
    {
        int cursize = 0, bit = 0;
        bool ReadBit()
        {
            if ((bit & 7) == 0) { bit = cursize * 8; ++cursize; }
            bool one = (data[bit >> 3] & (1 << (bit & 7))) != 0;
            ++bit;
            return one;
        }
        uint ReadBits(int n) { uint v = 0; for (int i = 0; i < n; ++i) if (ReadBit()) v |= 1u << i; return v; }
        short ReadShort() { short v = BitConverter.ToInt16(data, cursize); cursize += 2; return v; }
        float ReadFloat() { float v = BitConverter.ToSingle(data, cursize); cursize += 4; return v; }
        GlassSnapshotRecord Record(uint index)
        {
            uint state = ReadBits(2);
            if (state != 2) return new(index, state, default, default);
            Vector3 p = new(ReadFloat(), ReadFloat(), ReadFloat()), d = new(ReadFloat(), ReadFloat(), ReadFloat());
            return new(index, state, p, d);
        }
        if (!ReadBit())
        {
            if (ReadShort() != 0x75ca) throw new InvalidDataException("glass section: no end marker");
            return new(true, false, []);
        }
        bool full = ReadBit();
        int n = ReadShort();
        var states = new GlassSnapshotRecord[n];
        for (int i = 0; i < n; ++i)
            states[i] = Record(full ? (uint)i : ReadBits(10));
        if (ReadShort() != 0x75ca) throw new InvalidDataException("glass section: no end marker");
        if (cursize != data.Length) throw new InvalidDataException("glass section: trailing bytes");
        return new(false, full, states);
    }
}
