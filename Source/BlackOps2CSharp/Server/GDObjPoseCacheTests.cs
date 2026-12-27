using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The server pose cache (GDObjHitTrace.cs, "Server pose cache") must be invisible: a cached pose is bit-identical to a fresh
    // recompute, and every keyed input (locals, attachments, parent tags, models) invalidates it.
    [HudSuite("dobj-pose-cache")]
    static void CheckDObjPoseCache(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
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

        // A separate DObj object with copied inputs has its own (empty) cache entry: the reference recompute.
        static T6ServerDObj Fresh(T6ServerDObj source) => new()
        {
            Models = (uint[])source.Models.Clone(), ParentTags = (byte[])source.ParentTags.Clone(),
            ParentModels = (byte[])source.ParentModels.Clone(),
            AttachmentTranslations = (Vector3[])source.AttachmentTranslations.Clone(),
            AttachmentRotations = (Quaternion[])source.AttachmentRotations.Clone(),
            Playback = source.Playback.Select(p => new T6PlayerPoseSampler.Playback { LocalPose = (T6BoneSample[])p.LocalPose.Clone() }).ToArray(),
        };
        static bool SameRaw(T6DObjAnimMat[][] a, T6DObjAnimMat[][] b)
        {
            if (a.Length != b.Length) return false;
            for (int m = 0; m < a.Length; ++m)
                if (!MemoryMarshal.AsBytes(a[m].AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b[m].AsSpan()))) return false;
            return true;
        }
        static bool SameNeutral(T6BoneSample[][] a, T6BoneSample[][] b)
        {
            if (a.Length != b.Length) return false;
            for (int m = 0; m < a.Length; ++m)
            {
                if (a[m].Length != b[m].Length) return false;
                for (int i = 0; i < a[m].Length; ++i)
                {
                    float[] x = [a[m][i].Translation.X, a[m][i].Translation.Y, a[m][i].Translation.Z,
                        a[m][i].Rotation.X, a[m][i].Rotation.Y, a[m][i].Rotation.Z, a[m][i].Rotation.W];
                    float[] y = [b[m][i].Translation.X, b[m][i].Translation.Y, b[m][i].Translation.Z,
                        b[m][i].Rotation.X, b[m][i].Rotation.Y, b[m][i].Rotation.Z, b[m][i].Rotation.W];
                    for (int k = 0; k < x.Length; ++k)
                        if (BitConverter.SingleToInt32Bits(x[k]) != BitConverter.SingleToInt32Bits(y[k])) return false;
                }
            }
            return true;
        }
        static T6DObjAnimMat[][] CopyRaw(T6DObjAnimMat[][] source) => source.Select(m => (T6DObjAnimMat[])m.Clone()).ToArray();

        // Hit: the second call returns the cached arrays, equal to a recompute by an independent DObj.
        var raw1 = g.PlayerDObjRawPoses(obj);
        var raw2 = g.PlayerDObjRawPoses(obj);
        rig.Check(ReferenceEquals(raw1, raw2), "an unchanged DObj returns the cached raw pose");
        rig.Check(SameRaw(raw1, g.PlayerDObjRawPoses(Fresh(obj))), "cached raw pose equals a fresh recompute bit for bit");
        var neutral1 = g.PlayerDObjPoses(obj);
        rig.Check(ReferenceEquals(neutral1, g.PlayerDObjPoses(obj)), "an unchanged DObj returns the cached neutral pose");
        rig.Check(SameNeutral(neutral1, g.PlayerDObjPoses(Fresh(obj))), "cached neutral pose equals a fresh recompute bit for bit");
        var held = CopyRaw(raw1);

        // Locals replaced by a new array (what PoseSampler.Sample does each frame).
        var moved = (T6BoneSample[])first.Clone();
        moved[0] = new(new Vector3(7, 8, 9), Quaternion.Identity);
        obj.Playback[0].LocalPose = moved;
        var raw3 = g.PlayerDObjRawPoses(obj);
        rig.Check(!ReferenceEquals(raw1, raw3) && !SameRaw(raw3, held), "a replaced local pose invalidates the cached pose");
        rig.Check(SameRaw(raw3, g.PlayerDObjRawPoses(Fresh(obj))), "the recomputed pose equals a fresh recompute");
        rig.Check(SameRaw(raw1, held), "a result a caller still holds is not overwritten by the recompute");
        rig.CheckEqual(raw3[0][0].Translation, new Vector3(7, 8, 9), "the recomputed pose carries the new root translation");

        // Locals written in place (same array reference): the value comparison still catches it.
        moved[0] = new(new Vector3(-1, -2, -3), Quaternion.Identity);
        var raw4 = g.PlayerDObjRawPoses(obj);
        rig.CheckEqual(raw4[0][0].Translation, new Vector3(-1, -2, -3), "an in-place local pose write invalidates the cached pose");
        rig.Check(SameRaw(raw4, g.PlayerDObjRawPoses(Fresh(obj))), "in-place invalidation equals a fresh recompute");

        // Attachment offset, parent tag and model list are keyed too.
        var before = g.PlayerDObjRawPoses(obj);
        obj.AttachmentTranslations[2] = new Vector3(5, 6, 7);
        var raw5 = g.PlayerDObjRawPoses(obj);
        rig.Check(!ReferenceEquals(before, raw5) && !SameRaw(before, raw5), "an attachment translation change invalidates the cached pose");
        rig.Check(SameRaw(raw5, g.PlayerDObjRawPoses(Fresh(obj))), "attachment invalidation equals a fresh recompute");
        obj.ParentTags = [255, 255, 255];
        var raw6 = g.PlayerDObjRawPoses(obj);
        rig.Check(!ReferenceEquals(raw5, raw6), "a parent tag change invalidates the cached pose");
        rig.Check(SameRaw(raw6, g.PlayerDObjRawPoses(Fresh(obj))), "parent tag invalidation equals a fresh recompute");
        obj.Models = [model, model];
        obj.ParentTags = [255, 255]; obj.ParentModels = [255, 255];
        obj.AttachmentTranslations = [Vector3.Zero, Vector3.Zero];
        obj.AttachmentRotations = [Quaternion.Identity, Quaternion.Identity];
        obj.Playback = [new() { LocalPose = first }, new() { LocalPose = original }];
        var raw7 = g.PlayerDObjRawPoses(obj);
        rig.CheckEqual(raw7.Length, 2, "a model list change invalidates the cached pose");
        rig.Check(SameRaw(raw7, g.PlayerDObjRawPoses(Fresh(obj))), "model list invalidation equals a fresh recompute");

        // The unposed (authored locals) path caches the same way, and the neutral bind pose is shared per DObj.
        obj.Playback = [];
        var unposed1 = g.PlayerDObjRawPoses(obj);
        rig.Check(ReferenceEquals(unposed1, g.PlayerDObjRawPoses(obj)), "an unposed DObj returns the cached pose");
        rig.Check(SameRaw(unposed1, g.PlayerDObjRawPoses(Fresh(obj))), "the unposed pose equals a fresh recompute");
        rig.Check(ReferenceEquals(g.DObjBindPoses(obj), g.DObjBindPoses(obj)), "the neutral bind pose is cached per DObj");
        var skeleton = g.PoseSampler.Model(model);
        var bind = g.DObjBindPoses(obj);
        rig.Check(bind.Length == 2 && bind[0].Length == skeleton.Bones.Count
            && bind[0][0].Translation == skeleton.Bones[0].ModelTranslation && bind[0][0].Rotation == skeleton.Bones[0].ModelRotation,
            "the bind pose is the model's authored base pose");
    }
}
