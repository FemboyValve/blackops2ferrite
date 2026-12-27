using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-prethink")]
    static void ZombiesActorPreThinkComposition(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        int counterBefore = game.actorThreatUpdateCount;
        game.actorThreatUpdateCount = 0;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), other = game.Sentient_Alloc(target), actor = game.Actor_Alloc();
        _ = game.Dvar("ai_threatUpdateInterval") ?? game.Dvars.Dvar_RegisterInt("ai_threatUpdateInterval"u8, 500, 0, int.MaxValue, 0, "");
        _ = game.Dvar("ai_debugThreatSelection") ?? game.Dvars.Dvar_RegisterBool("ai_debugThreatSelection"u8, false, 0, "");
        int intervalBefore = game.DvarInt("ai_threatUpdateInterval");
        bool debugBefore = game.DvarBool("ai_debugThreatSelection");
        uint client = T6GameMemory.Client(0);
        byte[] clientBefore = game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
        try
        {
            game.Dvars.Dvar_SetIntFromSource(game.Dvar("ai_threatUpdateInterval"), 500, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(game.Dvar("ai_debugThreatSelection"), false, DvarSetSource.Internal);
            game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = self;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.mem.I32(target + GE.health) = 100;
            game.mem.I32(self + 4) = game.mem.I32(other + 4) = 1;
            game.level_time = 3000;
            // Same-frame return precedes even favorite/state validation.
            game.mem.I32(actor + 0x48) = 3000;
            game.mem.U16(actor + 0xa6c) = ushort.MaxValue;
            game.mem.U32(actor + 0x40) = uint.MaxValue;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            game.Actor_PreThink(actor);
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before) && game.actorThreatUpdateCount == 0,
                "same-frame PreThink preserves complete actor bytes before unsupported downstream input");
            game.mem.U16(actor + 0xa6c) = 0;
            for (uint depth = 0; depth < 6; ++depth)
            {
                game.level_time = 3001 + (int)depth;
                game.mem.U32(actor + 0x40) = depth;
                game.mem.I32(actor + 0x28 + depth * 4) = 100;
                game.mem.U8(actor + 0x1a8) = (byte)(depth + 1); game.mem.U8(actor + 0x1ab) = 0xff;
                game.Actor_PreThink(actor);
                rig.CheckEqual(game.actorThreatUpdateCount, (int)depth + 1, "every real stack depth admits targetless combat threat update");
                rig.CheckEqual(game.mem.I32(actor + 0xa68), game.level_time + 500, "real Threat cadence consumes PreThink timestamp");
                rig.Check(game.mem.U8(actor + 0x1a8) == 0 && game.mem.U8(actor + 0x1a9) == depth + 1 && game.mem.U8(actor + 0x1ab) == 0,
                    "orientation flags retain original byte copy and clear policy");
            }
            game.actorThreatUpdateCount = int.MaxValue;
            ++game.level_time; game.Actor_PreThink(actor);
            rig.CheckEqual(game.actorThreatUpdateCount, int.MinValue, "original threat counter wraps signed increment");
            game.mem.I32(actor + 0x28 + 5 * 4) = 101;
            game.mem.I32(actor + 0xa68) = game.level_time + 1000;
            ++game.level_time; game.Actor_PreThink(actor);
            rig.CheckEqual(game.actorThreatUpdateCount, int.MinValue, "noncombat substate does not force threat cadence");

            // Favorite is a sentient handle, while the authored script target is an
            // entity handle. Actual PerfectInfo, Threat, SetEnemy and last-sight
            // owners run, without callback hooks or active actor publication.
            game.mem.U16(actor + 0xa6c) = (ushort)((other - game.LevelU32(GL.level_locals_t.sentients)) / SentientSize + 1);
            game.mem.U32(target + GE.client) = client;
            game.mem.Clear(client, T6GameMemory.GCLIENT_SIZE);
            game.mem.I32(client + GL.playerState_s.deltaTime) = 1;
            game.WriteVec(client + GL.playerState_s.origin, [40, 50, 60]);
            game.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 8;
            game.WriteVec(target + GE.r_currentOrigin, [4, 5, 6]);
            game.mem.F32(self + 0x48) = 1;
            game.EntHandle_SetEnt(self + 0x40, target);
            game.Dvars.Dvar_SetIntFromSource(game.Dvar("ai_threatUpdateInterval"), 0, DvarSetSource.Internal);
            uint info = game.Actor_SentientInfo(actor, other);
            ++game.level_time;
            game.mem.U8(info) = 1; game.mem.I32(info + 8) = game.level_time;
            game.Actor_PreThink(actor);
            rig.CheckEqual(game.mem.I32(info + 0x10), game.level_time, "favorite resolves real sentient information producer");
            rig.CheckEqual(game.Actor_GetTargetEntity(actor), target, "PreThink executes actual script-target selection and SetEnemy");
            rig.Check(game.mem.U8(actor + 0x408) == 1 && game.mem.F32(actor + 0x40c) == 40 && game.mem.F32(actor + 0x414) == 68,
                "actual last-sight tail observes target and real player eye produced in this composition");
        }
        finally
        {
            game.actorThreatUpdateCount = counterBefore;
            game.Dvars.Dvar_SetIntFromSource(game.Dvar("ai_threatUpdateInterval"), intervalBefore, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(game.Dvar("ai_debugThreatSelection"), debugBefore, DvarSetSource.Internal);
            game.EntHandle_SetEnt(self + 0x3c, 0); game.EntHandle_SetEnt(self + 0x40, 0);
            game.mem.U16(actor + 0xa6c) = 0;
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0; game.Actor_ReleaseUnbound(actor);
            game.mem.U32(target + GE.client) = 0;
            game.Sentient_Free(other); game.Sentient_Free(self); game.G_FreeEntity(target); game.G_FreeEntity(entity);
            clientBefore.CopyTo(game.mem.Bytes(client, clientBefore.Length));
        }
    }
}
