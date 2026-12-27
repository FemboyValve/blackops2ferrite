using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-exposed-reaction")]
    static void ActorExposedReactionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = self;
        var inst = game.inst;
        // The oracle seeds post-animation VM type. Preserve the isolated rig's
        // actual object slot while comparing that disclosed seam's tail cases.
        uint previousType = inst.gScrVarGlob.objectVariableValue[123].w;
        try
        {
            foreach (var fixture in T6ActorExposedReactionOracle.Cases)
            {
                game.mem.U16(self + 0x38) = fixture.Synced;
                game.mem.U16(self + 0x3c) = fixture.Target;
                game.mem.U16(actor + 0x504) = fixture.Thread;
                game.mem.U8(actor + 0xa4c) = 7;
                game.mem.I32(actor + 0x1b4) = 9;
                inst.gScrVarGlob.objectVariableValue[123].w = fixture.Type | 0x780;
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(0x1b4), fixture.Orientation);
                expected[0xa4c] = fixture.Reaction;
                game.Actor_ExposedReactionAfterAnimation(actor);
                rig.Check(expected.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                    $"original reaction tail synced{fixture.Synced}/thread{fixture.Thread}/type{fixture.Type}/target{fixture.Target}");
            }
            game.mem.U16(actor + 0x504) = 0;
            inst.gScrVarGlob.objectVariableValue[123].w = previousType;
            game.mem.U16(self + 0x38) = game.mem.U16(self + 0x3c) = 0;
            game.mem.I32(actor + 0xc) = 0;
            byte[] beforeUnsupported = game.mem.Bytes(actor, ActorSize).ToArray();
            uint beforeClock = inst.gScrVarPub.time;
            bool refused = false;
            try { game.Actor_ZombieExposedReaction(actor); }
            catch (T6GameTrap) { refused = true; }
            rig.Check(refused && beforeClock == inst.gScrVarPub.time &&
                beforeUnsupported.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "unsupported reaction species rejects before actor or VM mutation");
            game.mem.I32(actor + 0xc) = 2;
            game.mem.U8(actor + 0xa4c) = 7;
            game.Actor_ZombieExposedReaction(actor);
            uint descriptor = game.mem.U32(actor + 0x508);
            rig.Check(descriptor != 0 && game.Actor_AnimationDescriptor(descriptor) == new ActorAnimationScript(0, 0, 0),
                "actual species2 reaction uses original initialized empty descriptor");
            rig.Check(game.mem.U16(actor + 0x504) == 0 && game.mem.U8(actor + 0xa4c) == 0 &&
                game.mem.I32(actor + 0x1b4) == 3 && game.mem.I32(actor + 0x528) == 4,
                "whole reaction runs actual animation owner, clears absent-thread reaction and orients to enemy");
            game.Actor_ZombieExposedReaction(actor);
            rig.Check(game.mem.U32(actor + 0x508) == descriptor, "reaction descriptor identity survives repeated substate execution");

            // Real animation VM wait and retirement, independent of CPU seams.
            using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
            var oldMemory = inst.scriptMemory;
            inst.scriptMemory = new GscScriptMemory(database, null);
            const uint code = 0x1000;
            var memory = inst.scriptMemory.Memory;
            memory.Map(code, 32, "reaction predecessor animation entity wait");
            memory.Span(code, 32).Clear();
            memory.Span(code, 32)[0] = GscOp.OP_ClearParams;
            memory.Span(code, 32)[1] = GscOp.OP_CheckClearParams;
            memory.Span(code, 32)[2] = GscOp.OP_GetString;
            BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const["killanimscript"]);
            memory.Span(code, 32)[6] = GscOp.OP_GetSelf;
            memory.Span(code, 32)[7] = GscOp.OP_WaitTill;
            memory.Span(code, 32)[8] = GscOp.OP_End;
            try
            {
                uint predecessor = game.Actor_RegisterAnimationScript(new(code, 0, 0));
                game.Actor_SetAnimScript(actor, predecessor, 1, 3);
                ushort thread = game.mem.U16(actor + 0x504);
                rig.Check(thread != 0 && game.Actor_IsAnimScriptAlive(actor), "real authored entity wait owns a live animation thread");
                game.mem.U16(self + 0x38) = 1;
                game.Actor_ZombieExposedReaction(actor);
                rig.Check(game.mem.U32(actor + 0x50c) == predecessor && game.mem.U32(actor + 0x508) == descriptor &&
                    game.mem.U16(actor + 0x504) == 0 && game.mem.I32(actor + 0x1b4) == 1,
                    "whole reaction retires predecessor through actual killanimscript and preserves synced orientation");
                rig.Check((inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) == VarType.VAR_FREE,
                    "reaction switch releases the predecessor's wait and retained VM reference");
            }
            finally
            {
                game.Actor_KillAnimScript(actor);
                GscVm.Scr_IncTime(inst);
                memory.Unmap(code);
                inst.scriptMemory = oldMemory;
            }
        }
        finally
        {
            inst.gScrVarGlob.objectVariableValue[123].w = previousType;
            game.mem.U16(actor + 0x504) = 0;
            game.mem.U16(self + 0x38) = game.mem.U16(self + 0x3c) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.mem.U32(actor + 0x508) = game.mem.U32(actor + 0x50c) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(self);
            game.G_FreeEntity(target);
            game.G_FreeEntity(entity);
        }
    }
}
