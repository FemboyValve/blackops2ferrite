using System.Buffers.Binary;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-server-animation")]
    static void ServerAnimationRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        var inst = game.inst;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        var priorMemory = inst.scriptMemory;
        var priorObserver = inst.OpcodeObserver;
        const uint code = 0x1000;
        inst.scriptMemory = new GscScriptMemory(database, null);
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "server animation notetrack wait fixture");
        memory.Span(code, 32).Clear();
        ushort name = (ushort)game.sl.SL_GetString("server_animation_note\0"u8, 0, 4);
        ushort track = (ushort)game.sl.SL_GetString("server_animation_track\0"u8, 0, 4);
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), name);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf;
        memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        const int number = 32;
        uint entity = T6GameMemory.Ent(number);
        T6ServerDObj? previousObj = game.Com_GetServerDObj(number);
        T6ServerDObj? previousNestedObj = game.Com_GetServerDObj(number + 1);
        var previousPool = game.actorAnimPool;
        var pool = new T6XAnimInfoPool(new ServerAnimationStrings(game));
        game.actorAnimPool = pool;
        var anims = new T6XAnims("server_animation_fixture", 2);
        anims.Blend(0, "root", 1, 1, 0);
        anims.Create(1, new T6XAnimParts { Name = "fixture", Frequency = 1, Notify = [new(track, 0.025f)] });
        var tree = new T6XAnimTree(anims, pool);
        var obj = new T6XAnimDObj { Tree = tree, EntNum = number + 1 };
        game.serverDObjs_[number] = new T6ServerDObj { Entity = number, ActorAnimationTree = tree };
        ushort thread = 0;
        uint? wakeTime = null;
        inst.OpcodeObserver = (instance, position, opcode, top) =>
        {
            priorObserver?.Invoke(instance, position, opcode, top);
            if (position == code + 8) wakeTime = instance.gScrVarPub.time;
        };
        try
        {
            game.mem.I32(entity + GE.s_number) = number;
            game.mem.U8(entity + GE.r_inuse) = 1;
            game.mem.U32(entity + GE.flags) = 0;
            thread = GscVm.Scr_ExecEntThreadNum(inst, number, 0, code, 0, 0);
            rig.Check((inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) == VarType.VAR_NOTIFY_THREAD,
                "actual entity script waits for the animation notify");
            tree.XAnimSetGoalWeight(obj, 1, 1, 0, 1, name);
            uint clock = inst.gScrVarPub.time;
            game.G_DObjInitActorServerTime(entity, 0.05f);
            game.mem.U32(entity + GE.flags) = 0x2000;
            game.G_DObjUpdateActorServerTimeIfLive(entity);
            rig.Check(wakeTime == null, "flag2000 excludes live server-time notification update");
            game.mem.U32(entity + GE.flags) = 0;
            game.G_DObjUpdateActorServerTimeIfLive(entity);
            rig.Check(wakeTime == clock && inst.gScrVarPub.time == clock,
                "real clip notetrack wakes and pumps its entity VM thread before advancing script time");
            rig.Check(pool.ServerNotifyList == null,
                "temporary server notify list retires after script delivery");
            rig.Check((inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) != VarType.VAR_NOTIFY_THREAD,
                "animation notify removes actual entity wait registration");
            // Fixed0.05 update and elapsed-frame old-time are distinct owners.
            var leaf = tree.ChildrenOf(tree.Root!).Single();
            rig.CheckEqual(leaf.CurrentAnimTime, 0.05f, "server update uses retail fixed50ms delta");
            game.G_DObjInitActorServerTime(entity, 0.1f);
            rig.CheckEqual(leaf.OldTime, 0.05f, "old-time phase retains the prior animation time");

            GscVariable.RemoveRefToObject(inst, thread);
            thread = 0;
            tree.XAnimFreeTree();
            // A real notified VM thread recursively enters the production
            // updater through its opcode observer. Two clip notes make native
            // outer-tail clearing observable; this is an owner fixture.
            anims.Entries[1].Parts!.Notify = [new(track, 0.025f), new(track, 0.035f)];
            tree = new T6XAnimTree(anims, pool);
            obj = new T6XAnimDObj { Tree = tree, EntNum = number + 1 };
            game.serverDObjs_[number]!.ActorAnimationTree = tree;
            game.serverDObjs_[number + 1] = null;
            bool nested = false;
            inst.OpcodeObserver = (instance, position, opcode, top) =>
            {
                priorObserver?.Invoke(instance, position, opcode, top);
                if (position != code + 8 || nested) return;
                nested = true;
                var outer = pool.ServerNotifyList!;
                rig.CheckEqual(outer.Notifies.Count, 2, "real animation queues both notetracks before VM delivery");
                game.G_DObjUpdateActorServerTime(T6GameMemory.Ent(number + 1));
                rig.Check(outer.Notifies.Count == 0 && pool.ServerNotifyList == null,
                    "recursive absent-DObj update releases outer queue and leaves native global list null");
            };
            thread = GscVm.Scr_ExecEntThreadNum(inst, number, 0, code, 0, 0);
            tree.XAnimSetGoalWeight(obj, 1, 1, 0, 1, name);
            game.G_DObjInitActorServerTime(entity, 0.05f);
            game.G_DObjUpdateActorServerTimeIfLive(entity);
            rig.Check(nested && pool.ServerNotifyList == null, "real VM wake executes recursive server update with coherent list retirement");

            GscVariable.RemoveRefToObject(inst, thread);
            thread = GscVm.Scr_ExecEntThreadNum(inst, number, 0, code, 0, 0);
            // No current list: native direct delivery wakes the wait, and its
            // caller pumps the thread separately without advancing VM time.
            anims.Entries[1].Parts!.Notify = [new(track, 0.075f)];
            tree.DObjInitServerTime(obj, 0.05f);
            tree.DObjUpdateServerTime(obj, 0.05f, true);
            rig.Check((inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) != VarType.VAR_NOTIFY_THREAD,
                "no-list server notification directly removes actual entity wait");
            GscVm.Scr_RunCurrentThreads(inst);
        }
        finally
        {
            if (thread != 0) GscVariable.RemoveRefToObject(inst, thread);
            tree.XAnimFreeTree();
            game.sl.SL_RemoveRefToString(name);
            game.sl.SL_RemoveRefToString(track);
            game.serverDObjs_[number] = previousObj;
            game.serverDObjs_[number + 1] = previousNestedObj;
            game.actorAnimPool = previousPool;
            memory.Unmap(code);
            inst.scriptMemory = priorMemory;
            inst.OpcodeObserver = priorObserver;
        }
    }
}
