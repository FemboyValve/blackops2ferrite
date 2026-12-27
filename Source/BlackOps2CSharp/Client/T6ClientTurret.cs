using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The cgame turret owner (Docs/T6VehiclePort.md, group 2 / 7): what CG_ProcessEntity does for an ET_TURRET (eType 0xb)
// packet entity, without its presentation extras.
//
//   CG_ShouldDelayEntityPacketPostPS  t6mp 0079fef0 (server 00437840)  a turret the local player uses or carries is
//                                                                     processed after the predicted player entity
//   CG_IsCarriedTurretEnt             t6mp 0079e750 (server 00433180)
//   CG_Turret                         t6mp 007a2df0 (server 004332d0)  the model choice and the draw gates
//   CG_Turret_PreControllers          t6mp 0040d390 (server 00432ed0)  cent->pose.turret from prevState / nextState
//   CG_Turret_UpdateMinigun           t6mp 0079e790 (server 004331c0)  the barrel spin (its sounds are open)
//   CG_Turret_DoControllers           t6mp 007b7830 (server 0046e6b0)  the bone controllers of the turret DObj
//
// Everything here is a function of the entity states and the predicted player state: the owner of the received cgame
// models calls it for an eType 0xb entity (the hooks are listed in the doc). Open presentation (documented, none on the
// frame path of this file): CG_Turret_OverheatUpdate (004dc5d0, the overheat effect), the rotation sound (00563740),
// the minigun sounds (CG_UpdateMinigunTurretSounds), the compass turret info (CG_CompassUpdateTurretInfo), the carried
// turret ghost (Turret_PlaceTurret_Client: GTurretPlacement.cs holds the shared internal), the laser (CG_LaserAdd) and
// the infrared render flags.
// ============================================================================

/// <summary>cent->pose.turret (CEntTurretInfo, cpose_t +0x68): the members the controllers read.</summary>
internal struct T6ClientTurretPose
{
    /// <summary>+0x68 / +0x6c: the gun pitch and yaw (a used turret: the player's view angles).</summary>
    public float Pitch, Yaw;
    /// <summary>+0x70: the third view angle of a used turret (written, never read by the controllers).</summary>
    public float Roll;
    /// <summary>+0x74.</summary>
    public bool PlayerUsing;
    /// <summary>+0x78 / +0x7c.</summary>
    public float MinigunRotation, MinigunRotationSpeed;
    /// <summary>+0x88, +0x8c, +0x90.</summary>
    public float BarrelPitch, PivotOffset, FiringOffset;
}

/// <summary>The DObj bone indices CG_Turret_PreControllers looks up (0xff: the model has no such bone).</summary>
internal struct T6ClientTurretTags
{
    public byte Aim, AimAnimated, Flash, Spin, AimPivot, Weapon;

    /// <summary>DObjGetBoneIndex of each tag over the DObj's models in DObj order (t6mp 0040d625..0040d6ad).</summary>
    public static T6ClientTurretTags Find(IReadOnlyList<T6SkeletalModel> models)
    {
        return new T6ClientTurretTags
        {
            Aim = Bone(models, "tag_aim"), AimPivot = Bone(models, "tag_aim_pitch"), AimAnimated = Bone(models, "tag_aim_animated"),
            Flash = Bone(models, "tag_flash"), Weapon = Bone(models, "tag_weapon"), Spin = Bone(models, "tag_spin"),
        };
    }

    static byte Bone(IReadOnlyList<T6SkeletalModel> models, string name)
    {
        int flat = 0;
        for (int m = 0; m < models.Count; ++m)
        {
            var bones = models[m].Bones;
            for (int b = 0; b < bones.Count; ++b, ++flat)
            {
                if (flat < 0xfe && string.Equals(bones[b].Name, name, StringComparison.OrdinalIgnoreCase))
                    return (byte)flat;
            }
        }
        return 0xff;
    }
}

internal static class T6ClientTurret
{
    /// <summary>ET_TURRET.</summary>
    public const int EntityType = 0xb;

    const int LerpU = GL.entityState_s.lerp + GL.LerpEntityState.u;
    const int GunAngles = LerpU + GL.LerpEntityStateTurret.gunAngles;
    const int PivotOffset = LerpU + GL.LerpEntityStateTurret.pivotOffset;
    const int TurretFlags = LerpU + GL.LerpEntityStateTurret.flags;

