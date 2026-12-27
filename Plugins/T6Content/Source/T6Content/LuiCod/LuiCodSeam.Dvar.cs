using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The dvar services the binding bodies call (lui_cod_t0.h:117-124, lui_cod_mp.h:55): Dvar_FindVar (0042d410),
// Dvar_FindMalleableVar (005afaf0 -> 008c8780), Dvar_GetBool / GetFloat / GetInt / GetString,
// Dvar_DisplayableValue (0058eac0), Dvar_GetUnpackedColor (006d7850), and the dvar_t fields t6mp reads directly
// (type +0x10 through 006e3030, the 16-byte current value +0x18 through 00454a80, the enum domain +0x48 / +0x4c
// through 0042e560 / 004e9810; lui_cod_t0.h:27-58).
//
// A `dvar_t *` is the 32-bit handle the dvar system hands out and stores in DvarMetatable userdata (0 = NULL); the
// dvar system (LuiCod part 1: dvar registration, Dvar metatable) implements ILuiCodDvars and the host sets it on
// LuiCodEngine.Dvars.
// ============================================================================

/// <summary>dvarType_t values the t6mp switch (00981f10, jump table 009820f4) uses (lui_cod_t0.h:61-75).</summary>
internal static class LuiCodDvarType
{
    public const int BOOL = 1;
    public const int FLOAT = 2;
    public const int FLOAT_2 = 3;
    public const int FLOAT_3 = 4;
    public const int FLOAT_4 = 5;
    public const int INT = 6;
    public const int ENUM = 7;
    public const int STRING = 8;
    public const int COLOR = 9;
    public const int INT64 = 10;
    public const int LINEAR_COLOR_RGB = 11;
    public const int COLOR_XYZ_TO_RGB = 12;
}

/// <summary>The engine dvar system as the LUI_CoD bindings reach it (see the file comment).</summary>
internal interface ILuiCodDvars
{
    /// <summary>Dvar_FindVar(name) (0042d410): the dvar's handle, 0 when none.</summary>
    uint FindVar(ReadOnlySpan<byte> name);

    /// <summary>Dvar_FindMalleableVar(hash) (005afaf0 -> 008c8780): the dvar with that name hash, 0 when none.</summary>
    uint FindMalleableVar(int hash);

    /// <summary>dvar_t.type (+0x10).</summary>
    int Type(uint dvar);

    /// <summary>dvar_t.current (+0x18), the 16 raw bytes of the value union.</summary>
    void Current(uint dvar, Span<byte> current16);

    /// <summary>dvar_t.current.string (+0x18 as <c>const char *</c>) for a STRING / ENUM dvar (NULL = null).</summary>
    byte[]? CurrentString(uint dvar);

    /// <summary>dvar_t.domain.enumeration.stringCount (+0x48).</summary>
    int EnumStringCount(uint dvar);

    /// <summary>dvar_t.domain.enumeration.strings[i] (+0x4c)[i] (NULL = null).</summary>
    byte[]? EnumString(uint dvar, int index);

    bool GetBool(uint dvar);
    float GetFloat(uint dvar);
    int GetInt(uint dvar);

    /// <summary>Dvar_GetString(dvar).</summary>
    byte[] GetString(uint dvar);

    /// <summary>Dvar_DisplayableValue(dvar) (0058eac0).</summary>
    byte[] DisplayableValue(uint dvar);

    /// <summary>Dvar_GetUnpackedColor(dvar, rgba) (006d7850 = engine 00700c70).</summary>
    void GetUnpackedColor(uint dvar, Span<float> rgba);

    /// <summary>Dvar_SetBool (0059d510).</summary>
    void SetBool(uint dvar, bool value);

    /// <summary>Dvar_SetFloat (00508300: Dvar_SetFloatFromSource 006bedc0, INTERNAL).</summary>
    void SetFloat(uint dvar, float value);

    /// <summary>Dvar_SetVec2 / Vec3 / Vec4 (006eca50 / 004060e0 / 004d9eb0) by the span's length, INTERNAL.</summary>
    void SetVec(uint dvar, ReadOnlySpan<float> value);

    /// <summary>Dvar_SetInt (004100c0: Dvar_SetIntFromSource 00413900, INTERNAL).</summary>
    void SetInt(uint dvar, int value);

    /// <summary>Dvar_SetString (0047f0a0: 008c96e0, INTERNAL).</summary>
    void SetString(uint dvar, ReadOnlySpan<byte> value);

    /// <summary>Dvar_SetInt64 (00642760: Dvar_SetInt64FromSource 005227d0, INTERNAL).</summary>
    void SetInt64(uint dvar, long value);
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The dvar system (LuiCod part 1).</summary>
    public ILuiCodDvars? Dvars;
}

internal static partial class LuiCodSeam
{
    static ILuiCodDvars Dvars =>
        E.Dvars ?? throw new HksTrapException(0x0042d410, "the dvar system is not attached (LuiCodEngine.Dvars)");

    /// <summary>t6mp 0042d410: Dvar_FindVar.</summary>
    public static uint LUI_CoD_Seam_DvarFindVar(LuiCStr name) => Dvars.FindVar(name.Bytes);

    /// <summary>t6mp 005afaf0 -> 008c8780: the find-by-hash.</summary>
    public static uint LUI_CoD_T0Seam_DvarFindMalleableVar(int hash) => Dvars.FindMalleableVar(hash);

    /// <summary>t6mp 006e3030: dvar ? dvar->type : 0xd.</summary>
    public static int DvarType(uint dvar) => dvar != 0 ? Dvars.Type(dvar) : 0xd;

    public static int LUI_CoD_T0Seam_DvarGetBool(uint dvar) => Dvars.GetBool(dvar) ? 1 : 0;

    public static float LUI_CoD_T0Seam_DvarGetFloat(uint dvar) => Dvars.GetFloat(dvar);

    public static int LUI_CoD_T0Seam_DvarGetInt(uint dvar) => Dvars.GetInt(dvar);

    /// <summary>t6mp 0058eac0: Dvar_DisplayableValue.</summary>
    public static LuiCStr LUI_CoD_T0Seam_DvarDisplayableValue(uint dvar) => LuiCStr.Copy(Dvars.DisplayableValue(dvar));

    /// <summary>t6mp 006d7850: Dvar_GetUnpackedColor.</summary>
    public static void LUI_CoD_T0Seam_DvarGetUnpackedColor(uint dvar, Span<float> rgba) => Dvars.GetUnpackedColor(dvar, rgba);

    /// <summary>Dvar_GetString.</summary>
    public static LuiCStr LUI_CoD_MPSeam_DvarGetString(uint dvar) => LuiCStr.Copy(Dvars.GetString(dvar));

    /// <summary>dvar_t.current (+0x18), read by 00454a80.</summary>
    public static void DvarCurrent(uint dvar, Span<byte> current16) => Dvars.Current(dvar, current16);

    public static LuiCStr DvarCurrentString(uint dvar) => LuiCStr.CopyOrNull(Dvars.CurrentString(dvar));

    public static int DvarEnumStringCount(uint dvar) => Dvars.EnumStringCount(dvar);

    public static LuiCStr DvarEnumString(uint dvar, int index) => LuiCStr.CopyOrNull(Dvars.EnumString(dvar, index));

    /// <summary>The dvar setters DvarMetatable.set (0097e660) calls.</summary>
    public static ILuiCodDvars DvarSetters => Dvars;
}
