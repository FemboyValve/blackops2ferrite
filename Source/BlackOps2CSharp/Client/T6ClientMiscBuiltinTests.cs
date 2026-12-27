using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientMiscBuiltinTests
{
    // CG_StartShakeCamera / CG_UpdateCameraShake / CG_ShakeCamera over the four-record set (T6ClientCameraShake.cs).
    [HudSuite("client-camera-shake")]
    static void CameraShake(T6HudRig rig)
    {
        byte[] records = new byte[0x90];
        var set = new T6CameraShakeSet(records);
        float Size(int slot) => BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(slot * 0x24 + 0x1c));
        float Rumble(int slot) => BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(slot * 0x24 + 0x20));
        int Start(int slot) => BinaryPrimitives.ReadInt32LittleEndian(records.AsSpan(slot * 0x24));

        // A shake without a radius: size = (1 - elapsed / length) * scale, rumbleScale the same.
        set.StartShakeCamera(1000, Vector3.Zero, 0.5f, 2000, new(100, 0, 0), 0);
        rig.Check(Start(0) == 1000 && Size(0) == 0.5f && Rumble(0) == 0.5f, "a new shake takes the first free record at full strength");
        // The radius falloff: 1 - distance / radius.
        set.StartShakeCamera(1000, Vector3.Zero, 1.0f, 1000, new(30, 40, 0), 100);
        rig.Check(Start(1) == 1000 && Size(1) == 0.5f && Rumble(1) == 1.0f, "the falloff scales the size, not the rumble scale");
        // Outside the radius the falloff is negative and retail divides it by the strength.
        set.StartShakeCamera(1000, Vector3.Zero, 0.5f, 1000, new(300, 0, 0), 100);
        rig.Check(Size(2) == -4.0f, "outside the radius the size is falloff / strength");
        set.StartShakeCamera(1000, Vector3.Zero, 0.25f, 1000, Vector3.Zero, 0);
        rig.Check(Start(3) == 1000 && Size(3) == 0.25f, "the fourth record");
        // All four running: a stronger shake replaces the smallest (record 2, size -4); a weaker one is dropped.
        set.StartShakeCamera(1100, Vector3.Zero, 0.75f, 1000, Vector3.Zero, 0);
        rig.Check(Start(2) == 1100 && Size(2) == 0.75f, "with four running the smallest record is replaced");
        set.StartShakeCamera(1100, Vector3.Zero, 0.01f, 1000, Vector3.Zero, 0);
        rig.Check(Start(0) == 1000 && Start(1) == 1000 && Start(2) == 1100 && Start(3) == 1000, "a shake weaker than all four is dropped");
        // An expired record is free again.
        set.StartShakeCamera(2500, Vector3.Zero, 0.3f, 500, Vector3.Zero, 0);
        rig.Check(Start(1) == 2500, "the first expired record is reused (record 0 still runs until 3000)");

        // CG_ShakeCamera: the strongest record drives the three sines; its rumbleScale is the amplitude factor.
        Array.Clear(records);
        set.Phase = 0.25f;
        set.StartShakeCamera(0, Vector3.Zero, 0.5f, 1000, Vector3.Zero, 0);
        Vector3 angles = set.ShakeCamera(new(1, 2, 3), 500, Vector3.Zero, 0);
        float seconds = 500 * 0.0016666667f, strength = (1.0f - 500f / 1000f) * 0.5f;
        rig.CheckEqual(angles.X, MathF.Sin(seconds * 25.132742f + 0.25f) * strength * 18.0f * strength + 1, "pitch: sin(8 pi t / 600 + phase) * scale * 18 * size");
        rig.CheckEqual(angles.Y, MathF.Sin(seconds * 47.12389f + 0.25f) * strength * 16.0f * strength + 2, "yaw: 15 pi, 16");
        rig.CheckEqual(angles.Z, MathF.Sin(seconds * 37.699112f + 0.25f) * strength * 10.0f * strength + 3, "roll: 12 pi, 10");
        rig.CheckEqual(set.Phase, 0.25f, "a running shake keeps the phase");
        // The size is capped at 1; cg.rumbleScale replaces a weaker shake.
        Array.Clear(records);
        Vector3 rumbled = set.ShakeCamera(Vector3.Zero, 0, Vector3.Zero, 3.0f);
        rig.CheckEqual(rumbled.X, MathF.Sin(0.25f) * 3.0f * 18.0f * 1.0f, "cg.rumbleScale drives the shake with the size capped at 1");
        // Nothing running: the angles are untouched and the phase is (rand() / 32768 * 2 - 1) * pi.
        HksCrt.srand(77);
        int expected = HksCrt.rand();
        HksCrt.srand(77);
        Vector3 idle = set.ShakeCamera(new(4, 5, 6), 5000, Vector3.Zero, 0);
        rig.Check(idle == new Vector3(4, 5, 6), "no shake leaves the view angles");
        rig.CheckEqual(set.Phase, (float)((expected * 3.0517578125e-05 * 2.0 - 1.0) * 3.1415927410125732), "the idle phase consumes one rand()");
    }

    // earthquake, the client objectives, the cg / centity state words, the playback controls and the viewmodel effect
    // (T6ClientCameraShake.cs, T6ClientObjectiveBuiltins.cs, T6ClientMiscWordBuiltins.cs).
    [HudSuite("client-misc-builtins")]
    static void Builtins(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].id = GscVariable.Scr_AllocArray(instance);
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.RegisterFields(runtime);
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        var cg = new LuiCodCgame { clientNum = 5, time = 4000 };
        rig.ClientEngine.cgArray = cg;
        rig.ClientEngine.clientUIActiveFlags = 1;
        int bottomOfCall = -1;
        try
        {
            // ---- earthquake ----
            rig.CheckEqual(Trap(() => Method(0x007c3090, 9, 0.5f, 1.5f, V(0, 0, 0), 0f)), 0x0060dc60u, "earthquake without a view owner's shake set is a loud trap");
            byte[] records = new byte[0x90];
            var shakes = new T6CameraShakeSet(records);
            world.CameraShakeOwner = () => shakes;
            cg.refdefVieworg[0] = 10; cg.refdefVieworg[1] = 0; cg.refdefVieworg[2] = 0;
            Method(0x007c3090, 9, 0.5f, 1.5f, V(10, 0, 50), 100f);
            rig.Check(BinaryPrimitives.ReadInt32LittleEndian(records) == 4000 && BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(4)) == 0.5f &&
                BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(8)) == 1500f && BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(0xc)) == 100f &&
                BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(0x18)) == 50f,
                "earthquake starts a shake at cg.time with scale, seconds * 1000, source and radius");
            rig.CheckEqual(BinaryPrimitives.ReadSingleLittleEndian(records.AsSpan(0x1c)), 0.25f, "its size uses the refdef view origin's distance to the source");

            // ---- client objectives ----
            Fn(0x007cc6b0, 0, 3, "active", V(10.9f, -20.9f, 30.5f), "axis", new Ent(7));
            var objective = cg.clientObjectives[3];
            rig.Check(objective.state == 1 && cg.localObjectiveStates_desc[3] == 1, "objective_add sets the state (and the compass's copy)");
            rig.Check(objective.origin[0] == 10 && objective.origin[1] == -20 && objective.origin[2] == 30, "the origin is truncated to integers");
            rig.Check(objective.entNum == 0x3ff && objective.teamNum == 2 && objective.ownerNum == 7, "entity link dropped, team and owner stored");
            Fn(0x007cc6b0, 0, 4, "invisible");
            rig.Check(cg.clientObjectives[4].state == 2 && cg.clientObjectives[4].teamNum == 0, "objective_add with three parameters: state only, team 0");
            rig.CheckEqual(Error(() => Fn(0x007cc6b0, 0, 32, "active")), "index 32 is an illegal objective index. Valid indexes are 0 to 31\n", "an index past 31 is the script error");
            rig.CheckEqual(Error(() => Fn(0x007cc6b0, 0, 3, "current")),
                "Illegal objective state \"current\". Valid states are \"empty\", \"invisible\", \"current\", \"active\"\n", "\"current\" does not parse");
            Fn(0x007cca80, 0, 3, new Ent(41), 1, 0, 1);
            rig.Check(objective.entNum == 41 && cg.objectiveMapInfo[70].flags == 0x12 && cg.objectiveMapInfo[71].flags == 0x12,
                "objective_onentity links the entity and sets rotate (bit 1) / colour (bit 4) on both map infos");
            rig.CheckEqual(Error(() => Fn(0x007cca80, 0, 3, new Ent(41), 1, 0)), "Expected 6 parameters, received 5\n", "objective_onentity wants six parameters");
            Fn(0x007cc8d0, 0, 3, 1);
            rig.CheckEqual(cg.objectiveMapInfo[70].flags, (byte)0x32, "objective_setstencil sets bit 5");
            Fn(0x007ccc00, 0, 3, 1);
            rig.CheckEqual(cg.objectiveMapInfo[71].flags, (byte)0x36, "objective_flipicon sets bit 2");
            rig.CheckEqual(Error(() => Fn(0x007ccc00, 0, 3)), "Expected 3 parameters, received 2\n", "objective_flipicon wants three parameters");
            Fn(0x007cc9b0, 0, 3, 2.5f);
            rig.Check(cg.objectiveMapInfo[70].iconSize == 2.5f && cg.objectiveMapInfo[71].iconSize == 2.5f, "objective_seticonsize stores both map infos' size");
            if (T6.Content.Lui.Lui.Assets is { } materials)
            {
                Fn(0x007cc820, 0, 3, "");
                uint defaultMaterial = materials.DefaultMaterial;
                rig.Check(defaultMaterial != 0 && objective.icon == unchecked((int)defaultMaterial) && cg.objectiveMapInfo[70].icon == defaultMaterial &&
                    cg.objectiveMapInfo[71].icon == defaultMaterial, "objective_seticon with an empty name is the default material on the objective and both map infos");
            }
            else rig.CheckEqual(Trap(() => Fn(0x007cc820, 0, 3, "")), 0x007cc820u, "objective_seticon without a material registry is a loud trap");
            Fn(0x007ccdc0, 0, 3, "invisible");
            rig.Check(objective.state == 2 && cg.localObjectiveStates_desc[3] == 2 && objective.entNum == 0x3ff, "objective_state to invisible drops the entity link");
            Fn(0x007ccce0, 0, 3);
            rig.Check(objective.state == 0 && objective.origin[0] == 0 && objective.teamNum == 0 && objective.icon == 0 &&
                cg.objectiveMapInfo[70].icon == 0 && cg.objectiveMapInfo[70].flags == 0 && cg.objectiveMapInfo[70].iconSize == 0,
                "objective_delete clears the objective and its map infos");

            // ---- state words ----
            Admit((40, 4, 2, 1000f, 0f), (41, 6, 1, 0f, 0f));
            Fn(0x007c23f0, 1, 0, "room_a");
            rig.CheckEqual(cg.ambientRoomOverride, T6SndEmitterCommands.HashName("room_a"u8), "forceambientroom(1, x, room) stores the room's hash");
            Fn(0x007c23f0, 0, 0, "room_a");
            rig.CheckEqual(cg.ambientRoomOverride, 0u, "forceambientroom with enable 0 clears it");
            Fn(0x007c23f0, 1, 0, "room_a"); Fn(0x007c23f0, 1, 0);
            rig.CheckEqual(cg.ambientRoomOverride, 0u, "forceambientroom without a room clears it");
            Fn(0x007c23f0, 1, 0, "room_a"); Fn(0x007c23f0, 1);
            rig.CheckEqual(cg.ambientRoomOverride, T6SndEmitterCommands.HashName("room_a"u8), "forceambientroom with one parameter does nothing");
            Method(0x0046c6c0, 41);
            rig.CheckEqual(world.CentityWords(41).Flags37c, 0x100u, "setforcenotsimple sets flags378[1] bit 0x100");
            Method(0x007cf5b0, 41, 2);
            rig.Check(cg.scriptExtraCamEntNum[2] == 41 && cg.scriptExtraCamEntNum[0] == 0x3ff, "isextracam stores the entity in the camera slot");
            rig.CheckEqual(Error(() => Method(0x007cf5b0, 41, 4)), "IsExtraCam: camIndex out of range: 4", "isextracam camera index 0..3");
            Method(0x007cf510, 41, 1);
            rig.Check(cg.scriptExtraCamMultiCamRequest, "setmultiextracamactive");
            rig.CheckEqual(Error(() => Method(0x007cbe70, 41)), "GetAnimStateCategory() can only be called on actors", "getanimstatecategory rejects a non-actor");
            {
                byte[] actorImage = world.RequireEntity(41).Image;
                ushort savedType = BinaryPrimitives.ReadUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.eType));
                ushort savedUn2 = BinaryPrimitives.ReadUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.un2));
                try
                {
                    void SetActorState(ushort eType, ushort animState)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.eType), eType);
                        BinaryPrimitives.WriteUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.un2), animState);
                    }
                    SetActorState(0x10, 0);
                    rig.CheckEqual(Text(Method(0x007cbe70, 41)), "init", "getanimstatecategory state 0 (idle) is init");
                    SetActorState(0x10, 1);
                    rig.CheckEqual(Text(Method(0x007cbe70, 41)), "move", "getanimstatecategory state 1 (move_run) is move");
                    SetActorState(0x10, 0x100 | 32);
                    rig.CheckEqual(Text(Method(0x007cbe70, 41)), "combat", "getanimstatecategory masks bit 0x100 (state 32 -> combat)");
                    SetActorState(0x12, 40);
                    rig.CheckEqual(Text(Method(0x007cbe70, 41)), "traverse", "getanimstatecategory on actor corpse (0x12) state 40 is traverse");
                    SetActorState(0x10, 200);
                    rig.CheckEqual(Text(Method(0x007cbe70, 41)), "", "getanimstatecategory out of s_animStateNames range returns empty string");
                }
                finally
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.eType), savedType);
                    BinaryPrimitives.WriteUInt16LittleEndian(actorImage.AsSpan(GL.entityState_s.un2), savedUn2);
                }
            }

            // No snapshot yet: the forced CTF carrier HUD update (0069b790) returns before it reads anything.
            Fn(0x007ce630, 0, "allies", 1);
            rig.Check(cg.ctfFlagState[0] == 1 && cg.ctfFlagState[1] == 0, "setflagasaway(client, \"allies\", 1) stores the allies flag word");
            Fn(0x007ce630, 0, "axis", 1); Fn(0x007ce630, 0, "allies", 0);
            rig.Check(cg.ctfFlagState[0] == 0 && cg.ctfFlagState[1] == 1, "the axis flag word; the allies word cleared");
            rig.CheckEqual(Error(() => Method(0x007cefd0, 300, 1)), "SetFlagAsAway must be called on a valid entity", "the method rejects an entity that is not in the snapshot");

            // ---- getmovementtype ----
            rig.CheckEqual(Text(Method(0x007c9910, 40)), "", "getmovementtype without two snapshots is the empty constant");
            cg.snap = new() { serverTime = 1000 }; cg.nextSnap = new() { serverTime = 1050 };
            Admit((40, 4, 2, 1004f, 3f), (41, 6, 1, 0f, 0f));
            // (4, 3) units in 50 ms: 100 units/s, squared 10000: run (walk is below 10000).
            rig.CheckEqual(Text(Method(0x007c9910, 40)), "run", "getmovementtype: 100 units per second is run");
            rig.CheckEqual(Text(Method(0x007c9910, 41)), "", "an entity that does not move");
            Admit((40, 4, 2, 1008f, 3f), (41, 6, 1, 1f, 0f));
            rig.CheckEqual(Text(Method(0x007c9910, 40)), "walk", "below 100 units per second is walk");
            Admit((40, 4, 2, 1108f, 3f), (41, 6, 1, 1f, 0f));
            rig.CheckEqual(Text(Method(0x007c9910, 40)), "sprint", "170 units per second and more is sprint");

            // ---- sound playback controls (the port's sound device is not initialized: g_snd.init 0) ----
            var playbacks = new T6SndPlaybackState();
            rig.CheckEqual(playbacks.PlayedMs(12345), 0, "playedMs of an unknown playback id is 0");
            playbacks.Publish(7, 12345); playbacks.PublishPlayedMs(7, 880);
            rig.CheckEqual(playbacks.PlayedMs(12345), 880, "playedMs of the first record with the id");
            if (T6SndDatabaseSession.TryGet(rig.Game.Database, out var session) && session != null)
                rig.CheckEqual(Int(Fn(0x007bf6d0, 12345)), 0, "getplaybacktime of an unknown playback id is 0");
            else
                rig.CheckEqual(Trap(() => Fn(0x007bf6d0, 12345)), 0x007bf510u, "getplaybacktime without a sound session is a loud trap");
            rig.CheckEqual(Fn(0x00605830, 12345).type, VarType.VAR_UNDEFINED, "stopsound without an initialized sound system does nothing");
            rig.CheckEqual(Fn(0x007bf530, 12345, 0.5f).type, VarType.VAR_UNDEFINED, "setsoundvolume without an initialized sound system does nothing");
            rig.CheckEqual(Error(() => Fn(0x007bf530, 12345, float.NaN)), "setsoundvolume cannot be NAN.", "setsoundvolume rejects NaN");
            rig.CheckEqual(Error(() => Fn(0x007bf5f0, 12345, float.PositiveInfinity)), "setsoundvolumerate cannot be NAN.", "setsoundvolumerate rejects an infinite rate");

            // ---- effects ----
            Fn(0x004acc30, V(0, 0, 0), V(1, 0, 0));
            rig.CheckEqual(world.ActiveLocalEntities.Count, 0, "bullettracer ignores segments at or below originCorrection (5.0)");
            Fn(0x004acc30, V(0, 0, 0), V(100, 0, 0));
            rig.CheckEqual(world.ActiveLocalEntities.Count, 1, "bullettracer spawns a LE_MOVING_TRACER local entity");
            var tracer = world.ActiveLocalEntities[0];
            rig.Check(tracer.LeType == T6ClientScriptWorld.LocalEntityMovingTracer && tracer.TrType == 3 &&
                tracer.ClipDist == 100f && tracer.TrTime == 4000 && tracer.TrBase == Vector3.Zero,
                "bullettracer populates LE_MOVING_TRACER trajectory and clip distance");
            rig.CheckEqual(Error(() => Fn(0x007cb6a0, 1, 1, "tag_flash")),
                "Trying to get a local client index for a client '1' that is not a local client.", "playviewmodelfx checks the local client");
        }
        finally
        {
            world.CameraShakeOwner = null;
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Admit(params (int Slot, int Type, int UseCount, float X, float Y)[] states) =>
            AdmitWithAnim(states.Select(s => (s.Slot, s.Type, s.UseCount, s.X, s.Y, (ushort)0)).ToArray());

        void AdmitWithAnim(params (int Slot, int Type, int UseCount, float X, float Y, ushort AnimState)[] states)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(states.Length);
                foreach (var state in states)
                {
                    byte[] image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), state.Slot);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (ushort)state.Type);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), (ushort)state.UseCount);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.un2), state.AnimState);
                    int trBase = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(trBase), state.X);
                    BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(trBase + 4), state.Y);
                    writer.Write(state.Slot); writer.Write(state.UseCount); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { ServerTime = cg.nextSnap?.serverTime ?? 0, PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }

        VariableValue Fn(uint address, params object[] arguments) => Call(address, null, arguments);
        VariableValue Method(uint address, int entity, params object[] arguments) => Call(address, new scr_entref_t((ushort)entity, 0, 0), arguments);

        string? Error(Action call)
        {
            instance.gScrVarPub.error_message = null;
            try { call(); }
            catch (GscScriptErrorException) { string? text = instance.gScrVarPub.error_message; Reset(); return text; }
            return null;
        }

        uint Trap(Action call)
        {
            try { call(); }
            catch (GscTrapException trap) { Reset(); return trap.Address; }
            return 0;
        }

        void Reset()
        {
            var vm = instance.gScrVmPub;
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (bottomOfCall >= 0 && vm.top > bottomOfCall)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
        }

        VariableValue Call(uint address, scr_entref_t? reference, object[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottomOfCall = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case string text: GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0")); break;
                    case float[] vector: GscVm.Scr_AddVector(instance, vector); break;
                    case float number: GscVm.Scr_AddFloat(instance, number); break;
                    case Ent entity: GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, entity.Number, 0, 0)); break;
                    default: GscVm.Scr_AddInt(instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            if (reference is { } self) GscNatives.Method(address)(instance, self);
            else GscNatives.Function(address)(instance);
            return vm.inparamcount == 0 ? default : instance.vmValues[vm.top];
        }

        int Int(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_INTEGER, "the builtin returns an integer");
            return unchecked((int)value.u);
        }
        string Text(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_STRING, "the builtin returns a string");
            return Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(value.u)).TrimEnd('\0');
        }
        float[] V(float x, float y, float z) => [x, y, z];
    }

    sealed record Ent(int Number);
}
