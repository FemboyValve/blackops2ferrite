using System.Numerics;

namespace T6.Game;

// ============================================================================
// hud suite "turret-placement" (BlackOps2CSharpTests hud <install> <map> turret-placement): carried-turret placement
// (GTurretPlacement.cs) against Turret_PlaceTurret_Internal (t6mp 00509c10), Turret_PlaceTurret_UpdateFooting (00925bd0)
// and Turret_PlaceTurret_Server (005e4e30). The internal runs over a scripted trace handler (the retail code reaches its
// traces through turretTraceHandlers), so every expected value is the body's arithmetic over known trace answers; the
// server instance runs on the level's collision.
// ============================================================================

internal static class GTurretPlacementTests
{
    static readonly T6TurretPlacementDvars Dvars = new(true, 12.0f, -8.0f, -42.0f, 42.0f, -22.0f, 22.0f);

    static bool Near(float a, float b, float eps = 1e-3f) => MathF.Abs(a - b) <= eps;

    static T6Trace Hit(float fraction, Vector3 normal, int hitId = 0x3fe) =>
        new(fraction, normal, 0, T6TraceHitType.Entity, hitId, false, false, true);

    [HudSuite("turret-placement")]
    static void Run(T6HudRig rig)
    {
        Vector3 mover = new(100, 200, 0), view = new(100, 200, 60), angles = new(35, 0, 0);
        float cos20 = MathF.Cos(20 * MathF.PI / 180), sin20 = MathF.Sin(20 * MathF.PI / 180);
        var calls = new List<(Vector3 Start, Vector3 Mins, Vector3 Maxs, Vector3 End, int Pass, uint Mask)>();

        // ---- flat ground: the sweep stops half way, every foot finds the ground at the neutral distance (fraction 0.5) ----
        T6TurretTraceHandler flat = (start, mins, maxs, end, pass, mask) =>
        {
            calls.Add((start, mins, maxs, end, pass, mask));
            return Hit(0.5f, Vector3.UnitZ);
        };
        int result = T6TurretPlacement.Turret_PlaceTurret_Internal(flat, Dvars, 7, mover, view, angles, out Vector3 origin, out Vector3 outAngles, 0);
        rig.CheckEqual(result, 1, "flat ground places the turret");
        rig.CheckEqual(calls.Count, 5, "one sweep and four feet");
        if (calls.Count == 5)
        {
            // The sweep: from 47 units along the yaw pitched 20 degrees down, at the view height + the trace offset (60 + 12),
            // straight down by the view height above the mover's feet (72).
            var sweep = calls[0];
            rig.Check(Near(sweep.Start.X, 100 + 47 * cos20) && Near(sweep.Start.Y, 200) && Near(sweep.Start.Z, 72 - 47 * sin20), $"the sweep starts 47 units ahead, 20 degrees down: {sweep.Start}");
            rig.Check(sweep.End.X == sweep.Start.X && sweep.End.Y == sweep.Start.Y && Near(sweep.End.Z, sweep.Start.Z - 72), "and ends straight below by the view height over the feet");
            rig.Check(sweep.Mins == new Vector3(-42) && sweep.Maxs == new Vector3(42), "the box is the trace mins / maxs dvars on every axis");
            rig.CheckEqual(sweep.Pass, 7, "the mover is the pass entity");
            rig.CheckEqual(sweep.Mask, 0x2818011u, "mask 0x2818011");
            // outOrigin: half way down, less the box maxs.
            rig.Check(Near(origin.X, 100 + 47 * cos20) && Near(origin.Y, 200) && Near(origin.Z, 72 - 47 * sin20 - 36 - 42), $"outOrigin is the stop less the maxs: {origin}");
            // The feet: +-17 forward, 20 / -20 left, 10 up of the origin (the frame here is x forward, y left, z up scaled
            // by cos 20: axis[0] and axis[1] of the first frame are not unit vectors, as in retail), each traced 20 down.
            float f = cos20;
            Vector3 p0 = origin + new Vector3(17 * f, 20 * f, 10);
            rig.Check(Near(calls[1].Start.X, p0.X) && Near(calls[1].Start.Y, p0.Y) && Near(calls[1].Start.Z, p0.Z), $"foot 0 at +17 forward, +20 left, +10 up: {calls[1].Start}");
            rig.Check(Near(calls[2].Start.X, p0.X - 34 * f) && Near(calls[2].Start.Y, p0.Y), "foot 1 is 34 back");
            rig.Check(Near(calls[3].Start.X, p0.X - 34 * f) && Near(calls[3].Start.Y, p0.Y - 40 * f), "foot 2 is 40 right of it");
            rig.Check(Near(calls[4].Start.X, p0.X) && Near(calls[4].Start.Y, p0.Y - 40 * f), "foot 3 is 34 forward of that");
            rig.Check(Near(calls[1].End.Z, calls[1].Start.Z - 20) && calls[1].Mins == Vector3.Zero && calls[1].Maxs == Vector3.Zero, "a foot is a point trace 20 units down");
        }
        rig.Check(Near(outAngles.X, 0) && Near(outAngles.Y, 0) && Near(outAngles.Z, 0), $"flat ground, yaw 0: angles (0, 0, 0): {outAngles}");

        // The yaw of the view turns the sweep and the result; the pitch of the view is not used.
        calls.Clear();
        result = T6TurretPlacement.Turret_PlaceTurret_Internal(flat, Dvars, 7, mover, view, new Vector3(-80, 90, 0), out origin, out outAngles, 0);
        rig.Check(result == 1 && Near(origin.X, 100) && Near(origin.Y, 200 + 47 * cos20), $"yaw 90 sweeps along +y: {origin}");
        rig.Check(Near(outAngles.Y, 90) && Near(outAngles.X, 0), $"and the turret faces yaw 90: {outAngles}");

        // Without the trace offset dvar the sweep starts at the view height.
        calls.Clear();
        T6TurretPlacement.Turret_PlaceTurret_Internal(flat, Dvars with { UseTraceOffset = false }, 7, mover, view, angles, out origin, out outAngles, 0);
        rig.Check(Near(calls[0].Start.Z, 60 - 47 * sin20) && Near(calls[0].End.Z, calls[0].Start.Z - 60), "no trace offset: the sweep starts at the view height");

        // The microwave flag (0x80) takes the guardian's dvars: offset -8, box +-22.
        calls.Clear();
        result = T6TurretPlacement.Turret_PlaceTurret_Internal(flat, Dvars, 7, mover, view, angles, out origin, out outAngles, 0x80);
        rig.Check(calls[0].Mins == new Vector3(-22) && calls[0].Maxs == new Vector3(22) && Near(calls[0].Start.Z, 52 - 47 * sin20), "turret flag 0x80 uses the microwave trace dvars");
        rig.Check(result == 1 && Near(origin.Z, 52 - 47 * sin20 - 26 - 22), $"and its maxs for the origin: {origin}");

        // ---- failures of the sweep: outOrigin.z falls back to the mover's ----
        (string What, T6Trace Trace)[] failures =
        [
            ("a start in solid", Hit(0.5f, Vector3.UnitZ) with { StartSolid = true }),
            ("all solid", Hit(0.5f, Vector3.UnitZ) with { AllSolid = true }),
            ("a fraction under 1e-4", Hit(0.00009f, Vector3.UnitZ)),
            ("a ground normal under 0.7", Hit(0.5f, Vector3.Normalize(new Vector3(0.72f, 0, 0.69f)))),
            ("no hit (fraction 1, no normal)", T6Trace.Clear),
        ];
        foreach (var (what, trace) in failures)
        {
            result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) => trace, Dvars, 7, mover with { Z = 5 }, view, angles, out origin, out outAngles, 0);
            rig.Check(result == 0 && origin.Z == 5, $"{what} fails with outOrigin.z = the mover's: {result} {origin}");
            rig.Check(outAngles == new Vector3(0, angles.Y, 0), $"{what}: the angles stay (0, view yaw, 0)");
        }
        // The boundaries hold: exactly 1e-4 and exactly 0.7 pass the sweep.
        result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) => Hit(mi == Vector3.Zero ? 0.5f : 1e-4f, new Vector3(MathF.Sqrt(1 - 0.7f * 0.7f), 0, 0.7f)),
            Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
        rig.CheckEqual(result, 1, "a fraction of exactly 1e-4 on a normal of exactly 0.7 is accepted");

        // The ground must be the world: an entity under the box fails after the origin is set.
        result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) => Hit(0.5f, Vector3.UnitZ, 40), Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
        rig.Check(result == 0 && Near(origin.Z, 72 - 47 * sin20 - 36 - 42), $"an entity under the box fails, outOrigin keeps the stop: {result} {origin}");

        // ---- the feet ----
        // One foot in the air: still placed; its distance is its diagonal partner's. Two: not placed.
        foreach (int missing in new[] { 1, 2 })
        {
            int foot = 0;
            result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) =>
            {
                if (mi != Vector3.Zero)
                    return Hit(0.5f, Vector3.UnitZ);
                return foot++ < missing ? T6Trace.Clear : Hit(0.5f, Vector3.UnitZ);
            }, Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
            rig.CheckEqual(result, missing < 2 ? 1 : 0, $"{missing} foot / feet without ground");
        }
        // The back feet (1, 2) 5 units lower than the front (0, 3): fraction 0.75 against 0.5 (distance = fraction * 20 - 10).
        // Both diagonals average 2.5, so the origin drops 2.5; the new up axis is perpendicular to the feet's plane, which
        // falls 5 units over the 34 between front and back: pitch -atan(5 / (34 cos 20)) (nose up), no roll.
        {
            int foot = 0;
            result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) =>
            {
                if (mi != Vector3.Zero)
                    return Hit(0.5f, Vector3.UnitZ);
                int i = foot++;
                return Hit(i is 1 or 2 ? 0.75f : 0.5f, Vector3.UnitZ);
            }, Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
            rig.CheckEqual(result, 1, "a slope under the feet places the turret");
            rig.Check(Near(origin.Z, 72 - 47 * sin20 - 36 - 42 - 2.5f), $"the origin drops by the mean foot distance (2.5): {origin}");
            float pitch = -MathF.Atan(5 / (34 * cos20)) * 180 / MathF.PI;
            // AxisToAngles answers in [0, 360): the nose-up pitch is 360 + pitch.
            rig.Check(Near(outAngles.X, 360 + pitch, 1e-2f) && Near(outAngles.Y, 0, 1e-2f) && Near(outAngles.Z, 0, 1e-2f), $"the turret pitches with the feet ({pitch}): {outAngles}");
        }
        // The right feet (2, 3) lower: the larger diagonal mean is taken (here both are 2.5 again) and the turret rolls.
        {
            int foot = 0;
            result = T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) =>
            {
                if (mi != Vector3.Zero)
                    return Hit(0.5f, Vector3.UnitZ);
                int i = foot++;
                return Hit(i is 2 or 3 ? 0.75f : 0.5f, Vector3.UnitZ);
            }, Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
            float roll = MathF.Atan(5 / (40 * cos20)) * 180 / MathF.PI;
            rig.Check(result == 1 && Near(outAngles.X, 0, 1e-2f) && Near(MathF.Abs(outAngles.Z), roll, 1e-2f), $"lower right feet roll the turret by {roll}: {outAngles}");
        }
        // A single low foot (0 at fraction 1: distance 10): diagonal (0, 2) averages 5, (1, 3) 0: the larger, 5, is the drop.
        {
            int foot = 0;
            T6TurretPlacement.Turret_PlaceTurret_Internal((s, mi, ma, e, p, m) =>
            {
                if (mi != Vector3.Zero)
                    return Hit(0.5f, Vector3.UnitZ);
                return Hit(foot++ == 0 ? 1.0f : 0.5f, Vector3.UnitZ);
            }, Dvars, 7, mover, view, angles, out origin, out outAngles, 0);
            rig.Check(Near(origin.Z, 72 - 47 * sin20 - 36 - 42 - 5), $"the larger diagonal mean is the drop (5): {origin}");
        }

        // ---- the server instance on the level (Turret_PlaceTurret_Server 005e4e30) ----
        T6ServerGame g = rig.Game;
        g.CM_ClearWorldSectors([-8192, -8192, -4096], [8192, 8192, 4096]);                     // the rig does not run SV_SpawnServer
        uint world = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);
        g.mem.I32(world + GE.s_number) = T6GameMemory.ENTITYNUM_WORLD;
        g.mem.U8(world + GE.r_inuse) = 1;
        rig.ConnectPlayer(0, 1);
        uint ent = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        g.mem.U32(ent + GE.client) = client;
        // Open floor of mp_raid (the pathnode the projectile suites use).
        Vector3 floor = new(1644.5f, 1414.72f, 134.43f);
        void Stand(Vector3 at, float yaw)
        {
            g.mem.F32(client + GL.playerState_s.origin) = at.X;
            g.mem.F32(client + GL.playerState_s.origin + 4) = at.Y;
            g.mem.F32(client + GL.playerState_s.origin + 8) = at.Z;
            g.mem.F32(client + GL.playerState_s.viewangles) = 0;
            g.mem.F32(client + GL.playerState_s.viewangles + 4) = yaw;
            g.mem.F32(client + GL.playerState_s.viewangles + 8) = 0;
            g.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 60;
            g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
        }
        if (g.LevelCollision == null)
        {
            Console.WriteLine("[turret-placement] no level collision: the server instance is not checked");
            return;
        }
        // The ground under the spot, by the level's own trace.
        T6Trace down = g.TurretTestTrace(floor + new Vector3(0, 0, 40), floor - new Vector3(0, 0, 200));
        rig.Check(down.Fraction < 1 && down.Normal.Z > 0.99f, $"the test spot is flat ground: {down.Fraction} {down.Normal}");
        float ground = floor.Z + 40 - 240 * down.Fraction;
        Stand(new Vector3(floor.X, floor.Y, ground), 0);
        g.mem.U32(client + GL.playerState_s.weapFlags) = 0x2000000;
        result = g.Turret_PlaceTurret_Server(client, out origin, out outAngles, world);
        rig.CheckEqual(result, 1, "flat open ground of the level places the turret");
        rig.Check(Near(origin.X, floor.X + 47 * cos20, 0.01f) && Near(origin.Y, floor.Y, 0.01f), $"47 cos 20 units ahead of the player: {origin}");
        rig.Check(MathF.Abs(origin.Z - ground) < 0.5f, $"resting on the ground ({ground}): {origin.Z}");
        rig.Check(MathF.Abs(outAngles.X) < 0.5f && MathF.Abs(outAngles.Y) < 0.5f && MathF.Abs(outAngles.Z) < 0.5f, $"level on flat ground: {outAngles}");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.weapFlags) & 0x2000000, 0u, "a good placement clears ps.weapFlags 0x2000000");

        // A mantling player (pm_flags 4) cannot place, whatever the ground.
        g.mem.U32(client + GL.playerState_s.pm_flags) = 4;
        result = g.Turret_PlaceTurret_Server(client, out origin, out outAngles, world);
        rig.Check(result == 0 && (g.mem.U32(client + GL.playerState_s.weapFlags) & 0x2000000) != 0, "pm_flags 4 answers 0 and sets ps.weapFlags 0x2000000");

        // In mid air: a height at which the level has nothing in the box's way from the view height down to the feet (the
        // map has clip brushes overhead, so the height is probed with the level's own box trace); the sweep ends without ground.
        float up = -1;
        foreach (float h in new float[] { 140, 180, 220, 260, 300, 400 })
        {
            Vector3 top = new(floor.X + 47 * cos20, floor.Y, ground + h + 72 - 47 * sin20);
            T6Trace free = g.TurretTestTrace(top, top - new Vector3(0, 0, 72), 42);
            if (free.Fraction >= 1 && !free.StartSolid && !free.AllSolid)
            {
                up = h;
                break;
            }
        }
        rig.Check(up > 0, "a free height over the test spot");
        if (up > 0)
        {
            Stand(new Vector3(floor.X, floor.Y, ground + up), 0);
            g.mem.U32(client + GL.playerState_s.weapFlags) = 0;
            result = g.Turret_PlaceTurret_Server(client, out origin, out outAngles, world);
            rig.Check(result == 0 && origin.Z == ground + up, $"mid air ({up} up): no placement, outOrigin.z = the player's: {result} {origin}");
            rig.Check((g.mem.U32(client + GL.playerState_s.weapFlags) & 0x2000000) != 0, "a failed placement sets ps.weapFlags 0x2000000");
        }

        // Facing a wall: the nearest wall along one of the four axes at chest height; standing 20 units from it the box
        // (84 wide, 47 cos 20 ahead) starts inside it.
        for (int dir = 0; dir < 4; ++dir)
        {
            float yaw = dir * 90;
            Vector3 forward = new(MathF.Cos(yaw * MathF.PI / 180), MathF.Sin(yaw * MathF.PI / 180), 0);
            Vector3 chest = new(floor.X, floor.Y, ground + 40);
            T6Trace wall = g.TurretTestTrace(chest, chest + forward * 4000);
            if (wall.Fraction >= 1 || MathF.Abs(wall.Normal.Z) > 0.2f)
                continue;
            Vector3 at = new Vector3(floor.X, floor.Y, ground) + forward * (4000 * wall.Fraction - 20);
            T6Trace under = g.TurretTestTrace(at + new Vector3(0, 0, 40), at - new Vector3(0, 0, 60));
            if (under.Fraction >= 1)
                continue;
            Stand(new Vector3(at.X, at.Y, at.Z + 40 - 100 * under.Fraction), yaw);
            result = g.Turret_PlaceTurret_Server(client, out origin, out outAngles, world);
            rig.CheckEqual(result, 0, $"20 units from a wall (yaw {yaw}) the turret cannot be placed");
            rig.Check((g.mem.U32(client + GL.playerState_s.weapFlags) & 0x2000000) != 0, "and ps.weapFlags 0x2000000 is set");
            return;
        }
        Console.WriteLine("[turret-placement] no wall within 4000 units of the test spot along the axes");
    }
}
