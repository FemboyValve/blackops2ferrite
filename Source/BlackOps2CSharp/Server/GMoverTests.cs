using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// hud suite "mover-carry" (BlackOps2CSharpTests hud <install> <map> mover-carry): the carrying movers of Z-06 -- the
// mover_info pose history (get_position t6zm 004fd430 / t6mp 005d0350), sv_update_mover_info (t6mp 00531a00) through
// G_RunMover / G_MoverTeam_New, sv_movers, G_MoverPush / G_PushEntity carrying an item, AdjustMovers / RestoreMovers, and a
// player attached to a moving platform: Pmove's BG_AdjustPositionForMover over the server world and ClientThink's entity
// adjustment (t6mp 0044007d).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TEST SEAM: G_RunMover (one server frame of a mover).</summary>
    internal void TestRunMover(uint ent) => G_RunMover(ent);
    /// <summary>TEST SEAM: ClientThink_real's adjustment of a player entity on a mover.</summary>
    internal void TestAdjustPlayerEntityForMover(uint ent, uint client) => G_AdjustPlayerEntityForMover(ent, client);
}

internal static class GMoverTests
{
    static Vector3 Vec(T6ServerGame g, uint a) => new(g.mem.F32(a), g.mem.F32(a + 4), g.mem.F32(a + 8));
    static void SetVec(T6ServerGame g, uint a, Vector3 v) { g.mem.F32(a) = v.X; g.mem.F32(a + 4) = v.Y; g.mem.F32(a + 8) = v.Z; }

    [HudSuite("vehicle-riding-default")]
    static void VehicleRidingDefault(T6HudRig rig)
    {
        int originalMode = rig.ClientEngine.sessionModeState;
        try
        {
            foreach (var (mode, enabled) in new[] { (0x02, false), (0x10, true), (0x12, true) })
            {
                rig.ClientEngine.sessionModeState = mode;
                var registry = new Dvars();
                rig.RegisterBgDvarsOnCurrentHost(registry);
                var riding = registry.Dvar_FindVar("vehicle_riding"u8);
                rig.Check(riding is { Type: DvarType.Bool } && riding.Current.Enabled == enabled && riding.Reset.Enabled == enabled,
                    $"vehicle_riding defaults to {enabled} in session mode 0x{mode:x}");
            }
        }
        finally
        {
            rig.ClientEngine.sessionModeState = originalMode;
        }
    }

    /// <summary>A carrying script model (eType 6, no model) moving along a linear-stop trajectory (pos) and, when
    /// <paramref name="yawSpeed"/> is not zero, turning about z (apos), from <paramref name="time"/> for 10 s.</summary>
    static uint Platform(T6ServerGame g, Vector3 at, Vector3 velocity, float yawSpeed, int time)
    {
        uint ent = g.G_Spawn();
        g.mem.I16(ent + GE.s_eType) = 6;
        SetVec(g, ent + GE.r_currentOrigin, at);
        for (uint i = 0; i < 12; i += 4)
        {
            g.mem.F32(ent + GE.r_mins + i) = -64;
            g.mem.F32(ent + GE.r_maxs + i) = 64;
        }
        g.mem.F32(ent + GE.r_mins + 8) = -8;
        g.mem.F32(ent + GE.r_maxs + 8) = 8;
        g.mem.I32(ent + GE.r_contents) = 1;
        g.mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x80000000;                  // setmovingplatformenabled(1)
        uint pos = ent + GE.s_pos;
        g.mem.U8(pos) = 4;                                                                       // TR_LINEAR_STOP
        g.mem.I32(pos + 4) = time;
        g.mem.I32(pos + 8) = 10000;
        SetVec(g, pos + 0xc, at);
        SetVec(g, pos + 0x18, velocity);
        if (yawSpeed != 0)
        {
            uint apos = ent + GE.s_apos;
            g.mem.U8(apos) = 4;
            g.mem.I32(apos + 4) = time;
            g.mem.I32(apos + 8) = 10000;
            SetVec(g, apos + 0x18, new Vector3(0, yawSpeed, 0));
        }
        g.TestLinkEntity(ent);
        return ent;
    }

