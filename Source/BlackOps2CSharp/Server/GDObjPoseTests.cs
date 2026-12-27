using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("dobj-pose")]
    static void CheckDObjPoseComposition(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        // Captured by executing actual t6mp 008db860/008dc2b0/008db7f0
        // with Unicorn; values are raw DObjAnimMat bytes, not recomputed expectations.
        (string Kind, string Input, string Output)[] retail =
        [
            ("root", "cdcccc3dcdcc4c3e9a99993e6666663f000020410000a0410000f041000010c1", "cdcccc3dcdcc4c3e9a99993e6666663f000020410000a0410000f041a2bc0640"),
            ("root", "00000040000040c0000080400000a040000020410000a0410000f041000010c1", "00000040000040c0000080400000a040000020410000a0410000f04126b4173d"),
            ("root", "00000000000000000000000000000000000020410000a0410000f041000010c1", "0000000000000000000000000000803f000020410000a0410000f04100000040"),
            ("root", "0ad7233c0ad7a33c0ad7233c0ad7233c000020410000a0410000f041000010c1", "0ad7233c0ad7a33c0ad7233c0000803f000020410000a0410000f04100000040"),
            ("child", "cdcccc3dcdcc4c3e9a99993e6666663f000020410000a0410000f041a2bc06400000003fcdcc4cbecdcccc3dcdcc4c3f0000803f0000004000004040000010c1", "f5281c3f92c2f53d3e0a573e7a142e3f000030410000b041000004424b560f40"),
            ("child", "00000040000040c0000080400000a040000020410000a0410000f04126b4173dcdcccc3dcdcc4c3e9a99993e6666663f000080c00000a0400000c0c0000010c1", "9799193f3133f3bf9a99b940cdcc6c40e438ce408ee3c0418ee3b84127b01f3d"),
            ("duplicate", "000000800100c07f0100803f00000040000040c00900c07f01000000feffff3f", "000000800100c07f0100803f00000040000040c00900c07f01000000feffff3f"),
        ];
        foreach (var test in retail)
        {
            byte[] bytes = Convert.FromHexString(test.Input);
            T6DObjAnimMat input = MemoryMarshal.Read<T6DObjAnimMat>(bytes);
            T6DObjAnimMat actual = test.Kind switch
            {
                "root" => T6DObjPose.Root(new(input.Translation, input.Rotation)),
                "child" => T6DObjPose.Child(input, new(MemoryMarshal.Read<T6DObjAnimMat>(bytes.AsSpan(32)).Translation,
                    MemoryMarshal.Read<T6DObjAnimMat>(bytes.AsSpan(32)).Rotation)),
                _ => input,
            };
            rig.Check(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref actual, 1)).SequenceEqual(Convert.FromHexString(test.Output)),
                $"retail {test.Kind} raw 32-byte result {test.Input}");
        }
        rig.CheckEqual(Marshal.SizeOf<T6DObjAnimMat>(), 32, "duplicate pose records retain all eight source floats");
        var duplicates = T6DObjPose.DuplicateSources([[1, 2], [1, 3], [1, 2, 3]], [255, 255, 255]);
        rig.CheckEqual(duplicates[2][0], 2, "duplicate lookup prefers the most recent preceding model");
        rig.CheckEqual(duplicates[2][1], 1, "lookup continues to older models for unmatched names");
        rig.CheckEqual(duplicates[2][2], 3, "lookup retains the preceding model's flat bone index");
        rig.CheckEqual(T6DObjPose.DuplicateSources([[0], [0]], [255, 255])[1][0], 0, "unnamed authored IDs retain duplicate identity");
        rig.CheckEqual(T6DObjPose.DuplicateSources([[1], [1]], [255, 0])[1][0], -1, "tagged attachments do not meld matching bone names");
        rig.CheckEqual(T6DObjPose.DuplicateSources([new ushort[160]], [255])[0].Length, 160, "retail bone capacity accepts 160");
        bool rejected = false;
        try { T6DObjPose.DuplicateSources([new ushort[161]], [255]); }
        catch (InvalidDataException) { rejected = true; }
        rig.Check(rejected, "retail bone capacity rejects 161");

        // A nonunit identity rotation must preserve raw W=2 and weight=.5,
        // while its geometric translation remains an identity rotation.
        var root = T6DObjPose.Root(new(new Vector3(11, 22, 33), new Quaternion(0, 0, 0, 2)));
        rig.CheckEqual(root.Rotation.W, 2f, "composition retains the nonunit raw quaternion");
        rig.CheckEqual(root.TransWeight, .5f, "nonunit rotation carries its corresponding transform weight");
        rig.CheckEqual(T6DObjPose.Transform(root, new(2, 3, 4)), new Vector3(13, 25, 37), "raw weighted identity transform preserves geometry");

        g.G_SetupWeaponDef();
        uint model = g.WeaponDefs.Def(g.G_GetWeaponForFullName("frag_grenade_mp")).projectileModel;
        var original = g.PoseSampler.BaseLocals(model);
        var first = (T6BoneSample[])original.Clone();
        first[0] = new(new Vector3(11, 22, 33), new Quaternion(0, 0, 0, 2));
        var obj = new T6ServerDObj
        {
            Models = [model, model, model], ParentTags = [255, 255, 0], ParentModels = [255, 255, 0],
            AttachmentTranslations = [Vector3.Zero, Vector3.Zero, new Vector3(2, 3, 4)],
            AttachmentRotations = [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity],
            Playback = [new() { LocalPose = first }, new() { LocalPose = original }, new() { LocalPose = original }],
        };
        var poses = g.PlayerDObjRawPoses(obj);
        for (int b = 0; b < first.Length; ++b)
            rig.Check(MemoryMarshal.AsBytes(poses[0].AsSpan(b, 1)).SequenceEqual(MemoryMarshal.AsBytes(poses[1].AsSpan(b, 1))),
                "actual authored duplicate model copies the complete raw pose record");
        rig.CheckEqual(poses[2][0].Translation, new Vector3(13, 25, 37), "tagged model root applies its attachment offset through parent pose");
        rig.CheckEqual(poses[2][0].Rotation.W, 2f, "tagged model composition preserves its nonunit parent quaternion");
        rig.CheckEqual(poses[2][0].TransWeight, .5f, "tagged model composition retains the matching raw weight");
        obj.Playback = [];
        rig.CheckEqual(g.PlayerDObjRawPoses(obj)[0].Length, original.Length, "nonanimated models use authored locals through the same DObj composition");
    }
}
