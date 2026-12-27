using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientQueryBuiltinTests
{
    // The client entity queries (T6ClientEntityQueryBuiltins), the client copies of the string / vector functions
    // (T6ClientScriptCommonBuiltins) and the predicted-state / client-field queries (T6ClientStateQueryBuiltins).
    [HudSuite("client-query-builtins")]
    static void Queries(T6HudRig rig)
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
        var fields = world.ClientFields.Fields;
        var missileField = fields.RegisterClientFieldInternal(ClientFieldSet.Missile, "query_missile", 1, 3, 0, 1, 0, 0)!;
        var playerField = fields.RegisterClientFieldInternal(ClientFieldSet.ToPlayer, "query_personal", 1, 2, 0, 1, 0, 1)!;
        var worldField = fields.RegisterClientFieldInternal(ClientFieldSet.World, "query_world", 1, 4, 0, 1, 0, 0)!;
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        var cg = new LuiCodCgame { clientNum = 5 };
        rig.ClientEngine.cgArray = cg;
        rig.ClientEngine.clientUIActiveFlags = 1;
        int serverTop = rig.Inst.gScrVmPub.top;
        int bottomOfCall = -1;
        try
        {
            // ---- vectors and strings ----
            rig.CheckEqual(Float(Fn(0x007bd7e0, V(1, 2, 3), V(4, 6, 3))), 5f, "distance");
            rig.CheckEqual(Float(Fn(0x007bd920, V(0, 3, 4))), 5f, "length");
            rig.CheckEqual(Float(Fn(0x007bd980, V(1, 2, 3))), 14f, "lengthsquared");
            rig.CheckEqual(Text(Fn(0x006e15e0, "abcdef", 2)), "cdef", "getsubstr(text, start)");
            rig.CheckEqual(Text(Fn(0x006e15e0, "abcdef", 1, 3)), "bc", "getsubstr(text, start, end)");
            rig.CheckEqual(Text(Fn(0x006e15e0, "abc", 1, 99)), "bc", "getsubstr stops at the terminator");
            rig.CheckEqual(Text(Fn(0x006e15e0, "abc", 2, 1)), "", "getsubstr with end before start is empty");
            rig.CheckEqual(Int(Fn(0x007c0790, "weapon_mp", "_mp")), 1, "issubstr finds the needle");
            rig.CheckEqual(Int(Fn(0x007c0790, "weapon_mp", "zm")), 0, "issubstr misses");
            rig.CheckEqual(Text(Fn(0x0053d7f0, "MiXed_09")), "mixed_09", "tolower");
            rig.CheckEqual(string.Join("|", Strings(0x005e7cc0, "a,b;;c", ",;")), "a|b|c", "strtok splits on every delimiter and drops empty runs");
            rig.CheckEqual(Strings(0x005e7cc0, ";;", ";").Length, 0, "strtok of delimiters alone is an empty array");
            rig.CheckEqual(Int(Fn(0x007be1e0)), 0, "issplitscreen is 0 on this client");
            rig.CheckEqual(Int(Fn(0x007c1000, 0)), 1, "localclientactive(0) reads the UI-active bit");
            rig.ClientEngine.clientUIActiveFlags = 0;
            rig.CheckEqual(Int(Fn(0x007c1000, 0)), 0, "localclientactive(0) of an inactive client");
            rig.ClientEngine.clientUIActiveFlags = 1;
            rig.CheckEqual(Fn(0x007bf6b0).type, VarType.VAR_INTEGER, "getrealtime returns the millisecond clock");

            // ---- entity queries ----
            // 40: a dud missile owned by client 9, linked to 41; 41: a script mover; 9: a player; 42: a live missile
            // owned by client 12, whose centity no snapshot ever filled.
            Admit((40, 4, 1, 9 << 4 | 2, 41), (41, 6, 0, 0, -1), (9, 1, 0, 0, -1), (42, 4, 0, 12 << 4 | 1, -1));
            rig.CheckEqual(Int(Method(0x007c9c70, 40)), 1, "isgrenadedud reads the missile's dud word");
            rig.CheckEqual(Int(Method(0x007c9c70, 42)), 0, "isgrenadedud of a live missile");
            rig.CheckEqual(Int(Method(0x007c9c70, 41)), 0, "isgrenadedud of another entity type");
            rig.CheckEqual(Int(Method(0x007c6a50, 9)), 1, "isplayer");
            rig.CheckEqual(Int(Method(0x007c6a50, 40)), 0, "isplayer of a missile");
            rig.CheckEqual(Int(Method(0x007c6b20, 9)), 0, "isai of a player");
            rig.CheckEqual(Int(Method(0x00473a10, 9)), 1, "isalive of a player");
            rig.CheckEqual(Error(() => Method(0x00473a10, 40)), "IsAlive called on the wrong kind of entity", "isalive rejects a missile");
            rig.CheckEqual(EntityNumber(Method(0x007ce850, 40, 0)), 9, "getowner is the entity of the owner client slot");
            rig.CheckEqual(EntityNumber(Method(0x007ce850, 42, 0)), 0, "getowner of a never-admitted client slot reads its zeroed number");
            rig.CheckEqual(EntityNumber(Method(0x007cf110, 40)), 41, "getparententity is the linked parent");
            rig.CheckEqual(Method(0x007cf110, 41).type, VarType.VAR_UNDEFINED, "getparententity without a link is undefined");
            rig.CheckEqual(Error(() => MethodOf(0x007c9c70, new scr_entref_t(40, 1, 0))), "not an entity", "a non-entity reference is the script error");
            rig.CheckEqual(Int(Method(0x007c6af0, 5)), 0, "islocalplayer needs a next snapshot with otherFlags & 6");
            cg.nextSnap = new();
            cg.nextSnap.ps.otherFlags = 2; cg.nextSnap.ps.clientNum = 5;
            rig.CheckEqual(Int(Method(0x007c6af0, 5)), 1, "islocalplayer of the snapshot's client");
            rig.CheckEqual(Int(Method(0x007c6af0, 9)), 0, "islocalplayer of another player");

            // ---- predicted player state ----
            rig.CheckEqual(Vector(Fn(0x007bfcb0, 0)), (0f, 0f, 0f), "getlocalclientpos before the first prediction is the zeroed state");
            byte[] ps = new byte[GL.playerState_s.Size];
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), rig.Game.G_GetWeaponForFullName("mp7_mp"));
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), 5);
            WriteVector(ps, GL.playerState_s.origin, 10, 20, 30);
            WriteVector(ps, GL.playerState_s.viewangles, 1, 90, 0);
            BitConverter.TryWriteBytes(ps.AsSpan(GL.playerState_s.viewHeightCurrent), 60f);
            BinaryPrimitives.WriteInt16LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked_entNum), 41);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientFields), 2u << (int)playerField.bitOffset);
            world.AdmitPrediction(ps);
            rig.CheckEqual(Vector(Fn(0x007bfcb0, 0)), (10f, 20f, 30f), "getlocalclientpos reads the predicted origin");
            rig.CheckEqual(Vector(Fn(0x007c0430, 0)), (1f, 90f, 0f), "getlocalclientangles reads the predicted view angles");
            rig.CheckEqual(Vector(Fn(0x007c0360, 0)), (10f, 20f, 90f), "getlocalclienteyepos adds viewHeightCurrent (no lean)");
            rig.CheckEqual(Int(Fn(0x007c0f10, 0, new Ent(41))), 1, "isinvehicle of the view-locked entity");
            rig.CheckEqual(Int(Fn(0x007c0f10, 0, new Ent(40))), 0, "isinvehicle of another entity");
            rig.CheckEqual(Error(() => Fn(0x007bfcb0, 1)), "Trying to get a local client index for a client '1' that is not a local client.",
                "a local client number other than 0 is the CScr_GetLocalClientNum error");

            // ---- client fields ----
            rig.CheckEqual(Int(Fn(0x007cdf30, new Ent(40), "query_missile")), 3, "codegetclientfield reads the missile set out of the entity");
            rig.CheckEqual(Error(() => Fn(0x007cdf30, new Ent(45), "query_missile")), "Unknown client field set.", "an entity type without a set");
            rig.CheckEqual(Int(Fn(0x007ce060, new Ent(9), "query_personal")), 2, "codegetplayerstateclientfield reads the predicted player state");
            rig.CheckEqual(Int(Fn(0x007ce0e0, "query_world")), 6, "codegetworldclientfield reads the snapshot's match state");

            // ---- centity / cg state words ----
            var footsteps = LuiCodEntityFootstepState.For(cg.clientEntities[9]);
            Method(0x007c97c0, 9, "MUD");
            rig.CheckEqual(footsteps.SurfaceOverride, (byte)14, "setmaterialoverride stores the surface type of a name (case-insensitive)");
            Method(0x007c97c0, 9, "no_such_surface");
            rig.CheckEqual(footsteps.SurfaceOverride, (byte)0, "an unknown surface name stores 0");
            Method(0x007c97c0, 9, "riotshield");
            Method(0x007c9820, 9);
            rig.CheckEqual(footsteps.SurfaceOverride, (byte)0, "clearmaterialoverride");
            Method(0x007c9860, 9, "fly_step_run_plr");
            rig.CheckEqual(unchecked((uint)footsteps.StepSound), T6SndEmitterCommands.HashName("fly_step_run_plr"u8), "setsteptriggersound stores SND_HashName");
            Method(0x007c98c0, 9);
            rig.CheckEqual(footsteps.StepSound, 0, "clearsteptriggersound");
            rig.CheckEqual(T6ClientMiscStateBuiltins.SurfaceTypeFromName("default"), 0, "Com_SurfaceTypeFromName: default is 0");
            rig.CheckEqual(T6ClientMiscStateBuiltins.SurfaceTypeFromName("bark"), 1, "Com_SurfaceTypeFromName: the first surface is 1");
            rig.CheckEqual(T6ClientMiscStateBuiltins.SurfaceTypeFromName("opaqueglass"), -1, "Com_SurfaceTypeFromName: only the 31 surface names match");
            Method(0x007ceb60, 9, 1);
            rig.CheckEqual(cg.globalScramblerActive, 1, "setenemyglobalscrambler stores cg.globalScramblerActive");
            Method(0x007ceb60, 9, 0);
            rig.CheckEqual(Int(Fn(0x004d1040, 0)), 1, "issplitscreenhost(0): the primary local client");
            rig.CheckEqual(Int(Fn(0x004d1040, -1)), 0, "issplitscreenhost(-1)");
            rig.CheckEqual(Int(Method(0x007c6bc0, 5)), 1, "issplitscreenhost on the primary client's entity");
            rig.CheckEqual(Int(Method(0x007c6bc0, 9)), 0, "issplitscreenhost on another player");
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "client queries leave the server VM untouched");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Admit(params (int Slot, int Type, int Dud, int Faction, int Parent)[] states)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(states.Length + 1);
                foreach (var state in states.Append((Slot: 45, Type: 0, Dud: 0, Faction: 0, Parent: -1)))
                {
                    byte[] image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), state.Slot);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (ushort)state.Type);
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u), state.Dud);
                    BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction), (short)state.Faction);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo), (ushort)(state.Parent + 1));
                    if (state.Type == 4)
                        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.clientFields),
                            3u << (int)missileField.bitOffset);
                    writer.Write(state.Slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            byte[] match = new byte[GL.MatchState.Size];
            new ImageWords(match).Word(worldField.fieldOffset) = 6u << (int)worldField.bitOffset;
            world.AdmitSnapshot(new() { PlayerState = new byte[GL.playerState_s.Size], MatchState = match, ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }

        static void WriteVector(byte[] image, int offset, float x, float y, float z)
        {
            BitConverter.TryWriteBytes(image.AsSpan(offset), x);
            BitConverter.TryWriteBytes(image.AsSpan(offset + 4), y);
            BitConverter.TryWriteBytes(image.AsSpan(offset + 8), z);
        }

        VariableValue Fn(uint address, params object[] arguments) => Call(address, null, arguments);
        VariableValue Method(uint address, int entity, params object[] arguments) => Call(address, new scr_entref_t((ushort)entity, 0, 0), arguments);
        VariableValue MethodOf(uint address, scr_entref_t reference, params object[] arguments) => Call(address, reference, arguments);

        string? Error(Action call)
        {
            instance.gScrVarPub.error_message = null;
            try { call(); }
            catch (GscScriptErrorException) { string? text = instance.gScrVarPub.error_message; Reset(); return text; }
            return null;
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

        // Runs the builtin and returns its (single) result; the result's references are released before the next call.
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
        float Float(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_FLOAT, "the builtin returns a float");
            return BitConverter.UInt32BitsToSingle(value.u);
        }
        string Text(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_STRING, "the builtin returns a string");
            return Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(value.u)).TrimEnd('\0');
        }
        (float, float, float) Vector(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_VECTOR, "the builtin returns a vector");
            return (GscVariable.VectorComponent(instance, value.u, 0), GscVariable.VectorComponent(instance, value.u, 1),
                GscVariable.VectorComponent(instance, value.u, 2));
        }
        int EntityNumber(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_POINTER, "the builtin returns an entity");
            return instance.gScrVarGlob.objectVariableValue[value.u].u_f_next;
        }
        string[] Strings(uint address, params object[] arguments)
        {
            var array = Fn(address, arguments);
            rig.CheckEqual(array.type, VarType.VAR_POINTER, "the builtin returns an array");
            var result = new List<string>();
            for (int index = 0; ; ++index)
            {
                uint child = GscVariable.FindVariable(instance, array.u, ((uint)index + 0xff800000) & 0xffffff);
                if (child == 0) break;
                result.Add(Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(instance.gScrVarGlob.childVariableValue[child].u)).TrimEnd('\0'));
            }
            return [.. result];
        }
        float[] V(float x, float y, float z) => [x, y, z];
    }

    sealed record Ent(int Number);
}
