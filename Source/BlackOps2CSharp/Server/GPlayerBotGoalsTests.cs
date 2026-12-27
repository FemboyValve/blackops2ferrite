using T6.Content.Loader;

namespace T6.Game;

internal static class GPlayerBotGoalsTests
{
    [HudSuite("botgoals")]
    static void Goals(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();                                                  // slot 0 is flagged a test client and level.bots rebound below
        rig.ConnectPlayer(0, 1);
        "Alice\0"u8.CopyTo(g.mem.Bytes(T6GameMemory.Client(0) + GC.sess_cs + GL.clientState_s.name, 32));
        var player = new T6HudRig.EntityArg(0);
        rig.CheckResult(rig.CallMethod(0x00823430, player, "route"),
            "error:Illegal call to CancelGoal(). Player 'Alice' is not a bot.", "human cancelgoal guard");
        const uint Record = 0x7ff70000, Zone = 0x7fa00000, Nodes = Zone + 0x100;
        g.mem.MapGlobal(Record, 0x510, "bot goal fixture");
        g.LevelU32(GL.level_locals_t.bots) = Record;
        g.svs_clients[0].bIsTestClient = true;
        g.mem.U32(Record) = T6GameMemory.Ent(0);
        g.LevelI32(GL.level_locals_t.time) = 5000;
        // Retail scripts own notify-string references in their constant table; native bot goals retain the raw IDs.
        // The rig otherwise releases each temporary parameter string immediately after its builtin call.
        uint routeName = rig.Inst.sl.SL_GetString("route\0"u8, 0, 0xe);
        uint nodeName = rig.Inst.sl.SL_GetString("nodegoal\0"u8, 0, 0xe);
        rig.CheckResult(rig.CallMethod(0x008232f0, player, new T6HudRig.VectorArg(10, 20, 30), 5f, 2, "route"),
            "int:1", "add vector goal through VM");
        rig.CheckResult(rig.CallMethod(0x008235b0, player, "route"), "int:1", "hasgoal through VM");
        rig.CheckResult(rig.CallMethod(0x00823670, player, "route"), "vector:(10, 20, 30)", "getgoal through VM");
        uint entity = T6GameMemory.Ent(0);
        g.mem.F32(entity + GE.r_currentOrigin) = 10;
        g.mem.F32(entity + GE.r_currentOrigin + 4) = 20;
        g.mem.F32(entity + GE.r_currentOrigin + 8) = 30;
        rig.CheckResult(rig.CallMethod(0x008234e0, player), "int:1", "at current goal through VM");
        g.mem.F32(entity + GE.r_currentOrigin) = 15;
        rig.CheckResult(rig.CallMethod(0x008234e0, player, "route"), "int:0", "exact radius is outside");
        g.Database.Memory.Map(Zone, 0x1000, "bot path ownership fixture");
        g.TestGameWorldMpHeader = Zone;
        XMemory m = g.Database.Memory;
        try
        {
            m.W32(Zone + (uint)L.GameWorldMp.path + (uint)L.PathData.nodes, Nodes);
            m.W32(Zone + (uint)L.GameWorldMp.path + (uint)L.PathData.nodeCount, 3);
            g.mem.I32(T6GameMemory.Client(0) + GC.sess_cs + GL.clientState_s.team) = 1;
            g.mem.U16(Record + 0x438) = 2;
            g.mem.I32(Record + 0xb8 + 0x18) = 0;
            g.mem.I32(Record + 0xb8 + 0x1c + 0x18) = 1;
            g.mem.U16(Record + 0x43e) = 1;
            m.W32(Nodes + 0x4c, 0x52);
            m.W32(Nodes + 0x90 + 0x4c, 0x73);
            BitConverter.TryWriteBytes(m.Span(Nodes + 0x90 + 0x6e, 2), (short)4);
            rig.CheckResult(rig.CallMethod(0x00823430, player, "route"), "none", "cancel current goal releases route");
            rig.CheckEqual(m.U32(Nodes + 0x4c), 0x51u, "team one reference decremented; team two preserved");
            rig.CheckEqual(m.U32(Nodes + 0x90 + 0x4c), 0x72u, "second path node reference decremented");
            rig.CheckEqual(m.I16(Nodes + 0x90 + 0x6e), (short)3, "negotiation user count released");
            rig.CheckEqual(g.mem.I32(Record + 0x438), 0, "path count and original count cleared");
            rig.CheckEqual(g.mem.U16(Record + 0x43e), (ushort)0, "negotiation path index cleared");
            rig.CheckEqual(g.mem.U16(Record + 0x442), (ushort)0xffff, "lookahead next node reset");
            rig.CheckEqual(g.mem.I32(Record + 0x490), 5000, "path clear time recorded");
            rig.CheckResult(rig.CallMethod(0x008235b0, player, "route"), "int:0", "cancelled goal absent");
            rig.CheckResult(rig.CallMethod(0x00823670, player, "route"), "undefined", "get cancelled goal undefined");
            // Native node argument uses class 2 and snapshots the node's position when adding.
            for (int a = 0; a < 3; ++a) BitConverter.TryWriteBytes(m.Span(Nodes + 0x18 + (uint)(a * 4), 4), (float)(a + 7));
            rig.CheckResult(rig.CallMethod(0x008232f0, player, new T6HudRig.EntityArg(0, 2), 10f, 3, "nodegoal"), "int:1", "add node goal");
            rig.CheckResult(rig.CallMethod(0x00823670, player, "nodegoal"), "vector:(7, 8, 9)", "node goal origin");
            rig.CheckEqual(g.mem.U32(Record + 4 + 0xc), Nodes, "native goal node pointer retained");
            rig.CheckResult(rig.CallMethod(0x008232f0, player, player, 10f, 3, "invalid"), "error:not a pathnode", "reject entity as node");
        }
        finally
        {
            g.TestGameWorldMpHeader = null;
            m.Unmap(Zone);
            rig.Inst.sl.SL_RemoveRefToString((ushort)routeName);
            rig.Inst.sl.SL_RemoveRefToString((ushort)nodeName);
        }
    }