    static int I32(ReadOnlySpan<byte> image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image[offset..]);
    static uint U32(ReadOnlySpan<byte> image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image[offset..]);
    static float F32(ReadOnlySpan<byte> image, int offset) => BinaryPrimitives.ReadSingleLittleEndian(image[offset..]);

    /// <summary>The turret the predicted player is on: ps.viewlocked_entNum while ps.eFlags has 0x300, else 0x3ff.</summary>
    static int UsedTurret(ReadOnlySpan<byte> ps) =>
        (U32(ps, GL.playerState_s.eFlags) & 0x300) == 0 ? 0x3ff : BinaryPrimitives.ReadInt16LittleEndian(ps[GL.playerState_s.viewlocked_entNum..]);

    // ===== t6mp 0079e750: CG_IsCarriedTurretEnt(cent) =====
    // A turret whose otherEntityNum is the predicted player's client and whose turret flags have 8 (setturretcarried).
    public static bool IsCarriedTurretEnt(ReadOnlySpan<byte> state, ReadOnlySpan<byte> ps) =>
        BinaryPrimitives.ReadInt16LittleEndian(state[GL.entityState_s.eType..]) == EntityType
        && BinaryPrimitives.ReadInt16LittleEndian(state[GL.entityState_s.otherEntityNum..]) == I32(ps, GL.playerState_s.clientNum)
        && (U32(state, TurretFlags) & 8) != 0;

    // ===== t6mp 0079fef0: CG_ShouldDelayEntityPacketPostPS(cent), the turret arm =====
    // The turret the predicted player is on, or the one he carries, is added after the predicted player entity
    // (UpdatePacketEnt 007a30f0 records it; CG_DrawActiveFrame adds it after CG_ProcessEntity(&cg.predictedPlayerEntity)).
    public static bool ShouldDelayEntityPacketPostPS(ReadOnlySpan<byte> state, ReadOnlySpan<byte> ps) =>
        I32(state, GL.entityState_s.number) == UsedTurret(ps)
        || (BinaryPrimitives.ReadInt16LittleEndian(state[GL.entityState_s.otherEntityNum..]) == I32(ps, GL.playerState_s.clientNum)
            && (U32(state, TurretFlags) & 8) != 0);

    // ===== t6mp 007a2df0: CG_Turret, the gates ahead of the DObj =====
    // Nothing is done for a hidden turret (lerp.eFlags 0x20), or one flagged eFlags2 0x20000 while a demo plays: its
    // DObj stays what it was.
    public static bool Hidden(ReadOnlySpan<byte> state, bool demoPlaying) =>
        (U32(state, GL.entityState_s.lerp + GL.LerpEntityState.eFlags) & 0x20) != 0
        || (demoPlaying && (U32(state, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2) & 0x20000) != 0);

    // ===== t6mp 007a2df0: CG_Turret, the model choice (007a2e40..007a2f28) =====
    // The DObj is the entity's model (cgs.gameModels[nextState.index]). A viewer with perk 0x36 who is not spectating
    // through another view (ps.otherFlags 0x40), looking at a turret that is not carried (turret flags 8) and is not
    // "his" (the turret's team is the viewer's and, for team 0, its owner is the viewer), sees the weapon's second
    // world model first, with the entity's model behind it.
    public static bool UsesAlternateModel(ReadOnlySpan<byte> state, bool hasAlternateModel, bool viewerHasPerk, uint viewerOtherFlags,
        int viewerClientNum, int viewerTeam)
    {
        if (!hasAlternateModel || !viewerHasPerk || (viewerOtherFlags & 0x40) != 0 || (U32(state, TurretFlags) & 8) != 0)
            return false;
        int faction = BinaryPrimitives.ReadInt16LittleEndian(state[(GL.entityState_s.lerp + GL.LerpEntityState.faction)..]);
        return !(viewerTeam == (faction & 0xf) && (viewerTeam != 0 || viewerClientNum == faction >> 4));
    }

    /// <summary>(x - floor(x + 0.5)) * 360 of x = angle / 360, in floats (e.g. t6mp 0040d495..0040d510).</summary>
    static float Normalize180(float angle)
    {
        float t = angle * 0.0027777778f;
        return (t - MathF.Floor(t + 0.5f)) * 360.0f;
    }

