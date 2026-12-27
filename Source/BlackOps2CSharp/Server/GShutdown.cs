using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Tearing the game down: G_FreeEntities (t6mp 006d5790, server 005a2040) and G_ShutdownGame (t6mp 0040dd00, server 005a3470),
// in the retail teardown order. A subsystem the port cannot tear down yet is a named PortOmitted at its retail position (so a
// later port of the subsystem finds the call site), and a state it would have to tear down but cannot is a loud trap.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>level.droppedWeaponCue[] (up to level.savepersist): the dropped-weapon cue entries (entity handles).</summary>
    const int DroppedWeaponCueSize = GL.level_locals_t.savepersist - GL.level_locals_t.droppedWeaponCue;

    // ===== t6mp 006d5790: G_FreeEntities(removeTargets) (server 005a2040) =====
    // Every entity in use is freed, then the world entity (0x3fe); with removeTargets the target table (Targ_RemoveAll 00444a90);
    // the actors' pile-up pointers and the dropped-weapon cue's entity handles are released (neither exists in the port: an actor
    // or a cue entry would be a loud trap); the entity counters reset.
    void G_FreeEntities(bool removeTargets)
    {
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0)
                G_FreeEntity(ent);
        }
        uint world = T6GameMemory.Ent(0x3fe);
        if (mem.U8(world + GE.r_inuse) != 0)
            G_FreeEntity(world);
        if (removeTargets)
            TargetRemoveAll(); // actual Targ_RemoveAll: clear registered slots/configstrings
        // Each live actor was retired by its entity's G_FreeEntity (Actor_Free 00663fd0); retail keeps no other actor pass.
        // 006d57d0..: level.droppedWeaponCue[]: the entity handles of dropped weapons are released (EntHandle lists).
        for (int i = 0; i < DroppedWeaponCueSize; i += 4)
            if (LevelI32(GL.level_locals_t.droppedWeaponCue + i) != 0)
                throw Trap(0x0069a630, "G_FreeEntities: a dropped-weapon cue entry holds an entity handle (the EntHandle lists are not ported)");
        level_num_entities = 0;
        LevelU32(GL.level_locals_t.firstFreeEnt) = 0;
        LevelU32(GL.level_locals_t.lastFreeEnt) = 0;
    }

    // ===== t6mp 0040dd00: G_ShutdownGame(complete) (server 005a3470) =====
    // 1. every client's pmove_t returns to its initial bounds (the proximity data of the GJK traces; the port's contexts are rebuilt on
    //    the next Pmove); the cm constraints (ropes) are cleared (ropes are not ported) and the glass count (GGlassServer.cs);
    // 2. the log file gets its closing lines; 3. entities are freed (G_FreeEntities(true)); 4. the hud elems (HudElem_DestroyAll);
    //    5. the pathnodes, script vehicles and vehicle paths; 6. the script system shuts down (the persistent client script
    //    objects freed unless the level saves persistence), the client fields; 7. a complete shutdown frees the scripts, the anim
    //    trees and the hunk (here: the host's responsibility); 8. the script IO buffers and the open file; 9. in a zombies session
    //    the per-client gravity overrides clear.
    public void G_ShutdownGame(bool complete)
    {
        RetireMovingCollisionWorld();
        RetireMantleAnimations(); // Retire captured streams even if a later subsystem teardown fails.
        ResetSnapshotArchive(); // release history before any later teardown can fail
        for (int i = 0; i < g_pmove.Length; ++i)
            g_pmove[i] = new T6Pmove();
        PortOmitted(0x00679720, "cm constraints reset (ropes)", "ropes and constraints are not ported");
        GlassesServer_Shutdown();                                                               // 0040dd5f 005e7870: svGlasses.numGlasses = 0 (t6zm 0054ce00)
        if (LevelI32(GL.level_locals_t.logFile) != 0)
        {
            G_LogPrintf("ShutdownGame:\n");
            G_LogPrintf("------------------------------------------------------------\n");
            PortOmitted(0x006d0800, "FS_FCloseFile(level.logFile)", "the host owns the log sink");
        }
        G_FreeEntities(true);
        if (avoidance.Count != 0) throw Trap(0x006d5790, "G_FreeEntities left live avoidance owners");
        avoidanceCollision = null;
        HudElem_DestroyAll();
        Path_Shutdown();                                                                        // 00597720 (GPathNodes.cs)
        G_FreeScrVehicles();                                                                    // 004f5240 (GVehicleSpawn.cs)
        G_FreeVehiclePaths();                                                                   // 0040ddbc 005dc600 (GVehicleNodes.cs): the nodes' part
        G_FreeHeliHeightPatches();                                                              // 005dc686 (GVehicleHeightLock.cs): the height patches' part of G_FreeVehiclePaths
        bool persistent = LevelI32(GL.level_locals_t.savepersist) != 0;
        if (inst.gScrVarPub.timeArrayId != 0 && inst.gScrVarPub.error_message == null && !persistent)
            SV_FreeClientScriptPers();
        ClearEntityTagCacheString();
        GscVm.Scr_ShutdownSystem(inst, !persistent);
        PortOmitted(0x00536080, "BG_ShutdownClientFields", "the client-field registry teardown is the HUD lane's (bg_clientfields); the next G_InitGame re-registers");
        if (complete)
            G_FreeActorCorpseTrees();                                                           // t6zm 00636841 0082eff0 (GActorCorpse.cs)
        if (complete)
            PortOmitted(0x0056ddc0, "complete shutdown: GScr_FreeScripts, anim trees, SL_ShutdownSystem, the script hunk, weapon def strings",
                "a complete shutdown ends the process's game; the host disposes the script system");
        PortOmitted(0x00909e90, "script IO buffers / open file", "no scr_ file IO exists");
    }

    // ===== t6mp 00673fa0: SV_FreeClientScriptPers() =====
    // Every client slot past CS_ZOMBIE (state >= 3) drops its script object (568f90: RemoveRefToObject, scriptId = 0) and takes a
    // fresh one (Scr_AllocArray), so the next game's scripts start with empty per-player data.
    void SV_FreeClientScriptPers()
    {
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            if (cl.state < 3)
                continue;
            GscVariable.RemoveRefToObject(inst, (uint)cl.scriptId);
            cl.scriptId = 0;
            cl.scriptId = (int)GscVariable.Scr_AllocArray(inst);
        }
    }
}
