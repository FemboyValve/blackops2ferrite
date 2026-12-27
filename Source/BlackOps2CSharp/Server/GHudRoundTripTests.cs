using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4 snapshot round trip (Docs/T6HudPort.md "The transport contract"): the server game's HUD data -- a client hud elem, an
// objective, a team score through G_PopulateMatchState, a world client field and a configstring -- goes through
// SV_SendClientMessages -> LoopbackSnapshotTransport -> CgameSnapshotFeed.Pump -> LuiCodCgameHudState (the cgame receiver)
// and is read back from the cgame's own snapshot / cgs / clientinfo objects, with the client-field value read through
// the shared bg_clientfields system over the RECEIVED match state image.
// ============================================================================
internal static class GHudRoundTripTests
{
    [HudSuite("roundtrip")]
    static void RoundTrip(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var transport = new LoopbackSnapshotTransport();
        g.Transport = transport;
        g.BG_InitClientFields();
        const int Slot = 9;   // a slot no other suite used: its reliable command sequence starts at 0
        rig.ConnectPlayer(Slot, 1);

        // Server state: a client hud elem with text, an active objective, scores, a world field, a configstring.
        T6HudRig.Result r = rig.CallFn(0x005328b0, new T6HudRig.EntityArg(Slot));
        rig.Check(!r.Failed, "newclienthudelem(client)");
                int index = Enumerable.Range(0, T6ServerGame.MAX_HUDELEMS).First(i =>
            g.HudMember<byte>(g.HudElem(i), GL.game_hudelem_s.elem + GL.hudelem_s.type) != 0
            && g.HudMember<int>(g.HudElem(i), GL.game_hudelem_s.clientNum) == Slot);
        rig.Check(!rig.CallMethod(0x0082e440, new T6HudRig.EntityArg(index, 1), "round trip").Failed, "hudelem settext");
        rig.CheckResult(rig.CallFn(0x0084bf10, 3, "active"), "none", "objective_add(3, active)");
        rig.CheckResult(rig.CallFn(0x00858400, "world", "rtfield", 1, 6, "int"), "none", "registerclientfield world rtfield");
        g.BG_FinalizeClientFieldRegistration();
        rig.CheckResult(rig.CallFn(0x00858800, "rtfield", 37), "none", "codesetworldclientfield rtfield 37");
        rig.CheckResult(rig.CallFn(0x00852300, "allies", 25), "none", "setteamscore allies 25");
        g.SV_SetConfigstring(0xc, "123456");

        g.G_UpdateObjectiveToClients();
        g.G_UpdateHudElemsToClients();
        g.G_PopulateMatchState();
        // A reused slot: commands were already queued for it before the gamestate (client_t.reliableSequence keeps counting).
        for (int i = 0; i < 4; ++i)
            g.SV_SendServerCommand(g.svs_clients[Slot], 0, "i 2 3");
        int gamestateSequence = g.svs_clients[Slot].reliableSequence - g.svs_clients[Slot].reliableCommands.Count;
        g.SV_SendClientGameState(Slot);   // CS_PRIMED, the gamestate queued
        g.svs_clients[Slot].state = 5;    // CS_ACTIVE (SvClient.cs)
        g.svs_time = 100;
        g.SV_SendClientMessages();

        // Client side: the receiver pumped from the loopback queue.
        LuiCodEngine engine = rig.ClientEngine;
        var hud = new LuiCodCgameHudState(engine);
        // The transport carries the gamestate's sequence (SendGamestate's third argument): the commands that precede it.
        int delivered = 0;
        while (transport.TryReceive(Slot, out LoopbackSnapshotTransport.Message? message))
        {
            ++delivered;
            switch (message)
            {
                case LoopbackSnapshotTransport.Gamestate gs:
                    rig.CheckEqual(gs.ServerCommandSequence, gamestateSequence, "the gamestate carries the client's reliable sequence");
                    hud.ReceiveGamestate(gs.Configstrings, gs.ServerCommandSequence);
                    break;
                case LoopbackSnapshotTransport.ServerCommand c: hud.ReceiveServerCommand(c.Text); break;
                case LoopbackSnapshotTransport.Snapshot sn: hud.ReceiveSnapshot(CgameSnapshotFeed.Parse(sn.Value)); break;
            }
        }
        rig.Check(delivered >= 2, $"the loopback delivered the gamestate and a snapshot ({delivered})");
        rig.CheckEqual(engine.gameState.GetString(0xc), "123456", "the gamestate carries configstring 0xc");

        var snapshot = new LuiCodSnapshot();
        var cg = new LuiCodCgame();
        var cgs = new LuiCodCgs();
        engine.cgArray = cg;   // CL_AllocatePerLocalClientMemory's result
        engine.cgsArray = cgs;
        rig.Check(hud.GetSnapshot(snapshot, cg, cgs), "the receiver pulls the snapshot");
        LuiCodPlayerState ps = snapshot.ps;
        rig.CheckEqual(ps.clientNum, Slot, "ps.clientNum");
        LuiCodHudElem[] all = [.. ps.hudCurrent, .. ps.hudArchival];
        rig.Check(all.Any(e => e.type == 1 && e.text > 0 && engine.gameState.GetString(0x1e8 + e.text).TrimStart((char)0x15) == "round trip"),
            "the client's text hud elem arrives with its localized text configstring");
        rig.CheckEqual(ps.objective[3].state, 1, "ps.objective[3].state (active) arrives");
        rig.CheckEqual(snapshot.matchState.teamScores[1], 25, "level.matchState teamScores[allies] arrives (G_PopulateMatchState)");
        rig.Check(cg.predictedObjectives[3].state == 1, "cg.predictedObjectives follows ps.objective");

        // The world client field read through the bg_clientfields system over the RECEIVED match state image.
        IClientFieldWords? words = snapshot.matchState.WorldFieldWords;
        rig.Check(words != null, "the match state image is kept for the client-field system");
        if (words != null)
            rig.CheckEqual(g.ClientFieldSystem.GetClientFieldIntVal(ClientFieldSet.World, "rtfield", words), 37u,
                "the world client field value arrives in the received match state");
        rig.Check(snapshot.ps.ClientFieldWords != null, "the player state image is kept for the toplayer / allplayers sets");
    }
}