    // ===== t6mp 0040d390: CG_Turret_PreControllers(obj, cent) =====
    // playerUsing: the predicted player is on this turret. firingOffset: a firing turret (lerp.eFlags 0x40) recoils on a
    // cosine of cg.time with a period of 150 ms. A used turret takes the player's view angles (its barrel pitch is 0);
    // any other the gun angles interpolated from prevState to nextState over the short arc by cg.frameInterpolation.
    public static void PreControllers(ref T6ClientTurretPose pose, ReadOnlySpan<byte> prevState, ReadOnlySpan<byte> nextState,
        ReadOnlySpan<byte> ps, int cgTime, float frameInterpolation)
    {
        pose.PlayerUsing = (U32(ps, GL.playerState_s.eFlags) & 0x300) != 0
            && BinaryPrimitives.ReadInt16LittleEndian(ps[GL.playerState_s.viewlocked_entNum..]) == I32(nextState, GL.entityState_s.number);
        if ((U32(nextState, GL.entityState_s.lerp + GL.LerpEntityState.eFlags) & 0x40) != 0)
        {
            float phase = ((float)cgTime * 0.001f * 360.0f / 0.15f - 180.0f) * 0.017453292f;      // 0040d3ea..0040d411
            float cos = (float)Math.Cos(phase);                                                 // 0040d435 fsincos
            pose.FiringOffset = (cos + 1.0f) * -1.0f * 0.5f;
        }
        else
            pose.FiringOffset = 0.0f;
        if (pose.PlayerUsing)
        {
            pose.Pitch = F32(ps, GL.playerState_s.viewangles);
            pose.Yaw = F32(ps, GL.playerState_s.viewangles + 4);
            pose.Roll = F32(ps, GL.playerState_s.viewangles + 8);
            pose.BarrelPitch = 0.0f;
        }
        else
        {
            float prev = F32(prevState, GunAngles);
            pose.Pitch = Normalize180(F32(nextState, GunAngles) - prev) * frameInterpolation + prev;
            prev = F32(prevState, GunAngles + 4);
            pose.Yaw = Normalize180(F32(nextState, GunAngles + 4) - prev) * frameInterpolation + prev;
            prev = F32(prevState, GunAngles + 8);
            pose.BarrelPitch = Normalize180(F32(nextState, GunAngles + 8) - prev) * frameInterpolation + prev;
        }
        pose.PivotOffset = F32(nextState, PivotOffset);
    }

    // ===== t6mp 0079e790: CG_Turret_UpdateMinigun(localClientNum, cent), without its sounds =====
    // A minigun turret (fire type 7) spins up while it fires (lerp.eFlags 0x40) or is flagged eFlags2 0x400000, over the
    // weapon's spin-up time, and down over its spin-down time; the speed stays in [0, 1] and turns the barrel by the
    // weapon's spin rate. Any other turret has no rotation. (Demo_IsTimeStopped is the caller's gate.)
    public static void UpdateMinigun(ref T6ClientTurretPose pose, ReadOnlySpan<byte> nextState, bool minigun, int spinUpTime,
        int spinDownTime, float spinRate, int frametime)
    {
        if (!minigun)
        {
            pose.MinigunRotation = 0.0f;
            return;
        }
        bool up = (U32(nextState, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2) & 0x400000) != 0
            || (U32(nextState, GL.entityState_s.lerp + GL.LerpEntityState.eFlags) & 0x40) != 0;
        float speed = (float)frametime * ((up ? 1.0f : -1.0f) / (float)(up ? spinUpTime : spinDownTime)) + pose.MinigunRotationSpeed;
        float clamped = speed - 1.0f < 0.0f ? speed : 1.0f;
        if (-speed >= 0.0f)
            clamped = 0.0f;
        pose.MinigunRotationSpeed = clamped;
        pose.MinigunRotation = spinRate * clamped + pose.MinigunRotation;
    }

    // The tunables of the pivot-less aim offset (t6mp 00d45dd0..00d45ddc, .data): 1, 1, 1, -1.3.
    const float AimOffsetSideScale = 1.0f, AimOffsetSidePitchScale = 1.0f, AimOffsetForwardScale = 1.0f, AimOffsetPitchScale = -1.3f;

