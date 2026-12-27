using T6.Content.LuiCod;
using static T6.Content.Gsc.GscVm;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the dvar builtins of common_functions (setdvar, setdvarint, makedvarserverinfo), transcribed from t6mp over
// the host's dvar system (IGscHost.Dvars: dvar.obj). The GetDvar* family is not here: T6 compiles it to opcodes
// (lane D, GscVm.Dvar.cs). An istring value goes through the host's Scr_ConstructMessageString (00475cb0), which
// reads player entities and the loc_warnings dvars.
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    const uint DVAR_EXTERNAL = 0x4000;
    const uint DVAR_SCRIPTINFO = 0x400;
    const uint DVAR_SERVERINFO = 0x100;

    static void RegisterDvar()
    {
        GscNatives.Register(0x0083d8c0, GScr_SetDvar);
        GscNatives.Register(0x0083d9b0, GScr_SetDvarInt);
        GscNatives.Register(0x0083da10, GScr_MakeDvarServerInfo);
    }

    static Dvars DvarSystem(GscInstance inst) =>
        (inst.host ?? throw new GscTrapException(0x0042d410, "dvar builtins: no IGscHost attached (dvar system)")).Dvars;

    // The name check setdvar and makedvarserverinfo open with: Dvar_IsValidName (0069f890) false: Scr_Error va("Dvar %s
    // has an invalid dvar name", name) (retail carries on when it returns).
    static void CheckDvarName(GscInstance inst, ReadOnlySpan<byte> name)
    {
        if (!Dvars.Dvar_IsValidName(name))
            Scr_Error(inst, GscFormat.va("Dvar %s has an invalid dvar name", System.Text.Encoding.Latin1.GetString(name)), false);
    }

    // The value parameter 1 of setdvar / makedvarserverinfo: an istring builds its message (Scr_ConstructMessageString
    // (1, outparamcount - 1, "Dvar Value", buf, 0x400), the host's); anything else is Scr_GetString(1). Retail then
    // copies it through I_CleanChar (005a9510) into a buffer nothing reads (the value passed on is the original).
    static byte[] DvarValueParam(GscInstance inst)
    {
        if (Scr_GetType(inst, 1) == VAR_ISTRING)
        {
            IGscHost host = inst.host ?? throw new GscTrapException(0x00475cb0, "dvar builtins: no IGscHost attached");
            return System.Text.Encoding.Latin1.GetBytes(
                host.Scr_ConstructMessageString(1, (int)Scr_GetNumParam(inst) - 1, "Dvar Value", 0x400));
        }
        return Scr_GetString(inst, 1).ToArray();
    }

    // ===== t6mp 0083d8c0: GScr_SetDvar =====
    // (name, value): the name check; Dvar_SetFromStringByName(name, value) (004db160 -> 00546a10 source INTERNAL: an
    // unknown name registers an "External Dvar" string, 0x4000); then Dvar_AddFlags(Dvar_FindVar(name), 0x400)
    // (004aabe0; retail writes through NULL for the empty name).
    static void GScr_SetDvar(GscInstance inst)
    {
        byte[] name = Scr_GetString(inst, 0).ToArray();
        CheckDvarName(inst, name);
        byte[] value = DvarValueParam(inst);
        Dvars dvars = DvarSystem(inst);
        dvars.Dvar_SetFromStringByName(name, value);
        Dvar? dvar = dvars.Dvar_FindVar(name) ?? throw new GscTrapException(0x0083d99c,
            "setdvar: Dvar_AddFlags of a NULL dvar (the empty name) writes through NULL in retail");
        Dvars.Dvar_AddFlags(dvar, DVAR_SCRIPTINFO);
    }

    // ===== t6mp 0083d9b0: GScr_SetDvarInt =====
    // (name, value): no name check. A registered dvar: Dvar_SetInt (004100c0: Dvar_SetIntFromSource INTERNAL); else
    // Dvar_RegisterInt(name, value, INT_MIN, INT_MAX, 0x4000, "") (006a1490).
    static void GScr_SetDvarInt(GscInstance inst)
    {
        byte[] name = Scr_GetString(inst, 0).ToArray();
        int value = Scr_GetInt(inst, 1);
        Dvars dvars = DvarSystem(inst);
        Dvar? dvar = dvars.Dvar_FindVar(name);
        if (dvar != null)
            dvars.Dvar_SetIntFromSource(dvar, value, DvarSetSource.Internal);
        else
            dvars.Dvar_RegisterInt(name, value, int.MinValue, int.MaxValue, DVAR_EXTERNAL, "");
    }

    // ===== t6mp 0083da10: GScr_MakeDvarServerInfo =====
    // (name [, value]): the name check. A registered dvar: Dvar_AddFlags(dvar, 0x500) and nothing more; else the value
    // parameter (as setdvar) and Dvar_RegisterString(name, value, 0x4500, "") (00498f50).
    static void GScr_MakeDvarServerInfo(GscInstance inst)
    {
        byte[] name = Scr_GetString(inst, 0).ToArray();
        CheckDvarName(inst, name);
        Dvars dvars = DvarSystem(inst);
        Dvar? dvar = dvars.Dvar_FindVar(name);
        if (dvar != null)
        {
            Dvars.Dvar_AddFlags(dvar, DVAR_SCRIPTINFO | DVAR_SERVERINFO);
            return;
        }
        byte[] value = DvarValueParam(inst);
        dvars.Dvar_RegisterString(name, value, DVAR_EXTERNAL | DVAR_SCRIPTINFO | DVAR_SERVERINFO, "");
    }
}
