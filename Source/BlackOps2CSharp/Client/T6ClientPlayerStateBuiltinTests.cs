using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientPlayerStateBuiltinTests
{
    // The predicted player state, client info and previous-lerp-state queries (T6ClientPlayerStateBuiltins).
    [HudSuite("client-player-state-builtins")]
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
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        float[] oldCenter = [.. rig.ClientEngine.mapCenter];
        var cg = new LuiCodCgame { clientNum = 5 };
        rig.ClientEngine.cgArray = cg;
        rig.ClientEngine.clientUIActiveFlags = 1;
        int bottomOfCall = -1;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
        uint mp7 = rig.Game.G_GetWeaponForFullName("mp7_mp");
        try
        {
            // ---- the predicted player state ----
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), 5);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), mp7);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.heldWeapons + 3 * GL.PlayerHeldWeapon.Size), mp7);
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.ammoInClip + 3 * GL.AmmoClip.Size), 27);
            BinaryPrimitives.WriteInt16LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked_entNum), 41);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.linkFlags), 5);
            WriteVector(ps, GL.playerState_s.velocity, 3, 4, 12);
            world.AdmitPrediction(ps);
            rig.CheckEqual(Text(Fn(0x007cc0d0, 0)), rig.Game.WeaponDefs.Variant(mp7).szInternalName, "getcurrentweapon is the variant's internal name");
            rig.CheckEqual(Int(Fn(0x007c0560, 0, "mp7_mp")), 27, "getweaponammoclip reads the clip of the held slot");
            rig.CheckEqual(Int(Fn(0x007c0560, 0, "an94_mp")), 0, "getweaponammoclip of a weapon that is not held");
            rig.CheckEqual(Int(Fn(0x0042a4d0, 0)), 0, "isads at fWeaponPosFrac 0");
            foreach (var (state, melee, grenade) in new[] { (0x12, 0, 0), (0x13, 1, 0), (0x15, 1, 0), (0x16, 0, 1), (0x1d, 0, 1), (0x1e, 0, 0) })
            {
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.weaponstate), state);
                world.AdmitPrediction(ps);
                rig.CheckEqual(Int(Fn(0x007c0630, 0)), melee, $"ismeleeing at weaponstate 0x{state:x}");
                rig.CheckEqual(Int(Fn(0x007c05c0, 0)), grenade, $"isthrowinggrenade at weaponstate 0x{state:x}");
            }
            rig.CheckEqual(Int(Fn(0x007c0730, 0)), 0, "isonturret without the turret flags");
            BitConverter.TryWriteBytes(ps.AsSpan(GL.playerState_s.fWeaponPosFrac), 0.25f);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.eFlags), 0x200);
            world.AdmitPrediction(ps);
            rig.CheckEqual(Int(Fn(0x0042a4d0, 0)), 1, "isads above 0");
            rig.CheckEqual(Int(Fn(0x007c0730, 0)), 1, "isonturret reads eFlags 0x300");
            rig.CheckEqual(Error(() => Fn(0x0042a4d0, 1)), "Trying to get a local client index for a client '1' that is not a local client.",
                "the predicted-state queries take local client 0 only");
            rig.ClientEngine.mapCenter[0] = 7; rig.ClientEngine.mapCenter[1] = -8; rig.ClientEngine.mapCenter[2] = 9;
            rig.CheckEqual(Vector(Fn(0x006460c0)), (7f, -8f, 9f), "getmapcenter is cls.mapCenter");
            rig.CheckEqual(string.Join("|", Strings(0x007bfd50, "a b  c ")), "a|b||c|", "splitargs cuts at every space and keeps empty pieces");
            rig.CheckEqual(string.Join("|", Strings(0x007bfd50, "single")), "single", "splitargs of a string without a space");

            // ---- entities: 40 a missile, 41 a script mover, 9 a player (remote-control flag), 30 a vehicle ----
            Admit(100, [], (40, 4, 0u, 0f), (41, 6, 0u, 0f), (9, 1, 0x10000000u, 0f), (30, 14, 0u, 0f));
            rig.CheckEqual(Int(Method(0x007cb900, 9)), 0, "isremotecontrolling before any transition reads the zeroed prevState");
            Admit(150, [Client(9, 0x3ff), Client(3, 30)], (40, 4, 0x200000u, 100f), (41, 6, 0u, 0f), (9, 1, 0u, 0f), (30, 14, 0u, 0f));
            rig.CheckEqual(Int(Method(0x007cb900, 9)), 1, "isremotecontrolling reads prevState.eFlags2 (the state before the transition)");
            rig.CheckEqual(Int(Method(0x007cb850, 40)), 0, "isburning reads prevState: the flag of the new state is not there yet");
            Admit(200, [Client(9, 0x3ff), Client(5, 30)], (40, 4, 0x200000u, 100f), (41, 6, 0u, 0f), (9, 1, 0u, 0f), (30, 14, 0u, 0f));
            rig.CheckEqual(Int(Method(0x007cb850, 40)), 1, "isburning one transition later");
            rig.CheckEqual(Int(Method(0x007cb900, 9)), 0, "isremotecontrolling once the flag left prevState");
            rig.CheckEqual(Int(Method(0x007c0e40, 41, 0)), 1, "islocalplayerviewlinked of the view-locked entity");
            rig.CheckEqual(Int(Method(0x007c0e40, 40, 0)), 0, "islocalplayerviewlinked of another entity");
            rig.CheckEqual(Int(Method(0x007c0d90, 5)), 0, "islocalplayerweaponviewonlylinked compares (linkFlags & 4) with 1: always 0");
            rig.CheckEqual(Int(Method(0x005e7a60, 9, 0)), 0, "isdriving of a client whose attachedVehEntNum is 0x3ff");
            rig.CheckEqual(Int(Method(0x005e7a60, 3, 0)), 1, "isdriving keeps the vehicle of a client the last snapshot did not list");
            rig.CheckEqual(Int(Method(0x005e7a60, 4, 0)), 1, "isdriving of a never-listed client reads the zeroed clientinfo (0 is not 0x3ff)");
            rig.CheckEqual(Error(() => Method(0x005e7a60, 40, 0)), "IsDriving not called on a player.", "isdriving above com_maxclients");
            rig.CheckEqual(Int(Method(0x00633280, 30)), 0, "getlocalclientdriver: the local client sits in the vehicle");
            rig.CheckEqual(Error(() => Method(0x00633280, 41)), "GetLocalClientDriver not called on a vehicle.", "getlocalclientdriver on a non-vehicle");
            rig.CheckEqual(Error(() => Method(0x0068f1c0, 41, 0)), "IsLocalClientDriver not called on a vehicle.", "islocalclientdriver on a non-vehicle");
            rig.CheckEqual(Int(Method(0x0068f1c0, 30, 0)), 1, "islocalclientdriver returns 1 when the predicted client is attached to this vehicle");
            rig.CheckEqual(Float(Method(0x007c2c30, 30)), 0f, "getspeed on a vehicle lerps trDelta without trapping");

            // ---- getspeed ----
            cg.snap = new() { serverTime = 150 }; cg.nextSnap = new() { serverTime = 200 };
            rig.CheckEqual(Float(Method(0x007c2c30, 40)), 0f, "getspeed of an entity at rest");
            Admit(250, [], (40, 4, 0u, 103f), (41, 6, 0u, 0f), (9, 1, 0u, 0f), (30, 14, 0u, 0f));
            cg.snap = new() { serverTime = 200 }; cg.nextSnap = new() { serverTime = 250 };
            rig.CheckEqual(Float(Method(0x007c2c30, 40)), (float)(3.0 / 50.0 * 1000.0), "getspeed is the distance between the two snapshot positions per second");
            cg.nextSnap.ps.otherFlags = 2; cg.nextSnap.ps.clientNum = 5;
            rig.CheckEqual(Float(Method(0x007c2c30, 5)), 13f, "getspeed of the local player is the length of the predicted velocity");
            cg.snap = null;
            rig.CheckEqual(Float(Method(0x007c2c30, 5)), 0f, "getspeed without two snapshots is 0");

            // ---- hasperk ----
            int perk = BgPerks.BG_GetPerkIndexForName("specialty_fastreload"u8);
            cg.clientinfo[9].infoValid = true;
            cg.clientinfo[9].perks[perk >> 5] = 1u << (perk & 31);
            rig.CheckEqual(Int(Method(0x007cba40, 9, 0, "specialty_fastreload")), 1, "hasperk reads the client info's perk bits");
            cg.clientinfo[9].perks[perk >> 5] = 0;
            rig.CheckEqual(Int(Method(0x007cba40, 9, 0, "specialty_fastreload")), 0, "hasperk without the bit and without a valid centity");
            rig.CheckEqual(Error(() => Method(0x007cba40, 9, 0, "specialty_nonsense")), "Unknown perk: specialty_nonsense\n", "hasperk of an unknown perk");
            rig.CheckEqual(Error(() => Method(0x007cba40, 18, 0, "specialty_fastreload")), "hasperk() can only be called on local players 18", "hasperk above client slot 17");
            rig.CheckEqual(Error(() => Method(0x007cba40, 9, 1, "specialty_fastreload")), "player hasperk(<localClientNum>, <perk>): localClientNum out of range", "hasperk of another local client");
        }
        finally
        {
            Reset();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            oldCenter.CopyTo(rig.ClientEngine.mapCenter, 0);
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        byte[] Client(int index, int vehicle)
        {
            byte[] image = new byte[GL.clientState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.clientState_s.clientIndex), index);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.clientState_s.attachedVehEntNum), vehicle);
            return image;
        }

        void Admit(int serverTime, byte[][] clients, params (int Slot, int Type, uint Flags2, float X)[] states)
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
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2), state.Flags2);
                    BitConverter.TryWriteBytes(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase), state.X);
                    writer.Write(state.Slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { ServerTime = serverTime, PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = clients,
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

        string? Error(Action call)
        {
            instance.gScrVarPub.error_message = null;
            try { call(); }
            catch (GscScriptErrorException) { string? text = instance.gScrVarPub.error_message; Reset(); return text; }
            return null;
        }

        bool Traps(Action call, uint address)
        {
            try { call(); }
            catch (GscTrapException trap) { Reset(); return trap.Address == address; }
            return false;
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
    }
}