    static void SetLocalTag(Span<T6DObjControl> controls, int bone, Vector3 trans, ReadOnlySpan<float> angles)
    {
        // DObjSetLocalTag (t6mp 005b6010): a bone below 0xfe that nothing has written yet.
        if ((uint)bone >= 0xfe || bone >= controls.Length || controls[bone].Kind != T6DObjControl.None)
            return;
        controls[bone] = new T6DObjControl { Kind = T6DObjControl.LocalTag, Quat = T6DObjControlMath.DObjSetAngles(angles), Trans = trans };
    }

    static void SetControlTagAngles(Span<T6DObjControl> controls, int bone, ReadOnlySpan<float> angles)
    {
        // DObjSetControlTagAngles (t6mp 0059af00).
        if ((uint)bone >= 0xfe || bone >= controls.Length || controls[bone].Kind != T6DObjControl.None)
            return;
        controls[bone] = new T6DObjControl { Kind = T6DObjControl.ControlAngles, Quat = T6DObjControlMath.DObjSetAngles(angles), Trans = default };
    }

    // ===== t6mp 007b7830: CG_Turret_DoControllers(pose, obj, partBits) =====
    // entityAngles: cent->pose.angles (a used turret's gun angles are the player's view angles relative to them).
    // controls: the DObj-wide bone controls, cleared by the caller.
    //
    // With a pitch pivot (tag_aim_pitch) the pivot takes (pitch, 0, 0) and the aim bones (0, yaw, 0). Without one the aim
    // bones take (pitch, yaw, 0) and an offset that swings the gun about a point pivotOffset ahead; a firing offset moves
    // them along the gun's forward axis, and tag_weapon back by the same. tag_flash takes the barrel pitch as control
    // angles; tag_spin the barrel rotation.
    public static void DoControllers(in T6ClientTurretPose pose, Vector3 entityAngles, in T6ClientTurretTags tags, Span<T6DObjControl> controls)
    {
        float pitch = pose.Pitch, yaw = pose.Yaw;
        if (pose.PlayerUsing)
        {
            pitch = Normalize180(pose.Pitch - entityAngles.X);                                  // 007b7858..007b78de
            yaw = Normalize180(pose.Yaw - entityAngles.Y);                                      // 007b78bc..007b792d
        }
        Span<float> angles = stackalloc float[3] { pitch, 0.0f, 0.0f };
        Span<float> zero = stackalloc float[3];
        Vector3 trans = default;
        if (tags.AimPivot == 0xff)
        {
            angles[1] = yaw;
            float off = pose.PivotOffset;
            float rp = pitch * 0.017453292f;
            float cp = (float)Math.Cos(rp), sp = (float)Math.Sin(rp);                           // 007b79a4 fsincos
            float ry = yaw * 0.017453292f;
            float cy = (float)Math.Cos(ry), sy = (float)Math.Sin(ry);                           // 007b79da fsincos
            trans.Z = -(sp * off) + 0.0f;                                                       // 007b79f6..007b7a01
            float forward = cp * off + 0.0f;                                                    // 007b7a0d
            float cym1 = cy - 1.0f;
            float x = (1.0f - cp) * off * AimOffsetPitchScale * cym1;                           // 007b7a24..007b7a37
            x += cym1 * off * AimOffsetForwardScale;                                            // 007b7a3b..007b7a47
            trans.X = x + forward;                                                              // 007b7a61
            float y = (cp - 1.0f) * off * AimOffsetSidePitchScale * sy;                         // 007b7a51..007b7a65
            y += sy * off * AimOffsetSideScale;                                                 // 007b7a7e..007b7a8b
            trans.Y = y + 0.0f;
            if (pose.FiringOffset != 0.0f)
            {
                Span<float> axis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis(angles, axis);                                   // 007b7ab4 004d01f0
                Vector3 push = new(axis[0] * pose.FiringOffset, axis[1] * pose.FiringOffset, axis[2] * pose.FiringOffset);
                trans += push;
                SetLocalTag(controls, tags.Weapon, -push, zero);                                // 007b7b43
            }
        }
        else
        {
            SetLocalTag(controls, tags.AimPivot, default, angles);                              // 007b7b92
            angles[0] = 0.0f;
            angles[1] = yaw;
        }
        SetLocalTag(controls, tags.Aim, trans, angles);                                         // 007b7b5f / 007b7bc0
        SetLocalTag(controls, tags.AimAnimated, trans, angles);                                 // 007b7b78 / 007b7bd9
        Span<float> barrel = stackalloc float[3] { pose.BarrelPitch, 0.0f, 0.0f };
        SetControlTagAngles(controls, tags.Flash, barrel);
        if (tags.Spin != 0xfe)
        {
            Span<float> spin = stackalloc float[3] { 0.0f, 0.0f, pose.MinigunRotation };
            SetLocalTag(controls, tags.Spin, default, spin);
        }
    }

