using System.Collections.ObjectModel;
using System.Security.Cryptography;
using T6.Content.Ui;
using T6.Content;

namespace T6.Game;

// Capture the renderer's actual emissive technique before the zone owner is
// released. This is not the world importer's LIT_SUN/LIT technique reduction.
internal sealed class T6FxMaterials
{
    internal sealed record Program(string Name, ReadOnlyMemory<byte> Bytecode, string Sha256);
    internal sealed record TextureBinding(int Index, uint NameHash, byte NameStart, byte NameEnd,
        byte SamplerState, byte Semantic, byte IsMatureContent, string ImageName, T6CapturedImage Image);
    internal sealed record Argument(T6MaterialArgumentType Type, ushort Location, ushort Size, ushort Buffer,
        uint Value, TextureBinding? Texture, T6MaterialConstant? Constant, IReadOnlyList<float>? Literal);
    internal sealed record Pass(uint LoadBits0, uint LoadBits1, Program Vertex, Program Pixel,
        IReadOnlyList<Argument> Dynamic, IReadOnlyList<Argument> Stable);
    internal sealed record Material(uint Header, string Name, string TechniqueSet, uint GameFlags,
        int TechniqueType, string TechniqueName, ushort TechniqueFlags,
        IReadOnlyList<Pass> Passes);
    readonly Dictionary<uint, Material> materials = [];
    internal IReadOnlyDictionary<uint, Material> Captured => new ReadOnlyDictionary<uint, Material>(materials);

    internal static T6FxMaterials Capture(T6UiAssets assets, T6FxGraph graph)
    {
        // Standard client R_UpdateDrawMethod sets emissiveTechType=3.
        return Capture(assets, graph.Effects.Values.SelectMany(effect => effect.Elements)
            .Where(element => element.Type is <= 6 or 11).SelectMany(element => element.AssetVisuals), 3);
    }
    internal static T6FxMaterials CaptureFloatZResolvers(T6UiAssets assets) => Capture(assets,
        new[] { 1, 2, 4, 8, 16 }.Select(samples => assets.RegisterMaterial($"pc_resolve_floatz{samples}").Header), 2);

    internal static T6FxMaterials Capture(T6UiAssets assets, IEnumerable<uint> headers, int technique)
    {
        var result = new T6FxMaterials();
        var images = new Dictionary<uint, T6CapturedImage>();
        Argument Own(T6MaterialArgument a)
        {
            TextureBinding? texture = null;
            if (a.Texture is { } source)
            {
                if (!images.TryGetValue(source.Image, out var image))
                    images.Add(source.Image, image = assets.CaptureImage(source.Image));
                texture = new(source.Index, source.NameHash, source.NameStart, source.NameEnd,
                    source.SamplerState, source.Semantic, source.IsMatureContent, source.ImageName, image);
            }
            // Literal's original u is a zone pointer; only the copied values
            // survive. All other argument u fields are scalar source identities.
            uint value = a.Literal is null ? a.Value : 0;
            return new(a.Type, a.Location, a.Size, a.Buffer, value,
                texture, a.Constant, a.Literal is null ? null : Array.AsReadOnly(a.Literal.ToArray()));
        }
        foreach (uint header in headers.Distinct())
        {
            if (header == 0) continue;
            var material = assets.MaterialAt(header);
            var selected = material.Technique(technique);
            // Retail R_AddCodeMeshDrawSurf also skips a missing emissive
            // technique. Preserve that absence rather than selecting a fallback.
            if (selected is null) continue;
            var passes = new List<Pass>();
            foreach (var pass in selected.Passes)
            {
                byte[] vertex = material.VertexShaderProgram(technique, pass.Index)
                    ?? throw new InvalidDataException($"FX '{material.Name}' technique {technique} pass has no vertex shader.");
                byte[] pixel = material.PixelShaderProgram(technique, pass.Index)
                    ?? throw new InvalidDataException($"FX '{material.Name}' technique {technique} pass has no pixel shader.");
                passes.Add(new(pass.LoadBits0, pass.LoadBits1,
                    new(pass.VertexShader, vertex, Convert.ToHexString(SHA256.HashData(vertex))),
                    new(pass.PixelShader, pixel, Convert.ToHexString(SHA256.HashData(pixel))),
                    Array.AsReadOnly(pass.DynamicArguments.Select(Own).ToArray()),
                    Array.AsReadOnly(pass.StableArguments.Select(Own).ToArray())));
            }
            // R_TessParticleCloudList selects its velocity-axis branch from the
            // selected technique's bit 0x100, independently of material gameFlags.
            // Keep the exact selection while its zone owner is still mounted.
            result.materials.Add(header, new(header, material.Name, material.TechniqueSetName, material.GameFlags,
                selected.Type, selected.Name, selected.Flags,
                Array.AsReadOnly(passes.ToArray())));
        }
        return result;
    }
}
