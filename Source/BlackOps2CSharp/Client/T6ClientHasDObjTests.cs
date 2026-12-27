using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientHasDObjTests
{
    // CScr_HasDObj (t6mp 0043add0, body 00488090) over the admitted cgame entities and the bound DObj owners.
    [HudSuite("client-hasdobj")]
    static void HasDObj(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        rig.Check(GscNatives.IsRegistered(0x0043add0, true), "the client runtime registers hasdobj");
        rig.Check(GscNatives.IsRegistered(0x004fca50, true) && GscNatives.IsRegistered(0x007ce950, true) &&
            GscNatives.IsRegistered(0x005f8e00, true) && GscNatives.IsRegistered(0x00553f60, true),
            "the client runtime registers the DObj tag and visibility methods");
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0)
            GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].id = GscVariable.Scr_AllocArray(instance);
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.RegisterFields(runtime);
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 5 };
        var asked = new List<T6ClientDObjDispatch.Owner>();
        var present = new HashSet<int>();
        try
        {
            Admit((40, 4, 0, 7), (41, 6, 0, 3), (42, 6, 0x20000, 1), (43, 14, 0, 1), (44, 5, 0, 1), (45, 0, 0, 9), (9, 1, 0, 2));
            bool trapped = false;
            try { Call(40, 0); }
            catch (GscTrapException trap) { trapped = trap.Address == 0x0043add0; }
            rig.Check(trapped, "a DObj query without a mounted cgame DObj owner is a loud trap");
            world.DObjs.BindExistence(owner => { asked.Add(owner); return present.Contains(owner.Entity); });
            rig.CheckEqual(Call(40, 0), 0, "a missile whose owner holds no DObj reads 0");
            rig.Check(asked.Count == 1 && asked[0] == new T6ClientDObjDispatch.Owner(40, 7, false),
                "the owner is asked for the admitted packet incarnation");
            present.Add(40); present.Add(41); present.Add(45); present.Add(9); present.Add(5);
            rig.CheckEqual(Call(40, 0), 1, "a missile with a DObj reads 1");
            rig.CheckEqual(Call(41, 0), 1, "a script mover with a DObj reads 1");
            rig.CheckEqual(Call(45, 0), 1, "a general entity with a DObj reads 1");
            rig.CheckEqual(Call(9, 0), 1, "a remote player with a DObj reads 1");
            asked.Clear();
            rig.CheckEqual(Call(5, 0), 1, "the local player reads its predicted DObj");
            rig.Check(asked.Count == 1 && asked[0] == new T6ClientDObjDispatch.Owner(5, 0, true),
                "the local player is asked as the predicted owner, without a packet entity");
            asked.Clear();
            rig.CheckEqual(Call(44, 0), 0, "an entity type CG_ProcessEntity gives no DObj reads 0");
            rig.CheckEqual(Call(300, 0), 0, "an entity outside the snapshot reads 0 (CG_ShutdownEntity freed its DObj)");
            rig.CheckEqual(asked.Count, 0, "neither asks a DObj owner");
            // No cgame DObj owner in this client (a destructible script mover): no client DObj, never a trap.
            asked.Clear();
            rig.Check(Call(42, 0) == 0 && asked.Count == 0,
                "an entity type without a mounted cgame DObj owner reads 0 and asks no owner");
            // A vehicle (eType 14) delegates to the mounted cgame DObj owner.
            asked.Clear();
            rig.CheckEqual(Call(43, 0), 0, "a vehicle without a mounted DObj reads 0");
            rig.CheckEqual(asked.Count, 1, "a vehicle asks its cgame DObj owner");
            present.Add(43);
            rig.CheckEqual(Call(43, 0), 1, "a vehicle with a mounted DObj reads 1");
            int fake = world.FakeEntities.Allocate();
            rig.CheckEqual(Call(T6ClientFakeEntities.FirstEntity + fake, 0), 0, "a client script entity without a model reads 0");
            world.FakeEntities.Delete(fake);
            rig.CheckEqual(Call(40, 1, "Trying to get a local client index for a client '1' that is not a local client."), -1,
                "a local client number other than 0 is the CScr_GetLocalClientNum error");
            rig.CheckEqual(Call(40, 0, classnum: 1), 1, "the class number of the reference is not read");
        }
        finally
        {
            world.DObjs.Unbind();
            rig.ClientEngine.cgArray = oldCg;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Admit(params (int Slot, int Type, uint Flags, int Generation)[] states)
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
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), state.Flags);
                    writer.Write(state.Slot); writer.Write(state.Generation); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }

        // The returned int, or -1 when the call raised the expected script error.
        int Call(int entity, int localClient, string? error = null, ushort classnum = 0)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            instance.gScrVarPub.error_message = null;
            try
            {
                GscVm.Scr_AddInt(instance, localClient);
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                bool failed = false;
                try { GscNatives.Method(0x0043add0)(instance, new scr_entref_t((ushort)entity, classnum, 0)); }
                catch (GscScriptErrorException) { failed = true; }
                rig.CheckEqual(failed, error != null, "hasdobj raises a script error only for a bad local client");
                if (error != null)
                {
                    rig.CheckEqual(instance.gScrVarPub.error_message, error, "hasdobj reports the retail local-client error");
                    return -1;
                }
                rig.CheckEqual(vm.inparamcount, 1u, "hasdobj returns one value");
                rig.CheckEqual(instance.vmValues[vm.top].type, VarType.VAR_INTEGER, "hasdobj returns an integer");
                return unchecked((int)instance.vmValues[vm.top].u);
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
            }
        }
    }
}
