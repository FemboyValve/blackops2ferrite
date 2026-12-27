using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    T6ClientCompletedEntityPoses? completedEntityPoses;
    /// <summary>The cgame pose resolver of the packet entities (T6ClientCompletedEntityPoses.cs); an entity type's
    /// presentation owner registers there.</summary>
    internal T6ClientCompletedEntityPoses CompletedEntityPoses => completedEntityPoses ??= new(() => ClientTime, () => FrameLerp,
        name =>
        {
            var dvars = engine.Dvars ?? throw new InvalidOperationException("Entity trajectories require the client dvar owner.");
            return dvars.GetFloat(dvars.FindVar(Encoding.Latin1.GetBytes(name)));
        },
        (parent, generation, tag) => DObjs.SampleTag(new(parent, generation, false,
            Encoding.Latin1.GetString(engine.gameState.Get(0xa41 + tag)), ClientTime)));

    /// <summary>centity_t.pose.origin / angles of any entity number, for every reader of an entity's pose. Never fails:
    /// a client script entity has its own pose, the local player outside the snapshot cg.predictedPlayerEntity's, a
    /// packet entity what the resolver gives (its owner's evaluation on demand, else CG_InterpolateEntityPosition and
    /// its link), an entity that left the pose its centity kept.</summary>
    internal (Vector3 Origin, Vector3 Angles) CentPose(int number)
    {
        if (FakeEntities.FindEntity(number) is { } fake) return (fake.Origin, fake.Angles);
        if (!CompletedEntityPoses.Admitted(number) && PredictedEntityImage is { } predicted &&
            BinaryPrimitives.ReadInt32LittleEndian(predicted.AsSpan(GL.entityState_s.number)) == number)
            return (Vector(predicted, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase),
                Vector(predicted, GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase));
        var pose = CompletedEntityPoses.Resolve(number);
        return (pose.Origin, pose.Angles);
    }

    /// <summary>CG_GetEntity (t6mp 0069d870) as the HUD reads it (LuiCodEngine.CgameEntityPose): <see cref="CentPose"/>
    /// and bit 1 of the centity flag word +0x378 (<see cref="CentityValid"/>).</summary>
    internal T6.Content.LuiCod.LuiCodCEntityPose HudCentPose(int number)
    {
        var (origin, angles) = CentPose(number);
        return new(origin, angles, CentityValid(number));
    }
}
