using System.Buffers.Binary;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // A real MT/XAnim/DObj ownership fixture, not natural spawning or authored
    // Town animation acceptance. Existing original XAnim corpus authenticates
    // the root query/finish engine; this suite verifies their server composition.
    [HudSuite("zombies-server-scripted-animation")]
    static void ServerScriptedAnimationRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc();
        uint sentient = game.Sentient_Alloc(entity);
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        game.mem.I32(actor + 0x1bc8) = 1;
        game.mem.U16(entity + GE.s_eType) = 16;
        game.mem.U8(entity + GL.gentity_t.avoidHandle) = T6Avoidance.Invalid;
        var anims = new T6XAnims("scripted_server_owner_fixture", 3);
        anims.Blend(0, "root", 1, 2, 0);
        anims.Create(1, new T6XAnimParts { Name = "root_motion", Frequency = 1, Delta = true,
            DeltaPart = new() { Trans = new() { Size = 0, Frame0 = [3, 4, 5] } } });
        anims.Create(2, new T6XAnimParts { Name = "loop", Frequency = 1, Loop = true });
        var tree = new T6XAnimTree(anims, game.ActorAnimationPool);
        var owner = new ActiveActorOwner(tree, new T6ProximityVisitor(new T6CollisionMap(new T6ClipMap())));
        game.activeActorOwners.Add(actor, owner);
        int number = game.mem.I32(entity + GE.s_number);
        var dobj = new T6ServerDObj { Entity = number, ActorAnimationTree = tree };
        game.serverDObjs_[number] = dobj;
        var obj = new T6XAnimDObj { Tree = tree, EntNum = number + 1 };
        int oldTime = game.level_time;
        uint oldMode = (uint)rig.ClientEngine.sessionModeState;
        try
        {
            game.level_time = 1234;
            rig.ClientEngine.sessionModeState |= 0x10;
            game.G_Animscripted(entity, [10, 20, 30], [0, 0, 0], 1, 0, 0, 0, 0);
            uint address = game.mem.U32(entity + 0x230);
            ushort node = game.serverScriptedAnimationNodes[entity];
            rig.Check(address == GscVariable.MT_BUFFER_ADDRESS + (uint)node * 24,
                "scripted entity stores its real shared MT node address");
            rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(game.mt.Bytes(node, 128)[0x68..]), 1184,
                "scripted start time is genuine level time minus50");
            game.G_Animscripted(entity, [10, 20, 30], [0, 0, 0], 1, 0, 0, 0, 0);
            rig.Check(game.serverScriptedAnimationNodes[entity] == node,
                "restart retains the same real128-byte MT allocation");
            tree.XAnimSetGoalWeight(obj, 1, 1, 0, 1, 0);
            game.G_Animscripted_Think(entity);
            rig.CheckEqual(game.mem.F32(entity + GE.r_currentOrigin), 13f, "actual clip root translation reaches entity X");
            rig.CheckEqual(game.mem.F32(entity + GE.r_currentOrigin + 4), 24f, "actual clip root translation reaches entity Y");
            rig.CheckEqual(game.mem.F32(entity + GE.r_currentOrigin + 8), 35f, "actual clip root translation reaches entity Z");
            rig.Check(game.mt.Bytes(node, 128)[0x64] == 1 && game.mem.U32(entity + 0x230) == address,
                "first genuine update sets started and delays finish check");
            tree.XAnimSetTime(1, 1f, -1);
            game.G_Animscripted_Think(entity);
            rig.Check(game.mem.U32(entity + 0x230) == 0 && !game.serverScriptedAnimationNodes.ContainsKey(entity),
                "real XAnim finish retires actual MT block and clears reciprocal address");
            game.G_Animscripted_Think(entity); game.G_FreeScriptedAnimation(entity);
            rig.Check(game.serverScriptedAnimationNodes.Count == 0, "postfinish cleanup cannot double free");
            game.G_Animscripted(entity, [0, 0, 0], [0, 0, 0], 2, 0, 0, 0, 0);
            tree.XAnimSetGoalWeight(obj, 2, 1, 0, 1, 0);
            game.G_Animscripted_Think(entity); game.G_Animscripted_Think(entity);
            rig.Check(game.mem.U32(entity + 0x230) != 0, "real unfinished loop remains owned without synthetic timer");
            // Paired005e090b calls Scr_ObjectError, before argument parsing.
            // Keep a real MT/tree/actor owner alive while the model is absent.
            game.serverDObjs_[number] = null;
            try
            {
                foreach (uint method in new uint[] { 0x008593f0, 0x00859410 })
                {
                    byte[] actorBefore = game.mem.Bytes(actor, ActorSize).ToArray();
                    byte[] entityBefore = game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE).ToArray();
                    byte[] mtBefore = game.mt.nodes.ToArray();
                    ushort[] headsBefore = game.mt.head.ToArray();
                    var treeBefore = SnapshotTree();
                    rig.Inst.gScrVarPub.error_index = 7;
                    rig.Inst.gScrVmPub.terminal_error = true;
                    var errorResult = rig.CallMethod(method, new T6HudRig.EntityArg(number));
                    rig.Check(errorResult.Error == "No model exists." && errorResult.ErrorIndex == -1 && !errorResult.TerminalError,
                        $"animscripted {method:x8} uses real nonterminal object error before VM cleanup");
                    rig.Check(actorBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                        entityBefore.AsSpan().SequenceEqual(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE)),
                        "no-model error preserves complete actor/state and entity records");
                    rig.Check(mtBefore.SequenceEqual(game.mt.nodes) && headsBefore.SequenceEqual(game.mt.head) &&
                        treeBefore.SequenceEqual(SnapshotTree()), "no-model error preserves actual MT and XAnim owners");
                }
            }
            finally { game.serverDObjs_[number] = dobj; }

            game.mem.I32(actor + 0x28) = 101;
            rig.Check(game.Actor_PushScriptedState(actor), "real PUSH9 producer admits ordinary exposed stack");
            game.Actor_ThinkStateTransitions(actor);
            rig.Check(game.mem.U32(actor + 0x40) == 1 && game.mem.I32(actor + 0x14) == 9 &&
                (game.mem.U32(entity + 8) & 2) != 0, "PUSH executes genuine Suspend/Start and scripted eFlags2");
            game.Actor_PopState(actor); game.Actor_ThinkStateTransitions(actor);
            rig.Check(game.mem.U32(actor + 0x40) == 0 && game.mem.I32(actor + 0x28) == 101 &&
                (game.mem.U32(entity + 8) & 2) == 0 && game.mem.U32(entity + 0x230) == 0,
                "POP executes Finish/free and exposed Resume preserves underlying substate");
            Span<float> origin = stackalloc float[3] { 10, 20, 30 };
            Span<float> error = stackalloc float[3] { 2, 3, 4 };
            rig.Check(G_ReduceScriptedOriginError(origin, error, [0.5f, 1, 2], 100, 0, 50) &&
                origin[0] == 12 && error[0] == 1.5f, "authentic deadline branch adds old error before reduction");
            G_ReduceScriptedOriginError(origin, error, [0.5f, 1, 2], 100, 0, 100);
            rig.Check(error.SequenceEqual([0f, 0f, 0f]), "exact deadline clears error without final addition");
        }
        finally
        {
            game.G_FreeScriptedAnimation(entity);
            game.serverDObjs_[number] = null;
            tree.XAnimFreeTree(); owner.Lerp.Retired = true;
            game.activeActorOwners.Remove(actor);
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 8) = 0;
            game.mem.U32(actor + 4) = 0; game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(sentient);
            game.G_FreeEntity(entity); game.level_time = oldTime;
            rig.ClientEngine.sessionModeState = (int)oldMode;
        }

        object?[] SnapshotTree() => new object?[] { tree.Children, tree.Inst, tree.Pool.FreeCount }
            .Concat(tree.Pool.NextFree(16).Select(value => (object?)value))
            .Concat(tree.Infos().SelectMany(info => typeof(T6XAnimInfo).GetFields()
                .OrderBy(field => field.Name).Select(field => field.GetValue(info) is float value
                    ? (object)BitConverter.SingleToInt32Bits(value) : field.GetValue(info)))).ToArray();
    }
}
