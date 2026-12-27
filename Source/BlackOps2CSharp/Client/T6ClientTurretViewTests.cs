using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// hud suite "client-turret-view" (BlackOps2CSharpTests hud <install> <map> client-turret-view): the turret camera
// (Client/T6ClientTurretView.cs).
//   - Tests/VehicleOracle/turret_view_oracle.py's cases (CG_CalcTurretViewValues t6mp 007d63f0 isolated under unicorn)
//     replayed bit for bit: the camera origin, the jittered view angles and the sway state. The fixture is
//     Tests/VehicleOracle/Data/turret_view_cases.tvo (or T6_TURRET_VIEW_ORACLE).
//   - CG_GetCameraMode's turret arm, CG_GetTurretViewFov (00466e30) and the weapon CG_GetViewFov reads, with values
//     worked from the t6mp bodies; T6View's CG_GetViewFov / CG_CalcViewValues reach them.
// ============================================================================

internal static class T6ClientTurretViewTests
{
    const int In = 42, Out = 20;

    sealed class Source : IT6TurretViewSource
    {
        public int Viewlocked { get; set; }
        public int ViewlockedEntNum { get; set; } = 37;
        public byte[]? State;
        public bool HasDObj = true, HasTag = true;
        public Vector3 Tag;
        public byte[]? NextState(int entity) => entity == ViewlockedEntNum ? State : null;
        public bool TagPlayer(int entity, out bool hasDObj, out Vector3 position)
        {
            hasDObj = HasDObj && entity == ViewlockedEntNum;
            position = Tag;
            return hasDObj && HasTag;
        }
    }

    static string OracleFile()
    {
        if (Environment.GetEnvironmentVariable("T6_TURRET_VIEW_ORACLE") is { Length: > 0 } path)
            return path;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string candidate = Path.Combine(d, "Tests", "VehicleOracle", "Data", "turret_view_cases.tvo");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Run Tests/VehicleOracle/turret_view_oracle.py (or set T6_TURRET_VIEW_ORACLE) for the t6mp cases.");
    }

    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
    static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
    static Vector3 V(ReadOnlySpan<uint> c, int i) => new(F(c[i]), F(c[i + 1]), F(c[i + 2]));
    static bool Same(Vector3 v, ReadOnlySpan<uint> c, int i) => B(v.X) == c[i] && B(v.Y) == c[i + 1] && B(v.Z) == c[i + 2];

