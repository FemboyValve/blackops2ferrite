using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("botgrenade")]
    static void ProjectileSolverAndThrowback(T6HudRig rig)
    {
        // 1. Bot_ProjectileSolve (server 00570750): low/high arc times and out-of-range rejection.
        Vector3 gravity = new(0f, 0f, -800f);
        bool solved = T6ServerGame.BotProjectileSolve(new(400f, 0f, 0f), gravity, 900f, out float t0, out float t1);
        rig.Check(solved && t0 > 0f && t1 > 0f && t1 < t0, $"BotProjectileSolve finds high ({t0}) and low ({t1}) roots");
        // Verify both roots satisfy |delta - 0.5*g*t^2| / t == speed.
        foreach (float t in new[] { t0, t1 })
        {
            Vector3 v = (new Vector3(400f, 0f, 0f) - 0.5f * gravity * (t * t)) / t;
            rig.Check(MathF.Abs(v.Length() - 900f) < 1e-2f, $"root t={t} reproduces speed 900 (got {v.Length()})");
        }
        bool outOfRange = T6ServerGame.BotProjectileSolve(new(5000f, 0f, 0f), gravity, 500f, out _, out _);
        rig.Check(!outOfRange, "BotProjectileSolve rejects unreachable target");

        // 2. Bot_ProjectileTrajectory (server 00570500): fuse-time gate & smoke grenade exemption.
        var fragDef = new T6WeaponDef
        {
            offhandClass = T6OffhandClass.OFFHAND_CLASS_FRAG_GRENADE,
            fuseTime = 300, // maxTime = (300 + 100) * 0.001 = 0.4s
            iProjectileSpeed = 900,
        };
        Vector3 dirFrag = new(400f, 0f, 0f);
        bool fragAccepted = T6ServerGame.BotProjectileTrajectoryCore(
            Vector3.Zero, ref dirFrag, new(400f, 0f, 0f), gravity, 900f, t0, t1, 85f, fragDef,
            (_, _, _) => true);
        rig.Check(!fragAccepted, "short-fuse frag rejects travel time >= (fuseTime + 100) * 0.001");

        var smokeDef = new T6WeaponDef
        {
            offhandClass = T6OffhandClass.OFFHAND_CLASS_SMOKE_GRENADE,
            fuseTime = 300,
            iProjectileSpeed = 900,
        };
        Vector3 dirSmoke = new(400f, 0f, 0f);
        bool smokeAccepted = T6ServerGame.BotProjectileTrajectoryCore(
            Vector3.Zero, ref dirSmoke, new(400f, 0f, 0f), gravity, 900f, t0, t1, 85f, smokeDef,
            (_, _, _) => true);
        rig.Check(smokeAccepted, "OFFHAND_CLASS_SMOKE_GRENADE bypasses fuse-time gate");

        // 3. Bot_ProjectilePredict (server 00570140): pitch-up clamping and launch velocity fields.
        var boostDef = new T6WeaponDef
        {
            iProjectileSpeed = 600,
            iProjectileSpeedUp = 120,
            iProjectileSpeedRelativeUp = 50,
            iProjectileSpeedForward = 100,
        };
        bool tooSteep = T6ServerGame.BotProjectileLaunchVelocity(new(0f, 0f, 1f), 85f, boostDef, out _);
        rig.Check(!tooSteep, "straight-up throw (|pitch|=90) rejected when player_view_pitch_up=85");
        bool levelOk = T6ServerGame.BotProjectileLaunchVelocity(new(1f, 0f, 0f), 85f, boostDef, out Vector3 vel);
        rig.Check(levelOk && MathF.Abs(vel.X - 700f) < 1f && MathF.Abs(vel.Y) < 1e-3f && MathF.Abs(vel.Z - 170f) < 1e-2f,
            $"level throw combines iProjectileSpeed+Forward ({vel.X}) and Up+RelativeUp ({vel.Z})");

        // 4. Bot_ProjectileArcTrace (server 0056ff50): 3-segment sampling and 64-unit hit-point proximity.
        int traceCount = 0;
        bool clearArc = T6ServerGame.BotProjectileArcTraceCore(Vector3.Zero, new(400f, 0f, 400f), new(400f, 0f, 0f),
            1.0f, 800f, (_, _) => { ++traceCount; return new T6MissileTrace { Fraction = 1f }; });
        rig.Check(clearArc && traceCount == 3, $"clear 1.0s arc traces 3 segments (got {traceCount})");

        bool blockedFar = T6ServerGame.BotProjectileArcTraceCore(Vector3.Zero, new(400f, 0f, 400f), new(400f, 0f, 0f),
            1.0f, 800f, (_, _) => new T6MissileTrace { Fraction = 0.25f });
        rig.Check(!blockedFar, "obstruction far from target (>= 64 units) rejects arc");

        bool hitNearTarget = T6ServerGame.BotProjectileArcTraceCore(Vector3.Zero, new(400f, 0f, 400f), new(400f, 0f, 0f),
            1.0f, 800f, (a, b) =>
            {
                // Hit right near the target on the final segment.
                float dist = Vector3.Distance(b, new(400f, 0f, 0f));
                return new T6MissileTrace { Fraction = dist < 40f ? 0.95f : 1f };
            });
        rig.Check(hitNearTarget, "hit within 64 units of target is accepted");

        // 5. Bot_Think grenade throwback (server 0056db70 / source_part14.cpp:2622-2624).
        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint entity = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        const uint record = 0x7ff81000;
        game.mem.MapGlobal(record, 0x510, "bot throwback fixture");
        game.mem.Clear(record, 0x510);
        game.mem.U32(record) = entity;
        game.mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) = 1500;
        int savedTime = game.level_time;
        try
        {
            game.level_time = 2000;
            var cmd = new T6UserCmd { ButtonBits0 = 0x80100000u }; // attack + ADS set
            game.Bot_Think(record, client, cmd);
            rig.Check((cmd.ButtonBits0 & 0x20000u) != 0 && (cmd.ButtonBits0 & 0xc0100000u) == 0,
                $"throwback at level_time=2000 sets CmdFrag and clears attack/sprint/ADS (0x{cmd.ButtonBits0:x})");

            game.level_time = 2050;
            var cmdOffTick = new T6UserCmd { ButtonBits0 = 0 };
            game.Bot_Think(record, client, cmdOffTick);
            rig.Check((cmdOffTick.ButtonBits0 & 0x20000u) == 0,
                "throwback does not trigger when level_time is not a multiple of 1000");

            game.level_time = 3000;
            game.mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) = 0;
            var cmdNoGrenade = new T6UserCmd { ButtonBits0 = 0 };
            game.Bot_Think(record, client, cmdNoGrenade);
            rig.Check((cmdNoGrenade.ButtonBits0 & 0x20000u) == 0,
                "throwback does not trigger when throwBackGrenadeTimeLeft <= 0");
        }
        finally
        {
            game.level_time = savedTime;
        }
    }

    [HudSuite("botgrenade")]
    static void NavigationFacingInvalidationAndSightDefault(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint entity = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);

        // 1. BotSightTargetDefaultPoint: player uses G_GetPlayerBodyViewOrigin, non-player uses G_EntityCentroid.
        Func<uint, float[]>? savedBody = game.PlayerBodyViewOriginHook;
        uint prop = game.G_Spawn();
        try
        {
            game.PlayerBodyViewOriginHook = ps => [10f, 20f, 70f];
            Vector3 playerPoint = game.BotSightTargetDefaultPoint(entity);
            rig.Check(playerPoint == new Vector3(10f, 20f, 70f),
                $"player sight target default uses G_GetPlayerBodyViewOrigin ({playerPoint})");

            game.mem.F32(prop + GE.r_currentOrigin) = 100f;
            game.mem.F32(prop + GE.r_currentOrigin + 4) = 200f;
            game.mem.F32(prop + GE.r_currentOrigin + 8) = 50f;
            uint mins = prop + (uint)(GL.gentity_t.r + GL.entityShared_t.mins);
            uint maxs = prop + (uint)(GL.gentity_t.r + GL.entityShared_t.maxs);
            game.mem.F32(mins) = -10f; game.mem.F32(mins + 4) = -20f; game.mem.F32(mins + 8) = 0f;
            game.mem.F32(maxs) = 10f; game.mem.F32(maxs + 4) = 20f; game.mem.F32(maxs + 8) = 40f;
            Vector3 propPoint = game.BotSightTargetDefaultPoint(prop);
            rig.Check(Vector3.Distance(propPoint, new Vector3(100f, 200f, 70f)) < 1e-3f,
                $"non-player sight target default uses G_EntityCentroid ({propPoint})");
        }
        finally
        {
            game.PlayerBodyViewOriginHook = savedBody;
            if (game.mem.U8(prop + GE.r_inuse) != 0) game.G_FreeEntity(prop);
        }

        // 2. Bot_InvalidatePath (server 005739e0) and BotSelectNavigationFacingNode (bot_navigation.cpp:350-366).
        if (game.PathStaticNodeCount >= 2)
        {
            const uint record = 0x7ff82000;
            game.mem.MapGlobal(record, 0x510, "bot nav facing & invalidate fixture");
            game.mem.Clear(record, 0x510);
            game.mem.U32(record) = entity;
            XMemory zone = game.Database.Memory;
            uint node0 = T6ServerGame.PathNodeAt(game.PathNodes, 0);
            uint node1 = T6ServerGame.PathNodeAt(game.PathNodes, 1);
            uint savedSpawnflags = zone.U32(node1 + (uint)L.pathnode_constant_t.spawnflags);
            try
            {
                // Set up a 2-point path where negotiation start is index 1 (node1, mantle 0x800000) and end is index 0 (node0).
                game.mem.I32(record + 0xb8 + 24) = 0;
                game.mem.I32(record + 0xb8 + 28 + 24) = 1;
                game.mem.U16(record + 0x438) = 2; // wPathLen
                game.mem.U16(record + 0x43a) = 2; // wOrigPathLen
                game.mem.U16(record + 0x43e) = 1; // wNegotiationStartNode
                game.mem.U16(record + 0x440) = 1; // lookaheadNextNode
                zone.W32(node1 + (uint)L.pathnode_constant_t.spawnflags, (savedSpawnflags & ~0x2000000u) | 0x800000u);
                var (facingNode, negFlags) = game.BotSelectNavigationFacingNode(record);
                rig.Check(facingNode == node0 && negFlags == 0x800000u,
                    "mantle negotiation faces pts[wNegotiationStartNode - 1] directly with body-view flag 0x800000");

                // Verify Bot_InvalidatePath clears path when any owned node has a disconnected link.
                ushort totalLinks = zone.U16(node0 + (uint)L.pathnode_constant_t.totalLinkCount);
                uint links = zone.U32(node0 + (uint)L.pathnode_constant_t.Links);
                if (totalLinks > 0 && links != 0)
                {
                    uint discAddr = links + (uint)L.pathlink_s.disconnectCount;
                    byte savedDisc = zone.U8(discAddr);
                    try
                    {
                        zone.Span(discAddr, 1)[0] = 0;
                        game.Bot_InvalidatePath(record);
                        rig.Check(game.mem.I16(record + 0x438) == 2, "Bot_InvalidatePath keeps path when links are connected");

                        zone.Span(discAddr, 1)[0] = 1;
                        game.Bot_InvalidatePath(record);
                        rig.Check(game.mem.I16(record + 0x438) == 0, "Bot_InvalidatePath clears path when a node has a disconnected link");
                    }
                    finally
                    {
                        zone.Span(discAddr, 1)[0] = savedDisc;
                    }
                }
            }
            finally
            {
                zone.W32(node1 + (uint)L.pathnode_constant_t.spawnflags, savedSpawnflags);
            }
        }
    }
}