    [HudSuite("mover-carry")]
    static void MoverCarry(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-65536, -65536, -65536], [65536, 65536, 65536]);
        g.SvMoverInfoLevelInit();
        g.SvMoversReset();

        // ---- mover_info_t: init / add_record / get_position ----
        var mi = new T6ServerGame.MoverInfo();
        mi.Init([0, 0, 0], [0, 350, 0], 1000);
        mi.AddRecord([10, 0, 0], [0, 10, 0], 1100);
        mi.AddRecord([30, 0, 0], [0, 20, 0], 1200);
        mi.AddRecord([31, 0, 0], [0, 21, 0], 1200);                                              // same time: overwrites
        mi.AddRecord([99, 0, 0], [0, 99, 0], 1150);                                              // earlier: dropped
        Span<float> o = stackalloc float[3], a = stackalloc float[3];
        mi.GetPosition(1050, o, a);
        rig.Check(o[0] == 5f && MathF.Abs(a[1] - 360f) < 0.001f, $"get_position halfway between the first two records: x 5, yaw 350 -> 10 lerps the short way to 360 ({o[0]}, {a[1]})");
        mi.GetPosition(1150, o, a);
        rig.Check(o[0] == 20.5f && MathF.Abs(a[1] - 15.5f) < 0.001f, $"get_position halfway to the overwritten record ({o[0]}, {a[1]})");
        mi.GetPosition(5000, o, a);
        rig.Check(o[0] == 31f && a[1] == 21f, "get_position after the last record: the last record");
        mi.GetPosition(900, o, a);
        rig.Check(o[0] == 0f && a[1] == 350f, "get_position before the oldest record: the oldest (the init copies)");
        rig.CheckEqual(mi.LastRecord, 2, "add_record advanced twice, the same time and the earlier time did not");
        for (int i = 0; i < 40; ++i)
            mi.AddRecord([i, 0, 0], [0, 0, 0], 2000 + i);
        rig.CheckEqual(mi.LastRecord, (2 + 40) % 32, "the ring of 32 records wraps");
        mi.GetPosition(2000, o, a);
        rig.CheckEqual(o[0], 8f, "after the wrap the oldest record is the ninth of the forty");

        // ---- a carrying platform run by G_RunMover, an item standing on it ----
        const int T0 = 10000;
        var start = new Vector3(1000, 2000, 3000);
        var velocity = new Vector3(100, -50, 20);
        uint platform = Platform(g, start, velocity, 0, T0);
        int number = g.mem.I32(platform + GE.s_number);
        uint item = g.G_Spawn();
        g.mem.I16(item + GE.s_eType) = 3;
        SetVec(g, item + GE.r_currentOrigin, start + new Vector3(10, 5, 12));
        SetVec(g, item + GE.s_pos + 0xc, start + new Vector3(10, 5, 12));
        for (uint i = 0; i < 12; i += 4) { g.mem.F32(item + GE.r_mins + i) = -4; g.mem.F32(item + GE.r_maxs + i) = 4; }
        g.mem.I32(item + GE.r_contents) = 0x2000000;
        g.mem.I16(item + GE.s_groundEntityNum) = (short)number;
        g.TestLinkEntity(item);

        int time = T0;
        Vector3 previousMover = start;
        bool carried = true, followed = true;
        for (int frame = 1; frame <= 6; ++frame)
        {
            g.SvMoversReset();
            time += 50;
            g.level_time = time;
            Vector3 itemBefore = Vec(g, item + GE.r_currentOrigin);
            g.TestRunMover(platform);
            Vector3 mover = Vec(g, platform + GE.r_currentOrigin);
            Vector3 expectedMover = start + velocity * ((time - T0) * 0.001f);
            followed &= Vector3.Distance(mover, expectedMover) < 0.01f;
            // G_PushEntity with an unrotated mover: v' = last + (v - prev), each component one SSE step (the first frame's
            // records are all the init copy: prev == last).
            Vector3 prev = frame == 1 ? mover : previousMover;
            Vector3 expectedItem = new(mover.X + (itemBefore.X - prev.X), mover.Y + (itemBefore.Y - prev.Y), mover.Z + (itemBefore.Z - prev.Z));
            carried &= Vec(g, item + GE.r_currentOrigin) == expectedItem && Vec(g, item + GE.s_pos + 0xc) == expectedItem;
            previousMover = mover;
        }
        rig.Check(followed, "the carrying platform follows its trajectory (the pose G_MoverPush takes from the record at level.time)");
        rig.Check(carried, "the item standing on the platform is carried by the motion between the last two records");
        rig.CheckEqual(g.SvMoversCount, 1, "G_RunMover listed the carrying platform in sv_movers");
        rig.Check(g.SvGetMoverInfo(platform) != null && g.SvGetMoverInfo(item) == null, "sv_update_mover_info: a record for the carrying mover only");

        // ---- AdjustMovers / RestoreMovers ----
        Vector3 now = Vec(g, platform + GE.r_currentOrigin);
        g.AdjustMovers(time - 100, link: false);
        Vector3 rewound = Vec(g, platform + GE.r_currentOrigin);
        rig.Check(Vector3.Distance(rewound, start + velocity * ((time - 100 - T0) * 0.001f)) < 0.01f, $"AdjustMovers rewinds the platform to the command time ({rewound})");
        g.RestoreMovers(link: false);
        rig.Check(Vec(g, platform + GE.r_currentOrigin) == now, "RestoreMovers puts the platform back");

        // ---- a player attached to the platform ----
        rig.ConnectPlayer(0, 1);
        uint client = T6GameMemory.Client(0);
        uint playerEnt = T6GameMemory.Ent(0);
        var world = new ServerPmoveWorld(g);
        var pm = new T6Pmove();
        pm.Ps.MoverEntityNum = number;
        pm.Ps.CommandTime = time - 100;
        pm.Cmd.ServerTime = time;
        var feet = now + new Vector3(-20, 30, 8);
        var origin = feet;
        var view = new Vector3(10, 45, 0);
        world.AdjustPositionForMover(pm, ref origin, ref view);
        Vector3 from = start + velocity * ((time - 100 - T0) * 0.001f);
        Vector3 moved = origin - feet;
        rig.Check(Vector3.Distance(moved, now - from) < 0.01f, $"Pmove's BG_AdjustPositionForMover carries the player by the platform's motion over the command ({moved} vs {now - from})");
        rig.Check(MathF.Abs(view.X - 10) < 0.01f && MathF.Abs(view.Y - 45) < 0.01f && MathF.Abs(view.Z) < 0.01f, $"an unrotated platform leaves the view ({view})");

        g.mem.I32(client + GL.playerState_s.moverEntityNum) = number;
        g.mem.I32(client + GL.playerState_s.commandTime) = time - 100;
        SetVec(g, playerEnt + GE.s_pos + 0xc, new Vector3(1000.25f, 2000.75f, 3000.3f));
        SetVec(g, playerEnt + GE.s_apos + 0xc, new Vector3(0, 90.4f, 0));
        g.TestAdjustPlayerEntityForMover(playerEnt, client);
        Vector3 entPos = Vec(g, playerEnt + GE.s_pos + 0xc);
        Vector3 rawPos = new Vector3(1000.25f, 2000.75f, 3000.3f) + (now - from);
        rig.Check(entPos == new Vector3(MathF.Round(rawPos.X, MidpointRounding.AwayFromZero), MathF.Round(rawPos.Y, MidpointRounding.AwayFromZero), MathF.Round(rawPos.Z, MidpointRounding.AwayFromZero)),
            $"ClientThink carries the player entity and snaps it to integers ({entPos}, raw {rawPos})");
        rig.CheckEqual(g.mem.F32(playerEnt + GE.s_apos + 0xc + 4), 90f, "and snaps its angles");

        // ---- a turning platform: the player and the view turn with it ----
        g.SvMoverInfoLevelInit();
        var center = new Vector3(-3000, 500, 2000);
        uint turner = Platform(g, center, Vector3.Zero, 90f, T0);
        int turnerNumber = g.mem.I32(turner + GE.s_number);
        for (int t = T0; t <= T0 + 1000; t += 50)
        {
            g.SvMoversReset();
            g.level_time = t;
            g.TestRunMover(turner);
        }
        pm.Ps.MoverEntityNum = turnerNumber;
        pm.Ps.CommandTime = T0;
        pm.Cmd.ServerTime = T0 + 1000;
        origin = center + new Vector3(100, 0, 30);
        view = new Vector3(0, 0, 0);
        world.AdjustPositionForMover(pm, ref origin, ref view);
        rig.Check(Vector3.Distance(origin, center + new Vector3(0, 100, 30)) < 0.01f, $"a quarter turn of the platform carries the player around its centre ({origin - center})");
        rig.Check(MathF.Abs(view.Y - 90f) < 0.01f && MathF.Abs(view.X) < 0.01f, $"and turns the view by the platform's yaw ({view})");

        // ---- the entity carried without a record: the world frame (from == to) is a no-op up to rounding ----
        uint still = g.G_Spawn();
        SetVec(g, still + GE.s_pos + 0xc, new Vector3(5, 6, 7));
        pm.Ps.MoverEntityNum = g.mem.I32(still + GE.s_number);
        origin = new Vector3(15, 16, 17);
        view = new Vector3(0, 30, 0);
        world.AdjustPositionForMover(pm, ref origin, ref view);
        rig.Check(origin == new Vector3(15, 16, 17) && MathF.Abs(view.Y - 30) < 0.001f, $"a non-mover ground entity carries nothing ({origin}, {view})");
    }
}
