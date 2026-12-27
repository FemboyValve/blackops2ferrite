using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    // Paired t6mp client handlers push SCRIPTINSTANCE_CLIENT (1). Their float
    // stores, x87 trig operations and SSE arithmetic match the existing shared
    // transcriptions, except that client asin/acos clamp instead of raising the
    // server's range error. Register exact client addresses, never by name.
    static void RegisterClientMath()
    {
        GscNatives.Register(0x007bfe50, GScr_Sin);
        GscNatives.Register(0x007bfe80, GScr_Cos);
        GscNatives.Register(0x007bfeb0, GScr_Tan);
        GscNatives.Register(0x007bff30, CScr_ASin);
        GscNatives.Register(0x007bff90, CScr_ACos);
        GscNatives.Register(0x007bfff0, GScr_ATan);
        GscNatives.Register(0x007c01b0, GScr_CastInt);
        GscNatives.Register(0x007c0230, GScr_CastFloat);
        GscNatives.Register(0x007c0020, GScr_Min);
        GscNatives.Register(0x007c0080, GScr_Max);
        GscNatives.Register(0x007c00e0, GScr_Floor);
        GscNatives.Register(0x007c0160, GScr_Ceil);
        GscNatives.Register(0x007c0190, GScr_Sqrt);
        GscNatives.Register(0x007bdcb0, GScr_LerpFloat);
        GscNatives.Register(0x007bdd40, GScr_LerpVector);
        GscNatives.Register(0x007bde10, GScr_GetMinBitCountForNum);
    }

    // 007bff30 / 007bff90 first compare the unrounded x87 value against -1,
    // then compare its float store against +1. Unordered comparisons preserve
    // NaN. Keep that ordering instead of Math.Clamp or server range validation.
    static float ClientArcInput(GscInstance inst)
    {
        double value = Scr_GetFloat(inst, 0);
        float rounded = (float)value;
        return value < -1.0 ? -1.0f : rounded > 1.0f ? 1.0f : rounded;
    }

    static void CScr_ASin(GscInstance inst) =>
        Scr_AddFloat(inst, MathF.Asin(ClientArcInput(inst)) * RAD2DEG);

    static void CScr_ACos(GscInstance inst) =>
        Scr_AddFloat(inst, MathF.Acos(ClientArcInput(inst)) * RAD2DEG);
}
