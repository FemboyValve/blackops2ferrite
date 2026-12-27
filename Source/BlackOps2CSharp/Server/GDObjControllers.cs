using System.Numerics;

namespace T6.Game;

// ============================================================================
// Entity bone controllers of the server DObj pose (Docs/T6VehiclePort.md, group 2).
//
// G_DObjCalcPose (t6mp 00471370) / G_DObjCalcBone (00573d70) run entityHandlers[handler].controller (t6mp table 00d4d300,
// +0x24) before DObjCalcSkel (004c9d20). A controller poses bones through
//   DObjSetLocalTag          t6mp 005b6010  the bone's local transform is replaced by (trans, angles);
//   DObjSetControlTagAngles  t6mp 0059af00  the bone is a "control" bone: its rotation is the angles, applied in the space
//                                           of the DObj's first bone, over its parent (CalcSkelNonRootBones, server
//                                           00716f70; t6mp 008dc2b0 by the address bridge).
// Both only take a bone below 0xfe that no earlier call (or the animation) has written: the first write wins (the
// skel's anim part bit). Both store the rotation through DObjSetAngles (server 00718250; t6mp 0042a2a0 writes it).
//
// The port composes a server DObj's pose on demand (PlayerDObjRawPoses, GDObjHitTrace.cs): it asks
// ServerDObjControllers for the entity's controlled bones and composes those through the two functions below.
// Ported controllers: turret_controller (handlers 0x11 / 0x12, GTurretFire.cs) and Scr_Vehicle_Controller (25 / 26:
// 00579830, GVehicleWeapons.cs). The player (handlers 1 / 2: 0050af20), corpse (13 / 15: 006eb090) and helicopter
// (28: 006fb770) controllers are not ported: those entities keep the pose they had before this file existed.
// ============================================================================

/// <summary>One bone a controller wrote: Kind 1 = DObjSetControlTagAngles, 2 = DObjSetLocalTag, 0 = untouched.</summary>
internal struct T6DObjControl
{
    public const byte None = 0, ControlAngles = 1, LocalTag = 2;
    public byte Kind;
    public Quaternion Quat;
    public Vector3 Trans;
}

internal static class T6DObjControlMath
{
    /// <summary>pi / 360 as retail's float (server 00718250: 0x3c0efa35).</summary>
    static readonly float HalfAngleScale = BitConverter.UInt32BitsToSingle(0x3c0efa35);

    // ===== DObjSetAngles(rotTrans, angles) (server 00718250) =====
    // The half angles are float products; fsincos of each is stored as floats; the quaternion keeps each rounded product
    // and its order (server 0071833f..0071838f).
    public static Quaternion DObjSetAngles(ReadOnlySpan<float> angles)
    {
        float yaw = angles[1] * HalfAngleScale, pitch = angles[0] * HalfAngleScale, roll = angles[2] * HalfAngleScale;
        float sy = (float)Math.Sin(yaw), cy = (float)Math.Cos(yaw);
        float sp = (float)Math.Sin(pitch), cp = (float)Math.Cos(pitch);
        float sr = (float)Math.Sin(roll), cr = (float)Math.Cos(roll);
        float a = -(sy * sp), b = cp * sy, c = cy * cp, d = cy * sp;
        return new Quaternion(sr * c + cr * a, sr * b + cr * d, cr * b - sr * d, cr * c - sr * a);
    }

