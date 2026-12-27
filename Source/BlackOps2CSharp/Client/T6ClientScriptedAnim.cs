using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

// The scripted animation of a client script mover: `animscripted` / `animflaggedscripted` (t6mp 007c6150 / 007c6170,
// the scripted tail of CScr_SetAnimInternal, recovered 00487100) name the animation in animScriptedAnim and leave the
// pose the mover holds in the two trajectories' trDelta. From then on CG_ProcessFakeEntity (00437410) does not
// evaluate the trajectories: CG_ScriptedAnimUpdate (00416db0) keeps the canimscripted_t (the matrix the animation
// starts from), and CG_ScriptedAnimTransformForEntity (00416d60) poses the entity at the animation's absolute delta
// (XAnimCalcAbsDelta) carried through that matrix, or through the link parent's (CG_LinkTransformForEntity 00416280,
// scripted branch). The step from the pose it held is blended out by CG_LerpOriginAnglesError (00436660).
//
// Nothing a client script reaches clears the animation again (stopanimscripted is not in the client tables).
internal sealed partial class T6ClientScriptWorld
{
    // canimscripted_t (0x34 bytes): axis[4] +0, anim +0x30, the "started" byte +0x32.
    internal sealed class ScriptedAnim
    {
        internal readonly float[] Axis = new float[12];
        internal ushort Anim;
        internal bool Started;
    }

    internal sealed partial class ClientCent
    {
        internal ScriptedAnim? Scripted;            // cent->scripted
        internal ushort PrevAnimScriptedAnim;       // prevState.u.scriptMover.animScriptedAnim
        internal Vector3 OriginError, AnglesError;  // cent->originError / anglesError; in use with bit 2 of Flags1
    }

    // LerpEntityStateScriptMover.animScriptedAnim in nextState.
    const int NextAnimScriptedAnim = GL.entityState_s.lerp + GL.LerpEntityState.u + 0x10;

