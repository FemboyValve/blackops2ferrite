using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("mover-sine-original")]
    static void CheckMoverSineOriginal(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        string path = Environment.GetEnvironmentVariable("T6_MOVER_SINE_ORACLE")
            ?? throw new InvalidOperationException("mover-sine-original requires T6_MOVER_SINE_ORACLE from an original CPU capture.");
        using var oracle = JsonDocument.Parse(File.ReadAllText(path));
        rig.Check(oracle.RootElement.GetProperty("seams").GetArrayLength() == 0,
            "paired original sine receipt executes the actual CRT without seams");
        var game = rig.Game;
        uint tr = game.G_Spawn() + EntityApos;
        game.mem.U8(tr) = 5;
        game.mem.I32(tr + TrajectoryTime) = 10000;
        game.WriteVec(tr + TrajectoryBase, [12f, -3f, 5f]);
        game.WriteVec(tr + TrajectoryDelta, [2f, -4f, 0f]);
        Span<float> result = stackalloc float[3];
        foreach (var row in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            int duration = row.GetProperty("duration").GetInt32();
            int elapsed = row.GetProperty("elapsed").GetInt32();
            int time = unchecked(10000 + elapsed);
            game.mem.I32(tr + TrajectoryDuration) = duration;
            rig.Check(row.GetProperty("positionError").ValueKind == JsonValueKind.Null &&
                row.GetProperty("deltaError").ValueKind == JsonValueKind.Null,
                "original sine receipt completes both consumers");
            game.BG_EvaluateTrajectory(tr, time, result);
            var received = T6MissilePresentation.Evaluate(new(5, 10000, duration, new(12, -3, 5), new(2, -4, 0)), time, _ => 0);
            for (int axis = 0; axis < 3; ++axis)
            {
                uint expected = row.GetProperty("positionBits")[axis].GetUInt32();
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(result[axis]), expected,
                    $"original sine position bits duration={duration} elapsed={elapsed} axis={axis}");
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(axis == 0 ? received.X : axis == 1 ? received.Y : received.Z), expected,
                    $"received sine position bits duration={duration} elapsed={elapsed} axis={axis}");
            }
            game.BG_EvaluateTrajectoryDelta(tr, time, result);
            for (int axis = 0; axis < 3; ++axis)
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(result[axis]), row.GetProperty("deltaBits")[axis].GetUInt32(),
                    $"original sine delta bits duration={duration} elapsed={elapsed} axis={axis}");
        }
    }

    [HudSuite("mover-vibrate")]
    static void CheckMoverVibrate(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        uint ent = game.G_Spawn();
        int number = game.mem.I32(ent + GE.s_number);
        var self = new T6HudRig.EntityArg(number);
        game.mem.U16(ent + GE.classname) = game.scr_const["script_origin"];
        game.mem.I16(ent + GE.s_eType) = 6;
        game.mem.U8(ent + GE.handler) = 8;
        game.G_SetAngle(ent, [0f, 0f, 0f]);
        game.level_time = 1000;
        rig.CheckResult(rig.CallMethod(0x00412b80, self, new T6HudRig.VectorArg(3, 4, 0), 10f, 2f, 0.25f), "none",
            "vibrate runs the real mover method through VM parameters");
        uint tr = ent + EntityApos;
        rig.CheckEqual(game.mem.U8(tr), (byte)5, "vibrate publishes angular sine trajectory");
        rig.CheckEqual(game.mem.I32(tr + TrajectoryDuration), 2000, "vibrate period seconds become milliseconds");
        rig.CheckEqual(game.mem.I32(tr + TrajectoryTime), 1250, "positive delay starts after current level time");
        rig.CheckEqual(game.mem.F32(tr + TrajectoryDelta), 6f, "normalised direction's forward component becomes pitch amplitude");
        rig.CheckEqual(game.mem.F32(tr + TrajectoryDelta + 4), 0f, "vibrate fixes yaw amplitude to zero");
        rig.CheckEqual(game.mem.F32(tr + TrajectoryDelta + 8), -8f, "negative left component becomes roll amplitude");
        Span<float> value = stackalloc float[3];
        game.BG_EvaluateTrajectory(tr, 1750, value);
        rig.CheckEqual(value[0], 6f, "quarter period reaches pitch amplitude");
        rig.CheckEqual(value[2], -8f, "quarter period reaches roll amplitude");
        game.BG_EvaluateTrajectoryDelta(tr, 1250, value);
        rig.CheckEqual(value[0], 3f, "retail sine delta starts at half amplitude");
        rig.CheckEqual(value[2], -4f, "retail sine delta keeps signed roll");
        var snapshot = new T6MissilePresentation.Trajectory(5, 1250, 2000, Vector3.Zero, new(6, 0, -8));
        rig.Check(T6MissilePresentation.Evaluate(snapshot, 1750, _ => 0) == new Vector3(6, 0, -8),
            "received script-mover trajectory consumer reaches the same quarter-period pose");
        game.level_time = 3250;
        game.G_MoverTeam(ent, null);
        rig.CheckEqual(game.mem.U8(tr), (byte)0, "real reached-mover handler retires completed vibration");
        rig.Check(game.mem.F32(ent + GE.r_currentAngles) == 0f && game.mem.F32(ent + GE.r_currentAngles + 8) == 0f,
            "real reached-mover handler restores original current angles");
        game.level_time = 1000;
        game.mem.U8(tr) = 5;
        game.mem.I32(tr + TrajectoryDuration) = 0;
        game.WriteVec(tr + TrajectoryBase, [11f, 22f, 33f]);
        game.BG_EvaluateTrajectory(tr, 1250, value);
        rig.Check(value.SequenceEqual([11f, 22f, 33f]), "zero sine period preserves base in server evaluator");
        rig.Check(T6MissilePresentation.Evaluate(snapshot with { Duration = 0, Base = new(11, 22, 33) }, 1250, _ => 0)
            == new Vector3(11, 22, 33), "zero sine period preserves base in received evaluator");
        game.BG_EvaluateTrajectoryDelta(tr, 1250, value);
        rig.Check(float.IsNaN(value[0]) && float.IsNaN(value[1]) && float.IsNaN(value[2]),
            "zero period delta retains original unordered division rather than fabricated velocity");
        game.G_SetAngle(ent, [10f, 20f, 30f]);
        rig.CheckResult(rig.CallMethod(0x00412b80, self, new T6HudRig.VectorArg(0, 0, 0), 10f, 1f, -0.1f), "none",
            "zero direction and negative delay follow real method");
        rig.CheckEqual(game.mem.I32(tr + TrajectoryTime), 900, "negative delay starts in the past");
        rig.Check(game.mem.F32(tr + TrajectoryBase) == 10f && game.mem.F32(tr + TrajectoryBase + 4) == 20f &&
            game.mem.F32(tr + TrajectoryBase + 8) == 30f && game.mem.F32(ent + MoverPositionsAngles + MpPos3) == 10f,
            "current angles seed trajectory base and reached-mover restoration");
        rig.Check(game.mem.F32(tr + TrajectoryDelta) == 0f && game.mem.F32(tr + TrajectoryDelta + 8) == 0f,
            "zero direction has zero angular amplitudes");
        rig.CheckResult(rig.CallMethod(0x00412b80, new T6HudRig.EntityArg(number, 1), new T6HudRig.VectorArg(1, 0, 0), 1f, 1f, 0f),
            "error:not an entity", "vibrate rejects nonentity receiver before mutation");
    }
}
