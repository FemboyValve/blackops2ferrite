using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-target-selection")]
    static void ZombiesActorTargetSelectionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        _ = game.Dvar("ai_eventDistNewEnemy") ?? game.Dvars.Dvar_RegisterFloat("ai_eventDistNewEnemy"u8, 1024f, 0f, 30000f, 0x3080, "");
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), first = game.G_Spawn(), second = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), one = game.Sentient_Alloc(first), two = game.Sentient_Alloc(second);
        uint actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = self;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        uint[] entities = [0, first, second];
        uint[] offsets = [0x42c, 0x428, 0x154, 0x2d8, 0x334, 0xa68, 0xa00];
        // Five complete unchanged ZM004b51b0 executions, captured at targets/oracle.json.
        var cases = new (int Old, int Next, int[] Actor, byte Reaction, byte Sight, int One, int Two, int Time)[]
        {
            (0, 1, [0,0,0,0,0,123,2], 1,0,5,7,3000),
            (1, 0, [0,0,0,123,123,0,0], 0,0,3,7,0),
            (1, 2, [0,0,0,123,123,123,2], 1,0,3,8,3000),
            (1, 1, [123,123,123,123,123,123,0], 1,1,4,7,0),
            (0, 0, [123,123,123,123,123,123,0], 0,1,4,7,0)
        };
        game.level_time = 2000;
        foreach (var fixture in cases)
        {
            game.EntHandle_SetEnt(self + 0x3c, entities[fixture.Old]);
            game.mem.I32(self + 0x2c) = 0;
            game.mem.I32(one + 0x30) = 4;
            game.mem.I32(two + 0x30) = 7;
            for (int i = 0; i < offsets.Length; ++i) game.mem.I32(actor + offsets[i]) = i == 6 ? 0 : 123;
            game.mem.U8(actor + 0xa4c) = game.mem.U8(actor + 0x408) = 1;
            game.mem.I32(entity + 0x60) = 0;
            byte[] expectedActor = game.mem.Bytes(actor, ActorSize).ToArray();
            for (int i = 0; i < offsets.Length; ++i)
                BinaryPrimitives.WriteInt32LittleEndian(expectedActor.AsSpan((int)offsets[i], 4), fixture.Actor[i]);
            expectedActor[0xa4c] = fixture.Reaction;
            expectedActor[0x408] = fixture.Sight;
            game.Sentient_SetEnemy(self, entities[fixture.Next], false, true);
            rig.Check(expectedActor.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                "complete actor record preserves every byte outside native target-publication writes");
            for (int i = 0; i < offsets.Length; ++i)
                rig.CheckEqual(game.mem.I32(actor + offsets[i]), fixture.Actor[i], "target publication/reset matches unchanged native execution");
            rig.CheckEqual(game.mem.U8(actor + 0xa4c), fixture.Reaction, "native reaction state");
            rig.CheckEqual(game.mem.U8(actor + 0x408), fixture.Sight, "native sight validity");
            rig.CheckEqual(game.mem.I32(one + 0x30), fixture.One, "previous enemy attack count");
            rig.CheckEqual(game.mem.I32(two + 0x30), fixture.Two, "next enemy attack count");
            rig.CheckEqual(game.mem.I32(self + 0x2c), fixture.Time, "native delayed team-event clock");
            uint target = entities[fixture.Next];
            rig.CheckEqual(game.mem.U16(self + 0x3c), target == 0 ? (ushort)0 : (ushort)(game.mem.I32(target + GE.s_number) + 1), "actual entity handle publication");
            int expectedNetwork = fixture.Next == fixture.Old ? 0 : target == 0 ? 0x3ff : game.mem.I32(target + GE.s_number);
            rig.CheckEqual(game.mem.I32(entity + 0x60), expectedNetwork, "native network enemy number");
        }
        game.EntHandle_SetEnt(self + 0x3c, first);
        game.mem.I32(self + 0x2c) = 3000;
        int count = game.mem.I32(one + 0x30);
        game.Sentient_SetEnemy(self, 0, true, true);
        rig.Check(game.mem.U16(self + 0x3c) == 0 && game.mem.I32(self + 0x2c) == 0 && game.mem.I32(one + 0x30) == count - 1,
            "pending own-team event completes real empty recipient iteration before retiring the old target");
        // Native script-target rejection is deliberately narrower than 'must be alive'.
        foreach (var fixture in new (bool Handle, byte InUse, bool Sentient, int Health, bool ReturnsTarget)[]
        {
            (false,1,true,100,false), (true,1,true,100,true), (true,1,true,0,false),
            (true,1,true,-1,false), (true,0,true,-1,true), (true,1,false,-1,true)
        })
        {
            game.EntHandle_SetEnt(self + 0x40, fixture.Handle ? first : 0);
            game.mem.U8(first + GE.r_inuse) = fixture.InUse;
            game.mem.I32(first + GE.health) = fixture.Health;
            game.mem.U32(first + GL.gentity_t.sentient) = fixture.Sentient ? one : 0;
            rig.CheckEqual(game.Actor_GetScriptTarget(actor), fixture.ReturnsTarget ? first : 0u,
                "script-target result matches unchanged retail handler including unused/non-sentient targets");
        }
        game.mem.U8(first + GE.r_inuse) = 1;
        game.mem.U32(first + GL.gentity_t.sentient) = one;
        game.EntHandle_SetEnt(self + 0x40, 0);
        game.mem.U32(entity + GL.gentity_t.actor) = 0;
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
        game.Actor_ReleaseUnbound(actor);
        foreach (uint sentient in new[] { self, one, two }) game.Sentient_Free(sentient);
        foreach (uint e in new[] { entity, first, second }) game.G_FreeEntity(e);
        game.G_InitActors();
    }

    [HudSuite("zombies-actor-target-selection")]
    static void ZombiesActorTargetNotifyRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), other = game.Sentient_Alloc(target), actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = self;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var inst = game.inst;
        var priorMemory = inst.scriptMemory;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        inst.scriptMemory = new GscScriptMemory(database, null);
        const uint code = 0x1000;
        var memory = inst.scriptMemory.Memory;
        memory.Map(code, 32, "real actor enemy notification wait");
        memory.Span(code, 32).Clear();
        memory.Span(code, 9)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 9)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 9)[2] = GscOp.OP_GetString;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(code + 4, 2), game.scr_const["enemy"]);
        memory.Span(code, 9)[6] = GscOp.OP_GetSelf;
        memory.Span(code, 9)[7] = GscOp.OP_WaitTill;
        memory.Span(code, 9)[8] = GscOp.OP_End;
        ushort thread = 0;
        try
        {
            thread = GscVm.Scr_ExecEntThreadNum(inst, game.mem.I32(entity + GE.s_number), 0, code, 0, 0);
            rig.Check(game.Scr_IsSystemActive() && Type() == VarType.VAR_NOTIFY_THREAD,
                "enemy consumer is a real active entity VM notification wait");
            uint client = T6GameMemory.Client(0);
            byte[] clientBefore = game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
            game.mem.U32(target + GE.client) = client;
            try
            {
                foreach (bool cover in new[] { false, true })
                foreach (bool linked in new[] { false, true })
                {
                    game.mem.U8(actor + 0x9c4) = cover ? (byte)1 : (byte)0;
                    uint info = game.Actor_SentientInfo(actor, other);
                    game.mem.U8(info) = 1;
                    game.mem.I32(info + 8) = game.level_time;
                    game.mem.I32(client + GL.playerState_s.deltaTime) = 0;
                    game.mem.U32(client + GL.playerState_s.linkFlags) = linked ? LinkFlags.Fixed : 0;
                    game.mem.U32(client + GL.playerState_s.eFlags) = linked ? 0 : EntityFlags.InVehicle;
                    byte[] actorBefore = game.mem.Bytes(actor, ActorSize).ToArray();
                    byte[] selfBefore = game.mem.Bytes(self, SentientSize).ToArray();
                    byte[] targetBefore = game.mem.Bytes(other, SentientSize).ToArray();
                    byte[] entityBefore = game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE).ToArray();
                    var handlesBefore = game.entHandleLists_.ToDictionary(pair => pair.Key, pair => pair.Value.ToHashSet());
                    bool refused = false;
                    try { game.Sentient_SetEnemy(self, target, true, true); }
                    catch (T6GameTrap) { refused = true; }
                    rig.Check(refused && actorBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                        selfBefore.AsSpan().SequenceEqual(game.mem.Bytes(self, SentientSize)) &&
                        targetBefore.AsSpan().SequenceEqual(game.mem.Bytes(other, SentientSize)) &&
                        entityBefore.AsSpan().SequenceEqual(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE)),
                        "unsupported player eye preflight preserves actor, enemy handle/counts and network state in cover and visible branches");
                    rig.Check(Type() == VarType.VAR_NOTIFY_THREAD,
                        "failed enemy eye preflight leaves actual VM enemy waiter registered");
                    rig.Check(game.entHandleLists_.Count == handlesBefore.Count && handlesBefore.All(pair =>
                        game.entHandleLists_.TryGetValue(pair.Key, out var handles) && handles.SetEquals(pair.Value)),
                        "failed enemy eye preflight preserves every entity handle registration");
                }
            }
            finally
            {
                clientBefore.CopyTo(game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE));
                game.mem.U32(target + GE.client) = 0;
                game.mem.U8(actor + 0x9c4) = 0;
                game.mem.U8(game.Actor_SentientInfo(actor, other)) = 0;
            }
            game.Sentient_SetEnemy(self, target, true, true);
            rig.Check(Type() != VarType.VAR_NOTIFY_THREAD, "enemy publication wakes the real VM notification consumer");
            GscVm.Scr_IncTime(inst);
            GscVm.Scr_FreeThread(inst, thread);
            thread = 0;
            game.Sentient_Dissociate(self);
            rig.CheckEqual(game.mem.I32(other + 0x30), 0, "outgoing dissociation retires published attack count");
        }
        finally
        {
            if (thread != 0) GscVm.Scr_FreeThread(inst, thread);
            memory.Unmap(code);
            inst.scriptMemory = priorMemory;
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(self);
            game.Sentient_Free(other);
            game.G_FreeEntity(entity);
            game.G_FreeEntity(target);
            game.G_InitActors();
        }
        uint Type() => inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK;
    }
}
