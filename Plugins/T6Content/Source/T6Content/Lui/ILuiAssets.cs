namespace T6.Content.Lui;

/// <summary>
/// The zone assets LUI core registers and reads (T6HksPortContract.md, "Engine seam"). The LuiCod layer adapts the
/// plugin's T6.Content.Ui asset APIs (T6UiAssets) to it and sets <see cref="Lui.Assets"/>.
///
/// Handles: a <c>Material *</c> / <c>Font_s *</c> is the asset header's address in the XAsset database's address space
/// (T6UiMaterial.Header / T6Font.Header), exactly the pointer retail's DB_FindXAssetHeader returns; LUI stores it in
/// elements, animation states and light userdata unchanged. Zone structs are read with the loader's layouts (class
/// <c>L</c>: <c>L.Font_s.pixelHeight</c>, <c>L.Glyph.*</c>, <c>L.Material.*</c>) through the zone-memory readers below, so
/// a transcribed <c>font-&gt;pixelHeight</c> stays <c>Assets.ZoneI32(font + L.Font_s.pixelHeight)</c>.
/// </summary>
internal interface ILuiAssets
{
    /// <summary>rgp.defaultMaterial (t6mp 035cf1e8: the "$default" entry of R_InitMaterials' table 00d2aca0), what
    /// Material_RegisterHandle (00734000) returns for an empty name.</summary>
    uint DefaultMaterial { get; }

    /// <summary>DB_FindXAssetHeader(ASSET_TYPE_MATERIAL, name, allowCreateDefault 1, -1).material (00733fd0).</summary>
    uint FindMaterial(ReadOnlySpan<byte> name);

    /// <summary>DB_FindXAssetHeader(ASSET_TYPE_FONT, name, 1, -1).font (R_RegisterFont 00733290 reads nothing else).</summary>
    uint FindFont(ReadOnlySpan<byte> name);

    /// <summary>Zone memory readers (little-endian, the database's address space).</summary>
    byte ZoneU8(uint address);
    sbyte ZoneI8(uint address);
    ushort ZoneU16(uint address);
    int ZoneI32(uint address);
    uint ZoneU32(uint address);
    float ZoneF32(uint address);

    /// <summary>The NUL-terminated string at <paramref name="address"/> in zone memory (Font_s.fontName...).</summary>
    ReadOnlySpan<byte> ZoneCString(uint address);
}
