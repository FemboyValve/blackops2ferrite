using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;
namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-goal-arrival")]
    static void ZombiesActorGoalArrivalRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game; game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn(), volume = game.G_Spawn();
        uint sentient = game.Sentient_Alloc(entity), actor = game.Actor_Alloc();
        var inst = game.inst; var priorMemory = inst.scriptMemory;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        var memory = inst.scriptMemory.Memory;
        memory.Map(0x1000, 64, "actual goal and run-to entity waiters");
        ushort goalThread = 0, runThread = 0;
        uint node = PathNodeAt(game.PathNodes, 0);
        byte[] savedNode = game.Database.Memory.Span(node, L.pathnode_t.Size).ToArray();
        try
        {
            foreach (var c in T6ActorGoalArrivalOracle.Cases)
            {
                game.mem.Clear(actor, ActorSize); game.mem.U32(actor) = 1;
                game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = sentient;
                game.WriteVec(actor + 0xb60, [0,0,0]); game.mem.F32(actor + 0xb78) = 10; game.mem.F32(actor + 0xb7c) = 20;
                game.WriteVec(actor + 0xb34, [0,0,0]); game.mem.F32(actor + 0xb4c) = 1; game.mem.F32(actor + 0xb50) = 1;
                game.WriteVec(entity + GE.r_currentOrigin, c.Origin.Select(BitConverter.UInt32BitsToSingle).ToArray());
                game.WriteVec(actor + 0x8d0, c.Final.Select(BitConverter.UInt32BitsToSingle).ToArray()); game.mem.I16(actor + 0x8c0) = c.Length;
                if (c.Handle) game.EntHandle_SetEnt(actor + 0xb88, target);
                game.mem.I32(actor + 0x2b0) = 7; game.WriteVec(actor + 0x2b4, [0,0,0]);
                rig.Check(game.Actor_IsAtScriptGoal(actor) == c.At, $"{c.Name}: whole unchanged original CPU arrival predicate");
                goalThread = Wait(0x1000, "goal"); runThread = Wait(0x1020, "runto_arrived");
                rig.Check(goalThread != 0 && runThread != 0 && IsWaiting(goalThread) && IsWaiting(runThread),
                    $"{c.Name}: genuine VM threads wait on their actual entity before notification");
                game.Actor_CheckNotify(actor);
                rig.Check(IsWaiting(goalThread) != c.Goal && IsWaiting(runThread) != c.RunTo,
                    $"{c.Name}: actual VM goal/run-to waiters match original CPU notification calls");
                rig.Check(game.mem.U32(actor + 0x2b0) == c.RunFlag, $"{c.Name}: real run-to flag matches original post-notify store");
                ReleaseWaiters(); game.EntHandle_SetEnt(actor + 0xb88, 0);
            }
            game.WriteVec(entity + GE.r_currentOrigin, [0,0,0]); game.mem.I16(actor + 0x8c0) = 0;
            game.WriteVec(actor + 0xb60, [0,0,0]); game.mem.F32(actor + 0xb78) = 10; game.mem.F32(actor + 0xb7c) = 20;
            game.WriteVec(actor + 0xb34, [50,0,0]); game.EntHandle_SetEnt(actor + 0xb88, target);
            rig.Check(!game.Actor_IsAtScriptGoal(actor), "retained real entity goal selects code goal rather than nearby script goal");
            game.EntHandle_SetEnt(actor + 0xb88, 0);
            game.mem.U8(volume + GE.r_svFlags) = 0x20; game.WriteVec(volume + GE.r_currentOrigin, [0,0,-10]); game.WriteVec(volume + GE.r_maxs, [5,5,20]);
            game.mem.U32(actor + 0xb84) = volume;
            rig.Check(game.Actor_IsAtScriptGoal(actor), "actual goal volume accepts entity point via retained cylinder contact");
            game.mem.I16(actor + 0x8c0) = 1; game.WriteVec(actor + 0x8d0, [6,0,0]);
            rig.Check(!game.Actor_IsAtScriptGoal(actor), "actual endpoint inside goal radius but outside real goal volume rejects arrival");
            game.mem.U32(actor + 0xb84) = 0; game.mem.I16(actor + 0x8c0) = 0;
            game.mem.I32(actor + 0x1b4) = 6; game.mem.I32(actor + 0x1c4) = 0; game.mem.U32(sentient + 0x64) = node;
            BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node, 4), 0); BinaryPrimitives.WriteUInt32LittleEndian(game.Database.Memory.Span(node + 4, 4), 0x8000);
            game.mem.F32(entity + 0x144) = 0;
            foreach (float yaw in new[] {0f, 19f, -19f, 20.01f, -20.01f, float.NaN})
            {
                BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node + 0x24, 4), BitConverter.SingleToInt32Bits(yaw));
                rig.Check(game.Actor_CheckGoalNotify(actor) == (yaw >= -20 && yaw <= 20), $"paired actual x87 yaw bounds for {yaw}");
            }
            BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node + 0x24, 4), BitConverter.SingleToInt32Bits(359f)); game.mem.F32(entity + 0x144) = 1;
            rig.Check(game.Actor_CheckGoalNotify(actor), "paired yaw wrapping accepts authored 359 vs actual entity 1");
            BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node + 0x24, 4), BitConverter.SingleToInt32Bits(90f)); game.mem.F32(entity + 0x144) = 0;
            BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node, 4), 2);
            rig.Check(game.Actor_CheckGoalNotify(actor), "actual type mask skips yaw requirement");
            BinaryPrimitives.WriteInt32LittleEndian(game.Database.Memory.Span(node, 4), 32);
            rig.Check(!game.Actor_CheckGoalNotify(actor), "x86 shift masks authored node type to five bits");
            BinaryPrimitives.WriteUInt32LittleEndian(game.Database.Memory.Span(node + 4, 4), 0);
            rig.Check(game.Actor_CheckGoalNotify(actor), "actual spawnflag controls yaw requirement");
        }
        finally
        {
            ReleaseWaiters(); inst.scriptMemory = priorMemory;
            savedNode.CopyTo(game.Database.Memory.Span(node, L.pathnode_t.Size));
            game.mem.U32(sentient + 0x64) = 0; game.EntHandle_SetEnt(actor + 0xb88, 0);
            game.mem.Clear(actor, ActorSize); game.Actor_ReleaseUnbound(actor); game.Sentient_Free(sentient); game.G_FreeEntity(entity); game.G_FreeEntity(target); game.G_FreeEntity(volume);
        }
        ushort Wait(uint code, string name)
        {
            memory.Span(code, 32).Clear(); memory.Span(code, 9)[0] = GscOp.OP_ClearParams; memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
            memory.Span(code, 9)[2] = GscOp.OP_GetString; BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const[name]);
            memory.Span(code, 9)[6] = GscOp.OP_GetSelf; memory.Span(code, 9)[7] = GscOp.OP_WaitTill; memory.Span(code, 9)[8] = GscOp.OP_End;
            return GscVm.Scr_ExecEntThreadNum(inst, game.mem.I32(entity + GE.s_number), 0, code, 0, 0);
        }
        bool IsWaiting(ushort thread) => (inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) == VarType.VAR_NOTIFY_THREAD;
        void ReleaseWaiters()
        {
            if (goalThread != 0) { GscVm.Scr_NotifyNum(inst, game.mem.I32(entity + GE.s_number), 0, game.scr_const["goal"], 0); GscVm.Scr_IncTime(inst); GscVariable.RemoveRefToObject(inst, goalThread); goalThread = 0; }
            if (runThread != 0) { GscVm.Scr_NotifyNum(inst, game.mem.I32(entity + GE.s_number), 0, game.scr_const["runto_arrived"], 0); GscVm.Scr_IncTime(inst); GscVariable.RemoveRefToObject(inst, runThread); runThread = 0; }
            GscVm.Scr_IncTime(inst);
        }
    }
}
