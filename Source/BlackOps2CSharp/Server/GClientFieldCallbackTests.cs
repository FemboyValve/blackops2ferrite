using System.Text;

namespace T6.Game;

// ============================================================================
// hud suite "clientfieldcallbacks": the client field table's setters and getters (GClientFieldCallbacks.cs) against the t6mp
// sequences (0081ffe0 .. 00820fe0): the game-memory members they write, the values they push, the script errors they raise.
// ============================================================================

internal static class GClientFieldCallbackTests
{
    static int FieldOffset(string name) => 0x6000 | Array.FindIndex(GameFields.ClientFields, f => f.Name == name);

    [HudSuite("clientfieldcallbacks")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint client = T6GameMemory.Client(0);
        T6HudRig.EntityArg p0 = new(0);
        const uint Cs = 0x54f0, CsScoreScore = 0x55c8, Columns = 0x55dc;
        // The column types of the match: score 2, kills 3, deaths 4, assists 5, defends 6 (level + 0x2fdc).
        for (int i = 0; i < 5; ++i)
            g.LevelI32(0x2fdc + i * 4) = new[] { 2, 3, 4, 5, 6 }[i];
        g.LevelI32(GL.level_locals_t.maxclients) = 18;

        rig.CheckResult(rig.SetField(p0, FieldOffset("name"), "bob"), "error:player field name is read-only", "name is read-only");
        rig.CheckResult(rig.SetField(p0, FieldOffset("pers"), 1), "error:player field pers is read-only", "pers is read-only");

        // score: clamped to +-30000, then CalculateRanks.
        rig.CheckResult(rig.SetField(p0, FieldOffset("score"), 25), "none", "score = 25");
        rig.CheckEqual(g.mem.I32(client + CsScoreScore), 25, "score stored in clientState.score.score");
        rig.CheckResult(rig.SetField(p0, FieldOffset("score"), 99999), "none", "score = 99999");
        rig.CheckEqual(g.mem.I32(client + CsScoreScore), 30000, "score clamps to 30000");
        rig.CheckResult(rig.SetField(p0, FieldOffset("score"), -99999), "none", "score = -99999");
        rig.CheckEqual(g.mem.I32(client + CsScoreScore), -30000, "score clamps to -30000");
        rig.CheckResult(rig.GetField(p0, FieldOffset("score")), "int:-30000", "score getter (generic)");

        // kills: the stat member, the column showing type 3 (column 1), the clientState member.
        rig.CheckResult(rig.SetField(p0, FieldOffset("kills"), 7), "none", "kills = 7");
        rig.CheckEqual(g.mem.I32(client + 0x5620), 7, "kills stat member");
        rig.CheckEqual(g.mem.I32(client + Columns + 4), 7, "kills cached in scoreboard column 1");
        rig.CheckEqual(g.mem.I32(client + 0x55cc), 7, "kills in clientState.score.kills");
        rig.CheckResult(rig.SetField(p0, FieldOffset("deaths"), 2), "none", "deaths = 2");
        rig.CheckEqual(g.mem.I32(client + Columns + 8), 2, "deaths cached in column 2");
        rig.CheckEqual(g.mem.I32(client + 0x55d4), 2, "deaths in clientState.score.deaths");
        rig.CheckResult(rig.SetField(p0, FieldOffset("assists"), 4), "none", "assists = 4");
        rig.CheckEqual(g.mem.I32(client + 0x55d0), 4, "assists in clientState.score.assists");
        rig.CheckResult(rig.SetField(p0, FieldOffset("defends"), 3), "none", "defends = 3");
        rig.CheckEqual(g.mem.I32(client + 0x562c), 3, "defends stat member");
        rig.CheckEqual(g.mem.I32(client + Columns + 16), 3, "defends cached in column 4");
        rig.CheckResult(rig.SetField(p0, FieldOffset("plants"), 9), "none", "plants = 9 (no column)");
        rig.CheckEqual(g.mem.I32(client + 0x5630), 9, "plants stat member");
        rig.CheckResult(rig.SetField(p0, FieldOffset("headshots"), 5), "none", "headshots = 5");
        rig.CheckEqual(g.mem.I32(client + 0x55f8), 5, "headshots in clientState.score.headshots even without a column");
        g.LevelI32(0x2fdc + 12) = 0x11;
        rig.CheckResult(rig.SetField(p0, FieldOffset("x2score"), 95), "none", "x2score = 95");
        rig.CheckEqual(g.mem.I32(client + 0x5658), 95, "x2score stat member");
        rig.CheckEqual(g.mem.I32(client + Columns + 12), 9, "x2score column caches value / 10");

        // sessionstate
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionstate"), "dead"), "none", "sessionstate = dead");
        rig.CheckEqual(g.mem.I32(client + 0x5410), 1, "dead is 1");
        rig.CheckResult(rig.GetField(p0, FieldOffset("sessionstate")), "string:dead", "sessionstate getter");
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionstate"), "spectator"), "none", "sessionstate = spectator");
        rig.CheckEqual(g.mem.I32(client + 0x5410), 2, "spectator is 2");
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionstate"), "playing"), "none", "sessionstate = playing");
        rig.CheckEqual(g.mem.I32(client + 0x5410), 0, "playing is 0");
        g.mem.U32(client + 0xfc) = 0;
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionstate"), "intermission"), "none", "sessionstate = intermission");
        rig.CheckEqual(g.mem.I32(client + 0x5410), 3, "intermission is 3");
        rig.CheckEqual(g.mem.U32(client + 0xfc), 2u, "intermission toggles the teleport bit of ps.eFlags");
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionstate"), "bogus"),
            "error:'bogus' is an illegal sessionstate string. Must be playing, dead, spectator, or intermission.", "sessionstate = bogus");

