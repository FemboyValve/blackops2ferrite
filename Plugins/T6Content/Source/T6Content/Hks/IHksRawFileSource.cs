namespace T6.Content.Hks;

/// <summary>
/// The engine seam of the HavokScript package loader (hks_lib_package: LUI_CoD_GetRawFile 00579380 ->
/// DB_FindXAssetHeader(ASSET_TYPE_RAWFILE 0x29, name, 0, 0), and hks_RawFileReader 005d1440's
/// Dvar_GetBool(lui_checksum_enabled)). The host (LUI_CoD) implements it over the loaded zones and binds it to a VM's
/// address space with <see cref="Hks.hks_bindRawFileSource"/>.
/// </summary>
public interface IHksRawFileSource
{
    /// <summary>The bytes of the RawFile asset named <paramref name="lowercasedPath"/> (already lower-cased by
    /// LUI_CoD_GetRawFile, e.g. "ui/lui/lui.lua"), or null when no loaded zone provides it.</summary>
    byte[]? Find(string lowercasedPath);

    /// <summary>The value of the lui_checksum_enabled dvar when hks_RawFileReader runs: whether the chunk bytes are
    /// folded into the running LUI checksum (LUI_GetLuaChecksum_desc).</summary>
    bool ChecksumEnabled { get; }
}
