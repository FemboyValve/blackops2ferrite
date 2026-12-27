using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// The GfxImageLoadDef retail's Load_Texture (t6mp 0x0074e9a0) consumed for one image: DXGI format and the
/// resourceSize bytes of fastfile pixels (empty when resourceSize is 0, i.e. the image is delay-loaded).
/// </summary>
/// <remarks>
/// The load def is streamed into XFILE_BLOCK_TEMP (Load_GfxTextureLoad pushes stream block 0), which is rewound after
/// every use, so it is only valid while Load_Texture runs; the loader records it there and stores its handle in
/// GfxImage.texture, where retail stores the texture it creates (<see cref="XAssetDatabase.TextureLoad"/>).
/// </remarks>
internal readonly record struct T6ImageLoadDef(int Format, ReadOnlyMemory<byte> Data)
{
    public static T6ImageLoadDef Of(XAssetDatabase database, XAssetEntry image)
    {
        var load = database.TextureLoad(image.Header)
            ?? throw new InvalidDataException($"image '{image.Name}' has no load def recorded by Load_Texture " +
                $"(zone {image.DefiningZone})");
        return new T6ImageLoadDef(load.Format, load.Data);
    }
}
