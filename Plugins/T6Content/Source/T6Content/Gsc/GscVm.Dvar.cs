using T6.Content.LuiCod;
using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// The GetDvar* opcodes (t6mp 008f5060 .. 008f5510, esi = the top value, the instance on the stack or in edi): the
// dvar named by a string or a hash (an int is taken as a hash too) read through the host's dvar system and put in
// place of the top value. Any other type reports "getdvar* expecting string or hash, given %s" and, when Scr_Error
// returns, reads the value as a string. The string forms release the name; the hash forms hold no reference.
//
// t6mp callees: Dvar_FindVar 0042d410, Dvar_FindMalleableVar 005afaf0 -> 008c8780, Dvar_GetVariantString 00553ea0
// (by name 004aecb0, by hash 00686300), Dvar_GetInt by hash 00465fa0 -> 006db760, Dvar_GetFloat by hash
// 004c6a30 -> 004674d0, Dvar_GetType 006e3030, Dvar_GetVec3 004c44a0, the color components by dvar (0055f420 /
// 004d6470 / 0042dcb0 / 006f4c30: a COLOR's packed byte, else Dvar_StringToColor of the string; * (1 / 255.0f)) and by
// hash (005c02d0 / 006b07f0 / 00652220 / 004d6320: Dvar_GetUnpackedColor 006d7850, 1.0 for a missing dvar), CRT atoi
// 00a7300a and atof 00a749b5.
// ============================================================================

internal static partial class GscVm
{
    static bool IsDvarHash(int type) => type == VAR_INTEGER || type == VAR_HASH;

    static void DvarTypeCheck(GscInstance inst, ref VariableValue value)
    {
        if (!IsDvarHash(value.type) && value.type != VAR_STRING)
            Scr_Error(inst, va("getdvar* expecting string or hash, given %s", var_typename[value.type]), false);
    }

    static Dvars DvarSystem(GscInstance inst) => Host(inst).Dvars;

    // ===== t6mp 008f5060: Scr_GetDvar (server 0077b130) =====
    public static void Scr_GetDvar(GscInstance inst, ref VariableValue value)
    {
        DvarTypeCheck(inst, ref value);
        byte[] text = IsDvarHash(value.type)
            ? Dvars.Dvar_GetVariantString(DvarSystem(inst).Dvar_FindMalleableVar(value.intValue))
            : Dvars.Dvar_GetVariantString(DvarSystem(inst).Dvar_FindVar(inst.sl.SL_ConvertToString(value.u)));
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_STRING;
        value.u = inst.sl.SL_GetString_(CStr(text), 0);
    }

    // ===== t6mp 008f50f0: Scr_GetDvarInt (server 0077b220) =====
    // By name: atoi of the variant string; by hash: Dvar_GetInt.
    public static void Scr_GetDvarInt(GscInstance inst, ref VariableValue value)
    {
        DvarTypeCheck(inst, ref value);
        if (IsDvarHash(value.type))
        {
            value.intValue = Dvars.Dvar_GetInt(DvarSystem(inst).Dvar_FindMalleableVar(value.intValue));
            value.type = VAR_INTEGER;
            return;
        }
        int result = CRuntime.Atoi(Dvars.Dvar_GetVariantString(DvarSystem(inst).Dvar_FindVar(inst.sl.SL_ConvertToString(value.u))));
        RemoveRefToValue(inst, value.type, value.u);
        value.intValue = result;
        value.type = VAR_INTEGER;
    }

    // ===== t6mp 008f5180: Scr_GetDvarFloat (server 0077b350) =====
    // By name: atof of the variant string (the x87 double stored as a float); by hash: Dvar_GetFloat.
    public static void Scr_GetDvarFloat(GscInstance inst, ref VariableValue value)
    {
        DvarTypeCheck(inst, ref value);
        if (IsDvarHash(value.type))
        {
            float f = Dvars.Dvar_GetFloat(DvarSystem(inst).Dvar_FindMalleableVar(value.intValue));
            value.type = VAR_FLOAT;
            value.floatValue = f;
            return;
        }
        float result = (float)CRuntime.Atof(Dvars.Dvar_GetVariantString(DvarSystem(inst).Dvar_FindVar(inst.sl.SL_ConvertToString(value.u))));
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_FLOAT;
        value.floatValue = result;
    }

    // ===== t6mp 008f5220: Scr_GetDvarVector (server 0077b460) =====
    // The dvar (by name, the name released; or by hash). None: "Invalid Dvar passed GetDvarVector3D" on the server
    // instance (retail names instance 0 whatever instance runs), the top left as it is. Not a vec3 (Dvar_GetType != 4):
    // "dvar is not a 3d vector, but GetDvarVector3D has been called on it" on instance 0; when that returns, the vector
    // retail reads is its uninitialised stack floats (zeros here).
    public static void Scr_GetDvarVector(GscInstance inst, ref VariableValue value)
    {
        DvarTypeCheck(inst, ref value);
        Dvar? dvar;
        if (IsDvarHash(value.type))
        {
            dvar = DvarSystem(inst).Dvar_FindMalleableVar(value.intValue);
        }
        else
        {
            dvar = DvarSystem(inst).Dvar_FindVar(inst.sl.SL_ConvertToString(value.u));
            RemoveRefToValue(inst, value.type, value.u);
        }
        GscInstance server = InstanceOf(inst.sl, ScriptInstance.SCRIPTINSTANCE_SERVER);
        if (dvar == null)
        {
            Scr_SetErrorMessage(server, "Invalid Dvar passed GetDvarVector3D");
            server.gScrVmPub.terminal_error = false;
            Scr_ErrorInternal(server);
            return;
        }
        Span<float> vec = stackalloc float[3];
        if (dvar.Type == DvarType.Float3)
        {
            (vec[0], vec[1], vec[2]) = Dvars.Dvar_GetVec3(dvar);
        }
        else
        {
            Scr_Error(server, "dvar is not a 3d vector, but GetDvarVector3D has been called on it", false);
        }
        value.type = VAR_VECTOR;
        value.u = Scr_AllocVector(inst, vec[0], vec[1], vec[2]);
    }

    // ===== t6mp 008f5330 / 008f53d0 / 008f5470 / 008f5510: Scr_GetDvarColorRed / Green / Blue / Alpha
    // (server 0077b5d0 ..) =====
    // By name: the component of Dvar_FindVar's dvar (retail dereferences a missing one: a loud trap here), the name
    // released; by hash: the component of Dvar_GetUnpackedColor, 1.0 for a missing dvar.
    public static void Scr_GetDvarColor(GscInstance inst, ref VariableValue value, int component)
    {
        DvarTypeCheck(inst, ref value);
        Span<float> color = stackalloc float[4];
        float result;
        if (IsDvarHash(value.type))
        {
            Dvar? dvar = DvarSystem(inst).Dvar_FindMalleableVar(value.intValue);
            if (dvar == null)
            {
                result = 1.0f;
            }
            else
            {
                Dvars.Dvar_GetUnpackedColor(dvar, color);
                result = color[component];
            }
        }
        else
        {
            Dvar? dvar = DvarSystem(inst).Dvar_FindVar(inst.sl.SL_ConvertToString(value.u))
                ?? throw new GscTrapException(0x0055f420, "GetDvarColor*: no dvar of that name (retail dereferences NULL)");
            Dvars.Dvar_GetUnpackedColor(dvar, color);
            result = color[component];
            RemoveRefToValue(inst, value.type, value.u);
        }
        value.type = VAR_FLOAT;
        value.floatValue = result;
    }
}