    [HudSuite("botlifecycle")]
    static void Lifecycle(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();
        const uint Size = 0x510, Flags = 0x50c, Stance = 0x4e0, UseUntil = 0x4e4, PathLen = 0x438, Lookahead = 0x442;
        // G_InitGame binds level.bots to the retail static; G_InitBots (0058ea70) clears all 18 records and Path_Clear sets lookahead 0xffff.
        g.LevelU32(GL.level_locals_t.bots) = T6GameMemory.BotsAddress;
        g.LevelI32(GL.level_locals_t.time) = 5000;
        for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
            g.mem.U32(T6GameMemory.BotsAddress + (uint)i * Size + 0x100) = 0xdeadbeef;
        g.G_InitBots();
        for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
        {
            uint record = T6GameMemory.BotsAddress + (uint)i * Size;
            rig.CheckEqual(g.mem.U32(record), 0u, $"init clears ent {i}");
            rig.CheckEqual(g.mem.U32(record + 0x100), 0u, $"init clears the body {i}");
            rig.CheckEqual(g.mem.U16(record + Lookahead), (ushort)0xffff, $"init lookahead {i}");
            rig.CheckEqual(g.mem.I32(record + PathLen), 0, $"init pathlen {i}");
        }

        // SV_BotNameRandom (004ca090): after the first draw the names run in table order and wrap after the 56th.
        rig.CheckEqual(T6ServerGame.BotNames.Length, 56, "the image botNames table has 56 entries");
        // 004ca0b3 increments the prior index before indexing botNames.
        g.botNameIndex = 53;
        rig.CheckEqual(g.SV_BotNameRandom(), "RFord", "name 54 is read from the table, not drawn");
        rig.CheckEqual(g.SV_BotNameRandom(), "Larry", "the next name follows");
        rig.CheckEqual(g.SV_BotNameRandom(), "DVonderhaar", "the index wraps to 0 after 55");

        // G_BotThink (0040eac0) translates the record virtual buttons into the command; slot 1 is a test client.
        rig.ConnectPlayer(1, 1);
        g.svs_clients[1].bIsTestClient = true;
        var bot = new T6HudRig.EntityArg(1);
        uint rec = T6GameMemory.BotsAddress + Size;
        uint client = T6GameMemory.Client(1);
        void Last(int serverTime) => g.svs_clients[1].lastCmd = new T6UserCmd { ServerTime = serverTime, AnglesPitch = 100, AnglesYaw = 200, ButtonBits0 = 0xffffffff, ButtonBits1 = 0xffffffff, Forwardmove = 50 };

        Last(1000);
        T6UserCmd cmd = g.G_BotThink(1);
        rig.CheckEqual(g.mem.U32(rec), T6GameMemory.Ent(1), "G_BotThink binds the record entity");
        rig.CheckEqual(cmd.ServerTime, 5000, "the command is stamped with level.time");
        rig.CheckEqual(cmd.ButtonBits0, 0u, "no virtual button and standing: no button bits (0xff37ffff mask)");
        rig.CheckEqual(cmd.ButtonBits1, 0u, "word 1 starts clear");
        rig.CheckEqual((int)cmd.Forwardmove, 0, "moves start at zero");
        rig.CheckEqual(cmd.MeleeChargeEnt, 0x3ff, "meleeChargeEnt starts at 0x3ff");
        rig.CheckEqual(cmd.AnglesPitch, 100, "the last command angles carry over (no Bot_Think yet)");
        rig.CheckEqual(cmd.AnglesYaw, 200, "yaw carries over");

        rig.CheckResult(rig.CallMethod(0x00824130, bot, 1), "none", "pressads(1)");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "crouch"), "none", "setstance(crouch)");
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0x100000u | 0x400000u, "ADS held (bit 20) and crouch stance (bit 22)");
        rig.CheckEqual(g.mem.U16(rec + Flags) & 1, 1, "ADS stays held across thinks");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "prone"), "none", "setstance(prone)");
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0x100000u | 0x800000u, "prone stance sets bit 23 and clears bit 22");

        rig.CheckResult(rig.CallMethod(0x00823e00, bot), "none", "pressattackbutton()");
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0 & 0xc0000000u, 0x80000000u, "the attack press sets bit 31 and clears bit 30");
        rig.CheckEqual(g.mem.U16(rec + Flags) & 0x1000, 0, "the press is consumed");
        rig.CheckResult(rig.CallMethod(0x00823e00, bot, 1), "none", "pressattackbutton(1)");
        cmd = g.G_BotThink(1);
        rig.CheckEqual((cmd.ButtonBits0 & 0x20000u) != 0, true, "attack mode 1 presses frag (0x20000)");
        rig.CheckResult(rig.CallMethod(0x00823e00, bot, 2), "none", "pressattackbutton(2)");
        cmd = g.G_BotThink(1);
        rig.CheckEqual((cmd.ButtonBits0 & 0x10000u) != 0, true, "attack mode 2 presses the secondary offhand (0x10000)");
        rig.CheckResult(rig.CallMethod(0x00824080, bot), "none", "pressmelee()");
        cmd = g.G_BotThink(1);
        rig.CheckEqual((cmd.ButtonBits0 & 0x20000000u) != 0, true, "melee press sets bit 29 outside the excluded weapon states");
        rig.CheckEqual(g.mem.U16(rec + Flags) & 4, 0, "the melee press is consumed");

        rig.CheckResult(rig.CallMethod(0x00823ef0, bot), "none", "pressdtpbutton()");
        cmd = g.G_BotThink(1);
        rig.CheckEqual((cmd.ButtonBits0 & 0x200000u) != 0, true, "dive press while standing jumps (0x200000)");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0x8000;
        rig.CheckResult(rig.CallMethod(0x00823ef0, bot), "none", "pressdtpbutton() again");
        cmd = g.G_BotThink(1);
        rig.CheckEqual((cmd.ButtonBits1 & 0x80000u) != 0, true, "dive press while diving sets word-1 bit 19");
        rig.CheckEqual((cmd.ButtonBits0 & 0x800000u) != 0, true, "dive press keeps prone");
        g.mem.U32(client + GL.playerState_s.pm_flags) = 0;

        // The use press: the command carries only the use bit until the end time passes, then the timer clears.
        g.mem.U16(rec + Flags) = 0;
        g.mem.I32(rec + Stance) = 0;
        rig.CheckResult(rig.CallMethod(0x00823750, bot, 0.5f), "none", "pressusebutton(0.5)");
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0x4000000u, "a held use press leaves only the use bit");
        rig.CheckEqual(g.mem.I32(rec + UseUntil), 5500, "the use timer runs until level.time + 500");
        g.LevelI32(GL.level_locals_t.time) = 5500;
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0x4000000u, "the use bit is sent on the frame the timer lapses");
        rig.CheckEqual(g.mem.I32(rec + UseUntil), 0, "the use timer clears at its end time");

        // A frozen client sends no movement.
        g.mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.flags)) = 4;
        cmd = g.G_BotThink(1);
        rig.CheckEqual((int)cmd.Forwardmove, 0, "frozen controls: no forward move");
        rig.CheckEqual(cmd.AnglesPitch, 100, "frozen controls: the last angles");
        g.mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.flags)) = 0;

        // A first-frame bot (lastUsercmd.serverTime < 1) is cleared before its buttons are read; the entity pointer stays.
        rig.CheckResult(rig.CallMethod(0x00824130, bot, 1), "none", "pressads(1) before the first frame");
        Last(0);
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0u, "a first-frame bot pressed buttons are cleared");
        rig.CheckEqual(g.mem.U32(rec), T6GameMemory.Ent(1), "Bot_Clear keeps the entity");

        // A dead bot sends its pending use press once, then its record is cleared down to the entity (Bot_ClearPath, memset).
        Last(1000);
        rig.CheckResult(rig.CallMethod(0x00823750, bot, 1.0f), "none", "pressusebutton(1)");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "crouch"), "none", "setstance(crouch) before death");
        g.mem.I32(T6GameMemory.Ent(1) + GE.health) = 0;
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0x4000000u, "a dead bot sends its pending use press");
        rig.CheckEqual(g.mem.I32(rec + Stance), 0, "death clears the stance");
        rig.CheckEqual(g.mem.I32(rec + UseUntil), 0, "death clears the use timer");
        rig.CheckEqual(g.mem.U32(rec), T6GameMemory.Ent(1), "death keeps the entity");
        g.mem.I32(T6GameMemory.Ent(1) + GE.health) = 100;

        // A spectator bot and an archived (killcam) bot clear the same way.
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "prone"), "none", "setstance(prone) before spectating");
        g.mem.I32(client + GCH.ClientStateTeam) = 9;
        cmd = g.G_BotThink(1);
        rig.CheckEqual(g.mem.I32(rec + Stance), 0, "a spectator bot record is cleared");
        g.mem.I32(client + GCH.ClientStateTeam) = 1;
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "prone"), "none", "setstance(prone) before archive");
        g.mem.I32(client + (uint)GC.sess_archiveTime) = 1;
        cmd = g.G_BotThink(1);
        rig.CheckEqual(g.mem.I32(rec + Stance), 0, "an archived bot record is cleared");
        g.mem.I32(client + (uint)GC.sess_archiveTime) = 0;

        // Host migration returns before any button translation.
        rig.CheckResult(rig.CallMethod(0x00824130, bot, 1), "none", "pressads(1) before migration");
        g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) = 1;
        cmd = g.G_BotThink(1);
        rig.CheckEqual(cmd.ButtonBits0, 0u, "host migration: no buttons");
        g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) = 0;

        // G_BotDisconnect (00521d00) zeroes the slot record, keeping the entity; a human slot has no record (loud trap).
        rig.CheckResult(rig.CallMethod(0x0084b7a0, bot, "crouch"), "none", "setstance(crouch) before disconnect");
        g.G_BotDisconnect(1);
        rig.CheckEqual(g.mem.I32(rec + Stance), 0, "disconnect clears the stance");
        rig.CheckEqual(g.mem.U32(rec), T6GameMemory.Ent(1), "disconnect keeps the entity");
        g.svs_clients[1].bIsTestClient = false;
        bool trapped = false;
        try { g.G_BotDisconnect(1); }
        catch (T6GameTrap) { trapped = true; }
        rig.CheckEqual(trapped, true, "a human slot is not a bot record");
    }
}
