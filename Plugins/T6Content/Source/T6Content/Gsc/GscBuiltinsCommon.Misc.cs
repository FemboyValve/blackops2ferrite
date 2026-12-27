using static T6.Content.Gsc.GscVm;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the remaining parameter-only builtins of common_functions, transcribed from t6mp: the shared constant stubs,
// gettime, the random builtins over the game's random stream (GscRandom: G_irand / G_flrand), istring, difftrack and
// difftrackangle.
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    static void RegisterMisc()
    {
        // 0083dbc0: Scr_AddInt(0) — isgodmode, shouldmonitorai, is_ps3, is_xenon, is_wiiu, sessionmodeiszombiesgame,
        // reloadonnunchuk, reloadonwiiumote. 008515a0: Scr_AddInt(1) — ismp, is_pc. 00909e90: an empty body (ret) —
        // rpc, logstring, bbprint, profilelog_*, addargus, removeargus, forceyellowdot, disableyellowdot,
        // allowcamerarotation and the dev file functions.
        GscNatives.Register(0x0083dbc0, GScr_ReturnFalse);
        GscNatives.Register(0x008515a0, GScr_ReturnTrue);
        GscNatives.Register(0x00909e90, GScr_Nothing);
        GscNatives.Register(0x0083dba0, GScr_GetTime);
        GscNatives.Register(0x0083dbd0, GScr_RandomInt);
        GscNatives.Register(0x0083dc10, GScr_RandomFloat);
        GscNatives.Register(0x0083dc50, GScr_RandomIntRange);
        GscNatives.Register(0x0083dca0, GScr_RandomFloatRange);
        GscNatives.Register(0x0083e050, GScr_IString);
        GscNatives.Register(0x0083e420, GScr_DiffTrack);
        GscNatives.Register(0x0083e4b0, GScr_DiffTrackAngle);
        GscNatives.Register(0x0065df50, GScr_SpawnStruct);
        // Client 004c6930 pushes SCRIPTINSTANCE_CLIENT and calls the same
        // Scr_SpawnStruct(00625e20) as the server wrapper. The supplied
        // instance owns both the allocation and its VM stack reference.
        GscNatives.Register(0x004c6930, GScr_SpawnStruct);
        GscNatives.Register(0x004675a0, GScr_ResetTimeout);
        GscNatives.Register(0x008581b0, GScr_PixMarker);
        GscNatives.Register(0x00853db0, GScr_IsLocalGame);
        GscNatives.Register(0x00853d70, GScr_IsSplitscreen);
    }

    // ===== t6mp 0065df50 -> 00625e20: GScr_SpawnStruct (instance 0) =====
    // id = Scr_AllocObject (005c56a0); Scr_AddObject (00477f50: the stack's reference); RemoveRefToObject (0045ca50:
    // the allocation's).
    static void GScr_SpawnStruct(GscInstance inst)
    {
        uint id = Scr_AllocObject(inst);
        Scr_AddObject(inst, id);
        GscVariable.RemoveRefToObject(inst, id);
    }

    // ===== t6mp 004675a0 -> 00517050: Scr_ResetTimeout (instance 0) =====
    // gScrVmGlob[inst].starttime (02e23c48 + inst * 0x2020) = Sys_Milliseconds (005bd480).
    static void GScr_ResetTimeout(GscInstance inst) =>
        inst.gScrVmGlob.starttime =
            (inst.host ?? throw new GscTrapException(0x00517050, "resettimeout: no IGscHost attached")).Sys_Milliseconds();

    // ===== t6mp 008581b0: pixbeginevent / pixmarker =====
    // va("SCRIPT: %s", Scr_GetString(0)) with the result unused (the PIX call is compiled out): only Scr_GetString's
    // own checks remain.
    static void GScr_PixMarker(GscInstance inst) => Scr_GetString(inst, 0);

    // ===== t6mp 00853db0: GScr_IsLocalGame =====  Scr_AddInt(Com_GameMode_IsMode(2)).
    static void GScr_IsLocalGame(GscInstance inst) => Scr_AddInt(inst, Com_GameMode_IsMode(inst, 2) ? 1 : 0);

    // ===== t6mp 00853d70: GScr_IsSplitscreen =====
    // Not an online session (0043e970), not system link (Com_SessionMode_IsMode(1)) and 0042e800 (PC: `xor al, al`,
    // always false): 1; else 0. The PC build therefore always pushes 0 after the two session reads.
    static void GScr_IsSplitscreen(GscInstance inst)
    {
        bool online = ((EngineHost(inst, 0x0043e970).sSessionModeState >> 2) & 1) != 0;
        bool splitscreen = !online && !Com_SessionMode_IsMode(inst, 1) && false;
        Scr_AddInt(inst, splitscreen ? 1 : 0);
    }

    // ===== t6mp 0083dbc0: Scr_AddInt(0) =====
    static void GScr_ReturnFalse(GscInstance inst) => Scr_AddInt(inst, 0);

    // ===== t6mp 008515a0: Scr_AddInt(1) =====
    static void GScr_ReturnTrue(GscInstance inst) => Scr_AddInt(inst, 1);

    // ===== t6mp 00909e90: ret =====
    static void GScr_Nothing(GscInstance inst)
    {
    }

    // ===== t6mp 0083dba0: GScr_GetTime =====  Scr_AddInt(level.time) (02367318).
    static void GScr_GetTime(GscInstance inst) =>
        Scr_AddInt(inst, (inst.host ?? throw new GscTrapException(0x0083dba0, "gettime: no IGscHost attached (level.time)")).levelTime);

    // ===== t6mp 0083dbd0: GScr_RandomInt =====
    // n = Scr_GetInt(0); n <= 0: Scr_Error "RandomInt parm must be positive integer.\n" and return; else G_irand(0, n).
    static void GScr_RandomInt(GscInstance inst)
    {
        int n = Scr_GetInt(inst, 0);
        if (n <= 0)
        {
            Scr_Error(inst, "RandomInt parm must be positive integer.\n", false);
            return;
        }
        Scr_AddInt(inst, GscRandom.G_irand(0, n));
    }

    // ===== t6mp 0083dc10: GScr_RandomFloat =====  G_flrand(0, (float)Scr_GetFloat(0)), stored as float.
    static void GScr_RandomFloat(GscInstance inst)
    {
        float max = (float)Scr_GetFloat(inst, 0);
        Scr_AddFloat(inst, (float)GscRandom.G_flrand(0.0f, max));
    }

    // ===== t6mp 0083dc50: GScr_RandomIntRange =====
    // hi <= lo: Scr_Error "RandomIntRange's second parameter must be greater than the first.\n" (retail then carries on
    // when it returns); G_irand(lo, hi).
    static void GScr_RandomIntRange(GscInstance inst)
    {
        int lo = Scr_GetInt(inst, 0);
        int hi = Scr_GetInt(inst, 1);
        if (hi <= lo)
            Scr_Error(inst, "RandomIntRange's second parameter must be greater than the first.\n", false);
        Scr_AddInt(inst, GscRandom.G_irand(lo, hi));
    }

    // ===== t6mp 0083dca0: GScr_RandomFloatRange =====
    // lo = (float)Scr_GetFloat(0); hi = Scr_GetFloat(1) compared unrounded (fcompi: lo < hi or unordered passes), else
    // Scr_Error "Scr_RandomFloatRange's second parameter must be greater than the first.\n"; G_flrand(lo, (float)hi).
    static void GScr_RandomFloatRange(GscInstance inst)
    {
        float lo = (float)Scr_GetFloat(inst, 0);
        double hiExact = Scr_GetFloat(inst, 1);
        float hi = (float)hiExact;
        if (!(lo < hiExact || double.IsNaN(hiExact) || float.IsNaN(lo)))
            Scr_Error(inst, "Scr_RandomFloatRange's second parameter must be greater than the first.\n", false);
        Scr_AddFloat(inst, (float)GscRandom.G_flrand(lo, hi));
    }

    // ===== t6mp 0083e050: GScr_IString =====
    // A string or istring: its const string held (SL reference) across Scr_AddIString of its text, then released. Else
    // Scr_ParamError(0, "cannot cast %s to istring").
    static void GScr_IString(GscInstance inst)
    {
        int type = Scr_GetType(inst, 0);
        if ((uint)(type - VAR_STRING) > 1)
        {
            Scr_ParamError(inst, 0, GscFormat.va("cannot cast %s to istring", Scr_GetTypeName(inst, 0)));
            return;
        }
        uint stringValue = Scr_GetConstString(inst, 0);
        inst.sl.SL_AddRefToString(stringValue);
        byte[] text = Scr_GetString(inst, 0).ToArray();
        Scr_AddIString(inst, text);
        inst.sl.SL_RemoveRefToString(stringValue);
    }

    // ===== t6mp 004ba190: DiffTrack(tgt, cur, rate, deltaTime) =====
    // d = tgt - cur; step = d * rate * deltaTime; |d| > 0.001 (NaN fails) and not |step| > |d|: step + cur on the x87
    // stack (the float sum rounded to double); else tgt.
    static double DiffTrack(float tgt, float cur, float rate, float deltaTime)
    {
        float d = tgt - cur;
        float step = d * rate * deltaTime;
        float absD = MathF.Abs(d);
        if (absD > 0.001f && !(MathF.Abs(step) > absD))
            return (double)step + cur;
        return tgt;
    }

    // ===== t6mp 006ec080: DiffTrackAngle(tgt, cur, rate, deltaTime) =====
    // tgt brought within 180 of cur (-360 while tgt - cur > 180, then +360 while -180 > tgt - cur); the DiffTrack step
    // (here a float addss); then x87: p = r * (1 / 360) (double), (p as float - floor(p + 0.5)) * 360.
    static double DiffTrackAngle(float tgt, float cur, float rate, float deltaTime)
    {
        if (tgt - cur > 180.0f)
        {
            do
                tgt -= 360.0f;
            while (tgt - cur > 180.0f);
        }
        while (-180.0f > tgt - cur)
            tgt += 360.0f;
        float d = tgt - cur;
        float step = d * rate * deltaTime;
        float absD = MathF.Abs(d);
        float result = absD > 0.001f && !(MathF.Abs(step) > absD) ? step + cur : tgt;
        double p = (double)result * INV_360;
        float pf = (float)p;
        return ((double)pf - Math.Floor(p + 0.5)) * 360.0;
    }

    // ===== t6mp 0083e420: GScr_DiffTrack =====  Scr_AddFloat(DiffTrack(float p0, p1, p2, p3)).
    static void GScr_DiffTrack(GscInstance inst)
    {
        float tgt = (float)Scr_GetFloat(inst, 0);
        float cur = (float)Scr_GetFloat(inst, 1);
        float rate = (float)Scr_GetFloat(inst, 2);
        float deltaTime = (float)Scr_GetFloat(inst, 3);
        Scr_AddFloat(inst, (float)DiffTrack(tgt, cur, rate, deltaTime));
    }

    // ===== t6mp 0083e4b0: GScr_DiffTrackAngle =====  Scr_AddFloat(DiffTrackAngle(float p0, p1, p2, p3)).
    static void GScr_DiffTrackAngle(GscInstance inst)
    {
        float tgt = (float)Scr_GetFloat(inst, 0);
        float cur = (float)Scr_GetFloat(inst, 1);
        float rate = (float)Scr_GetFloat(inst, 2);
        float deltaTime = (float)Scr_GetFloat(inst, 3);
        Scr_AddFloat(inst, (float)DiffTrackAngle(tgt, cur, rate, deltaTime));
    }
}
