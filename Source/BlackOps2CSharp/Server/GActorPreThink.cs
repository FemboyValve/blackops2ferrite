namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Original ZM006b6d10..006b6dac. The original counter has one direct code
    // reference (this increment) and static zero initialization. Keep its lifetime
    // on the game instance; no unauthenticated frame/actor-init reset is inserted.
    int actorThreatUpdateCount;

    void Actor_PreThink(uint actor)
    {
        if (mem.I32(actor + 0x48) == level_time) return;
        mem.I32(actor + 0x48) = level_time;
        ushort favorite = mem.U16(actor + 0xa6c);
        if (favorite != 0)
            Actor_GetPerfectInfo(actor, LevelU32(GL.level_locals_t.sentients) + (uint)(favorite - 1) * SentientSize);
        uint depth = Actor_StateDepth(actor);
        if (mem.I32(actor + 0x28 + depth * 4) == 100 && Actor_GetTargetEntity(actor) == 0)
        {
            actorThreatUpdateCount = unchecked(actorThreatUpdateCount + 1);
            mem.I32(actor + 0xa68) = level_time;
        }
        mem.U8(actor + 0x1ab) = 0;
        mem.U8(actor + 0x1a9) = mem.U8(actor + 0x1a8);
        mem.U8(actor + 0x1a8) = 0;
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePrethinkSight)) Actor_UpdateSight(actor);
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePrethinkThreat))
        {
            Actor_Threat(actor);
            Actor_UpdateLastEnemySightPos(actor);
        }
    }
}
