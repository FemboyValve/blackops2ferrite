using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-animation-scripts")]
    static void ActorAnimationScriptsRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        var inst = game.inst;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        var priorMemory = inst.scriptMemory;
        var priorObserver = inst.OpcodeObserver;
        uint priorFlashed = game.g_scr_data.zombieAnim[7];
        ushort priorFlashedName = game.g_scr_data.zombieAnimName[7];
        uint? scriptClock = null;
        inst.OpcodeObserver = (instance, position, opcode, top) =>
        {
            priorObserver?.Invoke(instance, position, opcode, top);
            if (position == 0x1000) scriptClock = instance.gScrVarPub.time;
        };
        inst.scriptMemory = new GscScriptMemory(database, null);
        const uint code = 0x1000;
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "animation lifecycle wait/notify fixture");
        memory.Span(code, 32).Clear();
        // Real compiled entry protocol and entity waittill, followed by End.
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const["killanimscript"]);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf;
        memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        uint entity = T6GameMemory.Ent(32);
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.I32(entity + GE.s_number) = 32;
        game.mem.U8(entity + GE.r_inuse) = 0;
        try
        {
            uint script = game.Actor_RegisterAnimationScript(new(code, 0, 0));
            uint clock = inst.gScrVarPub.time;
            game.Actor_SetAnimScript(actor, script, 2, 3);
            rig.Check(scriptClock == (unchecked(clock - 1) & 0x00ffffff),
                "real script entry observes retail decrement with high VM clock byte cleared");
            ushort thread = game.mem.U16(actor + 0x504);
            rig.Check(thread != 0 && ThreadType(thread) == VarType.VAR_NOTIFY_THREAD,
                "real animation thread retains its VM handle while waiting on its entity");
            game.mem.I32(actor + 0x52c) = 7;
            game.Actor_SetAnimScript(actor, script, 2, 3);
            rig.Check(game.mem.U16(actor + 0x504) == thread && game.mem.I32(actor + 0x528) == 7,
                "same descriptor preserves retained thread and script-selected animation mode");
            game.mem.U32(actor + 0x2b0) = 123;
            game.Actor_KillAnimScript(actor);
            rig.Check(game.mem.U16(actor + 0x504) == 0 && game.mem.U32(actor + 0x508) == 0 &&
                game.mem.U32(actor + 0x50c) == script && game.mem.U8(actor + 0x522) == 0 && game.mem.U32(actor + 0x2b0) == 0,
                "kill preserves descriptor for end callback and clears only owned thread/run-to fields");
            rig.Check(ThreadType(thread) != VarType.VAR_NOTIFY_THREAD,
                "actual killanimscript entity notify removes the VM wait registration");
            GscVm.Scr_IncTime(inst);
            rig.Check(ThreadType(thread) == VarType.VAR_FREE,
                "notified thread completes and last retained reference has been released");
            game.mem.U32(actor + 0x2b0) = 321;
            game.mem.U8(actor + 0x522) = 1;
            game.Actor_KillAnimScript(actor);
            rig.Check(game.mem.U32(actor + 0x2b0) == 321 && game.mem.U32(actor + 0x50c) == script && game.mem.U8(actor + 0x522) == 1,
                "no-current/no-thread branch preserves previous descriptor, termination flag and run-to override");
            game.mem.U32(actor + 0x508) = script;
            game.Actor_KillAnimScript(actor);
            rig.Check(game.mem.U32(actor + 0x2b0) == 321 && game.mem.U8(actor + 0x522) == 0,
                "descriptor-without-thread branch resets previous termination without clearing run-to override");
            game.mem.U32(actor + 0x508) = uint.MaxValue;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            bool refused = false;
            try { game.Actor_KillAnimScript(actor); }
            catch (T6GameTrap) { refused = true; }
            rig.Check(refused && before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "foreign descriptor fails cleanup preflight before partial actor mutation");
            game.mem.U32(actor + 0x508) = 0;
            game.mem.U8(entity + GE.r_inuse) = 1;
            uint time = inst.gScrVarPub.time;
            game.Actor_SetAnimScript(actor, script, 2, 3);
            rig.Check(time == inst.gScrVarPub.time && game.mem.U32(actor + 0x508) == script && game.mem.U16(actor + 0x504) != 0,
                "live entity without a DObj follows retail no-op update and retains the actual animation thread");
            game.Actor_KillAnimScript(actor);
            GscVm.Scr_IncTime(inst);
            game.mem.I32(actor + 0xc) = 2;
            game.mem.I32(actor + 0x1b4) = 17;
            game.g_scr_data.zombieAnim[7] = 0;
            before = game.mem.Bytes(actor, ActorSize).ToArray();
            time = inst.gScrVarPub.time;
            refused = false;
            try { game.Actor_ZombieExposedFlashBanged(actor); }
            catch (T6GameTrap) { refused = true; }
            rig.Check(refused && time == inst.gScrVarPub.time && before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "missing authored flashed descriptor fails before actor or VM clock publication");
            game.g_scr_data.zombieAnim[7] = code;
            game.g_scr_data.zombieAnimName[7] = game.scr_const["killanimscript"];
            game.Actor_ZombieExposedFlashBanged(actor);
            uint flashed = game.mem.U32(actor + 0x508);
            thread = game.mem.U16(actor + 0x504);
            rig.Check(flashed != 0 && thread != 0 && ThreadType(thread) == VarType.VAR_NOTIFY_THREAD &&
                game.Actor_AnimationDescriptor(flashed).Function == code &&
                game.Actor_AnimationDescriptor(flashed).EndFunction == 0,
                "flashed resolves loaded species2 Main/Name into a retained typed descriptor and real VM thread");
            rig.Check(game.mem.I32(actor + 0x1b4) == 1 && game.mem.U8(actor + 0x520) == 0 &&
                game.mem.I32(actor + 0x528) == 4,
                "whole flashed leaf selects move mode0, animation mode4 and code orientation1");
            game.mem.I32(actor + 0x52c) = 7;
            game.Actor_ZombieExposedFlashBanged(actor);
            rig.Check(game.mem.U32(actor + 0x508) == flashed && game.mem.U16(actor + 0x504) == thread &&
                game.mem.I32(actor + 0x528) == 7,
                "repeated flashed substate retains descriptor identity and existing authored wait thread");
            game.Actor_KillAnimScript(actor);
            GscVm.Scr_IncTime(inst);
            rig.Check(ThreadType(thread) == VarType.VAR_FREE,
                "flashed retirement notifies and releases its actual entity wait thread");
        }
        finally
        {
            game.g_scr_data.zombieAnim[7] = priorFlashed;
            game.g_scr_data.zombieAnimName[7] = priorFlashedName;
            memory.Unmap(code);
            inst.scriptMemory = priorMemory;
            inst.OpcodeObserver = priorObserver;
            game.mem.Clear(actor, ActorSize);
            game.mem.U8(entity + GE.r_inuse) = 0;
            game.G_InitActors();
        }
        uint ThreadType(ushort thread) => inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK;
    }
}