    static Quaternion Multiply(Quaternion p, Quaternion q) => new(
        ((p.W * q.X + p.X * q.W) + p.Y * q.Z) - p.Z * q.Y,
        ((p.W * q.Y - p.X * q.Z) + p.Y * q.W) + p.Z * q.X,
        ((p.X * q.Y + p.W * q.Z) - p.Y * q.X) + p.Z * q.W,
        ((p.W * q.W - p.X * q.X) - p.Y * q.Y) - p.Z * q.Z);

    /// <summary>
    /// The bone locals of one model of the turret DObj with its controls applied, for a composer that only knows
    /// parent-times-local bones (T6DObjPose.Child). locals: in, the model's locals (its base pose or animation); out, the
    /// controlled locals. flat: the DObj-space matrices composed so far (the earlier models' bones, then this model's as
    /// they are composed); first: this model's first DObj bone index.
    ///
    /// A DObjSetLocalTag bone replaces its local (its translation over the model's own for a non-root bone). A
    /// DObjSetControlTagAngles bone is composed as retail does (CalcSkelNonRootBones' control branch: the control rotation
    /// in the space of the DObj's first bone, over the parent) and handed on as the local that composes to it:
    /// conj(parent) * composed. That product associates differently from retail's, so the last bits of a control bone's
    /// rotation can differ from t6mp's; its translation is exact.
    /// </summary>
    public static void ApplyControls(T6SkeletalModel model, Span<T6BoneSample> locals, ReadOnlySpan<T6DObjControl> controls, Span<T6DObjAnimMat> flat, int first)
    {
        for (int b = 0; b < locals.Length; ++b)
        {
            int parent = model.Bones[b].Parent;
            int index = first + b;
            T6DObjControl control = index < controls.Length ? controls[index] : default;
            if (control.Kind == T6DObjControl.LocalTag)
                locals[b] = new T6BoneSample(parent >= 0 ? model.Bones[b].ArrayTranslation + control.Trans : control.Trans, control.Quat);
            if (parent < 0)
            {
                flat[index] = T6DObjPose.Root(locals[b]);
                continue;
            }
            T6DObjAnimMat parentMat = flat[first + parent];
            if (control.Kind != T6DObjControl.ControlAngles)
            {
                flat[index] = T6DObjPose.Child(parentMat, locals[b]);
                continue;
            }
            T6DObjAnimMat composed = T6DObjControlMath.ControlChild(flat[0], parentMat, control.Quat, locals[b].Translation);
            flat[index] = composed;
            Quaternion p = parentMat.Rotation;
            float norm = ((p.X * p.X + p.Y * p.Y) + p.Z * p.Z) + p.W * p.W;
            Quaternion inverse = new(-p.X / norm, -p.Y / norm, -p.Z / norm, p.W / norm);
            locals[b] = new T6BoneSample(locals[b].Translation, Multiply(inverse, composed.Rotation));
        }
    }
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The entity UpdatePacketEnt left for after the player state this frame (0x3ff: none).</summary>
    int postPlayerStateEntity = 0x3ff;

    /// <summary>
    /// UpdatePacketEnt (t6mp 007a30f0): a turret the predicted player is on or carries is not processed in the packet
    /// pass; CG_AddPacketEntities returns it and CG_DrawActiveFrame adds it after the predicted player entity. True when
    /// the entity was taken.
    /// </summary>
    bool DelayTurretPacketPostPS(int number, byte[] image)
    {
        if (predictedPlayerState is not { } ps || !T6ClientTurret.ShouldDelayEntityPacketPostPS(image, ps))
            return false;
        postPlayerStateEntity = number;
        return true;
    }

    // ===== CG_DrawActiveFrame (cg_view_mp.cpp 385): CG_AddPacketEntity(delayedEnt) after the predicted player entity =====
    public void ProcessPostPlayerStateEntityScript(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        int number = postPlayerStateEntity;
        postPlayerStateEntity = 0x3ff;
        if (number == 0x3ff || !entities.TryGetValue(number, out var entity))
            return;
        ProcessEntityScript(runtime, number, entity.Image, Cent(number), false);
    }
}