        // spectator / killcam entities
        rig.CheckResult(rig.SetField(p0, FieldOffset("spectatorclient"), 4), "none", "spectatorclient = 4");
        rig.CheckEqual(g.mem.I32(client + 0x5414), 4, "spectatorclient");
        rig.CheckResult(rig.SetField(p0, FieldOffset("spectatorclient"), 18),
            "error:spectatorclient can only be set to -1, or a valid client number", "spectatorclient = 18");
        rig.CheckResult(rig.SetField(p0, FieldOffset("killcamentity"), 100), "none", "killcamentity = 100");
        rig.CheckEqual(g.mem.I32(client + 0x5418), 100, "killcamentity");
        rig.CheckResult(rig.SetField(p0, FieldOffset("killcamtargetentity"), -1), "none", "killcamtargetentity = -1");
        rig.CheckEqual(g.mem.I32(client + 0x541c), -1, "killcamtargetentity");
        rig.CheckResult(rig.SetField(p0, FieldOffset("killcamentity"), 0x400),
            "error:killcamentity can only be set to -1, or a valid entity number", "killcamentity out of range");
        g.mem.I32(client + 0x5680) = 6;
        rig.CheckResult(rig.GetField(p0, FieldOffset("currentspectatingclient")), "int:6", "currentspectatingclient getter");

        // maxhealth
        g.mem.I32(client + 0x238) = 150;
        rig.CheckResult(rig.SetField(p0, FieldOffset("maxhealth"), 120), "none", "maxhealth = 120");
        rig.CheckEqual(g.mem.I32(client + 0x54cc), 120, "sess.maxHealth");
        rig.CheckEqual(g.mem.I32(client + 0x238), 120, "health stat clamped to the maximum");
        rig.CheckEqual(g.mem.I32(T6GameMemory.Ent(0) + GE.health), 120, "entity health follows");
        rig.CheckEqual(g.mem.I32(client + 0x240), 120, "maxhealth stat");
        rig.CheckResult(rig.SetField(p0, FieldOffset("maxhealth"), -5), "none", "maxhealth = -5");
        rig.CheckEqual(g.mem.I32(client + 0x54cc), 1, "maxhealth is at least 1");

        // archivetime / psoffsettime
        rig.CheckResult(rig.SetField(p0, FieldOffset("archivetime"), 1.5f), "none", "archivetime = 1.5");
        rig.CheckEqual(g.mem.I32(client + 0x5420), 1500, "archivetime in milliseconds");
        rig.CheckResult(rig.GetField(p0, FieldOffset("archivetime")), "float:1.5000001", "archivetime getter (1500 * 0.001f in single precision)");
        rig.CheckResult(rig.SetField(p0, FieldOffset("psoffsettime"), 33), "none", "psoffsettime = 33");
        rig.CheckEqual(g.mem.I32(client + 0x5610), 33, "psoffsettime member");
        rig.CheckResult(rig.GetField(p0, FieldOffset("psoffsettime")), "int:1500", "psoffsettime's getter answers the archive time (retail wiring)");

