using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("grenade-rolling")]
    static void CheckGrenadeRolling(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.RegisterMissileDvars();
        string[] names = ["grenadeBumpFreq", "grenadeBumpMag", "grenadeBumpMax", "grenadeWobbleFreq",
            "grenadeWobbleFwdMag", "grenadeWobbleSideDamp", "grenadeWobbleSideMag", "grenadeCurveMax"];
        float[] saved = names.Select(g.DvarFloatOrZero).ToArray();
        float savedGravity = g.Dvar("bg_gravity")!.Current.Value;
        bool savedRolling = g.Dvar("grenadeRollingEnabled")!.Current.Enabled;
        uint savedRandom = g.animHoldrand_;
        uint ent = g.G_Spawn();
        uint delta = ent + GE.s_pos + TrajectoryDelta;
        try
        {
            foreach (string name in names) g.Dvar(name)!.Current.Value = 0;
            g.Dvar("bg_gravity")!.Current.Value = 800;
            g.Dvar("grenadeRollingEnabled")!.Current.Enabled = true;
            uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
            var def = g.WeaponDefs.Def(frag);
            rig.Check(def.isRollingGrenade != 0, "authored frag enables retail rolling behavior");
            g.mem.U8(ent + GE.s_pos) = 6;
            g.mem.F32(delta) = 100; g.mem.F32(delta + 4) = g.mem.F32(delta + 8) = 0;
            bool roll = g.GrenadeBounceVelocity([100, 0, 0], 0, Vector3.UnitZ, 0, def, ent + GE.s_pos, false,
                out float slideSpeed, out Vector3 slideDir);
            rig.Check(roll && slideSpeed == 100 && slideDir == Vector3.UnitX,
                "rolling exposes pre-friction tangent speed and direction");
            g.mem.F32(delta) = 100; g.mem.F32(delta + 4) = g.mem.F32(delta + 8) = 0;
            roll = g.GrenadeBounceVelocity([100, 0, -25], -25, Vector3.UnitZ, 0, def, ent + GE.s_pos, false,
                out slideSpeed, out slideDir);
            rig.Check(!roll && slideSpeed == 0 && slideDir == Vector3.Zero,
                "impact magnitude exactly25 excludes shallow rolling and clears slide outputs");
            // Suppress the lateral trace while exercising the independent curve/RNG ownership.
            g.Dvar("grenadeWobbleSideDamp")!.Current.Value = 1;
            var flat = new T6MissileTrace { Normal = Vector3.UnitZ };
            void Velocity() { g.mem.F32(delta) = 100; g.mem.F32(delta + 4) = g.mem.F32(delta + 8) = 0; }
            const uint seed = 1234567;
            uint oneDraw = unchecked(seed * 0x343fdu + 0x269ec3u);
            uint twoDraws = unchecked(oneDraw * 0x343fdu + 0x269ec3u);
            Velocity();
            g.animHoldrand_ = seed;
            g.mem.F32(ent + 0x280) = 1;
            g.mem.F32(ent + 0x284) = .25f;
            g.BounceMissileRolling(ent, flat, 100, Vector3.UnitX);
            rig.CheckEqual(g.animHoldrand_, oneDraw, "rolling bump samples RNG even when bump frequency is zero");
            rig.CheckEqual(g.mem.F32(ent + 0x280), 1f, "zero wobble frequency preserves phase");
            rig.CheckEqual(g.mem.F32(ent + 0x284), .25f, "existing curve seed is retained");
            rig.CheckEqual(g.mem.F32(delta), 100f, "zero bump/curve and unchanged sine preserve tangent velocity");
            rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryBase + 4), 0f, "rolling angular yaw follows the velocity");
            rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryBase + 8), 90f, "rolling angular base uses retail quarter turn");
            rig.CheckEqual(BitConverter.SingleToInt32Bits(g.mem.F32(ent + GE.s_apos + TrajectoryDelta)), 0x448f3d54,
                "100-unit rolling velocity uses the client SSE circumference/divide/multiply order");
            rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryDelta + 4), 0f, "rolling clears yaw angular velocity");
            rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryDelta + 8), 0f, "rolling clears roll angular velocity");
            g.animHoldrand_ = seed;
            g.mem.F32(ent + 0x284) = 0;
            Velocity();
            g.BounceMissileRolling(ent, flat, 100, Vector3.UnitX);
            rig.CheckEqual(g.animHoldrand_, twoDraws, "zero curve seed takes a second source RNG draw");
            float expectedCurve = (float)((double)(int)(twoDraws >> 17) / 32768.0 * 2.0 - 1.0);
            rig.CheckEqual(g.mem.F32(ent + 0x284), expectedCurve, "curve seed uses the wide source random*2−1 result");
            g.animHoldrand_ = seed;
            g.mem.F32(ent + 0x284) = 0;
            g.mem.F32(ent + 0x280) = 1;
            Velocity();
            g.BounceMissileRolling(ent, new T6MissileTrace { Normal = new(0, 0, .7f) }, 100, Vector3.UnitX);
            rig.CheckEqual(g.animHoldrand_, oneDraw, "normal at exactly .7 excludes curve/wobble initialization");
            rig.CheckEqual(g.mem.F32(ent + 0x284), 0f, "excluded wobble gate does not invent a curve seed");
            g.animHoldrand_ = seed;
            g.mem.F32(ent + 0x280) = 7;
            Velocity();
            g.BounceMissileRolling(ent, flat, 100, Vector3.UnitX);
            rig.CheckEqual(g.mem.F32(ent + 0x280), 7f - BitConverter.Int32BitsToSingle(0x40c90fd0),
                "phase wraps with the authored float 2PI constant");
            g.Dvar("grenadeBumpFreq")!.Current.Value = 1;
            g.Dvar("grenadeBumpMag")!.Current.Value = 1;
            g.Dvar("grenadeBumpMax")!.Current.Value = 40;
            Velocity();
            g.BounceMissileRolling(ent, flat, 100, new(0, 0, 25));
            rig.CheckEqual(g.mem.F32(delta + 8), 0f, "bump at gravity*.05 threshold cannot lift the grenade");
            g.Dvar("grenadeBumpMax")!.Current.Value = 41;
            Velocity();
            g.BounceMissileRolling(ent, flat, 100, new(0, 0, 25));
            rig.CheckEqual(g.mem.F32(delta + 8), 41f, "bump above gravity*.05 applies capped normal impulse");
        }
        finally
        {
            for (int i = 0; i < names.Length; ++i) g.Dvar(names[i])!.Current.Value = saved[i];
            g.Dvar("bg_gravity")!.Current.Value = savedGravity;
            g.Dvar("grenadeRollingEnabled")!.Current.Enabled = savedRolling;
            g.animHoldrand_ = savedRandom;
            g.G_FreeEntity(ent);
        }
    }
}
