using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientScriptFieldCallbackTests
{
    [HudSuite("clientfield-killcam-exit")]
    static void KillcamExit(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        var priorCg = engine.cgArray;
        var cg = new LuiCodCgame { clientNum = 0, wasInKillCam = 1, inKillCam = 0 };
        engine.cgArray = cg;
        var instance = rig.Game.clientInst;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        var priorMemory = instance.scriptMemory;
        var priorObserver = instance.OpcodeObserver;
        instance.scriptMemory = new GscScriptMemory(database, null);
        var world = new T6ClientScriptWorld(rig.Game, engine, () => {}, () => new(0, 10, false, false), () => 0);
        // The live runtime attachment performs Scr_VM_Init, including the
        // actual stack bounds and host hooks. Scr_InitSystem alone allocates
        // level/time objects and cannot initialize an unattached client VM.
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        var memory = instance.scriptMemory.Memory;
        const uint code = 0x1000;
        memory.Map(code, 16, "actual clientfield killcam callback bytecode");
        memory.Span(code, 16).Clear();
        // These callbacks intentionally use none of their seven real arguments.
        // Follow the compiled function-entry protocol: release unused arguments,
        // convert the PRECODEPOS marker, then end the thread at CODEPOS.
        foreach (uint entry in new uint[] { code, code + 4 })
        {
            memory.Span(entry, 3)[0] = GscOp.OP_ClearParams;
            memory.Span(entry, 3)[1] = GscOp.OP_CheckClearParams;
            memory.Span(entry, 3)[2] = GscOp.OP_End;
        }
        var mover = Register(ClientFieldSet.ScriptMover, "exit_mover", code);
        var player = Register(ClientFieldSet.AllPlayersClient, "exit_player", code + 4);
        _ = Register(ClientFieldSet.World, "exit_world", code);
        _ = Register(ClientFieldSet.ToPlayer, "exit_personal", code);
        world.ClientFields.FinalizeRegistration();
        var executed = new List<uint>();
        instance.OpcodeObserver = (_, position, opcode, _) =>
        { if (opcode == GscOp.OP_End) executed.Add(position); };
        try
        {
            var source = Snapshot(0);
            bool rejected = false;
            try { world.QueueKillcamExitEntityClientFields(source); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected && world.FieldCallbacks.Pending.Count == 0,
                "killcam field tail cannot run before completed received-world admission");
            world.AdmitSnapshot(source, _ => null);
            world.QueueKillcamExitEntityClientFields(source);
            var pending = world.FieldCallbacks.Pending;
            rig.Check(pending.Count == 2 && pending[0].Entity == 7 && pending[1].Entity == 2,
                "forced exit follows actual packet entity order and excludes world/personal/event sets");
            rig.Check(ReferenceEquals(pending[0].Field, mover) && ReferenceEquals(pending[1].Field, player),
                "source entity types select real registered callback sets");
            rig.Check(pending.All(item => item.OldValue == 2 && item.NewValue == 2 &&
                item.NewEntity && !item.InitialSnapshot && !item.WasDemoJump),
                "post-reset equal field words still enqueue fresh callbacks with source flags");
            world.FieldCallbacks.Execute(instance, 0);
            rig.Check(executed.SequenceEqual(new uint[] { code + 2, code + 6 }) && world.FieldCallbacks.Pending.Count == 0,
                "real instance-one entity callback bytecode executes in packet order and drains queue");
            rejected = false;
            try { world.QueueKillcamExitEntityClientFields(Snapshot(0)); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected, "equal snapshot bytes cannot substitute another admission identity");
            cg.inKillCam = 1;
            rejected = false;
            try { world.QueueKillcamExitEntityClientFields(source); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected, "continuing replay cannot invoke its exit field phase");
            cg.inKillCam = 0;
            var replay = Snapshot(1000); world.AdmitSnapshot(replay, _ => null);
            rejected = false;
            try { world.QueueKillcamExitEntityClientFields(replay); }
            catch (InvalidOperationException) { rejected = true; }
            rig.Check(rejected, "archived player-state delay cannot masquerade as a live exit snapshot");
        }
        finally
        {
            instance.OpcodeObserver = priorObserver;
            world.ClearLevel(); GscVm.Scr_ShutdownSystem(instance, true);
            runtime.Dispose();
            memory.Unmap(code); instance.scriptMemory = priorMemory; engine.cgArray = priorCg;
        }

        ClientField Register(int set, string name, uint callback)
        {
            var field = world.ClientFields.Fields.RegisterClientFieldInternal(set, name, 1, 2, 0, 1, 0, 1)!;
            field.scriptCallbackFunc = unchecked((int)callback);
            return field;
        }
        ServerSnapshot Snapshot(int delta)
        {
            var ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.deltaTime), delta);
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(3);
                foreach (var (number, type, field) in new[] { (7, 6, mover), (2, 1, player), (8, 100, mover) })
                {
                    var image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (ushort)type);
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.clientFields),
                        2u << field.bitOffset);
                    writer.Write(number); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            return new() { PlayerState = ps, MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = stream.ToArray() } };
        }
    }

    [HudSuite("clientfield-callbacks")]
    static void Admission(T6HudRig rig)
    {
        var instance = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, rig.Game.sl);
        var registry = new T6ClientScriptFieldRegistry(instance, () => new(0, 10, false, false));
        var integer = registry.Fields.RegisterClientFieldInternal(ClientFieldSet.World, "callback_int", 1, 3, 0, 1, 0, 0)!;
        var floating = registry.Fields.RegisterClientFieldInternal(ClientFieldSet.Actor, "callback_float", 1, 2, 1, 1, 0, 0)!;
        floating.floatMin = -1; floating.floatMax = 2;
        var local = registry.Fields.RegisterClientFieldInternal(ClientFieldSet.AllPlayersClient, "callback_local", 1, 2, 0, 1, 0, 1)!;
        var personal = registry.Fields.RegisterClientFieldInternal(ClientFieldSet.ToPlayer, "callback_personal", 1, 2, 0, 1, 0, 1)!;
        registry.FinalizeRegistration();
        var callbacks = new T6ClientScriptFieldCallbacks(registry);
        var old = new ImageWords(new byte[GL.MatchState.Size]);
        var next = new ImageWords(new byte[GL.MatchState.Size]);
        callbacks.ProcessSet(0, 0, 1022, old, next, true, false, false);
        rig.CheckEqual(callbacks.Pending.Count, 0, "new zero suppressed by field policy");
        next.Word(integer.fieldOffset) = 3u << integer.bitOffset;
        callbacks.ProcessSet(0, 0, 1022, old, next, true, false, true);
        rig.CheckEqual(callbacks.Pending.Count, 1, "new nonzero queues exactly one event");
        rig.CheckEqual(callbacks.Pending[0].NewValue, 3u, "integer field bits decoded");
        rig.Check(callbacks.Pending[0].NewEntity && !callbacks.Pending[0].InitialSnapshot && callbacks.Pending[0].WasDemoJump,
            "new entity, initial snapshot and demo flags remain independent");
        callbacks.Reset();
        old.Word(integer.fieldOffset) = next.Word(integer.fieldOffset) | ~integer.accessMask;
        callbacks.ProcessSet(0, 0, 1022, old, next, false, false, false);
        rig.CheckEqual(callbacks.Pending.Count, 0, "unrelated word bits cannot trigger callback");
        callbacks.ProcessSet(0, 0, 1022, next, next, false, true, false);
        rig.Check(callbacks.Pending.Count == 1 && callbacks.Pending[0].InitialSnapshot,
            "same-data initial processing differs from ordinary masked deltas");
        callbacks.Reset();
        var actorOld = new ImageWords(new byte[128]);
        var actorNew = new ImageWords(new byte[128]);
        actorNew.Word(floating.fieldOffset) = 2u << floating.bitOffset;
        callbacks.ProcessSet(ClientFieldSet.Actor, 0, 4, actorOld, actorNew, true, false, false);
        rig.CheckEqual(callbacks.Pending[0].OldValue, BitConverter.SingleToUInt32Bits(-1), "fresh float minimum decoded");
        rig.CheckEqual(callbacks.Pending[0].NewValue, BitConverter.SingleToUInt32Bits(1), "fresh float reciprocal quantization decoded");
        callbacks.Reset();
        callbacks.AdmitSnapshot(Snapshot(0, 1, 2));
        rig.CheckEqual(callbacks.Pending.Count, 0, "initial cgame snapshot only establishes baseline");
        callbacks.AdmitSnapshot(Snapshot(50, 1, 2));
        rig.CheckEqual(callbacks.Pending.Count, 2, "first transitioned local entity queues allplayers and toplayer");
        rig.Check(ReferenceEquals(callbacks.Pending[0].Field, local) && callbacks.Pending[0].NewValue == 1 &&
            ReferenceEquals(callbacks.Pending[1].Field, personal) && callbacks.Pending[1].NewValue == 2,
            "local entity and personal fields use distinct authenticated PS words");
        callbacks.Reset();
        integer.bCallbacksFor0WhenNew = 1;
        for (int i = 0; i < 256; ++i) callbacks.ProcessSet(0, 0, 1022, next, next, true, false, false);
        bool overflow = false;
        try { callbacks.ProcessSet(0, 0, 1022, next, next, true, false, false); }
        catch (GscComErrorException e) { overflow = e.Text.Contains("Ran out of clientfield callbacks.", StringComparison.Ordinal); }
        rig.Check(overflow && callbacks.Pending.Count == 256, "native queue capacity rejects event 257 before mutation");
        callbacks.Reset();
        rig.CheckEqual(callbacks.Pending.Count, 0, "map teardown drops pending callbacks");

        ServerSnapshot Snapshot(int time, uint entityValue, uint playerValue)
        {
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.entityStateClientFields), entityValue << local.bitOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientFields), playerValue << personal.bitOffset);
            using var data = new MemoryStream();
            using (var output = new BinaryWriter(data, System.Text.Encoding.UTF8, true)) { output.Write(1); output.Write(0); }
            return new() { ServerTime = time, PlayerState = ps, MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
        }
    }
}