        // team fields
        rig.CheckResult(rig.GetField(p0, FieldOffset("sessionteam")), "string:allies", "sessionteam getter (team 1)");
        rig.CheckResult(rig.GetField(new T6HudRig.EntityArg(1), FieldOffset("sessionteam")), "string:axis", "sessionteam getter (team 2)");
        g.svs_clients[0].userinfo = @"\name\Alice\team\axis";
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionteam"), "axis"), "none", "sessionteam = axis");
        rig.CheckEqual(g.mem.I32(client + Cs + 4), 2, "sessionteam axis is 2");
        rig.CheckResult(rig.GetField(p0, FieldOffset("sessionteam")), "string:axis", "sessionteam getter after the set");
        rig.CheckResult(rig.SetField(p0, FieldOffset("sessionteam"), "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", "sessionteam = bogus");
        rig.CheckResult(rig.SetField(p0, FieldOffset("ffateam"), "axis"), "none", "ffateam = axis");
        rig.CheckEqual(g.mem.I32(client + Cs + 8), 1, "ffateam axis is 1");
        rig.CheckResult(rig.GetField(p0, FieldOffset("ffateam")), "string:axis", "ffateam getter");
        rig.CheckResult(rig.SetField(p0, FieldOffset("ffateam"), "spectator"), "none", "ffateam = spectator");
        rig.CheckEqual(g.mem.I32(client + Cs + 8), 0, "ffateam spectator is 0");
        rig.CheckResult(rig.GetField(p0, FieldOffset("ffateam")), "string:none", "ffateam getter (none)");
        rig.CheckResult(rig.SetField(p0, FieldOffset("ffateam"), "team7"),
            "error:'team7' is an illegal ffateam string. Must be allies or axis.", "ffateam = team7");

        // icons: the precached tables
        rig.CheckResult(rig.CallFn(0x0084cd50, "status_a"), "none", "precachestatusicon(status_a)");
        rig.CheckResult(rig.CallFn(0x0084cd50, "status_b"), "none", "precachestatusicon(status_b)");
        rig.CheckResult(rig.SetField(p0, FieldOffset("statusicon"), "STATUS_B"), "none", "statusicon = STATUS_B");
        rig.CheckEqual(g.mem.I32(client + 0x55c0), 2, "statusicon slot is 1-based (case-insensitive)");
        rig.CheckResult(rig.GetField(p0, FieldOffset("statusicon")), "string:status_b", "statusicon getter");
        rig.CheckResult(rig.SetField(p0, FieldOffset("statusicon"), ""), "none", "statusicon = empty");
        rig.CheckEqual(g.mem.I32(client + 0x55c0), 0, "no status icon");
        rig.CheckResult(rig.GetField(p0, FieldOffset("statusicon")), "string:", "statusicon getter (empty)");
        rig.CheckResult(rig.SetField(p0, FieldOffset("statusicon"), "nope"), "error:Status icon 'nope' was not precached\n", "statusicon not precached");
        rig.CheckResult(rig.CallFn(0x0084ce00, "head_a"), "none", "precacheheadicon(head_a)");
        rig.CheckResult(rig.SetField(p0, FieldOffset("headicon"), "head_a"), "none", "headicon = head_a");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Ent(0) + 0xf4), (byte)1, "entityState.iHeadIcon");
        rig.CheckResult(rig.GetField(p0, FieldOffset("headicon")), "string:head_a", "headicon getter");
        rig.CheckResult(rig.SetField(p0, FieldOffset("headiconteam"), "allies"), "none", "headiconteam = allies");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Ent(0) + 0x7a), (byte)1, "entityState team byte");
        rig.CheckResult(rig.GetField(p0, FieldOffset("headiconteam")), "string:allies", "headiconteam getter");
        g.mem.U8(T6GameMemory.Ent(0) + 0x7a) = 0;
        rig.CheckResult(rig.GetField(p0, FieldOffset("headiconteam")), "string:none", "headiconteam getter (none)");

        // getters through callbacks
        g.mem.I32(client + 0xa4) = 0x3ff;
        rig.CheckResult(rig.GetField(p0, FieldOffset("groundentity")), "none", "groundentity with nothing under the player pushes nothing");
        g.mem.I32(client + 0xb0) = 0;
        rig.CheckResult(rig.GetField(p0, FieldOffset("groundsurfacetype")), "none", "groundsurfacetype with no ground type");
        g.mem.I32(client + 0xb0) = 5;
        rig.CheckResult(rig.GetField(p0, FieldOffset("groundsurfacetype")), "string:concrete", "groundsurfacetype 5");
        rig.CheckResult(rig.GetField(p0, FieldOffset("name")), "string:Alice", "name getter (set by sessionteam's ClientUserinfoChanged)");
        Encoding.Latin1.GetBytes("Bob\0\0").CopyTo(g.mem.Bytes(client + 0x5534, 32));
        rig.CheckResult(rig.GetField(p0, FieldOffset("name")), "string:Bob", "name getter");
        Encoding.Latin1.GetBytes("CLN").CopyTo(g.mem.Bytes(client + 0x54f0 + 176, 8));
        rig.CheckResult(rig.GetField(p0, FieldOffset("name")), "string:[CLN]Bob", "name getter with a clan abbreviation");

        // The rig is shared by the suites: leave the player as ConnectPlayer made it (playing, no scoreboard columns).
        g.mem.I32(client + 0x5410) = 0;
        for (int i = 0; i < 5; ++i)
            g.LevelI32(0x2fdc + i * 4) = 0;
    }
}
