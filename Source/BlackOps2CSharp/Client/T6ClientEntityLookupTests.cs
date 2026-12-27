using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientEntityLookupTests
{
    [HudSuite("client-entity-lookup")]
    static void Lookup(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        // Live boot seeds the shared canonical table through the server loader
        // before registering client fields. The HUD rig does not load scripts.
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0)
            GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].id = GscVariable.Scr_AllocArray(instance);
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.RegisterFields(runtime);
        world.ClientFields.FinalizeRegistration();
        int serverTop = rig.Inst.gScrVmPub.top;
        byte[] target = "lookup_fixture"u8.ToArray();
        ushort hash = checked((ushort)GscStringList.GetHashCode(target, (uint)target.Length));
        try
        {
            Call(0x006adde0, [0, "lookup_fixture", "targetname"], 0, null);
            Call(0x006b8c50, [0, 72], 1, value =>
                rig.CheckEqual(value.type, VarType.VAR_UNDEFINED, "server entities do not qualify before client snapshot admission"));
            Admit(72);
            Call(0x006adde0, [0, "lookup_fixture", "targetname"], 1, EntityNumber(72));
            Call(0x006b8c50, [0, 72], 1, EntityNumber(72));
            Call(0x006adde0, [0, "missing", "targetname"], 0, null);
            Call(0x006adde0, [0, "lookup_fixture", "unregistered_field"], 0, null);
            Call(0x006adde0, [0, "lookup_fixture", "origin"], 0, null, "key is not internally a string");
            Admit(72, 73);
            Call(0x006adde0, [0, "lookup_fixture", "targetname"], 0, null, "getent used with more than one entity");
            world.ClearSnapshot();
            Call(0x006b8c50, [0, 72], 1, value =>
                rig.CheckEqual(value.type, VarType.VAR_UNDEFINED, "snapshot retirement removes active lookup state"));
            int fake = world.FakeEntities.Allocate();
            var entity = world.FakeEntities.FindEntity(1024 + fake)!;
            uint name = instance.sl.SL_GetString("lookup_fixture\0"u8, 0, 6);
            entity.OwnedTargetName = checked((ushort)name);
            BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.targetname), (ushort)name);
            try
            {
                Call(0x006adde0, [0, "lookup_fixture", "targetname"], 1, EntityNumber(1024 + fake));
                Call(0x006b8c50, [0, 1024 + fake], 1, EntityNumber(1024 + fake));
            }
            finally
            {
                world.FakeEntities.Delete(fake);
                instance.sl.SL_RemoveRefToString(name);
            }
            Call(0x006b8c50, [0, 1024 + fake], 1, value =>
                rig.CheckEqual(value.type, VarType.VAR_UNDEFINED, "fake entity deletion retires lookup visibility"));
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "client entity lookup leaves server VM stack untouched");
        }
        finally
        {
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        Action<VariableValue> EntityNumber(int expected) => value =>
        {
            rig.CheckEqual(value.type, VarType.VAR_POINTER, "matching client centity returns a client entity object");
            rig.CheckEqual(instance.gScrVarGlob.objectVariableValue[value.u].u_f_next, (ushort)expected,
                "lookup preserves nextState.number rather than server entity identity");
        };

        void Admit(params int[] slots)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(slots.Length);
                foreach (int slot in slots)
                {
                    byte[] image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), slot);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.targetname), hash);
                    writer.Write(slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }

        void Call(uint address, object[] arguments, uint returns, Action<VariableValue>? inspect, string? error = null)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            instance.gScrVarPub.error_message = null;
            try
            {
                for (int index = arguments.Length - 1; index >= 0; --index)
                    if (arguments[index] is string text) GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0"));
                    else GscVm.Scr_AddInt(instance, (int)arguments[index]);
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                bool failed = false;
                try { GscNatives.Function(address)(instance); }
                catch (GscScriptErrorException) { failed = true; }
                rig.CheckEqual(failed, error != null, "lookup preserves retail error versus undefined result contract");
                if (error != null) rig.CheckEqual(instance.gScrVarPub.error_message, error, "lookup reports authenticated retail error");
                else
                {
                    rig.CheckEqual(vm.inparamcount, returns, "lookup preserves exact native return arity");
                    inspect?.Invoke(instance.vmValues[vm.top]);
                }
            }
            finally
            {
                if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
                while (vm.top > bottom)
                {
                    var value = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, value.type, value.u);
                }
                vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
                rig.CheckEqual(vm.top, bottom, "lookup releases every input and output VM reference");
            }
        }
    }
}
