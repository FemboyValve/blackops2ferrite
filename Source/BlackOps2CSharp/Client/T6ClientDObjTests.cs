using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientDObjTests
{
    [HudSuite("client-dobj-dispatch")]
    static void Dispatch(T6HudRig rig)
    {
        byte[] image = new byte[GL.entityState_s.Size];
        int offset = GL.entityState_s.lerp + GL.LerpEntityState.eFlags;
        foreach (uint flags in new uint[] { 0, 2, 0x20, 0x22, 0xabcdefdf, uint.MaxValue })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(offset), flags);
            T6ClientDObjBuiltins.SetHidden(image, true);
            rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset)), flags | 0x20u,
                "hide changes only the packet centity visibility bit");
            T6ClientDObjBuiltins.SetHidden(image, false);
            rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset)), flags & ~0x20u,
                "show preserves every other entity flag");
        }
        var dispatch = new T6ClientDObjDispatch();
        bool rejected = false;
        try { dispatch.TryTag(new(3, 17, false, "tag_absent"), out _); }
        catch (GscTrapException) { rejected = true; }
        rig.Check(rejected, "unbound DObj owner is an integration failure");
        var pose = new T6FxEvaluation.Orientation(new(1, 2, 3), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        foreach (var result in new[] { T6WeaponBoltPose.Result.Unavailable, T6WeaponBoltPose.Result.MissingBone })
        {
            dispatch.Bind(request => new(result, pose));
            rig.Check(!dispatch.TryTag(new(3, 17, false, "tag_absent"), out _),
                "missing authored tag does not expose the weapon root fallback");
        }
        dispatch.Bind(request => request.Generation == 17 && request.Entity == 3 && !request.Predicted
            ? new(T6WeaponBoltPose.Result.Bone, pose) : new(T6WeaponBoltPose.Result.Unavailable, default));
        rig.Check(dispatch.TryTag(new(3, 17, false, "tag_origin"), out var actual) && actual == pose,
            "exact evaluated owner returns its real authored tag pose");
        rig.Check(!dispatch.TryTag(new(3, 18, false, "tag_origin"), out _),
            "retired incarnation does not admit a replacement entity pose");
        int captures = 0;
        dispatch.Bind(request => { ++captures; return new(T6WeaponBoltPose.Result.Bone, pose); });
        dispatch.TryTag(new(3, 17, false, "tag_origin", 100), out _);
        dispatch.TryTag(new(3, 17, false, "tag_origin", 100), out _);
        rig.CheckEqual(captures, 1, "successful same-frame query reuses the evaluated cached matrix");
        dispatch.TryTag(new(3, 17, false, "tag_origin", 101), out _);
        rig.CheckEqual(captures, 2, "next cgame frame refreshes the evaluated matrix");
        dispatch.Invalidate();
        dispatch.TryTag(new(3, 17, false, "tag_origin", 101), out _);
        rig.CheckEqual(captures, 3, "same-frame DObj retirement invalidates successful cache");
        dispatch.Unbind();
    }
}