    // ===== CalcSkelNonRootBones, the control-bone branch (server 00716f70; t6mp 008dc2b0) =====
    // root: the DObj's first bone (skel mat[0]); parent: the bone's parent, already composed; control: the control quaternion.
    // q = root * (control * (conj(root) * parent)) in the quaternion product CalcSkel uses for every bone (the port's
    // T6DObjPose.Child rotation), each product's terms in retail's order; then the normalisation gate and transWeight of
    // every non-root bone, and the model's local translation (the control's own translation is zero) through the parent.
    public static T6DObjAnimMat ControlChild(T6DObjAnimMat root, T6DObjAnimMat parent, Quaternion control, Vector3 localTranslation)
    {
        Quaternion r = root.Rotation, p = parent.Rotation, c = control;
        float tx = ((p.X * r.W - r.X * p.W) - r.Y * p.Z) + r.Z * p.Y;
        float ty = ((p.Z * r.X + p.Y * r.W) - r.Y * p.W) - r.Z * p.X;
        float tz = ((p.Z * r.W - p.Y * r.X) + r.Y * p.X) - r.Z * p.W;
        float tw = ((r.X * p.X + p.W * r.W) + p.Y * r.Y) + r.Z * p.Z;
        float ux = ((tx * c.W + c.X * tw) + tz * c.Y) - ty * c.Z;
        float uy = ((ty * c.W - tz * c.X) + tw * c.Y) + tx * c.Z;
        float uz = ((tz * c.W + ty * c.X) - tx * c.Y) + tw * c.Z;
        float uw = ((tw * c.W - tx * c.X) - ty * c.Y) - c.Z * tz;
        float x = ((uw * r.X + r.W * ux) + uz * r.Y) - uy * r.Z;
        float y = ((uy * r.W - uz * r.X) + uw * r.Y) + r.Z * ux;
        float z = ((uy * r.X + uz * r.W) - r.Y * ux) + uw * r.Z;
        float w = ((uw * r.W - r.X * ux) - uy * r.Y) - uz * r.Z;
        float norm = ((y * y + x * x) + z * z) + w * w;
        Vector3 translation = T6DObjPose.Transform(parent, localTranslation);
        if (!(norm > 0.001f))
            return new T6DObjAnimMat(new Quaternion(x, y, z, 1.0f), translation, 2.0f);
        return new T6DObjAnimMat(new Quaternion(x, y, z, w), translation, 2.0f / norm);
    }
}

internal sealed partial class T6ServerGame
{
    /// <summary>The controlled bones of the DObj being posed, by DObj-wide bone index (a DObj has at most 160 bones).</summary>
    readonly T6DObjControl[] dobjControls_ = new T6DObjControl[160];

    // ===== t6mp 005b6010: DObjSetLocalTag(obj, partBits, boneIndex, trans, angles) =====
    void DObjSetLocalTag(int boneIndex, Vector3 trans, ReadOnlySpan<float> angles)
    {
        if ((uint)boneIndex >= 0xfe || boneIndex >= dobjControls_.Length || dobjControls_[boneIndex].Kind != T6DObjControl.None)
            return;
        dobjControls_[boneIndex] = new T6DObjControl { Kind = T6DObjControl.LocalTag, Quat = T6DObjControlMath.DObjSetAngles(angles), Trans = trans };
    }

    // ===== t6mp 0059af00: DObjSetControlTagAngles(obj, partBits, boneIndex, angles) =====
    void DObjSetControlTagAngles(int boneIndex, ReadOnlySpan<float> angles)
    {
        if ((uint)boneIndex >= 0xfe || boneIndex >= dobjControls_.Length || dobjControls_[boneIndex].Kind != T6DObjControl.None)
            return;
        dobjControls_[boneIndex] = new T6DObjControl { Kind = T6DObjControl.ControlAngles, Quat = T6DObjControlMath.DObjSetAngles(angles), Trans = default };
    }

    /// <summary>
    /// entityHandlers[handler].controller(ent, partBits) for the DObj's entity (G_DObjCalcPose t6mp 00471370): the bones it
    /// controls, or null when the handler has no ported controller. The buffer is the game's scratch: it is valid until the
    /// next call.
    /// </summary>
    T6DObjControl[]? ServerDObjControllers(T6ServerDObj dobj)
    {
        if ((uint)dobj.Entity >= T6GameMemory.MAX_GENTITIES)
            return null;
        uint ent = T6GameMemory.Ent(dobj.Entity);
        byte handler = mem.U8(ent + GE.handler);
        if (handler is TurretInitHandler or TurretHandler)
        {
            Array.Clear(dobjControls_);
            turret_controller(ent);                                                             // 006c6310 (GTurretFire.cs)
            return dobjControls_;
        }
        if (handler is VehicleInitHandler or VehicleHandler && mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
        {
            Array.Clear(dobjControls_);
            Scr_Vehicle_Controller(ent);                                                        // 00579830 (GVehicleWeapons.cs)
            return dobjControls_;
        }
        return null;
    }
}
