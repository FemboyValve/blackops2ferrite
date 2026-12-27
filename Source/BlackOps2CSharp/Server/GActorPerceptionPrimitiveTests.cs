using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-sentient-eye")]
    static void ZombiesSentientEyeRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        int savedSession = rig.ClientEngine.sessionModeState, savedMode = rig.ClientEngine.gameModeState;
        try
        {
            rig.SetModes(0x10, 0);
            game.TestInitializeSentientPool();
            game.G_InitActors();
            uint actor = game.Actor_Alloc(), entity = game.G_Spawn();
            uint sentient = game.Sentient_Alloc(entity);
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.WriteVec(actor + 0x170, [0.25f, -0.5f, 0.75f]);
            game.WriteVec(actor + 0x244, [1f, 2f, 3f]);
            game.mem.I32(actor + 0x240) = 0;
            // Three complete unchanged ZM00495110 actor-branch executions are
            // recorded in sentient-eye/oracle.json. Their DObj/tag input is absent.
            foreach (var fixture in new[]
            {
                (Time: 1234, Origin: new float[] {10f, 20f, 30f}, Eye: new float[] {10f, 20f, 94f}),
                (Time: 1234, Origin: new float[] {40f, 50f, 60f}, Eye: new float[] {10f, 20f, 94f}),
                (Time: 1235, Origin: new float[] {40f, 50f, 60f}, Eye: new float[] {40f, 50f, 124f})
            })
            {
                game.level_time = fixture.Time;
                game.WriteVec(entity + GE.r_currentOrigin, fixture.Origin);
                byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
                rig.Check(game.Sentient_GetEye(sentient).SequenceEqual(fixture.Eye),
                    "sentient actor eye matches unchanged ZM dispatch/cache execution");
                rig.CheckEqual(game.mem.I32(actor + 0x240), fixture.Time,
                    "sentient eye retains native cache timestamp");
                rig.Check(game.mem.Bytes(actor, 0x240).SequenceEqual(before.AsSpan(0, 0x240)) &&
                    game.mem.Bytes(actor + 0x25c, ActorSize - 0x25c).SequenceEqual(before.AsSpan(0x25c)),
                    "sentient eye preserves complete actor record outside cache");
            }
            rig.SetModes(0, 0);
            rig.Check(game.Sentient_GetEye(sentient).SequenceEqual(new float[] {40f, 50f, 124f}),
                "MP actor eye uses Actor_UpdateEyeInformation + eyeInfo.pos (server 007be520)");
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(sentient);
            game.G_FreeEntity(entity);
        }
        finally { rig.SetModes(savedSession, savedMode); }
    }

    [HudSuite("zombies-actor-perception-primitives")]
    static void ZombiesActorPerceptionPrimitiveRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), entity = game.G_Spawn(), targetEntity = game.G_Spawn();
        uint own = game.Sentient_Alloc(entity), target = game.Sentient_Alloc(targetEntity);
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = own;
        foreach (var fixture in T6ZombiesActorPerceptionOracle.Eyes)
        {
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            Span<float> matrix = stackalloc float[12];
            matrix[0] = BitConverter.UInt32BitsToSingle(fixture.X);
            matrix[1] = BitConverter.UInt32BitsToSingle(fixture.Y);
            matrix[2] = 7f; matrix[9] = 11f; matrix[10] = -17f; matrix[11] = 23f;
            game.Actor_StoreEyeTagInformation(actor, matrix);
            for (uint k = 0; k < 6; ++k)
                rig.CheckEqual(game.mem.U32(actor + 0x244 + k * 4), fixture.Expected[k], "eye tag output matches unchanged retail SSE instructions");
            rig.Check(game.mem.Bytes(actor, 0x244).SequenceEqual(before.AsSpan(0, 0x244)) &&
                game.mem.Bytes(actor + 0x25c, ActorSize - 0x25c).SequenceEqual(before.AsSpan(0x25c)),
                "eye tag owner preserves the complete record outside its output");
        }
        game.level_time = 1234;
        game.mem.I32(actor + 0x240) = 0;
        game.WriteVec(entity + GE.r_currentOrigin, [10f, 20f, 30f]);
        game.WriteVec(actor + 0x170, [0.25f, -0.5f, 0.75f]);
        game.Actor_UpdateEyeInformation(actor);
        rig.Check(game.ReadVec(actor + 0x244).SequenceEqual(new float[] {10f, 20f, 94f}), "absent actual DObj/tag uses entity origin plus retail 64 height");
        rig.Check(game.ReadVec(actor + 0x250).SequenceEqual(new float[] {0.25f, -0.5f, 0.75f}), "fallback preserves look direction without horizontal normalization");
        rig.CheckEqual(game.mem.I32(actor + 0x240), 1234, "eye owner stamps actual server time");
        game.WriteVec(entity + GE.r_currentOrigin, [40f, 50f, 60f]);
        game.Actor_UpdateEyeInformation(actor);
        rig.CheckEqual(game.mem.F32(actor + 0x244), 10f, "same-frame eye cache short circuits changed entity origin");
        ++game.level_time;
        game.Actor_UpdateEyeInformation(actor);
        rig.CheckEqual(game.mem.F32(actor + 0x244), 40f, "next server time refreshes the owned eye cache");

        game.level_time = 2000;
        game.mem.I32(actor + 0xa00) = 3;
        uint info = game.Actor_SentientInfo(actor, target);
        foreach (var fixture in T6ZombiesActorPerceptionOracle.Visibility)
        {
            game.mem.Bytes(info, ActorSentientInfoSize).Fill(0x55);
            game.level_time = fixture.Time;
            game.Actor_StoreVisibilityRecord(actor, target, fixture.Visible);
            rig.CheckEqual(Convert.ToHexString(game.mem.Bytes(info, ActorSentientInfoSize)), fixture.Expected,
                "complete visibility record matches unchanged retail writer, preserving last-visible time on false");
        }
        game.level_time = 2000;
        game.mem.I32(info + 0x10) = 1001;
        rig.Check(game.Actor_RequiresFovCheck(actor, target), "unrelated sentient requires FOV despite recent knowledge");
        game.mem.U16(actor + 0xa6c) = checked((ushort)((target - game.LevelU32(GL.level_locals_t.sentients)) / SentientSize + 1));
        rig.Check(!game.Actor_RequiresFovCheck(actor, target), "favorite handle resolves actual pool slot and recent alert bypasses FOV");
        game.mem.I32(info + 0x10) = 1000;
        rig.Check(game.Actor_RequiresFovCheck(actor, target), "exact thousand millisecond age requires FOV");
        game.mem.I32(info + 0x10) = 2001;
        rig.Check(!game.Actor_RequiresFovCheck(actor, target), "future timestamp retains retail signed subtraction semantics");
        game.mem.I32(actor + 0xa00) = 2;
        rig.Check(game.Actor_RequiresFovCheck(actor, target), "low alert requires FOV even for favorite");
        game.mem.I32(actor + 0xa00) = 3;
        game.mem.U16(actor + 0xa6c) = 0;
        // Raw handle fixture exercises the resolver only; no production enemy is
        // installed, and the handle is removed before sentient retirement.
        game.mem.U16(own + 0x3c) = checked((ushort)(game.mem.I32(targetEntity + GE.s_number) + 1));
        rig.CheckEqual(game.Actor_GetTargetSentient(actor), target, "target resolver consumes actual entity handle and sentient association");
        rig.Check(!game.Actor_RequiresFovCheck(actor, target), "recent current target bypasses FOV");
        game.mem.U16(own + 0x3c) = 0;
        rig.CheckEqual(game.Actor_GetTargetSentient(actor), 0u, "zero target handle resolves no sentient");

        var intervalDvar = game.Dvar("ai_threatUpdateInterval") ??
            game.Dvars.Dvar_RegisterInt("ai_threatUpdateInterval"u8, 500, 0, int.MaxValue, 0, "");
        int oldInterval = game.DvarInt("ai_threatUpdateInterval");
        try
        {
            foreach (var fixture in T6ZombiesActorPerceptionOracle.Threats)
            {
                game.Dvars.Dvar_SetIntFromSource(intervalDvar, fixture.Interval, DvarSetSource.Internal);
                game.level_time = fixture.Time;
                game.mem.I32(actor + 0xa68) = fixture.Old;
                rig.CheckEqual(game.Actor_ScheduleThreatUpdate(actor), fixture.Expected, "threat schedule matches unchanged retail signed IDIV instructions");
            }
            game.Dvars.Dvar_SetIntFromSource(intervalDvar, 0, DvarSetSource.Internal);
            game.level_time = 0;
            game.mem.I32(actor + 0xa68) = 0;
            bool failed = false;
            try { game.Actor_ScheduleThreatUpdate(actor); } catch (DivideByZeroException) { failed = true; }
            rig.Check(failed, "zero-interval direct misuse fails instead of inventing a cadence");
        }
        finally { game.Dvars.Dvar_SetIntFromSource(intervalDvar, oldInterval, DvarSetSource.Internal); }
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
        game.Actor_ReleaseUnbound(actor);
        game.Sentient_Free(own); game.Sentient_Free(target);
        game.G_FreeEntity(entity); game.G_FreeEntity(targetEntity);
    }
}
