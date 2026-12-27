using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

internal static class TileBlendCommand
{
    public static int Run(string[] args)
    {
        if (args.Length != 1)
            return 2;
        using var db = new XAssetDatabase(args[0], TestInstall.Language(args[0]));
        db.LoadMpResidentZones();
        db.LoadMpLevel("mp_raid");
        string[] names = ["mlv/mtl_p6_rocks_boulder_01_nospec", "mlv/mtl_p6_rocks_boulder_02_nospec",
            "mlv/mtl_p6_rocks_boulder_03_nospec", "mlv/mtl_p6_rocks_cliffside_03_nospec",
            "mlv/mtl_p6_rocks_cluster_03_nospec"];
        var infos = T6MaterialExtractor.Extract(db, names.Append("mlv/mtl_p6_rocks_cliffside_01"));
        foreach (string name in names)
        {
            var info = infos[name];
            if (info.TileBlend is not { } blend)
                throw new InvalidDataException($"retail tile-blend shader not recognized: {name}");
            using var doc = JsonDocument.Parse(T6ContentPlugin.WriteTileBlendMaterialDocument("materials/test", blend, info));
            var root = doc.RootElement;
            var shader = root.GetProperty("shader");
            if (root.GetProperty("version").GetInt32() != 2 || root.TryGetProperty("texture", out _) ||
                shader.GetProperty("shadingModel").GetString() != "defaultLit" ||
                shader.GetProperty("blendMode").GetString() != "opaque" ||
                // G-E18b: the kernel applies the retail fog itself, so it opts out of the engine's view fog.
                !(shader.TryGetProperty("appliesOwnFog", out var ownFog) && ownFog.GetBoolean()))
                throw new InvalidDataException("wrong neutral material policy");
            var parameters = shader.GetProperty("parameters").EnumerateArray().ToArray();
            if (parameters.Length != 18 || shader.GetProperty("vertexEntry").GetString() != T6TileBlendShader.VertexEntry ||
                shader.GetProperty("pixelEntry").GetString() != T6TileBlendShader.PixelEntry)
                throw new InvalidDataException("lost material bindings");
            // G-B2c: the retail vertex fog reads the six T6WorldFog collection constants (default zero: no scene fog).
            for (int i = 0; i < T6SceneFog.ParameterNames.Length; ++i)
            {
                var p = parameters[12 + i];
                if (p.GetProperty("name").GetString() != T6SceneFog.ParameterNames[i] ||
                    p.GetProperty("collection").GetString() != T6SkyShader.WorldFogCollection ||
                    p.GetProperty("value").EnumerateArray().Any(v => v.GetSingle() != 0))
                    throw new InvalidDataException($"wrong fog collection parameter {i}");
            }
            for (int i = 0; i < 6; ++i)
            {
                var p = parameters[6 + i];
                if (p.GetProperty("name").GetString() != T6TileBlendShader.TextureNames[i] ||
                    p.GetProperty("type").GetString() != "texture2d" ||
                    p.GetProperty("texture").GetString() != T6ContentPlugin.TextureIdentity(blend.Textures[i].ImageName) ||
                    p.GetProperty("sampler").GetProperty("addressU").GetString() != "wrap")
                    throw new InvalidDataException($"wrong texture binding {i}");
            }
            bool rejected = false;
            try { T6ContentPlugin.WriteTileBlendMaterialDocument("materials/test", blend, info with { Translucent = true }); }
            catch (InvalidDataException) { rejected = true; }
            if (!rejected)
                throw new InvalidDataException("changed blend state was accepted");
            Console.WriteLine($"PASS {name}: 6 textures, 6 constants, 6 T6WorldFog constants, vertex fog, opaque DefaultLit MJ01");
        }
        if (infos["mlv/mtl_p6_rocks_cliffside_01"].TileBlend is not null)
            throw new InvalidDataException("different specular shader incorrectly accepted");
        Console.WriteLine("PASS specular shader rejected by fingerprint");
        return 0;
    }
}
