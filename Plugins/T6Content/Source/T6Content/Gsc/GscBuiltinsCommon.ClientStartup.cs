using T6.Content.LuiCod;
using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    static void RegisterClientStartup()
    {
        GscNatives.Register(0x007bdff0, CScr_SetDvar);
        GscNatives.Register(0x007be0d0, CScr_SetSavedDvar);
        GscNatives.Register(0x007bd8b0, CScr_DistanceSquared);
        // Paired MP client007c0fa0 is the shared constant-zero handler for
        // sessionmodeiszombiesgame/isps3/isxenon, not a server session query.
        GscNatives.Register(0x007c0fa0, (GscBuiltinFunction)(instance => Scr_AddInt(instance, 0)));
        // t6zm 007c1060: push 1; push SCRIPTINSTANCE_CLIENT; Scr_AddInt; ret.
        GscNatives.Register(0x007c1060, (GscBuiltinFunction)(instance => Scr_AddInt(instance, 1)));
        // Paired PC client007c0fb0 always returns one local-client slot.
        GscNatives.Register(0x007c0fb0, (GscBuiltinFunction)(instance => Scr_AddInt(instance, 1)));
    }

    // Paired client 007bdff0 reads both arguments with Scr_GetString(1),
    // cleans double quotes, and writes with DVAR_SOURCE_SCRIPT. Unlike the
    // server handler it forbids internal dvars and does not add SCRIPTINFO.
    static void CScr_SetDvar(GscInstance instance)
    {
        byte[] name = Scr_GetString(instance, 0).ToArray();
        byte[] value = ClientDvarText(instance, saved: false);
        CheckDvarName(instance, name);
        Dvars dvars = DvarSystem(instance);
        Dvar? existing = dvars.Dvar_FindVar(name);
        if (existing is not null && (existing.Flags & DVAR_EXTERNAL) == 0)
        {
            Scr_Error(instance, $"Invalid Dvar set: {System.Text.Encoding.Latin1.GetString(name)} - Internal Dvars cannot be changed by script. Use 'setsaveddvar' to alter SAVED internal dvars\n", false);
            return;
        }
        dvars.Dvar_SetFromStringByNameFromSource(name, value, DvarSetSource.Script);
    }

    // Paired client 007be0d0 rejects type3 (VAR_ISTRING) before converting parameter 1.
    // The supplied dvar must already exist with SAVED (0x1000). This must not
    // be aliased to server setdvar or create missing internal renderer dvars.
    static void CScr_SetSavedDvar(GscInstance instance)
    {
        byte[] name = Scr_GetString(instance, 0).ToArray();
        if (Scr_GetType(instance, 1) == VarType.VAR_ISTRING)
        {
            Scr_Error(instance, "Cannot set saved dvar on client side with a string value", false);
            return;
        }
        byte[] value = ClientDvarText(instance, saved: true);
        CheckDvarName(instance, name);
        Dvars dvars = DvarSystem(instance);
        Dvar? existing = dvars.Dvar_FindVar(name);
        if (existing is null)
        {
            Scr_Error(instance, $"SetSavedDvar(): The dvar \"{System.Text.Encoding.Latin1.GetString(name)}\" does not exist.", false);
            return;
        }
        if ((existing.Flags & 0x1000) == 0)
        {
            Scr_Error(instance, "SetSavedDvar can only be called on dvars with the SAVED flag set", false);
            return;
        }
        dvars.Dvar_SetFromStringByNameFromSource(name, value, DvarSetSource.Script);
    }

    static byte[] ClientDvarText(GscInstance instance, bool saved)
    {
        ReadOnlySpan<byte> text = Scr_GetString(instance, 1);
        // Client setdvar explicitly limits its 1024-byte buffer to 1023 bytes.
        // Saved dvar rejects localized strings. A value larger than its actual
        // 1024-byte buffer is a retail stack overflow, not a supported value.
        if (saved && text.Length > 1023)
            throw new GscTrapException(0x007be134, "setsaveddvar value overflows the paired client stack buffer");
        byte[] value = text[..Math.Min(text.Length, 1023)].ToArray();
        for (int index = 0; index < value.Length; ++index)
            if (value[index] == (byte)'"') value[index] = (byte)'\'';
        return value;
    }

    // Client007bd8b0: SSE (dy*dy + dx*dx) + dz*dz, argument zero minus one.
    static void CScr_DistanceSquared(GscInstance instance)
    {
        float[] a = GetVector(instance, 0), b = GetVector(instance, 1);
        float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        Scr_AddFloat(instance, dy * dy + dx * dx + dz * dz);
    }
}
