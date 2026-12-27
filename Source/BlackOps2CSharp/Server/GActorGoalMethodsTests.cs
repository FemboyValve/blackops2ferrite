using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-goal-methods")]
    static void ZombiesActorGoalMethodRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn(), volume = game.G_Spawn();
        uint actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var self = new T6HudRig.EntityArg(game.mem.I32(entity + GE.s_number));
        uint node = PathNodeAt(game.PathNodes, 0);
        float[] nodeOrigin = [game.Database.Memory.F32(node + 0x18), game.Database.Memory.F32(node + 0x1c), game.Database.Memory.F32(node + 0x20)];
        try
        {
            // Whole unchanged original setter executions have no external seams.
            // Foreign numeric node values here are pointer-comparison inputs only;
            // the registered method below separately uses an actual loaded node.
            foreach (var c in T6ActorScriptGoalOracle.Cases)
            {
                game.mem.Clear(actor, ActorSize);
                game.mem.U32(actor) = 1; game.mem.U32(actor + 4) = entity;
                game.mem.U8(actor + 0x341) = 1; game.mem.U8(actor + 0x342) = 17;
                game.mem.U32(actor + 0x2ac) = 18; game.mem.U32(actor + 0x2b0) = 19;
                game.WriteVec(actor + 0xb6c, [11,12,13]); game.mem.U32(actor + 0xb80) = c.OldNode;
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                for (int i = 0; i < c.Changes.Length; i += 2) expected[c.Changes[i]] = (byte)c.Changes[i + 1];
                game.Actor_SetScriptGoalPos(actor, c.Position.Select(BitConverter.UInt32BitsToSingle).ToArray(), c.Node,
                    c.Angles.Select(BitConverter.UInt32BitsToSingle).ToArray());
                rig.Check(expected.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                    $"whole {c.Name} goal setter matches unchanged original instructions with no hooked calls");
            }
            game.mem.Clear(actor, ActorSize);
            game.mem.U32(actor) = 1; game.mem.U32(actor + 4) = entity;
            game.WriteVec(actor + 0xb34, [91, 92, 93]);
            game.mem.U8(actor + 0x341) = 1;
            game.mem.U8(actor + 0x342) = 17;
            game.mem.U32(actor + 0x2ac) = 18; game.mem.U32(actor + 0x2b0) = 19;
            game.EntHandle_SetEnt(actor + 0xb88, target);
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(4, 5, 6)), "none", "actual VM setgoalpos with angles");
            rig.Check(game.ReadVec(actor + 0xb60).SequenceEqual(new float[] {1,2,3}) &&
                game.ReadVec(actor + 0xb6c).SequenceEqual(new float[] {4,5,6}) && game.mem.U32(actor + 0xb80) == 0,
                "position method publishes script position/angles with no node");
            rig.Check(game.mem.U8(actor + 0x341) == 0 && game.mem.U8(actor + 0x342) == 17 &&
                game.mem.U32(actor + 0x2ac) == 0 && game.mem.U32(actor + 0x2b0) == 0 && game.mem.U32(actor + 0xb88) == 0,
                "changed goal clears exactly keepClaimed/arrival fields and retires reciprocal entity goal");
            rig.Check(!game.entHandleLists_[game.mem.I32(target + GE.s_number)].Contains(actor + 0xb88),
                "script goal entity handle has left the real target retirement list");
            rig.Check(game.ReadVec(actor + 0xb34).SequenceEqual(new float[] {91,92,93}),
                "setgoalpos preserves code goal for the real subsequent update owner");

            game.mem.U8(actor + 0x341) = 1;
            game.mem.U32(actor + 0x2ac) = 23; game.mem.U32(actor + 0x2b0) = 24;
            game.EntHandle_SetEnt(actor + 0xb88, target);
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(7, 8, 9)), "none", "same position ignores new angles");
            rig.Check(game.ReadVec(actor + 0xb6c).SequenceEqual(new float[] {4,5,6}) &&
                game.mem.U8(actor + 0x341) == 1 && game.mem.U32(actor + 0x2ac) == 23 && game.mem.U32(actor + 0x2b0) == 24 &&
                game.mem.U32(actor + 0xb88) == 0,
                "unchanged goal preserves angles/flags but still clears entity goal handle");

            rig.CheckResult(rig.CallMethod(0x009090c0, self, new T6HudRig.EntityArg(0, 2)), "none", "actual VM setgoalnode with loaded class-2 object");
            rig.Check(game.mem.U32(actor + 0xb80) == node && game.ReadVec(actor + 0xb60).SequenceEqual(nodeOrigin) &&
                game.ReadVec(actor + 0xb6c).SequenceEqual(new float[] {0,0,0}),
                "node method retains exact authored zone node identity and its origin with zero angles");
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(nodeOrigin[0], nodeOrigin[1], nodeOrigin[2])), "none", "same position with changed node identity");
            rig.Check(game.mem.U32(actor + 0xb80) == 0 && game.mem.U8(actor + 0x341) == 0,
                "changing node alone triggers the genuine changed-goal branch");

            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(10, 20, 30), 99, 100), "none", "three parameters do not consume optional angles");
            rig.Check(game.ReadVec(actor + 0xb6c).SequenceEqual(new float[] {0,0,0}),
                "optional angle vector is read only at the original exact parameter count of two");
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            rig.Check(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(40,50,60), 99).Failed &&
                before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)), "wrong optional-angle type fails before goal publication");
            rig.Check(rig.CallMethod(0x009090c0, self, new T6HudRig.EntityArg(0)).Error == "not a pathnode" &&
                before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)), "entity argument cannot masquerade as authored node");
            foreach (uint method in new uint[] { 0x009090c0, 0x00909130 })
            {
                foreach (var invalidSelf in new[]
                {
                    new T6HudRig.EntityArg(self.Entnum, 2),
                    new T6HudRig.EntityArg(game.mem.I32(target + GE.s_number))
                })
                {
                    // Seed real VM state so a generic Scr_Error cannot accidentally pass.
                    rig.Inst.gScrVarPub.error_index = 7;
                    rig.Inst.gScrVmPub.terminal_error = true;
                    var error = rig.CallMethod(method, invalidSelf, new T6HudRig.VectorArg(1,2,3));
                    rig.Check(error.Error == "not an actor" && error.ErrorIndex == -1 && !error.TerminalError,
                        $"actor method {method:x8} self class {invalidSelf.Classnum} reports genuine object error before VM cleanup");
                    rig.Check(before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                        $"actor method {method:x8} invalid self preserves the complete actor record");
                }
            }

            // Real goal volume: cylinder contact is the retained SV_EntityContact implementation.
            game.mem.U8(volume + GE.r_svFlags) = 0x20;
            game.WriteVec(volume + GE.r_currentOrigin, [0,0,-10]);
            game.WriteVec(volume + GE.r_maxs, [10,10,20]);
            game.mem.U32(actor + 0xb84) = volume;
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(0,0,0)), "none", "goal inside retained volume");
            rig.Check(game.mem.U32(actor + 0xb84) == volume, "real point contact preserves script goal volume");
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(100,0,0)), "none", "goal outside retained volume");
            rig.Check(game.mem.U32(actor + 0xb84) == 0, "real point contact clears departed script goal volume");

            game.WriteVec(actor + 0xb60, [0,0,0]);
            game.WriteVec(actor + 0xb6c, [11,12,13]);
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(-0f,0,0), new T6HudRig.VectorArg(14,15,16)), "none", "signed zero compares equal");
            rig.Check(game.mem.U32(actor + 0xb60) == 0 && game.mem.F32(actor + 0xb6c) == 11,
                "equal signed zeros preserve old stored bits and ignored new angles");
            float snan = BitConverter.UInt32BitsToSingle(0x7f812345);
            rig.CheckResult(rig.CallMethod(0x00909130, self, new T6HudRig.VectorArg(snan,0,0), new T6HudRig.VectorArg(snan,2,3)), "none", "unordered goal comparison follows changed branch");
            rig.Check(game.mem.U32(actor + 0xb60) == 0x7fc12345 && game.mem.U32(actor + 0xb6c) == 0x7fc12345,
                "original x87 goal copies quiet signalling NaNs without losing payload");

            game.EntHandle_SetEnt(actor + 0xb88, target);
            game.G_FreeEntity(target);
            rig.Check(game.mem.U32(actor + 0xb88) == 0, "actual target retirement clears a newly retained script goal handle");
            target = game.G_Spawn();
            rig.Check(game.mem.U32(actor + 0xb88) == 0, "recycled entity slot cannot resurrect an old script goal handle");
        }
        finally
        {
            game.EntHandle_SetEnt(actor + 0xb88, 0);
            game.mem.U32(actor + 0xb84) = 0;
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.G_FreeEntity(entity); game.G_FreeEntity(target); game.G_FreeEntity(volume);
            game.G_InitActors();
        }
    }
}