    /// <summary>Diagnostics: each model the client script movers hold a DObj of, with how many play which scripted animation.</summary>
    internal IEnumerable<string> ClientScriptModelSummary()
    {
        var rows = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (number, entity) in ClientModelEntities())
        {
            var cent = RequireClientCent(number);
            int index = BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index));
            string model = (uint)index < 0x200 ? System.Text.Encoding.Latin1.GetString(engine.gameState.Get(0x436 + index)) : $"#{index}";
            string anim = cent.Scripted is not { } scripted ? "no scripted animation"
                : HeldCentAnim(number)?.Tree is { } tree && scripted.Anim < tree.Anims.Size ? tree.Anims.AnimNames[scripted.Anim] ?? $"anim {scripted.Anim}" : $"anim {scripted.Anim}";
            string row = $"{model}: {anim}";
            rows[row] = rows.GetValueOrDefault(row) + 1;
        }
        return rows.Select(row => $"{row.Value} x {row.Key}");
    }

    // ===== CScr_SetAnimInternal (00487100), scripted: after the goal weight is set =====
    internal void SetAnimScripted(int number, uint anim, uint address)
    {
        RequireGameplayPhase();
        if (number < T6ClientFakeEntities.FirstEntity) throw new GscTrapException(address,
            "animscripted on a snapshot entity needs the scripted branch of CG_AddPacketEntity (004368c0) in the received entity pose owner (prevState.u.scriptMover.animScriptedAnim, CG_ReduceOriginError).");
        var entity = FakeEntities.FindEntity(number) ?? throw new GscTrapException(address,
            $"animscripted on client entity {number}, which is not in use.");
        var cent = RequireClientCent(number);
        cent.PrevAnimScriptedAnim = (ushort)anim;
        BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(NextAnimScriptedAnim), (ushort)anim);
        WriteVector(entity.Image, PosTrajectory + GL.trajectory_t.trDelta, entity.Origin);
        WriteVector(entity.Image, AposTrajectory + GL.trajectory_t.trDelta, entity.Angles);
        entity.Touch();
    }

    // ===== CG_ScriptedAnimUpdate (00416db0) for a client script mover =====
    void ScriptedAnimUpdate(int number, Entity entity, ClientCent cent)
    {
        uint anim = cent.PrevAnimScriptedAnim;
        if (anim == 0)
        {
            if (cent.Scripted == null) return;
            // The scripted state is freed, a link with it (CG_LinkedEntUpdate 00417060), and the error to the lerped
            // snapshot pose is taken (CG_CalcCurrentOriginAnglesError 00416ab0, from prevState's trajectories).
            throw new GscTrapException(0x00416db0,
                $"Client entity {number} left its scripted animation: no client builtin clears animScriptedAnim, and the snapshot trajectory pair CG_CalcCurrentOriginAnglesError reads is not a client script entity's.");
        }
        var scripted = cent.Scripted ??= new();
        if (scripted.Started && scripted.Anim == anim) return;
        scripted.Anim = (ushort)anim;
        scripted.Started = true;
        Vector3 startAngles = Vector(entity.Image, AposTrajectory + GL.trajectory_t.trDelta);
        EntityAxis(startAngles, Vector(entity.Image, PosTrajectory + GL.trajectory_t.trDelta), scripted.Axis);
        Vector3 origin = entity.Origin, angles = entity.Angles;
        if (ClientLinkParent(number) < 0)
        {
            CalcEntityScriptedAnimTransform(number, cent, scripted.Axis, ref origin, ref angles);
            cent.OriginError = new(entity.Origin.X - origin.X, entity.Origin.Y - origin.Y, entity.Origin.Z - origin.Z);
            cent.AnglesError = AnglesSubtract(entity.Angles, angles);
        }
        else ScriptedLinkTransform(number, cent, ref origin, ref angles);   // the result is dropped
        cent.Flags1 |= 2;
        if (cent.Link is { } link)
        {
            // The link matrix becomes the identity: the animation plays in the parent's own space.
            Identity43(link.Axis);
        }
    }

    // ===== CG_ScriptedAnimTransformForEntity (00416d60) =====
    void ScriptedAnimTransformForEntity(int number, Entity entity, ClientCent cent)
    {
        if (cent.Scripted is not { } scripted) return;
        Vector3 origin = entity.Origin, angles = entity.Angles;
        if (ClientLinkParent(number) >= 0) ScriptedLinkTransform(number, cent, ref origin, ref angles);
        else CalcEntityScriptedAnimTransform(number, cent, scripted.Axis, ref origin, ref angles);
        entity.Origin = origin; entity.Angles = angles;
    }

    // ===== CG_LinkTransformForEntity (00416280) with cent->scripted: CG_CalcTagParentAxis (00416190), then the
    // animation's delta through the parent's matrix =====
    void ScriptedLinkTransform(int number, ClientCent cent, ref Vector3 origin, ref Vector3 angles)
    {
        var link = cent.Link!;
        Span<float> parent = stackalloc float[12];
        if (link.Tag != null)
        {
            if (!TagMatrix(link.LinkEnt, link.Tag, parent)) throw new GscTrapException(0x00416190,
                $"The link parent {link.LinkEnt} of client entity {number} left the snapshot under CG_CalcTagParentAxis (retail uses an unwritten stack matrix).");
        }
        else
        {
            var pose = RequireEntity(link.LinkEnt);
            EntityAxis(pose.Angles, pose.Origin, parent);
        }
        CalcEntityScriptedAnimTransform(number, cent, parent, ref origin, ref angles);
    }

    // ===== CG_CalcEntityScriptedAnimTransform (00416210) =====
    // Only with a client DObj that holds a tree; otherwise the outputs keep what they held.
    void CalcEntityScriptedAnimTransform(int number, ClientCent cent, ReadOnlySpan<float> matrix, ref Vector3 origin, ref Vector3 angles)
    {
        if (!cent.HasDObj || HeldCentAnim(number) is not { Obj: { Tree: not null } obj }) return;
        Span<float> rot = stackalloc float[4], trans = stackalloc float[3];
        T6XAnimCalc.XAnimCalcAbsDelta(obj, cent.Scripted!.Anim, rot, trans);
        LocalToWorldOriginAndAngles(matrix, trans, rot, out origin, out angles);
    }

    // ===== LocalToWorldOriginAndAngles (00415cf0) =====
    internal static void LocalToWorldOriginAndAngles(ReadOnlySpan<float> matrix, ReadOnlySpan<float> trans, ReadOnlySpan<float> rot,
        out Vector3 origin, out Vector3 angles)
    {
        origin = new(
            matrix[0] * trans[0] + trans[1] * matrix[3] + trans[2] * matrix[6] + matrix[9],
            matrix[1] * trans[0] + matrix[4] * trans[1] + matrix[7] * trans[2] + matrix[10],
            matrix[2] * trans[0] + matrix[5] * trans[1] + matrix[8] * trans[2] + matrix[11]);
        Span<float> temp = stackalloc float[9], axis = stackalloc float[9];
        T6ServerDObjMath.QuatToAxis(new Quaternion(rot[0], rot[1], rot[2], rot[3]), temp);
        for (int row = 0; row < 3; ++row)
        {
            float x = temp[row * 3], y = temp[row * 3 + 1], z = temp[row * 3 + 2];
            axis[row * 3] = matrix[0] * x + matrix[3] * y + matrix[6] * z;
            axis[row * 3 + 1] = matrix[1] * x + matrix[4] * y + matrix[7] * z;
            axis[row * 3 + 2] = matrix[2] * x + matrix[5] * y + matrix[8] * z;
        }
        Span<float> result = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, result);
        angles = new(result[0], result[1], result[2]);
    }

    // ===== AnglesSubtract (com_math.cpp:33): each component into [-180, 180) =====
    static Vector3 AnglesSubtract(Vector3 a, Vector3 b)
    {
        static float Component(float x, float y)
        {
            float turns = (x - y) * (1f / 360f);
            return (turns - MathF.Floor(turns + 0.5f)) * 360f;
        }
        return new(Component(a.X, b.X), Component(a.Y, b.Y), Component(a.Z, b.Z));
    }

    // ===== CG_LerpOriginAnglesError (00436660) =====
    void LerpOriginAnglesError(Entity entity, ClientCent cent)
    {
        if ((cent.Flags1 & 2) == 0) return;
        Vector3 origin = entity.Origin, angles = entity.Angles;
        ReduceOriginError(ref origin, ref cent.OriginError, xanimFrametime);
        ReduceAnglesError(ref angles, ref cent.AnglesError, xanimFrametime);
        entity.Origin = origin; entity.Angles = angles;
    }

    // ===== CG_ReduceOriginError (004363c0) =====
    // The error shrinks by frametime * 0.005 of its length a frame while it is under 10 units; a larger one is shown
    // whole once more and dropped. The length is the engine's one-step reciprocal square root.
    internal static void ReduceOriginError(ref Vector3 origin, ref Vector3 error, int frametime)
    {
        float lengthSquared = error.X * error.X + error.Y * error.Y + error.Z * error.Z;
        if (lengthSquared == 0f) return;
        Vector3 from = origin;
        float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(lengthSquared) >> 1));
        float step = (1.5f - lengthSquared * 0.5f * inverse * inverse) * inverse * (float)frametime * 0.001f * 5f;
        if (step < 1f && lengthSquared < 100f)
        {
            step = -step;
            origin = new(error.X * step + from.X + error.X, step * error.Y + from.Y + error.Y, step * error.Z + from.Z + error.Z);
            error = new(origin.X - from.X, origin.Y - from.Y, origin.Z - from.Z);
            return;
        }
        origin = new(from.X + error.X, from.Y + error.Y, from.Z + error.Z);
        error = default;
    }

    // ===== CG_ReduceAnglesError (00436540): 360 degrees a second, each component =====
    internal static void ReduceAnglesError(ref Vector3 angles, ref Vector3 error, int frametime)
    {
        float rate = (float)frametime * 0.001f * 360f;
        Component(ref angles.X, ref error.X);
        Component(ref angles.Y, ref error.Y);
        Component(ref angles.Z, ref error.Z);

        void Component(ref float angle, ref float left)
        {
            float value = left;
            if (value == 0f) return;
            float turns;
            if (value <= rate)
            {
                if (-rate <= value)
                {
                    angle += value;
                    left = 0f;
                    return;
                }
                value += rate;
                left = value;
                turns = (angle + value) * (1f / 360f);
            }
            else
            {
                left = value - rate;
                turns = (angle + (value - rate)) * (1f / 360f);
            }
            turns -= MathF.Floor(turns);
            float result = turns * 360f - 360f;
            if (result < 0f) result = turns * 360f;
            angle = result;
        }
    }
}
