using System.Security.Cryptography;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("ragdoll-definition-capture")]
    static void RagdollDefinitionCapture(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var memory = database.Memory;
        var entry = database.Find(XAssetType.RawFile, "ragdoll.cfg");
        rig.Check(entry != null && !database.IsDefault(XAssetType.RawFile, "ragdoll.cfg"),
            "mounted ragdoll.cfg has a real nondefault rawfile owner");
        if (entry == null || database.IsDefault(XAssetType.RawFile, "ragdoll.cfg")) return;
        int length = memory.I32(entry.Header + L.RawFile.len);
        uint buffer = memory.U32(entry.Header + L.RawFile.buffer);
        if (length <= 0 || buffer == 0) throw new InvalidDataException("Mounted ragdoll.cfg has no payload");
        byte[] bytes = memory.Span(buffer, length).ToArray();
        var models = new List<object>();
        foreach (var model in database.AssetsOfType(XAssetType.XModel)
            .Where(model => model.Name.StartsWith("c_", StringComparison.Ordinal) &&
                !database.IsDefault(XAssetType.XModel, model.Name) &&
                memory.U8(model.Header + L.XModel.numBones) > 0))
        {
            var captured = rig.Game.PoseSampler.Model(model.Header);
            models.Add(new { model.Name, Header = model.Header, captured.RootBoneCount,
                Bones = captured.Bones.Select(bone => new { bone.Name, bone.Parent,
                    TranslationBits = new[] { BitConverter.SingleToUInt32Bits(bone.ModelTranslation.X),
                        BitConverter.SingleToUInt32Bits(bone.ModelTranslation.Y), BitConverter.SingleToUInt32Bits(bone.ModelTranslation.Z) },
                    RotationBits = new[] { BitConverter.SingleToUInt32Bits(bone.ModelRotation.X),
                        BitConverter.SingleToUInt32Bits(bone.ModelRotation.Y), BitConverter.SingleToUInt32Bits(bone.ModelRotation.Z),
                        BitConverter.SingleToUInt32Bits(bone.ModelRotation.W) } }).ToArray() });
        }
        rig.Check(models.Count > 0, "mounted player model skeleton associations are captured");
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Console.WriteLine($"RAGDOLL_CFG_CAPTURE name={entry.Name} header={entry.Header:x8} length={length} sha256={hash} models={models.Count}");
        if (Environment.GetEnvironmentVariable("T6_RAGDOLL_DEFINITION_CAPTURE") is { Length: > 0 } output)
        {
            string full = Path.GetFullPath(output);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, JsonSerializer.Serialize(new { Name = entry.Name, Header = entry.Header,
                Length = length, Sha256 = hash, Payload = Convert.ToBase64String(bytes), Models = models },
                new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
