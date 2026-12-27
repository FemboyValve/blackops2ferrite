using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // The client mover commands and the per-frame pose of a client script mover.
    [HudSuite("csc-client-movers")]
    static void Movers(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        f.Admit();
        int start = f.Time;
        // (The parameters of the last builtin call leave the VM stack before the frame runs threads on it.)
        // Each At is one client frame: CG_DrawActiveFrame's clock makes bgs.time the previous frame's cg.time.
        void At(int milliseconds) { f.Reset(); f.SetClientTime(start + milliseconds); f.Runtime.Frame(); }
        // The commands below run inside a client frame at `now` whose previous frame ran at now - 16 (bgs.time); End
        // closes it, so the next At steps bgs.time to `now`.
        const int Previous = 16;
        void Begin(int now)
        {
            f.SetClientTime(now - Previous); world.CG_EndActiveFrameClock();
            world.CG_DrawActiveFrameClock(); f.SetClientTime(now);
        }
        void End() => world.CG_EndActiveFrameClock();
        T6ClientScriptWorld.Entity Mover(out int number)
        {
            number = f.Spawn(0, 0, 0, "script_origin");
            return world.FakeEntities.FindEntity(number)!;
        }
        int bgs = start - Previous;
        Begin(start);
        rig.CheckEqual(world.BgsTime, bgs, "CG_DrawActiveFrame's clock: bgs.time is the previous frame's cg.time");

        // moveto: one linear trajectory; its end is the movedone notify.
        var a = Mover(out int na);
        f.On(0x0068c430, na, new float[] { 100, 0, 0 }, 2f);
        End();
        var tr = Trajectory(a, GL.LerpEntityState.pos);
        rig.Check(tr == (4, bgs, 2000, new Vector3(0, 0, 0), new Vector3(50, 0, 0)), "moveto writes a linear-stop trajectory from the pose to the target, starting at bgs.time (t6mp 007c4260)");
        rig.Check((world.RequireClientCent(na).Flags & 0x40000000) != 0, "moveto sets the moving bit");
        At(1000);
        rig.CheckEqual(world.BgsTime, start, "the next frame's bgs.time is the command frame's cg.time");
        rig.Check(a.Origin == Evaluate(new(4, bgs, 2000, Vector3.Zero, new(50, 0, 0)), start + 1000), "the frame evaluates the position trajectory at cg.time");
        rig.Check((world.RequireClientCent(na).Flags & 0x40000000) != 0, "still moving at half time");
        At(2001);
        rig.Check(a.Origin == new Vector3(100, 0, 0), "the mover rests at the target");
        rig.Check((world.RequireClientCent(na).Flags & 0x40000000) == 0, "the run-out trajectory clears the moving bit (movedone)");

        // movez with accel / decel: only the first (accelerating) trajectory ever runs on the client.
        start = f.Time; Begin(start);
        var b = Mover(out int nb);
        f.On(0x004433f0, nb, 100f, 2f, 0.5f, 0.5f);
        End();
        tr = Trajectory(b, GL.LerpEntityState.pos);
        float speed = 100f * 2f / ((2f * 2f - 0.5f) - 0.5f);
        rig.Check(tr.Type == 8 && tr.Time == bgs && tr.Duration == 500 && tr.Delta == new Vector3(0, 0, 1f / 100f * 100f * speed), "an accelerating move starts with the type 8 trajectory at the cruise velocity");
        At(501);
        rig.Check((world.RequireClientCent(nb).Flags & 0x40000000) == 0, "the position trajectory has no later phase: movedone after the acceleration time");
        float accelEnd = Evaluate(new(8, start, 500, Vector3.Zero, new(0, 0, 1f / 100f * 100f * speed)), start + 500).Z;
        rig.Check(accelEnd > 16.6f && accelEnd < 16.7f, "BG_EvaluateTrajectory of the accelerating trajectory at its end");
        rig.CheckEqual(b.Origin.Z, accelEnd, "the mover stops where the acceleration ended (retail)");

        // rotateyaw: linear, then CScriptMover_UpdateMove ends it on the target with rotatedone.
        start = f.Time; Begin(start);
        var c = Mover(out int nc);
        f.On(0x00521170, nc, 90f, 1f);
        End();
        rig.Check(Trajectory(c, GL.LerpEntityState.apos) == (4, bgs, 1000, Vector3.Zero, new Vector3(0, 90, 0)), "rotateyaw writes the angular trajectory");
        At(500);
        rig.Check(c.Angles == Evaluate(new(4, bgs, 1000, Vector3.Zero, new(0, 90, 0)), start + 500), "the turn at cg.time, from bgs.time");
        At(1001);
        rig.Check(c.Angles == new Vector3(0, 90, 0), "the turn ends on the target");
        var parked = Trajectory(c, GL.LerpEntityState.apos);
        rig.Check(parked.Type == 0 && (world.RequireClientCent(nc).Flags & 0x80000000) == 0, "CScriptMover_UpdateMove parks the trajectory and clears the rotating bit (rotatedone)");
        rig.CheckEqual(parked.Time, start + 500, "CScriptMover_UpdateMove's trTime is bgs.time, the previous frame's cg.time (t6mp 00458a7f)");

        // rotateyaw with accel and decel: three phases through CScriptMover_UpdateMove, each starting at the bgs.time of the
        // frame that found the previous phase run out.
        start = f.Time; Begin(start);
        var d = Mover(out int nd);
        f.On(0x00521170, nd, 90f, 2f, 0.5f, 0.5f);
        End();
        var mover = world.RequireClientCent(nd).Mover!;
        rig.Check(mover.Speed == 60f && mover.MidTime == 1f && mover.DecelTime == 0.5f, "the speed, cruise time and decel time of the turn");
        var accelerating = new T6MissilePresentation.Trajectory(8, bgs, 500, Vector3.Zero, new(0, 60, 0));
        Vector3 pos1 = Evaluate(accelerating, bgs + 500);
        rig.Check(MathF.Abs(pos1.Y - 15f) < 0.001f, "the acceleration covers 15 degrees");
        rig.Check(mover.Pos1 == pos1 && mover.Pos2 == new Vector3(0, 60f * 1f + pos1.Y, 0) && mover.Pos3 == new Vector3(0, 90, 0), "the phase boundaries (in the linear members: retail's CScriptMover_Rotate)");
        At(250);
        rig.CheckEqual(d.Angles.Y, Evaluate(accelerating, start + 250).Y, "the accelerating phase");
        At(501);
        rig.Check(Trajectory(d, GL.LerpEntityState.apos) == (4, start + 250, 1000, pos1, new Vector3(0, (mover.Pos2.Y - pos1.Y) * (1000f / 1000), 0)), "the cruise phase starts from pos1 toward pos2 at the previous frame's time");
        At(1100);
        At(1260);
        var decel = Trajectory(d, GL.LerpEntityState.apos);
        rig.Check(decel.Type == 9 && decel.Time == start + 1100 && decel.Duration == 500 && decel.Base == mover.Pos2 && decel.Delta == new Vector3(0, 60, 0), "the decelerating phase starts from pos2 at the cruise speed");
        rig.Check((world.RequireClientCent(nd).Flags & 0x80000000) != 0, "still rotating");
        At(1601);
        rig.Check(d.Angles == new Vector3(0, 90, 0) && (world.RequireClientCent(nd).Flags & 0x80000000) == 0, "the turn ends on the target after the decel phase");

        // rotateto takes the nearest turn; rotatepitch / rotateroll address their axes.
        start = f.Time; Begin(start);
        var e = Mover(out int ne);
        f.On(0x004b9020, ne, new float[] { 0, 350, 0 }, 1f);
        var turn = Trajectory(e, GL.LerpEntityState.apos).Delta;
        rig.Check(turn.X == 0 && turn.Z == 0 && MathF.Abs(turn.Y + 10f) < 0.001f, "rotateto goes the short way round");
        var g = Mover(out int ng);
        f.On(0x00518ca0, ng, 30f, 1f);
        rig.Check(Trajectory(g, GL.LerpEntityState.apos).Delta == new Vector3(30, 0, 0), "rotatepitch");
        f.On(0x00507600, ng, -20f, 1f);
        rig.Check(Trajectory(g, GL.LerpEntityState.apos).Delta == new Vector3(0, 0, -20), "rotateroll (from the pose angles, replacing the pitch turn)");
        f.On(0x00684a60, ng, 5f, 1f);
        f.On(0x004033c0, ng, 6f, 1f);
        rig.Check(Trajectory(g, GL.LerpEntityState.pos).Delta == new Vector3(0, 6, 0), "movex / movey each start from the pose");

        // rotatevelocity: the angular members, a constant rate for the time.
        var h = Mover(out int nh);
        f.On(0x006f2620, nh, new float[] { 0, 90, 0 }, 1f);
        rig.Check(Trajectory(h, GL.LerpEntityState.apos) == (4, bgs, 1000, Vector3.Zero, new Vector3(0, 90, 0)), "rotatevelocity writes the rate as the trajectory delta, from bgs.time (t6mp 007c4630)");
        var angular = world.RequireClientCent(nh).Mover!;
        rig.Check(angular.AMidTime == 1f && angular.APos3 == new Vector3(0, 90, 0) && angular.MidTime == 0f, "rotatevelocity fills the angular members only");

        // movegravity: a gravity trajectory of ten thousand milliseconds per second asked, no moving bit.
        var k = Mover(out int nk);
        f.On(0x007c4b20, nk, new float[] { 0, 0, 100 }, 1f);
        rig.Check(Trajectory(k, GL.LerpEntityState.pos) == (6, start, 10000, Vector3.Zero, new Vector3(0, 0, 100)), "movegravity writes the gravity trajectory, starting at cg.time (t6mp 007c4ab5)");
        rig.Check((world.RequireClientCent(nk).Flags & 0x40000000) == 0, "movegravity sets no moving bit");
        // movegravity on a moving entity: its start is the position at bgs.time (007c4a80), its trTime cg.time.
        var m = Mover(out int nm);
        f.On(0x0068c430, nm, new float[] { 100, 0, 0 }, 1f);
        var moving = Trajectory(m, GL.LerpEntityState.pos);
        End();
        Begin(start + 100);
        f.On(0x007c4b20, nm, new float[] { 0, 0, 100 }, 1f);
        var thrown = Trajectory(m, GL.LerpEntityState.pos);
        Vector3 atBgs = Evaluate(new((byte)moving.Type, moving.Time, moving.Duration, moving.Base, moving.Delta), start + 100 - Previous);
        rig.Check(thrown == (6, start + 100, 10000, atBgs, new Vector3(0, 0, 100)), "movegravity re-reads the moving position at bgs.time and starts at cg.time");
        End();

        // The command times.
        rig.CheckEqual(f.Error(() => f.On(0x0068c430, nk, new float[] { 1, 0, 0 }, 0f)), "total time must be positive", "a zero time");
        rig.CheckEqual(f.Error(() => f.On(0x0068c430, nk, new float[] { 1, 0, 0 }, 1f, -1f)), "accel time must be nonnegative", "a negative accel time");
        rig.CheckEqual(f.Error(() => f.On(0x0068c430, nk, new float[] { 1, 0, 0 }, 1f, 0f, -1f)), "decel time must be nonnegative", "a negative decel time");
        rig.CheckEqual(f.Error(() => f.On(0x0068c430, nk, new float[] { 1, 0, 0 }, 1f, 0.75f, 0.75f)), "accel time plus decel time is greater than total time", "accel + decel over the total");
        rig.CheckEqual(f.Error(() => f.Call(0x0068c430, new scr_entref_t((ushort)nk, 1, 0), new float[] { 1, 0, 0 }, 1f)), "not an entity", "a non-entity reference");

        static Vector3 Evaluate(T6MissilePresentation.Trajectory trajectory, int time) => T6MissilePresentation.Evaluate(trajectory, time, _ => 0f);

        static (int Type, int Time, int Duration, Vector3 Base, Vector3 Delta) Trajectory(T6ClientScriptWorld.Entity entity, int which)
        {
            int at = GL.entityState_s.lerp + which;
            byte[] image = entity.Image;
            Vector3 V(int o) => new(BitConverter.ToSingle(image, at + o), BitConverter.ToSingle(image, at + o + 4), BitConverter.ToSingle(image, at + o + 8));
            return (image[at], BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime)),
                BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration)), V(GL.trajectory_t.trBase), V(GL.trajectory_t.trDelta));
        }
    }
}
