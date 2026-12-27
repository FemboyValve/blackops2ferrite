using System.Numerics;
using System.Reflection;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "soundfx": the sound, rumble, FX, camera and screen-effect builtins (GSoundBuiltins.cs, GScreenEffects.cs, GFxBuiltins.cs)
// against the t6mp sequences their banners name. Expected values are derived by hand from the disassembly (the event numbers from the
// recovered entity_event_t, the alias hashes from SND_HashName); the unicorn oracle (soundfx_oracle.py) replays the arithmetic-only handlers.
// ============================================================================

internal static class GSoundFxTests
{
    static T6HudRig.EntityArg Ent(int n) => new(n);

    static void MakeEntity(T6ServerGame g, int n)
    {
        uint e = T6GameMemory.Ent(n);
        g.mem.U8(e + GE.r_inuse) = 1;
        g.mem.I32(e + GE.s_number) = n;
        if (n >= g.level_num_entities)
            g.level_num_entities = n + 1;
    }

    static uint Hash(string alias) => T6SndHash.SND_HashName(Encoding.Latin1.GetBytes(alias));

    static string[] Commands(T6ServerGame g, int client) => [.. g.svs_clients[client].reliableCommands];

    static void Clear(T6ServerGame g)
    {
        foreach (var c in g.svs_clients)
            c.reliableCommands.Clear();
    }

    static int FindConfigstring(T6ServerGame g, string text, int baseIndex, int count)
    {
        for (int i = 1; i < count; ++i)
            if (g.SV_GetConfigstring(baseIndex + i) == text)
                return i;
        return 0;
    }

    static float DvarFloat(T6ServerGame g, string name) => T6.Content.LuiCod.Dvars.Dvar_GetFloat(g.Dvars.Dvar_FindVar(name));

    static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;

    /// <summary>The temp entity a call created (the entity after the previous top).</summary>
    static uint NewEntity(T6ServerGame g, int before) => T6GameMemory.Ent(before);

    [HudSuite("soundfx")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 9);
        uint client0 = T6GameMemory.Client(0), client2 = T6GameMemory.Client(2);
        MakeEntity(g, 21);
        MakeEntity(g, 22);
        uint e21 = T6GameMemory.Ent(21);
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(g, null);
        // The dvars G_InitGame registers (BG_RegisterServerDvars; the rig boots without them), as the generated registrations spell them.
        if (g.Dvars.Dvar_FindVar("g_broadcastLocalSound") is null)
        {
            g.Dvars.Dvar_RegisterBool("g_broadcastLocalSound"u8, true, 0x20000, "");
            g.Dvars.Dvar_RegisterColorPacked("g_fogColorReadOnly"u8, 0xff0000ffu, 0x10c0, "");
            g.Dvars.Dvar_RegisterFloat("g_fogStartDistReadOnly"u8, 0.0f, 0.0f, float.MaxValue, 0x10c0, "");
            g.Dvars.Dvar_RegisterFloat("g_fogHalfDistReadOnly"u8, 0.1f, 0.0f, float.MaxValue, 0x10c0, "");
        }
        g.mem.F32(e21 + GE.r_currentOrigin) = 100.7f; g.mem.F32(e21 + GE.r_currentOrigin + 4) = 200.2f; g.mem.F32(e21 + GE.r_currentOrigin + 8) = 300.9f;

