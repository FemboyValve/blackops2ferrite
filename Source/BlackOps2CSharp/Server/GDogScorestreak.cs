using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// K9 Unit (dogs_mp) scorestreak actor builtin(s) and MP dog helpers.
//
// Audit of retail MP dog paths (actor_dog_exposed.cpp, bg_actor_dog.cpp) vs
// our GActor*.cs files:
//   - Actor_Dog_Exposed_Think (server 00797530) and all dog exposed helpers
//     (PredictPosition, GetEnemyPos, ShouldAttack, SetMeleeAttackSpot,
//     IsEnemyInAttackRange, Attack, ObstacleInPath, GetDeltaTurnYaw,
//     ShouldTurn) are already ported in GActorThink.cs with MP branches
//     ((SessionModeState & 0x10) == 0).
//   - Missing script builtin called by maps/mp/killstreaks/_dogs.gsc:dog_leave:
//     clearentitytarget (t6mp 00909b90 / server 007ab510), implemented below.
//   - Known MP dog traps in existing shared files (not modified here):
//     * GActorAnimationState.cs:23 (BG_Actor_UpdateAnimationState traps on MP
//       when (SessionModeState & 0x10) == 0; MP dogs use BG_Dog_UpdateAnimationState
//       / AIDogAnimationFuncTable from bg_actor_dog.cpp).
//     * GActorTargetSelection.cs:49 (Sentient_PreflightEye traps on MP actors
//       and vehicles, even though Sentient_GetEye in GPlayerBuiltins.cs supports both).
//     * GActorSpawn.cs:204 (Actor_FinishSpawningAll omits MP actor spawning).
// ============================================================================

internal sealed partial class T6ServerGame
{
    internal void RegisterDogScorestreakBuiltins()
    {
        // t6mp 00909b90 (server 007ab510): ActorCmd_ClearEntityTarget (clearentitytarget)
        Method(0x00909b90, (g, e) => g.ActorCmd_ClearEntityTarget(e));
    }

    // ===== t6mp 00909b90 (server 007ab510): ActorCmd_ClearEntityTarget =====
    // If the actor's sentient has a scriptTargetEnt (+0x40) that is also its current targetEnt (+0x3c),
    // clears the enemy via Sentient_SetEnemy(sentient, 0, true, true) (and in MP clears the actor's
    // navigation path, matching retail 007ab510's `(sSessionModeState & 0x10) == 0 -> Path_Clear`).
    // Then reloads actor->sentient, clears scriptTargetEnt (+0x40) and zeros scriptTargetTag (+0x44).
    internal void ActorCmd_ClearEntityTarget(scr_entref_t entref)
    {
        uint actor = Actor_ScriptMethodOwner(entref);
        uint sentient = mem.U32(actor + 8);
        ushort scriptTargetHandle = mem.U16(sentient + 0x40);
        if (scriptTargetHandle != 0)
        {
            ushort targetHandle = mem.U16(sentient + 0x3c);
            uint targetEnt = targetHandle == 0 ? 0 : T6GameMemory.Ent(targetHandle - 1);
            if (targetEnt == T6GameMemory.Ent(scriptTargetHandle - 1))
            {
                Sentient_SetEnemy(sentient, 0, true, true);
                if ((env_.SessionModeState() & 0x10) == 0)
                    Actor_ClearPath(actor);
            }
        }
        uint selfSentient = mem.U32(actor + 8);
        EntHandle_SetEnt(selfSentient + 0x40, 0);
        mem.U16(selfSentient + 0x44) = 0;
    }
}