    static byte[] TurretState(uint weapon)
    {
        var image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), 37);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 0xb);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon), weapon);
        return image;
    }

    [HudSuite("client-turret-view")]
    static void Suite(T6HudRig rig)
    {
        // The weapon definitions as G_InitGame sets them up (G_SetupWeaponDef: BG_ClearWeaponDef, the default attachment).
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
        IT6WeaponDefs defs = rig.Game.WeaponDefs;
        // The oracle's weapon is index 1 with no attachment: its definition takes each case's values, and is restored.
        const uint Weapon = 1;
        T6WeaponDef def = defs.Def(Weapon);
        rig.Check(T6BgWeapons.Attachments(defs, Weapon).All(a => a is null), "weapon 1 without attachment fields has no attachment");
        var saved = (def.vProneOfs, def.horizViewJitter, def.vertViewJitter, def.swayMaxAngle, def.swayLerpSpeed, def.swayPitchScale,
            def.swayYawScale, def.swayHorizScale, def.swayVertScale, def.aimDownSight);
        T6WeaponDef none = defs.Def(0);
        var savedNone = (none.vProneOfs, none.horizViewJitter, none.vertViewJitter);
        try
        {
            Oracle(rig, defs, def);
            (none.vProneOfs, none.horizViewJitter, none.vertViewJitter) = savedNone;
            CameraModeAndFov(rig, defs, def, Weapon);
            ViewHooks(rig, defs, def, Weapon);
        }
        finally
        {
            (none.vProneOfs, none.horizViewJitter, none.vertViewJitter) = savedNone;
            (def.vProneOfs, def.horizViewJitter, def.vertViewJitter, def.swayMaxAngle, def.swayLerpSpeed, def.swayPitchScale,
                def.swayYawScale, def.swayHorizScale, def.swayVertScale, def.aimDownSight) = saved;
        }
    }

    static void Oracle(T6HudRig rig, IT6WeaponDefs defs, T6WeaponDef def)
    {
        byte[] data = File.ReadAllBytes(OracleFile());
        rig.Check(data.Length > 8 && data.AsSpan(0, 4).SequenceEqual("TVO1"u8), "a turret_view_oracle.py cases file");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        rig.Check(count >= 100 && data.Length == 8 + count * (In + Out) * 4, $"{count} cases of {In} + {Out} words");
        // The layout the oracle stages by number.
        rig.CheckEqual(GL.playerState_s.eFlags, 0x481a4 - 0x480a8, "ps.eFlags at cg +0x481a4 (007d63ff)");
        rig.CheckEqual(GL.playerState_s.viewlocked, 0x48518 - 0x480a8, "ps.viewlocked at cg +0x48518 (007d64ea)");
        rig.CheckEqual(GL.playerState_s.viewlocked_entNum, 0x4851c - 0x480a8, "ps.viewlocked_entNum at cg +0x4851c (007d6415)");
        rig.CheckEqual(GL.playerState_s.viewangles, 0x482a0 - 0x480a8, "ps.viewangles at cg +0x482a0 (007d65a1)");
        int bad = 0, errors = 0, jittered = 0, noDObj = 0, swayed = 0;
        string? first = null;
        Span<uint> c = stackalloc uint[In + Out];
        for (int n = 0; n < count; ++n)
        {
            for (int i = 0; i < c.Length; ++i)
                c[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + (n * (In + Out) + i) * 4));
            var source = new Source { Viewlocked = (int)c[1], HasDObj = c[4] != 0, HasTag = c[5] != 0, Tag = V(c, 7), State = TurretState(c[6]) };
            var view = new T6ClientTurretView(source);
            int rands = 0;
            uint r0 = c[27], r1 = c[28];
            view.Rand = () => (int)(rands++ == 0 ? r0 : r1);
            // The oracle's BG_GetWeaponDef answers the case's definition for every weapon, index 0 (the "none" weapon) too.
            foreach (T6WeaponDef d in new[] { def, defs.Def(0) })
            {
                d.vProneOfs = V(c, 16);
                d.horizViewJitter = F(c[19]);
                d.vertViewJitter = F(c[20]);
            }
            def.swayMaxAngle = F(c[21]); def.swayLerpSpeed = F(c[22]); def.swayPitchScale = F(c[23]);
            def.swayYawScale = F(c[24]); def.swayHorizScale = F(c[25]); def.swayVertScale = F(c[26]);
            view.SwayViewAngles = V(c, 29);
            view.SwayOrigin = V(c, 32);
            view.SwayAngles = V(c, 35);
            view.SwayTime = (int)c[38];
            var cg = new T6CgView { Time = (int)c[3], RenderingThirdPerson = (int)c[2], Vieworg = V(c, 39), RefdefViewAngles = V(c, 13) };
            cg.Predicted.EFlags = c[0];
            cg.Predicted.ViewanglesPitch = F(c[10]); cg.Predicted.ViewanglesYaw = F(c[11]); cg.Predicted.ViewanglesRoll = F(c[12]);
            bool error = false;
            try { view.CalcTurretViewValues(defs, cg); }
            catch (T6ComError e) when (e.Code == 1 && e.Text == "\u0015Turret has no bone: tag_player") { error = true; }
            ReadOnlySpan<uint> o = c[In..];
            bool ok = error == (o[16] != 0);
            if (!error)
                ok = ok && Same(cg.Vieworg, o, 0) && Same(cg.RefdefViewAngles, o, 3) && Same(view.SwayViewAngles, o, 6) && Same(view.SwayOrigin, o, 9)
                    && Same(view.SwayAngles, o, 12) && view.SwayTime == (int)o[15] && rands == (int)o[17];
            if (error) ++errors;
            if (rands == 2) ++jittered;
            if (c[4] == 0 && c[0] != 0) ++noDObj;
            if (!error && (c[33] != o[10] || c[34] != o[11])) ++swayed;
            if (!ok)
            {
                ++bad;
                first ??= $"case {n}: eFlags 0x{c[0]:x} viewlocked {c[1]} third {c[2]} time {(int)c[3]} dobj {c[4]} tag {c[5]} weapon 0x{c[6]:x}: " +
                    $"vieworg {cg.Vieworg} want {V(o, 0)}, angles {cg.RefdefViewAngles} want {V(o, 3)}, sway origin {view.SwayOrigin} want {V(o, 9)}, " +
                    $"sway angles {view.SwayAngles} want {V(o, 12)}, last angles {view.SwayViewAngles} want {V(o, 6)}, time {view.SwayTime} want {(int)o[15]}, " +
                    $"rands {rands} want {o[17]}, error {error} want {o[16]}";
            }
        }
        rig.Check(bad == 0, $"CG_CalcTurretViewValues 007d63f0 bit-identical to t6mp over {count} cases ({bad} differ; {first})");
        rig.Check(errors > 0 && jittered > 20 && noDObj > 0 && swayed > 50,
            $"the cases cover the missing tag ({errors}), the view jitter ({jittered}), no DObj ({noDObj}) and a moving sway ({swayed})");
    }

    static void CameraModeAndFov(T6HudRig rig, IT6WeaponDefs defs, T6WeaponDef def, uint weapon)
    {
        var source = new Source { Viewlocked = 1, State = TurretState(weapon) };
        var view = new T6ClientTurretView(source);
        var ps = new T6PlayerState();
        // CG_GetCameraMode 0049527a..004952a5.
        rig.Check(!view.CameraMode(ps), "no camera mode 5 without eFlags 0x300");
        ps.EFlags = 0x4300;
        rig.Check(!view.CameraMode(ps), "nor in a vehicle (eFlags 0x4000 is tested first, 00495148)");
        ps.EFlags = 0x100;
        source.ViewlockedEntNum = 0x3ff;
        rig.Check(!view.CameraMode(ps), "nor without a view-locked entity (00495286)");
        source.ViewlockedEntNum = 37;
        rig.Check(view.CameraMode(ps) && !view.RemoteControlled, "eFlags 0x100 with a view-locked entity: mode 5, not remote-controlled");
        ps.EFlags = 0x300; ps.EFlags2 = 0x10000000;
        rig.Check(view.CameraMode(ps) && view.RemoteControlled, "eFlags2 0x10000000 latches the remote-control flag (cg +0x64a25)");
        // CG_GetPlayerTurretWeapon 004db970 / 005b4280.
        rig.CheckEqual(view.TurretWeapon(), weapon, "the turret weapon is the view-locked centity's nextState.weapon");
        rig.CheckEqual(view.ViewWeapon(77), weapon, "CG_GetViewFov reads the turret's weapon");
        source.State = TurretState(0x100);
        rig.CheckEqual(view.ViewWeapon(77), 77u, "a turret weapon of index 0 leaves the player's own (005b42bb)");
        source.Viewlocked = 0;
        source.State = TurretState(weapon);
        rig.CheckEqual(view.TurretWeapon(), 0u, "no turret weapon without ps.viewlocked");
        source.Viewlocked = 1;

        // CG_GetTurretViewFov 00466e30.
        var cg = new T6CgView();
        ps.EFlags = 0x300; ps.EFlags2 = 0;
        def.aimDownSight = false;
        ps.FWeaponPosFrac = 1.0f;
        rig.CheckEqual(view.GetTurretViewFov(defs, cg, ps), 55.0f, "a turret weapon without aimDownSight: 55 degrees");
        def.aimDownSight = true;
        float zoomFov = T6BgWeapons.GetADSZoomFOV(defs, weapon).Fov1;
        float zoomed = zoomFov < 55.0f ? zoomFov : 55.0f;
        rig.CheckEqual(view.GetTurretViewFov(defs, cg, ps), zoomed, $"at full ADS: the first zoom fov, at most 55 ({zoomFov})");
        ps.FWeaponPosFrac = 0.0f;
        rig.CheckEqual(view.GetTurretViewFov(defs, cg, ps), 55.0f, "at the hip: 55 degrees");
        foreach (bool toAds in new[] { true, false })
        {
            cg.PositionToAds = toAds;
            float zoomFrac = toAds ? T6BgWeapons.GetADSZoomInFrac(defs, weapon) : T6BgWeaponsView.GetADSZoomOutFrac(defs, weapon);
            foreach (float frac in new[] { 0.1f, 0.5f, 0.9f })
            {
                ps.FWeaponPosFrac = frac;
                float t = frac - (1.0f - zoomFrac);
                float expected = !(t > 0.0f) || !(t / zoomFrac > 0.0f) ? 55.0f : 55.0f - (55.0f - zoomed) * (t / zoomFrac);
                rig.CheckEqual(view.GetTurretViewFov(defs, cg, ps), expected, $"fraction {frac}, {(toAds ? "zooming in" : "zooming out")} (zoom fraction {zoomFrac})");
            }
        }
        source.State = TurretState(0x100);
        rig.CheckEqual(view.GetTurretViewFov(defs, cg, ps), 55.0f, "a turret without a weapon: 55 degrees");
    }

    // T6View's hooks: CG_GetViewFov's turret arm (0047768d..004776bc) and CG_CalcViewValues' mode 5 arm (007d6c03).
    static void ViewHooks(T6HudRig rig, IT6WeaponDefs defs, T6WeaponDef def, uint weapon)
    {
        using IDisposable? binding = T6ViewWeaponDef.Source is null || ReferenceEquals(T6ViewWeaponDef.Source, defs) ? T6ViewWeaponDef.Bind(defs) : null;
        rig.Check(ReferenceEquals(T6ViewWeaponDef.Source, defs), "the view reads the rig's weapon definitions");
        if (!ReferenceEquals(T6ViewWeaponDef.Source, defs))
            return;
        var d = new T6ViewDvars();
        var source = new Source { Viewlocked = 1, State = TurretState(weapon), Tag = new(100.0f, 200.0f, 300.0f) };
        var cg = new T6CgView { Time = 5000 };
        T6PlayerState ps = cg.Predicted;
        ps.EFlags = 0x300;
        ps.WeaponData = 0;
        ps.Origin = new(1.0f, 2.0f, 3.0f);
        ps.ViewanglesPitch = 10.0f; ps.ViewanglesYaw = 45.0f; ps.ViewanglesRoll = 2.0f;
        def.aimDownSight = false;
        def.vProneOfs = new(1.5f, -2.5f, 4.0f);
        def.horizViewJitter = def.vertViewJitter = 0.0f;
        bool trapped = false;
        try { T6View.GetViewFov(cg, ps, d, false); }
        catch (NotSupportedException) { trapped = true; }
        rig.Check(trapped, "CG_GetViewFov on a turret without the cgame entities is a loud trap");
        trapped = false;
        try { T6View.CalcViewValues(cg, 0, d, 1.7777778f); }
        catch (NotSupportedException) { trapped = true; }
        rig.Check(trapped, "and so is CG_CalcViewValues");
        cg.TurretView = new T6ClientTurretView(source);
        rig.CheckEqual(T6View.GetViewFov(cg, ps, d, false), 55.0f * d.CgFovScale, "CG_GetViewFov on a mounted turret: CG_GetTurretViewFov's 55 degrees times cg_fovScale");
        ps.EFlags2 = 0x10000000;
        float remote = T6View.GetWeaponViewFov(cg, ps, weapon, d.CgFov, false, d.CgUseWeaponBasedVariableZoom);
        rig.CheckEqual(T6View.GetViewFov(cg, ps, d, false), (float)((double)d.CgFovScale * remote),
            "a remote-controlled turret keeps the turret weapon's view fov (004776a9)");
        ps.EFlags2 = 0;
        T6View.CalcViewValues(cg, 0, d, 1.7777778f);
        Vector3 expected = new(1.5f + 100.0f, -2.5f + 200.0f, 4.0f + 300.0f);
        rig.Check(cg.Vieworg == expected, $"CG_CalcViewValues puts the camera on tag_player plus the weapon's offset ({cg.Vieworg}, expected {expected})");
        rig.Check(cg.RefdefViewAngles == new Vector3(10.0f, 45.0f, 2.0f), $"with ps.viewangles whole ({cg.RefdefViewAngles})");
        rig.CheckEqual(cg.TurretView.SwayTime, 5000, "the sway history starts at cg.time");
        source.HasDObj = false;
        T6View.CalcViewValues(cg, 0, d, 1.7777778f);
        rig.Check(cg.Vieworg == ps.Origin, $"a turret without a client DObj leaves the camera at ps.origin ({cg.Vieworg})");
    }
}