        // ---- playsound / G_Sound (00849e50, 004057e0): an EV_SOUND_ALIAS event entity at the truncated origin, broadcast ----
        int before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849e50, Ent(21), "weap_fire"), "none", "playsound");
        uint temp = NewEntity(g, before);
        rig.CheckEqual(g.level_num_entities, before + 1, "playsound spawns one event entity");
        rig.CheckEqual(g.mem.U16(temp + GE.s_eType), (ushort)(T6Event.EV_SOUND_ALIAS + 0x15), "ET_EVENTS + EV_SOUND_ALIAS");
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.loopSoundId), Hash("weap_fire"), "the alias hash");
        rig.CheckEqual(g.mem.U16(temp + GL.entityState_s.otherEntityNum), (ushort)21, "otherEntityNum is the entity");
        rig.CheckEqual(g.mem.U8(temp + GE.r_svFlags) & 8, 8, "SVF_BROADCAST");
        rig.CheckEqual(g.mem.I32(temp + GL.entityState_s.un3), 0, "no tag");
        rig.CheckEqual((g.mem.F32(temp + GE.r_currentOrigin), g.mem.F32(temp + GE.r_currentOrigin + 4), g.mem.F32(temp + GE.r_currentOrigin + 8)),
            (100f, 200f, 300f), "the origin truncated to whole units");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849e50, Ent(21), ""), "none", "playsound with an empty alias");
        rig.CheckEqual(g.level_num_entities, before, "an empty alias (hash 0) plays nothing");
        rig.CheckResult(rig.CallMethod(0x00849e50, new T6HudRig.EntityArg(21, 1), "x"), "error:not an entity", "playsound on a non-entity");

        // ---- playsoundontag (00849f00): tag_origin needs no bone lookup; its configstring index is the event's tag ----
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849f00, Ent(21), "weap_fire", "tag_origin"), "none", "playsoundontag tag_origin");
        temp = NewEntity(g, before);
        rig.CheckEqual(g.mem.I32(temp + GL.entityState_s.un3), g.G_TagIndex("tag_origin"), "the tag's configstring index");
        rig.Check(g.mem.I32(temp + GL.entityState_s.un3) != 0, "tag_origin has a non-zero index");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849f00, Ent(21)), "none", "playsoundontag without parameters");
        rig.CheckEqual(g.level_num_entities, before, "no alias: nothing plays");

        // ---- playsoundtoplayer (00842de0): hidden from every client but the player ----
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00842de0, Ent(21), "dialog", Ent(1)), "none", "playsoundtoplayer");
        temp = NewEntity(g, before);
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.clientMask), 0xfffffffdu, "clientMask: every client but 1 hidden");
        rig.CheckResult(rig.CallMethod(0x00842de0, Ent(21), "dialog", Ent(21)), "error:entity 21 is not a player", "playsoundtoplayer to a non-player");

        // ---- playbattlechattertoteam (0084a0d0): both hashes, shown to the team's clients only ----
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x0084a0d0, Ent(21), "chat_a", "chat_b", "allies"), "none", "playbattlechattertoteam");
        temp = NewEntity(g, before);
        rig.CheckEqual(g.mem.U16(temp + GE.s_eType), (ushort)(T6Event.EV_SOUND_BATTLECHAT_ALIAS + 0x15), "ET_EVENTS + EV_SOUND_BATTLECHAT_ALIAS");
        rig.CheckEqual((g.mem.U32(temp + GL.entityState_s.loopSoundId), g.mem.U32(temp + GL.entityState_s.un3)), (Hash("chat_a"), Hash("chat_b")), "the two hashes");
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.clientMask), 0xfffffffeu, "team allies (1): client 0 sees it, the others are hidden");

        // ---- playloopsound / stoploopsound / stopsounds (0084a270 / 0084a340 / 0084a400) ----
        g.mem.U8(e21 + GE.r_svFlags) = 1;
        rig.CheckResult(rig.CallMethod(0x0084a270, Ent(21), "loop_a"), "none", "playloopsound");
        rig.CheckEqual(g.mem.U8(e21 + GE.r_svFlags) & 1, 0, "playloopsound shows the entity");
        rig.CheckEqual(g.mem.I32(e21 + GL.gentity_t.r + (uint)GL.entityShared_t.broadcastTime), -1, "broadcast time -1");
        rig.CheckEqual((g.mem.U32(e21 + GL.entityState_s.loopSoundId), g.mem.U16(e21 + GL.entityState_s.loopSoundFade)), (Hash("loop_a"), (ushort)0), "loop id, no fade");
        rig.CheckResult(rig.CallMethod(0x0084a270, Ent(21), "loop_a", 2.5f), "none", "playloopsound with a fade");
        rig.CheckEqual(g.mem.U16(e21 + GL.entityState_s.loopSoundFade), (ushort)2500, "fade in milliseconds");
        rig.CheckResult(rig.CallMethod(0x0084a270, Ent(21), "loop_a", 33f), "error:playloopsound: invalid fade value 33.000000. it must be between 0 and 32 seconds.", "fade above 32 s");
        rig.CheckResult(rig.CallMethod(0x0084a340, Ent(21), 2f), "none", "stoploopsound with a fade");
        rig.CheckEqual(g.mem.U16(e21 + GL.entityState_s.loopSoundFade), (ushort)unchecked((ushort)-2000), "a fade out is negative");
        rig.CheckEqual(g.mem.U32(e21 + GL.entityState_s.loopSoundId), Hash("loop_a"), "the loop stays while it fades");
        rig.CheckEqual(g.mem.I32(e21 + GL.gentity_t.r + (uint)GL.entityShared_t.broadcastTime), g.level_time + 300, "keeps broadcasting 300 ms");
        // G_RunFrameForEntity (00830cb1..00830ce8): the fade out counts the frame's milliseconds up to zero, then the
        // loop is cleared.
        var runEntity = typeof(T6ServerGame).GetMethod("G_RunFrameForEntity", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int savedTime = g.level_time, savedPrevious = g.LevelI32(GL.level_locals_t.previousTime), savedFrame = g.LevelI32(GL.level_locals_t.framenum);
        void RunFrame(int milliseconds)
        {
            g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
            g.level_time += milliseconds;
            ++g.LevelI32(GL.level_locals_t.framenum);
            runEntity.Invoke(g, [e21]);
        }
        RunFrame(50);
        rig.CheckEqual((g.mem.U32(e21 + GL.entityState_s.loopSoundId), g.mem.I16(e21 + GL.entityState_s.loopSoundFade)), (Hash("loop_a"), (short)-1950),
            "a frame takes its milliseconds off the fade out; the loop stays");
        runEntity.Invoke(g, [e21]);
        rig.CheckEqual(g.mem.I16(e21 + GL.entityState_s.loopSoundFade), (short)-1950, "an entity runs once per frame");
        RunFrame(1900);
        rig.CheckEqual((g.mem.U32(e21 + GL.entityState_s.loopSoundId), g.mem.I16(e21 + GL.entityState_s.loopSoundFade)), (Hash("loop_a"), (short)-50), "still fading");
        RunFrame(50);
        rig.CheckEqual((g.mem.U32(e21 + GL.entityState_s.loopSoundId), g.mem.I16(e21 + GL.entityState_s.loopSoundFade)), (0u, (short)0), "the fade reaching zero ends the loop");
        rig.CheckResult(rig.CallMethod(0x0084a270, Ent(21), "loop_a", 2.5f), "none", "playloopsound with a fade in");
        RunFrame(50);
        rig.CheckEqual(g.mem.I16(e21 + GL.entityState_s.loopSoundFade), (short)2500, "a fade in is not counted by the server");
        g.level_time = savedTime; g.LevelI32(GL.level_locals_t.previousTime) = savedPrevious; g.LevelI32(GL.level_locals_t.framenum) = savedFrame;
        rig.CheckResult(rig.CallMethod(0x0084a340, Ent(21), 2f), "none", "stoploopsound with a fade again");
        rig.CheckResult(rig.CallMethod(0x0084a340, Ent(21)), "none", "stoploopsound");
        rig.CheckEqual((g.mem.U32(e21 + GL.entityState_s.loopSoundId), g.mem.U16(e21 + GL.entityState_s.loopSoundFade)), (0u, (ushort)0), "cleared");
        g.mem.U8(e21 + GE.r_svFlags) = 1;
        int sequence = g.mem.I16(e21 + GL.entityState_s.eventSequence);
        rig.CheckResult(rig.CallMethod(0x0084a400, Ent(21)), "none", "stopsounds");
        rig.CheckEqual(g.mem.U8(e21 + GE.r_svFlags) & 1, 0, "stopsounds shows the entity");
        rig.CheckEqual(g.mem.U8(e21 + GL.entityState_s.events + (uint)(sequence & 3)), (byte)T6Event.EV_STOPSOUNDS, "EV_STOPSOUNDS");

        // ---- playlocalsound / stoplocalsound (00828240 / 00828300): "B <hash>" / "C <hash>", and to the spectators following the client ----
        Clear(g);
        g.mem.I32(client2 + (uint)GC.AfterSess(GL.gclient_t.spectatorClient)) = 0;
        rig.CheckResult(rig.CallMethod(0x00828240, Ent(0), "ui_ping"), "none", "playlocalsound");
        string expected = "B " + (int)Hash("ui_ping");
        rig.CheckEqual(string.Join("|", Commands(g, 0)), expected, "the client gets B <alias hash>");
        rig.CheckEqual(string.Join("|", Commands(g, 2)), expected, "g_broadcastLocalSound: the spectator following client 0 gets it too");
        rig.CheckEqual(Commands(g, 1).Length, 0, "and nobody else");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00828300, Ent(0), "ui_ping"), "none", "stoplocalsound");
        rig.CheckEqual(string.Join("|", Commands(g, 0)), "C " + (int)Hash("ui_ping"), "C <hash>");
        rig.CheckResult(rig.CallMethod(0x00828240, Ent(21), "x"), "error:entity 21 is not a player", "playlocalsound on a non-player");

        // ---- playsoundatposition (008412f0) ----
        before = g.level_num_entities;
        rig.CheckResult(rig.CallFn(0x008412f0, "boom", new T6HudRig.VectorArg(1.9f, -2.9f, 3f)), "none", "playsoundatposition");
        temp = NewEntity(g, before);
        rig.CheckEqual((g.mem.U32(temp + GL.entityState_s.loopSoundId), g.mem.U16(temp + GL.entityState_s.otherEntityNum)), (Hash("boom"), (ushort)0x3fe), "alias hash, no owner entity");
        rig.CheckEqual(g.mem.F32(temp + GE.r_currentOrigin + 4), -2f, "truncated towards zero");
        string far = rig.CallFn(0x008412f0, "boom", new T6HudRig.VectorArg(1e6f, 0, 0)).ToString();
        rig.Check(far.StartsWith("error:Trying to spawn sound at position (1000000.00, 0.00, 0.00) will place it outside of map ranges that can be sent across the network.\n Which given a map center (0.00, 0.00, 0.00) should be between (-16384.00, -16384.00, -32768.00) to (16384.00, 16384.00, 32768.00)\n", StringComparison.Ordinal),
            "an origin outside the map range: " + far);

        // ---- soundgetplaybacktime (00849e30): no sound banks, -1 ----
        rig.CheckResult(rig.CallFn(0x00849e30, "ui_ping"), "int:-1", "soundgetplaybacktime with no sound banks");

        // ---- soundexists (00849e00, t6zm 00848920): no sound banks, 0; the empty name 0 before any lookup ----
        rig.CheckResult(rig.CallFn(0x00849e00, "ui_ping"), "int:0", "soundexists with no sound banks");
        rig.CheckResult(rig.CallFn(0x00849e00, ""), "int:0", "soundexists of the empty name");

        // ---- rumble (0084a4c0 / 0084a520 / 0084a540 / 00853d10 / 00853d20) ----
        int rumble = g.G_RumbleIndex("test_rumble");
        rig.Check(rumble != 0, "G_RumbleIndex registered the rumble");
        uint ps0 = client0;
        int psSequence = g.mem.I16(ps0 + GL.playerState_s.unpredictableEventSequence);
        rig.CheckResult(rig.CallMethod(0x0084a4c0, Ent(0), "test_rumble"), "none", "playrumbleonentity");
        rig.CheckEqual((g.mem.I32(ps0 + GL.playerState_s.unpredictableEvents + (uint)(psSequence & 3) * 4), g.mem.I32(ps0 + GL.playerState_s.unpredictableEventParms + (uint)(psSequence & 3) * 4)),
            (T6Event.EV_PLAY_RUMBLE_ON_ENT, rumble), "the player's event ring gets EV_PLAY_RUMBLE_ON_ENT with the index");
        rig.CheckResult(rig.CallMethod(0x0084a520, Ent(0), "test_rumble"), "none", "playrumblelooponentity");
        rig.CheckEqual(g.mem.U32(ps0 + GL.playerState_s.eFlags) & 0x1000, 0x1000u, "the loop raises the looped-rumble eFlag on the playerState");
        rig.CheckResult(rig.CallMethod(0x0084a540, Ent(0), "test_rumble"), "none", "stoprumble");
        rig.CheckEqual(g.mem.U32(ps0 + GL.playerState_s.eFlags) & 0x1000, 0u, "stoprumble clears it");
        psSequence = g.mem.I16(ps0 + GL.playerState_s.unpredictableEventSequence) - 1;
        rig.CheckEqual(g.mem.I32(ps0 + GL.playerState_s.unpredictableEvents + (uint)(psSequence & 3) * 4), T6Event.EV_STOP_RUMBLE, "EV_STOP_RUMBLE");
        rig.CheckResult(rig.CallMethod(0x0084a540, Ent(0), ""), "error:unknown rumble name ''", "an empty rumble name");
        rig.CheckResult(rig.CallMethod(0x0084a520, Ent(21), "test_rumble"), "none", "playrumblelooponentity on a plain entity");
        rig.CheckEqual(g.mem.U32(e21 + GE.s_eFlags) & 0x1000, 0x1000u, "the looped-rumble eFlag on the entity state");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallFn(0x00853d10, "test_rumble", new T6HudRig.VectorArg(5, 6, 7)), "none", "playrumbleonposition");
        temp = NewEntity(g, before);
        rig.CheckEqual((g.mem.U16(temp + GE.s_eType), g.mem.I32(temp + GL.entityState_s.eventParm)), ((ushort)(T6Event.EV_PLAY_RUMBLE_ON_POS + 0x15), rumble), "rumble position event");

        // ---- the camera commands (00822970 / 00822a00 / 00822b80) ----
        Clear(g);
        rig.CallMethod(0x00822970, Ent(0), 1);
        rig.CallMethod(0x00822a00, Ent(0), new T6HudRig.VectorArg(1, 2, 3));
        rig.CallMethod(0x00822a00, Ent(0), new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(4, 5, 6));
        rig.CallMethod(0x00822a00, Ent(0), Ent(21));
        rig.CallMethod(0x00822b80, Ent(0));
        rig.CallMethod(0x00822b80, Ent(0), new T6HudRig.VectorArg(7, 8, 9));
        rig.CallMethod(0x00822b80, Ent(0), Ent(21));
        rig.CheckEqual(string.Join("|", Commands(g, 0)),
            "X 1|X 2 1.000000 2.000000 3.000000 0.000000 0.000000 0.000000|X 2 1.000000 2.000000 3.000000 4.000000 5.000000 6.000000|X 4 21|X 32|X 8 7.000000 8.000000 9.000000|X 16 21",
            "the camera commands");

        // ---- resetfov (00845240), setblur (00855b80), setburn (0084ecd0), setvisionsetforplayer (00844bb0) ----
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00845240, Ent(1)), "none", "resetfov");
        rig.CheckEqual(string.Join("|", Commands(g, 1)), "s", "resetfov sends s");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00855b80, Ent(0), 0.5f, 2f), "none", "setblur");
        rig.CheckEqual(string.Join("|", Commands(g, 0)), "( 2000 0.500000 0 1", "setblur command");
        rig.CheckResult(rig.CallMethod(0x00855b80, Ent(0), 0.5f, -1f), "error:Time must be positive", "setblur with a negative time");
        rig.CheckResult(rig.CallMethod(0x00855b80, Ent(0), -0.5f, 1f), "error:Blur value must be greater than 0", "setblur with a negative blur");
        rig.CheckResult(rig.CallMethod(0x00855b80, Ent(21), 0.5f, 1f), "error:setblur() called on an invalid client entity.\n", "setblur on a non-client");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x0084ecd0, Ent(0), 1.5f), "none", "setburn");
        rig.CheckEqual(string.Join("|", Commands(g, 0)), "W 1500", "setburn command");
        Clear(g);
        rig.CallMethod(0x00844bb0, Ent(0), "mpIntro");
        rig.CallMethod(0x00844bb0, Ent(0), "mpIntro", 2.5f);
        rig.CheckEqual(string.Join("|", Commands(g, 0)), "o mpIntro 1000|o mpIntro 2500", "setvisionsetforplayer with one and two parameters");
        rig.CheckResult(rig.CallMethod(0x00844bb0, Ent(0), "mpIntro", 1f, 2), "error:Incorrect number of parameters.\n", "setvisionsetforplayer with three parameters");

        // ---- flags: starttanning / stopburning, poisoning, infrared, server vision set, ghost ----
        rig.CallMethod(0x0084ef70, Ent(0));
        rig.CheckEqual(g.mem.U32(client0 + GL.playerState_s.eFlags2) & 0x200000, 0x200000u, "starttanning");
        rig.CallMethod(0x0084f030, Ent(0));
        rig.CheckEqual(g.mem.U32(client0 + GL.playerState_s.eFlags2) & 0x200000, 0u, "stopburning");
        rig.CallMethod(0x0084ef70, Ent(21));
        rig.CheckEqual(g.mem.U32(e21 + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2) & 0x200000, 0x200000u, "starttanning on a plain entity: the entity state");
        rig.CallMethod(0x00850200, Ent(0));
        rig.CheckEqual(g.mem.I32(client0 + GL.playerState_s.poisoned), 1, "startpoisoning");
        rig.CallMethod(0x00850260, Ent(0));
        rig.CheckEqual(g.mem.I32(client0 + GL.playerState_s.poisoned), 0, "stoppoisoning");
        rig.CheckResult(rig.CallMethod(0x00850200, Ent(21)), "error:USAGE: Must be called on a client\n", "startpoisoning on a non-client");
        rig.CallMethod(0x00843180, Ent(21), 1);
        rig.CheckEqual(g.mem.U32(e21 + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2) & 0x20000000, 0x20000000u, "setdrawinfrared");
        rig.CallMethod(0x00843180, Ent(21), 0);
        rig.CheckEqual(g.mem.U32(e21 + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2) & 0x20000000, 0u, "setdrawinfrared off");
        rig.CallMethod(0x00844d00, Ent(0), 1);
        rig.CallMethod(0x00844c80, Ent(0), 1);
        rig.CheckEqual(g.mem.U32(client0 + GL.playerState_s.otherFlags) & 0x1800, 0x1800u, "setinfraredvision / useservervisionset");
        rig.CallMethod(0x00844d00, Ent(0), 0);
        rig.CheckEqual(g.mem.U32(client0 + GL.playerState_s.otherFlags) & 0x1800, 0x0800u, "setinfraredvision off");
        rig.CallMethod(0x0058cb00, Ent(0));
        rig.CheckEqual((g.mem.U32(client0 + GL.playerState_s.eFlags) & 0x20, g.mem.U32(T6GameMemory.Ent(0) + GE.s_eFlags) & 0x20), (0x20u, 0x20u), "ghost: both eFlags");

        // ---- viewkick (00852cb0), setdepthoffield (008529c0), earthquake (00852540) ----
        g.mem.I32(T6GameMemory.Ent(0) + GE.maxHealth) = 100;
        g.mem.F32(client0 + GL.playerState_s.origin) = 10f; g.mem.F32(client0 + GL.playerState_s.origin + 4) = 20f; g.mem.F32(client0 + GL.playerState_s.origin + 8) = 30f;
        rig.CheckResult(rig.CallMethod(0x00852cb0, Ent(0), 50, new T6HudRig.VectorArg(1, 2, 3)), "none", "viewkick");
        rig.CheckEqual(g.mem.I32(client0 + (uint)GC.AfterSess(GL.gclient_t.damage_blood)), 50, "(50 * 100 + 50) / 100");
        rig.CheckEqual((g.mem.F32(client0 + (uint)GC.AfterSess(GL.gclient_t.damage_from)), g.mem.F32(client0 + (uint)GC.AfterSess(GL.gclient_t.damage_from) + 4),
            g.mem.F32(client0 + (uint)GC.AfterSess(GL.gclient_t.damage_from) + 8)), (9f, 18f, 27f), "damage_from = origin - parameter");
        rig.CheckResult(rig.CallMethod(0x00852cb0, Ent(0), -5, new T6HudRig.VectorArg(1, 2, 3)), "error:viewkick: damage -5 < 0\n", "viewkick with a negative damage");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 0f, 10f, 100f, 200f, 6f, 3f), "none", "setdepthoffield");
        rig.CheckEqual((g.mem.F32(client0 + GL.playerState_s.dofNearStart), g.mem.F32(client0 + GL.playerState_s.dofNearEnd), g.mem.F32(client0 + GL.playerState_s.dofFarStart),
            g.mem.F32(client0 + GL.playerState_s.dofFarEnd), g.mem.F32(client0 + GL.playerState_s.dofNearBlur), g.mem.F32(client0 + GL.playerState_s.dofFarBlur)), (0f, 10f, 100f, 200f, 6f, 3f), "dof values stored");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 20f, 10f, 100f, 200f, 6f, 3f), "none", "setdepthoffield with near start >= near end");
        rig.CheckEqual((g.mem.F32(client0 + GL.playerState_s.dofNearStart), g.mem.F32(client0 + GL.playerState_s.dofNearEnd)), (0f, 0f), "the near field is disabled");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 0f, 10f, 100f, 200f, 6f, 0f), "none", "setdepthoffield with a zero far blur");
        rig.CheckEqual((g.mem.F32(client0 + GL.playerState_s.dofFarStart), g.mem.F32(client0 + GL.playerState_s.dofFarEnd)), (0f, 0f), "the far field is disabled");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 0f, 10f, 100f, 200f, 3f, 3f), "error:near blur should be between 4 and 10", "near blur out of range");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 0f, 10f, 100f, 200f, 5f, 6f), "error:far blur should be >= 0 and <= near blur", "far blur above the near blur");
        rig.CheckResult(rig.CallMethod(0x008529c0, Ent(0), 0f, 100f, 50f, 200f, 5f, 2f), "error:far start must be >= near end, or far depth of field should be disabled with far start >= far end or far blur == 0", "far start before the near end");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallFn(0x00852540, 0.5f, 2f, new T6HudRig.VectorArg(1, 2, 3), 500f), "none", "earthquake");
        temp = NewEntity(g, before);
        rig.CheckEqual(g.mem.U16(temp + GE.s_eType), (ushort)(T6Event.EV_EARTHQUAKE + 0x15), "ET_EVENTS + EV_EARTHQUAKE");
        rig.CheckEqual((g.mem.F32(temp + 0x54), g.mem.F32(temp + 0x58), g.mem.I32(temp + 0x5c)), (0.5f, 500f, 2000), "scale, radius, duration");
        before = g.level_num_entities;
        rig.CallFn(0x00852540, 0.5f, 2f, new T6HudRig.VectorArg(1, 2, 3), 500f, Ent(1));
        temp = NewEntity(g, before);
        rig.CheckEqual(g.mem.U32(temp + GL.entityState_s.clientMask), 0xfffffffdu, "earthquake for one player: hidden from the others");
        rig.CheckResult(rig.CallFn(0x00852540, 0f, 2f, new T6HudRig.VectorArg(1, 2, 3), 500f), "error:Scale must be greater than 0", "earthquake scale");
        rig.CheckResult(rig.CallFn(0x00852540, 1f, 0f, new T6HudRig.VectorArg(1, 2, 3), 500f), "error:duration must be greater than 0", "earthquake duration");
        rig.CheckResult(rig.CallFn(0x00852540, 1f, 1f, new T6HudRig.VectorArg(1, 2, 3), 0f), "error:Radius must be greater than 0", "earthquake radius");

        // ---- effects: playfx (008508d0), playfxontag (00850c20), playloopedfx (00850d50), spawnfx (00850fc0), triggerfx (00851240), fxblocksight (008512d0) ----
        g.SV_SetConfigstring(0x636 + 1, "test/fx_name");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(10.7f, 20.2f, 30.9f)), "none", "playfx");
        temp = NewEntity(g, before);
        rig.CheckEqual((g.mem.U16(temp + GE.s_eType), g.mem.I32(temp + GL.entityState_s.eventParm)), ((ushort)(T6Event.EV_PLAY_FX + 0x15), 1), "EV_PLAY_FX with the effect id");
        rig.CheckEqual((g.mem.F32(temp + 0x3c), g.mem.F32(temp + 0x40), g.mem.F32(temp + 0x44)), (270f, 0f, 0f), "no direction: the effect points up");
        rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 1, 0));
        temp = NewEntity(g, before + 1);
        rig.Check(Near(g.mem.F32(temp + 0x3c), 0f) && Near(g.mem.F32(temp + 0x40), 90f) && Near(g.mem.F32(temp + 0x44), 0f), "forward +y: yaw 90");
        rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 1, 0), new T6HudRig.VectorArg(0, 0, 1));
        temp = NewEntity(g, before + 2);
        rig.Check(Near(g.mem.F32(temp + 0x3c), 0f) && Near(g.mem.F32(temp + 0x40), 90f) && Near(g.mem.F32(temp + 0x44), 0f), "forward +y, up +z: the axis angles");
        rig.CheckResult(rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 0, 0)),
            "error:playFx called with (0 0 0) forward direction (effect = test/fx_name)\n", "playfx with a zero forward");
        rig.CheckResult(rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 1, 0), new T6HudRig.VectorArg(0, 0, 0)),
            "error:playFx called with (0 0 0) up direction (effect = test/fx_name)\n", "playfx with a zero up");
        rig.CheckResult(rig.CallFn(0x008508d0, 1, new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 1, 0), new T6HudRig.VectorArg(0, 1, 0)),
            "error:forward and up vectors are the same direction or exact opposite directions", "playfx with forward == up");

        g.mem.U16(e21 + GE.model) = 1;
        g.SV_SetConfigstring(0x436 + 1, "test_model");
        int sequence21 = g.mem.I16(e21 + GL.entityState_s.eventSequence);
        rig.CheckResult(rig.CallFn(0x00850c20, 1, Ent(21), "TAG_ORIGIN"), "none", "playfxontag with tag_origin");
        int pair = FindConfigstring(g, "001tag_origin", 0x6fa, 0x100);
        rig.CheckEqual((g.mem.U8(e21 + GL.entityState_s.events + (uint)(sequence21 & 3)), g.mem.I32(e21 + GL.entityState_s.eventParms + (uint)(sequence21 & 3) * 4)),
            ((byte)T6Event.EV_PLAY_FX_ON_TAG, pair), "EV_PLAY_FX_ON_TAG with the pair's configstring index");
        rig.CheckResult(rig.CallFn(0x00850c20, 0, Ent(21), "tag_origin"), "error:effect id 0 is invalid\n", "playfxontag with effect id 0");
        rig.CheckResult(rig.CallFn(0x00850c20, 0xc4, Ent(21), "tag_origin"), "error:effect id 196 is invalid\n", "playfxontag with effect id 0xc4");
        rig.CheckResult(rig.CallFn(0x00850c20, 1, Ent(22), "tag_origin"), "error:cannot play fx on entity with no model", "playfxontag on a model-less entity");

        before = g.level_num_entities;
        rig.Check(rig.CallFn(0x00850d50, 1, 1.5f, new T6HudRig.VectorArg(1, 2, 3), 100f).ToString().StartsWith("object", StringComparison.Ordinal), "playloopedfx returns the entity");
        uint loop = NewEntity(g, before);
        rig.CheckEqual((g.mem.U16(loop + GE.s_eType), g.mem.U8(loop + GL.entityState_s.un1), g.mem.U8(loop + GE.r_svFlags)), ((ushort)9, (byte)1, (byte)8), "ET_LOOP_FX, the effect id, broadcast");
        rig.CheckEqual((g.mem.F32(loop + 0x54), g.mem.I32(loop + 0x58)), (100f, 1500), "cull distance and period (ms)");
        rig.CheckEqual((g.mem.F32(loop + 0x3c), g.mem.F32(loop + 0x40), g.mem.F32(loop + 0x44)), (270f, 0f, 0f), "up");
        rig.CheckEqual((g.mem.F32(loop + GE.r_currentOrigin), g.mem.F32(loop + GE.r_currentOrigin + 4), g.mem.F32(loop + GE.r_currentOrigin + 8)), (1f, 2f, 3f), "the origin, not truncated");
        rig.CheckResult(rig.CallFn(0x00850d50, 1, 0f, new T6HudRig.VectorArg(1, 2, 3), 100f), "error:playLoopedFx called with repeat < 0.001 seconds (effect = test/fx_name)\n", "playloopedfx with a zero repeat");

        before = g.level_num_entities;
        rig.Check(rig.CallFn(0x00850fc0, 1, new T6HudRig.VectorArg(1.9f, 2.9f, -3.9f), new T6HudRig.VectorArg(1, 0, 0)).ToString().StartsWith("object", StringComparison.Ordinal), "spawnfx returns the entity");
        uint fx = NewEntity(g, before);
        rig.CheckEqual((g.mem.U16(fx + GE.s_eType), g.mem.U8(fx + GL.entityState_s.un1), g.mem.U8(fx + GE.r_svFlags)), ((ushort)8, (byte)1, (byte)8), "ET_FX, the effect id, broadcast");
        rig.CheckEqual((g.mem.F32(fx + GE.r_currentOrigin), g.mem.F32(fx + GE.r_currentOrigin + 4), g.mem.F32(fx + GE.r_currentOrigin + 8)), (1f, 2f, -3f), "the origin truncated");
        rig.CheckEqual((g.mem.F32(fx + 0x3c), g.mem.F32(fx + 0x40), g.mem.F32(fx + 0x44)), (0f, 0f, 0f), "forward +x: angles 0");
        rig.CheckResult(rig.CallFn(0x00851240, new T6HudRig.EntityArg(g.mem.I32(fx + GE.s_number))), "none", "triggerfx");
        rig.CheckEqual(g.mem.I32(fx + GL.entityState_s.time2), g.level_time, "triggerfx without a delay: level.time");
        rig.CallFn(0x00851240, new T6HudRig.EntityArg(g.mem.I32(fx + GE.s_number)), 2.5f);
        rig.CheckEqual(g.mem.I32(fx + GL.entityState_s.time2), 2500, "triggerfx with a delay: the milliseconds");
        rig.CheckResult(rig.CallFn(0x00851240, Ent(21)), "error:entity wasn't created with 'newFx'", "triggerfx on a plain entity");
        rig.CheckResult(rig.CallFn(0x008512d0, Ent(21), 50f), "none", "fxblocksight");
        uint blockers = T6GameMemory.Level(GL.level_locals_t.fxVisibilityEnts);
        rig.CheckEqual((g.mem.U32(blockers), g.mem.F32(blockers + 4)), (e21, 50f), "the first slot holds the entity and the size");
        rig.CallFn(0x008512d0, Ent(21), 75f);
        rig.CheckEqual((g.mem.U32(blockers), g.mem.F32(blockers + 4), g.mem.U32(blockers + 8)), (e21, 75f, 0u), "the same entity updates its slot");
        rig.CheckResult(rig.CallFn(0x008512d0, new T6HudRig.EntityArg(g.mem.I32(fx + GE.s_number)), 1f), "error:FXSightBlock: entity must be ET_GENERAL type", "fxblocksight on an ET_FX entity");

        // ---- the fogs (008519f0 / 00851bb0) and G_SetFog ----
        rig.CheckResult(rig.CallFn(0x008519f0, 10f, 100f, 0.5f, 0.25f, 1f, 2f), "none", "setexpfog");
        rig.CheckEqual(g.SV_GetConfigstring(10), "10 0.01 0 0 0.5 0.25 1 2000 1 0.5 0.5 0.5 1 0 0 0 0 1", "the fog string");
        rig.CheckEqual(g.mem.F32(T6GameMemory.Level(GL.level_locals_t.fFogOpaqueDist)), float.MaxValue, "no opaque distance (the third value is 0)");
        rig.CheckEqual(DvarFloat(g, "g_fogStartDistReadOnly"), 10f, "g_fogStartDistReadOnly");
        rig.CheckEqual(DvarFloat(g, "g_fogHalfDistReadOnly"), 100f, "g_fogHalfDistReadOnly");
        var fogColor = g.Dvars.Dvar_FindVar("g_fogColorReadOnly")!.Current;
        rig.CheckEqual((fogColor.Color(0), fogColor.Color(1), fogColor.Color(2), fogColor.Color(3)), ((byte)128, (byte)64, (byte)255, (byte)255), "g_fogColorReadOnly: 0.5 * 255 + 2^-30 rounds to 128, 0.25 to 64, 1 to 255");
        rig.CheckResult(rig.CallFn(0x008519f0, -1f, 100f, 0.5f, 0.25f, 1f, 2f), "error:setExpFog: startDist must be greater or equal to 0", "setexpfog start");
        rig.CheckResult(rig.CallFn(0x008519f0, 1f, 0f, 0.5f, 0.25f, 1f, 2f), "error:setExpFog: halfwayDist must be greater than 0", "setexpfog halfway");
        rig.CheckResult(rig.CallFn(0x00851bb0, 100f, 200f, 50f, 10f, 0.5f, 0.5f, 0.5f, 3f), "none", "setvolfog with 8 parameters");
        rig.CheckEqual(g.SV_GetConfigstring(10), "100 0.005 0.02 10 1 1 1 3000 0.5 0.5 0.5 0.5 1 0 0 0 0 1", "the volumetric fog string");
        rig.CheckResult(rig.CallFn(0x00851bb0, 100f, 200f, 1f, 10f, 0.5f, 0.5f, 0.5f, 3f), "none", "setvolfog with a halfway height of 1");
        rig.CheckEqual(g.mem.F32(T6GameMemory.Level(GL.level_locals_t.fFogOpaqueDist)), (0.005f - 100f) + 100f, "the opaque distance when the third value is >= 1");
        rig.CheckResult(rig.CallFn(0x00851bb0, 100f), "error:Incorrect number of parameters\nUSAGE: setVolFog(<startDist>, <halfwayDist>, <halfwayHeight>, <baseHeight>, <red>, <green>, <blue>, <transition time>)\nOR:    SetVolFog(<startDist>, <halfwayDist>, <halfwayHeight>, <baseHeight>, <red>, <green>, <blue>, <fogColorScale>, <sunFogRed>, <sunFogGreen>, <sunFogBlue>, <sunFogDirX>, <sunFogDirY>, <sunFogDirZ>, <sunFogStartAng>, <sunFogEndAng>, <transition time>)\n", "setvolfog usage");

        // ---- setslowmotion (00855380) and spawntimedfx (008484f0) ----
        rig.CheckResult(rig.CallFn(0x00855380, 0.5f, 1f, 2f), "none", "setslowmotion");
        rig.CheckEqual(g.SV_GetConfigstring(0xe), $"{g.level_time} 2000 0.5 1", "the slow motion configstring");
        rig.CheckResult(rig.CallFn(0x00855380), "error:SetSlowMotion requires at least 1 parameter.", "setslowmotion without parameters");
        before = g.level_num_entities;
        rig.Check(rig.CallFn(0x008484f0, "defaultweapon_mp", new T6HudRig.VectorArg(1.5f, 2.5f, 3.5f)).ToString().StartsWith("object", StringComparison.Ordinal), "spawntimedfx returns the entity");
        uint timed = NewEntity(g, before);
        rig.CheckEqual(g.mem.U32(timed + GE.s_eFlags) & 0x4030, 0x4030u, "eFlags 0x20 | 0x4000 | 0x10");
        rig.CheckEqual((g.mem.U8(timed + GE.handler), g.mem.I32(timed + GE.nextthink), g.mem.I32(timed + GL.entityState_s.time2)), ((byte)0xb, g.level_time + 1, g.level_time + 10000), "handler, nextthink, end time");
        rig.CheckEqual(g.mem.U8(timed + GE.r_svFlags), (byte)8, "svFlags is assigned broadcast");
        rig.CheckEqual((g.mem.F32(timed + GE.r_currentOrigin), g.mem.F32(timed + GE.r_currentOrigin + 4), g.mem.F32(timed + GE.r_currentOrigin + 8)), (1f, 2f, 3f), "origin truncated");
        rig.CheckEqual(g.mem.U8(timed + GL.entityState_s.events), (byte)T6Event.EV_TIMED_FX, "EV_TIMED_FX");
        rig.CheckEqual(g.mem.I32(timed + GL.entityState_s.eventParms), (int)T6ServerGame.DirToByte(new Vector3(0, 0, 1)), "the direction byte of straight up");
        rig.CheckResult(rig.CallFn(0x008484f0, "none", new T6HudRig.VectorArg(1, 2, 3)), "error:Weapon name \"none\" is not valid.\n", "spawntimedfx with weapon none");
    }
}

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-sound-notify")]
    static void SoundWaitLifecycleRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint entity = game.G_Spawn();
        int number = game.mem.I32(entity + GE.s_number);
        uint wait = entity + (uint)GL.gentity_t.snd_wait;
        game.mem.I16(entity + GE.s_eType) = 0x12; // ordinary think-only entity; no test playback owner
        game.mem.F32(entity + GE.r_currentOrigin) = 12.5f;
        game.svs_time = 100;
        int before = game.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00849e90, new T6HudRig.EntityArg(number), "round_sound", "round_done"), "none", "real playsoundwithnotify builtin");
        uint temp = T6GameMemory.Ent(before);
        rig.Check(game.mem.U16(temp + GE.s_eType) == T6Event.EV_SOUND_ALIAS_NOTIFY + 0x15 &&
            game.mem.U16(temp + GL.entityState_s.otherEntityNum) == number &&
            game.mem.U32(temp + GL.entityState_s.loopSoundId) == T6SndHash.SND_HashName("round_sound"u8) &&
            game.mem.I32(temp + GL.entityState_s.un3) == 0 &&
            (game.mem.U8(temp + GE.r_svFlags) & T6SvFlags.Broadcast) == 0,
            "retail notify event carries alias and owner without adding broadcast");
        rig.Check(game.mem.U16(wait) != 0 && game.mem.I32(wait + 0xc) == 100 && game.mem.I32(wait + 0x10) == -1 && game.mem.U8(wait + 8) == 1,
            "registration retains real notify and server clock with unknown duration");
        game.sl.Scr_SetString(ref game.mem.U16(wait), 0);
        ushort notify = (ushort)game.sl.SL_GetString("lifecycle_done\0"u8, 0, 6);
        int baseline = (ushort)game.sl.RefData(notify);
        var inst = game.inst;
        var previousMemory = inst.scriptMemory;
        using var database = new T6.Content.Loader.XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        const uint code = 0x1000;
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "sound lifecycle entity waittill fixture");
        memory.Span(code, 32).Clear();
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), notify);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf;
        memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        var threads = new List<ushort>();
        uint Type(ushort thread) => inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK;
        ushort WaitThread()
        {
            ushort thread = GscVm.Scr_ExecEntThreadNum(inst, number, 0, code, 0, 0);
            threads.Add(thread);
            return thread;
        }
        void Frame(int time)
        {
            game.svs_time = time;
            game.mem.I32(entity + (uint)GL.gentity_t.processedFrame) = -1;
            game.G_RunFrameForEntity(entity);
        }
        try
        {
            uint alias = T6SndHash.SND_HashName("round_sound"u8);
            game.G_RegisterSoundWait(entity, alias, notify);
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)(baseline + 1), "sound wait owns exactly one string reference");
            ushort replaced = WaitThread();
            rig.Check(Type(replaced) == VarType.VAR_NOTIFY_THREAD, "actual VM waittill registers before replacement");
            game.G_RegisterSoundWait(entity, alias, notify);
            rig.Check(Type(replaced) != VarType.VAR_NOTIFY_THREAD && game.mem.U16(wait) == notify,
                "replacement notifies the existing real wait while retaining the incoming same string");
            GscVm.Scr_IncTime(inst);
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)(baseline + 1), "replacement releases temporary and prior string references");
            ushort timeout = WaitThread();
            Frame(5099);
            rig.Check(game.mem.U16(wait) == notify && Type(timeout) == VarType.VAR_NOTIFY_THREAD, "unknown length retains actual waiter until retail 5000 ms");
            Frame(5100);
            rig.Check(game.mem.U16(wait) == 0 && Type(timeout) != VarType.VAR_NOTIFY_THREAD, "normal frame expiry delivers real VM notify and retires sound wait");
            GscVm.Scr_IncTime(inst);
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)baseline, "normal expiry releases the owned notify reference");
            game.svs_time = 10000;
            game.G_RegisterSoundWait(entity, alias, notify);
            ushort lengthWait = WaitThread();
            game.svs_time = 10100;
            game.ClientCommand(0, ["sl", number.ToString(), "12000"]);
            rig.Check(game.mem.I32(wait + 0x10) == 12000 && game.mem.I32(wait + 0xc) == 10100, "real sl client command stores greater length and restarts its clock");
            game.svs_time = 10200;
            game.ClientCommand(0, ["sl", number.ToString(), "12000"]);
            game.ClientCommand(0, ["sl", number.ToString(), "4000"]);
            rig.Check(game.mem.I32(wait + 0x10) == 12000 && game.mem.I32(wait + 0xc) == 10100, "equal and smaller lengths preserve prior duration and baseline");
            Frame(22099);
            rig.Check(game.mem.U16(wait) == notify && Type(lengthWait) == VarType.VAR_NOTIFY_THREAD, "reported longer sound remains pending before its deadline");
            Frame(22100);
            rig.Check(game.mem.U16(wait) == 0 && Type(lengthWait) != VarType.VAR_NOTIFY_THREAD, "reported sound expires through normal frame owner at its deadline");
            GscVm.Scr_IncTime(inst);
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)baseline, "reported duration expiry releases sound string reference");
            bool rejectedCount = false, rejectedEntity = false;
            try { game.ClientCommand(0, ["sl", "0"]); } catch (T6ComError) { rejectedCount = true; }
            try { game.ClientCommand(0, ["sl", "-1", "1"]); }
            catch (T6ComError error) { rejectedEntity = error.Message.Contains("entnum -1", StringComparison.Ordinal); }
            rig.Check(rejectedCount && rejectedEntity, "retail sl drop contract rejects malformed arguments and unsigned entity overflow");
            game.G_RegisterSoundWait(entity, alias, notify);
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)(baseline + 1), "pending sound owns its string before entity retirement");
            game.G_FreeEntity(entity);
            rig.Check(game.mem.U8(entity + GE.r_inuse) == 0 && game.mem.U16(wait) == 0,
                "normal entity retirement clears its pending wait before slot reuse");
            rig.CheckEqual((ushort)game.sl.RefData(notify), (ushort)baseline, "pending entity retirement releases the sound owner string without completion fabrication");
        }
        finally
        {
            game.sl.Scr_SetString(ref game.mem.U16(wait), 0);
            foreach (ushort thread in threads) GscVariable.RemoveRefToObject(inst, thread);
            game.sl.SL_RemoveRefToString(notify);
            memory.Unmap(code);
            inst.scriptMemory = previousMemory;
            if (game.mem.U8(entity + GE.r_inuse) != 0) game.G_FreeEntity(entity);
        }
    }
}
