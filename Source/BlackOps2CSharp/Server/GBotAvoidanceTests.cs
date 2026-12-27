using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("botavoidance")]
    static void CheckBotAvoidance(T6HudRig rig)
    {
        // Expected outputs independently captured from unchanged client00481180.
        (Vector2 Velocity, Vector2 Preferred, (Vector3 Position, Vector2 Velocity, int Flags)[] Neighbors, uint X, uint Y)[] cases =
        [
            (new(0, 0), new(70, 40), [], 1116471296, 1109393408),
            (new(0, 0), new(200, 0), [], 1120403456, 0),
            (new(80, 0), new(100, 0), [(new(120, 0, 0), new(-80, 0), 0)], 1117126656, 1110258816),
            (new(80, 0), new(100, 0), [(new(120, 0, 0), new(-80, 0), 1)], 1113325569, 1117512307),
            (new(60, 0), new(100, 0), [(new(80, 80, 0), new(0, -60), 0)], 1109416964, 1096601597),
            (new(60, 0), new(100, 0), [(new(20, 0, 0), new(0, 0), 0)], 3253731328, 0),
            (new(60, 0), new(100, 0), [(new(0, 0, 0), new(0, 0), 0)], 1120403456, 0),
            (new(80, 0), new(100, 0), [(new(120, 0, 0), new(-80, 0), 0), (new(0, 80, 0), new(0, -60), 1)], 1117126656, 1110258816),
        ];
        foreach (var c in cases)
        {
            var agent = new T6Avoidance.Agent { Position = default, Velocity = c.Velocity, PreferredVelocity = c.Preferred, Radius = 30, MaxSpeed = 100 };
            var neighbors = c.Neighbors.Select(n => new T6Avoidance.Agent { Position = n.Position, Velocity = n.Velocity, Radius = 30, Flags = n.Flags }).ToArray();
            T6Avoidance.UpdateOne(agent, neighbors, []);
            rig.Check(Math.Abs((long)BitConverter.SingleToUInt32Bits(agent.Velocity.X) - c.X) <= 2, "unchanged native ORCA X bits");
            rig.Check(Math.Abs((long)BitConverter.SingleToUInt32Bits(agent.Velocity.Y) - c.Y) <= 2, "unchanged native ORCA Y bits");
        }
        var pool = new T6Avoidance();
        rig.Check(pool.Allocate(false, 1, default, 30, 100, false) == 97 && pool.Count == 0, "disabled source allocation");
        for (int i = 0; i < 96; ++i)
            rig.Check(pool.Allocate(true, i, new(i, 0, 0), 30, 100, false) == i, "source96 ordered pool slots");
        rig.Check(pool.Allocate(true, 96, default, 30, 100, false) == 97 && pool.Count == 96, "source full sentinel97");
        pool.Free(5);
        rig.Check(pool.Count == 95 && pool.Allocate(true, 7, default, 50, 400, true) == 5, "source first freed slot reused");
        pool.Disable(5);
        rig.Check(pool.Agents[5].Flags == 3, "stubborn disabled bits retain both flags");
        pool.UpdateNoGoal(5, new(1, 2, 3), new(4, 5, 6));
        rig.Check(pool.Agents[5].Flags == 1 && pool.Agents[5].Position == new Vector3(1, 2, 3)
            && pool.Agents[5].Velocity == new Vector2(4, 5) && pool.Agents[5].PreferredVelocity == new Vector2(4, 5), "source no-goal update clears disabled and remains stubborn");
        pool.Free(5); pool.Free(5);
        rig.Check(pool.Count == 95, "stale free cannot release twice");
        pool.Reset();
        rig.Check(pool.Count == 0 && pool.Agents.All(a => a.Entity == 1023), "level reset preserves source vacant sentinel");

        byte mine = pool.Allocate(true, 0, default, 30, 100, false);
        pool.Agents[mine].PreferredVelocity = new(100, 0);
        for (int i = 1; i <= 40; ++i) pool.Allocate(true, i, new(10, 0, 0), 30, 100, false);
        var result = pool.GetNeighbors(pool.Agents[mine], 0x1fe, _ => throw new Exception("unfiltered native team must not query entities"));
        rig.Check(result.Length == 32 && result.Select(a => a.Entity).SequenceEqual(Enumerable.Range(1, 32)), "source neighbor cap keeps pool visit order");
        pool.Agents[1].Position = new(200, 0, 0); // strict range at(100+100)*.5*2
        pool.Agents[2].Position = new(10, 0, 90);
        pool.Agents[3].Flags = 2;
        pool.Agents[4].Priority = 0;
        result = pool.GetNeighbors(pool.Agents[mine], 1, n => n == 5 ? 2 : 1);
        rig.Check(result.All(a => a.Entity > 5) && result.Length == 32, "range and Z equality, disabled, priority, opposite team rejected");
        pool.Agents[1].Position = new(199, 0, 89);
        result = pool.GetNeighbors(pool.Agents[mine], 1, _ => 1);
        rig.Check(result[0].Entity == 1, "source strict interior range/Z admitted");

        var brush = new T6ClipMap.Brush(new(-10, -20, -30), 1, new(10, 20, 30), 2, 0, new int[6], new int[6], 0, 0, 0);
        Vector3 closest = T6Avoidance.ClosestPoint(new(40, 40, -50), brush,
            [new(new(.6f, .8f, 0), 5), new(new(0, 1, 0), 2)]);
        rig.Check(BitConverter.SingleToUInt32Bits(closest.X) == 3192704256 && closest.Y == 2 && closest.Z == -30,
            "actual native closest-point stored-side sequence");
        var staticAgent = new T6Avoidance.Agent { Radius = 30 };
        var staticPlane = T6Avoidance.StaticPlane(staticAgent, new(20, 0, 30), .5f);
        rig.Check(staticPlane.HasValue && staticPlane.Value.Point == new Vector2(25, 0)
            && BitConverter.SingleToUInt32Bits(staticPlane.Value.Direction.X) == 0x80000000
            && staticPlane.Value.Direction.Y == 1, "actual native static ORCA plane");
        rig.Check(T6Avoidance.StaticPlane(staticAgent, new(20, 0, 100), .5f) == null,
            "source vertical surface constraint rejected");

        int traces = 0;
        bool Trace(Vector3 origin, Vector3 lookahead, Vector3 avoided, float fraction, bool solid = false) =>
            BotAvoidTraceAdmission(origin, lookahead, avoided, (start, end) =>
            {
                ++traces;
                rig.Check(start.Z == origin.Z + 18 && end.Z == avoided.Z + 18, "native avoidance trace Z+18");
                return T6Trace.Clear with { Fraction = fraction, StartSolid = solid };
            });
        rig.Check(Trace(default, default, new(15, 0, 9), 0, true) && traces == 0, "native225 equality does not trace");
        rig.Check(!Trace(default, default, new(16, 0, 9), 1, true), "native source point start-solid rejects");
        rig.Check(!Trace(default, default, new(40, 0, 9), .5f), "fractional halfway travel below15 rejects");
        rig.Check(Trace(default, default, new(60, 0, 9), .5f), "halfway travel exactly15 admits");
        rig.Check(Trace(default, default, new(16, 0, 9), 1), "source point clear admits");

        // Safe reconstruction admission holds32static+32neighbor constraints, not the native overflowing frame.
        var many = Enumerable.Range(0, 32).Select(_ => new T6Avoidance.Agent { Position = new(120, 0, 0), Velocity = new(-80, 0), Radius = 30 }).ToArray();
        var planes = Enumerable.Range(0, 32).Select(_ => new T6Avoidance.Plane(new(0, -100), new(1, 0))).ToArray();
        var capacityAgent = new T6Avoidance.Agent { Velocity = new(80, 0), PreferredVelocity = new(100, 0), Radius = 30, MaxSpeed = 100 };
        T6Avoidance.UpdateOne(capacityAgent, many, planes);
        rig.Check(float.IsFinite(capacityAgent.Velocity.X) && float.IsFinite(capacityAgent.Velocity.Y), "combined64 safe owned constraints remain finite");

        T6ServerGame game = rig.Game;
        using var isolated = rig.Isolate();
        int oldCount = game.avoidance.Count;
        uint entity = game.G_Spawn();
        byte handle = game.avoidance.Allocate(true, game.mem.I32(entity + GE.s_number), default, 30, 100, false);
        rig.Check(handle != T6Avoidance.Invalid, "fixture real entity avoidance allocation");
        game.mem.U8(entity + GL.gentity_t.avoidHandle) = handle;
        game.AvoidDisableEntity(entity);
        rig.Check(game.avoidance.Get(handle)?.Flags == 2, "real entity disable preserves owned source handle");
        game.G_FreeEntity(entity);
        rig.Check(game.avoidance.Count == oldCount && game.avoidance.Get(handle) == null, "actual entity free releases avoidance before slot recycling");
    }
}
