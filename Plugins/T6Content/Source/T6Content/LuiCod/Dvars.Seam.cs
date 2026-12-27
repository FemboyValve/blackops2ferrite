namespace T6.Content.LuiCod;

// ============================================================================
// The dvar system as the LUI_CoD binding seam reaches it (ILuiCodDvars, LuiCodSeam.Dvar.cs): a `dvar_t *` is the
// Dvar's retail-shaped address (Dvar.Address, 0 = NULL), resolved back with FromAddress. Each member is the engine
// body named in the interface; a handle this system did not hand out is a loud error (retail would have read
// through a wild pointer).
// ============================================================================
internal sealed partial class Dvars : ILuiCodDvars
{
    Dvar Handle(uint dvar) =>
        FromAddress(dvar) ?? throw new Hks.HksTrapException(dvar, "a dvar_t * that is not a registered dvar");

    uint ILuiCodDvars.FindVar(ReadOnlySpan<byte> name) => Dvar_FindVar(name)?.Address ?? 0;

    uint ILuiCodDvars.FindMalleableVar(int hash) => Dvar_FindMalleableVar(hash)?.Address ?? 0;

    int ILuiCodDvars.Type(uint dvar) => (int)Handle(dvar).Type;

    // dvar_t.current (+0x18): the union's four dwords (a STRING value's dword is a pointer in retail; its bytes are
    // CurrentString).
    void ILuiCodDvars.Current(uint dvar, Span<byte> current16)
    {
        var v = Handle(dvar).Current;
        BitConverter.TryWriteBytes(current16, v.W0);
        BitConverter.TryWriteBytes(current16[4..], v.W1);
        BitConverter.TryWriteBytes(current16[8..], v.W2);
        BitConverter.TryWriteBytes(current16[12..], v.W3);
    }

    byte[]? ILuiCodDvars.CurrentString(uint dvar)
    {
        var d = Handle(dvar);
        if (d.Type == DvarType.String)
            return d.Current.Str;
        throw new Hks.HksTrapException(dvar, $"dvar {d.NameText} of type {d.Type} read as a string");
    }

    int ILuiCodDvars.EnumStringCount(uint dvar) => Handle(dvar).Domain.StringCount;

    byte[]? ILuiCodDvars.EnumString(uint dvar, int index) => Handle(dvar).Domain.EnumStrings?[index];

    bool ILuiCodDvars.GetBool(uint dvar) => Dvar_GetBool(dvar == 0 ? null : Handle(dvar));

    float ILuiCodDvars.GetFloat(uint dvar) => Dvar_GetFloat(dvar == 0 ? null : Handle(dvar));

    int ILuiCodDvars.GetInt(uint dvar) => Dvar_GetInt(dvar == 0 ? null : Handle(dvar));

    byte[] ILuiCodDvars.GetString(uint dvar) => Dvar_GetString(dvar == 0 ? null : Handle(dvar)).ToArray();

    byte[] ILuiCodDvars.DisplayableValue(uint dvar) => Dvar_DisplayableValue(Handle(dvar));

    void ILuiCodDvars.GetUnpackedColor(uint dvar, Span<float> rgba) => Dvar_GetUnpackedColor(Handle(dvar), rgba);

    void ILuiCodDvars.SetBool(uint dvar, bool value) => Dvar_SetBool(Handle(dvar), value);

    void ILuiCodDvars.SetFloat(uint dvar, float value) => Dvar_SetFloatFromSource(Handle(dvar), value, DvarSetSource.Internal);

    void ILuiCodDvars.SetVec(uint dvar, ReadOnlySpan<float> value) => Dvar_SetVecFromSource(Handle(dvar), value, DvarSetSource.Internal);

    void ILuiCodDvars.SetInt(uint dvar, int value) => Dvar_SetIntFromSource(Handle(dvar), value, DvarSetSource.Internal);

    void ILuiCodDvars.SetString(uint dvar, ReadOnlySpan<byte> value) => Dvar_SetStringFromSource(Handle(dvar), value);

    void ILuiCodDvars.SetInt64(uint dvar, long value) => Dvar_SetInt64FromSource(Handle(dvar), value, DvarSetSource.Internal);
}
