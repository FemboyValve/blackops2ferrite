using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientRumbleTests
{
    // The cgame rumble owner (T6ClientRumble) over the install's own rumble files, and the client-script rumble
    // builtins (T6ClientRumbleBuiltins).
    [HudSuite("client-rumble")]
    static void Rumble(T6HudRig rig)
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
        var engine = rig.ClientEngine;
        var oldCg = engine.cgArray;
        int oldFlags = engine.clientUIActiveFlags;
        var saved = Enumerable.Range(0, T6ClientRumble.MaxInfos).Select(index =>
            engine.gameState.Get(T6ClientRumble.FirstConfigString + index).ToArray()).ToArray();
        var cg = new LuiCodCgame { clientNum = 5, time = 1000 };
        engine.cgArray = cg;
        engine.clientUIActiveFlags = 1;
        int bottomOfCall = -1;
        var device = new RecordingDevice();
        try
        {
            // ---- registration from the configstrings and the install's rumble files ----
            string[] names = ["damage_heavy", "grenade_rumble", "slide_rumble", "riotshield_impact"];
            for (int index = 0; index < T6ClientRumble.MaxInfos; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index,
                    index >= 1 && index <= names.Length ? Encoding.Latin1.GetBytes(names[index - 1]) : []);
            world.RegisterRumbles();
            var rumble = world.Rumble;
            rig.Check(ReferenceEquals(rumble.Device, FerriteGamepadRumbleDevice.Instance),
                "T6ClientRumble defaults to FerriteGamepadRumbleDevice.Instance");
            rumble.Device = device;
            for (int index = 1; index <= names.Length; ++index)
            {
                var info = rumble.Infos[index];
                Console.WriteLine($"rumble {names[index - 1]}: duration {info.Duration} ms, range {info.Range}, fade {info.FadeWithDistance}, broadcast {info.Broadcast}, " +
                    $"high {info.HighRumbleGraph?.Name} ({info.HighRumbleGraph?.KnotCount} knots), low {info.LowRumbleGraph?.Name} ({info.LowRumbleGraph?.KnotCount} knots)");
                rig.CheckEqual(info.RumbleNameIndex, T6ClientRumble.FirstConfigString + index, $"{names[index - 1]}: registered under its configstring");
                rig.Check(info.Duration > 0 && info.HighRumbleGraph is { KnotCount: > 1 } && info.LowRumbleGraph is { KnotCount: > 1 },
                    $"{names[index - 1]}: a duration in milliseconds and two parsed graphs");
                rig.Check(info.Broadcast == 0 || info.Range != 0, $"{names[index - 1]}: a broadcast rumble has a range");
            }
            rig.CheckEqual(rumble.Infos[names.Length + 1].RumbleNameIndex, 0, "registration stops at the first empty configstring");
            // damage_heavy, grenade_rumble and riotshield_impact name two files each. slide_rumble names one file for both
            // motors: LoadRumbleGraph reads a file no loaded graph has once per motor, so it holds two graphs of one name.
            rig.CheckEqual(rumble.Graphs.Count(graph => graph.KnotCount != 0), 8, "every missing graph file is read into its own slot");
            rig.Check(rumble.Infos[3].HighRumbleGraph!.Name == rumble.Infos[3].LowRumbleGraph!.Name &&
                !ReferenceEquals(rumble.Infos[3].HighRumbleGraph, rumble.Infos[3].LowRumbleGraph),
                "an unloaded file named for both motors is loaded twice (LoadRumbleGraph)");
            for (int index = 1; index < T6ClientRumble.MaxInfos; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index, index == 1 ? "riotshield_impact"u8 : []);
            world.RegisterRumbles();
            rig.Check(rumble.Graphs.Count(graph => graph.KnotCount != 0) == 8 && ReferenceEquals(rumble.Infos[1].HighRumbleGraph, rumble.Infos[4].HighRumbleGraph),
                "a loaded graph is shared by file name (without case)");
            for (int index = 1; index <= names.Length; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index, Encoding.Latin1.GetBytes(names[index - 1]));
            world.RegisterRumbles();
            rig.CheckEqual(rumble.GetRumbleInfoIndexFromName("slide_rumble"u8), 3, "GetRumbleInfoIndexFromName matches exactly");
            rig.CheckEqual(rumble.GetRumbleInfoIndexFromName("Slide_Rumble"u8), -1, "GetRumbleInfoIndexFromName is case-sensitive");

            int local = Array.FindIndex(names, name => rumble.Infos[Array.IndexOf(names, name) + 1].Broadcast == 0) + 1;
            int broadcast = Array.FindIndex(names, name => rumble.Infos[Array.IndexOf(names, name) + 1].Broadcast != 0) + 1;
            rig.Check(local > 0 && broadcast > 0, "the fixture holds a non-broadcast and a broadcast rumble");
            if (local <= 0 || broadcast <= 0) return;
            byte[] localName = Encoding.Latin1.GetBytes(names[local - 1]), broadcastName = Encoding.Latin1.GetBytes(names[broadcast - 1]);
            var localInfo = rumble.Infos[local];
            var broadcastInfo = rumble.Infos[broadcast];

            // ---- PlayRumbleInternal's gate ----
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 5, default);
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null), "no rumble plays before the first snapshot");
            cg.nextSnap = new();
            cg.nextSnap.ps.clientNum = 5;
            Admit((5, 1, 0u, new Vector3(0, 0, 0)), (9, 1, 0u, new Vector3(100, 0, 0)), (40, 4, 0u, new Vector3(0, 300, 0)));
            cg.nextSnap.ps.pm_type = 5;
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 5, default);
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null), "no rumble plays in pm_type 5");
            cg.nextSnap.ps.pm_type = 0;

            // ---- a non-broadcast rumble on the local player ----
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 5, default);
            var first = rumble.Active[0];
            rig.Check(ReferenceEquals(first.RumbleInfo, localInfo) && first.StartTime == 1000 && !first.Loop &&
                first.SourceType == T6ClientRumble.SourceEntity && first.EntityNum == 5, "the rumble takes the first free slot");
            float expectedLow = Evaluate(localInfo.LowRumbleGraph!, 0f), expectedHigh = Evaluate(localInfo.HighRumbleGraph!, 0f);
            rig.Check(rumble.LowRumble == expectedLow && rumble.HighRumble == expectedHigh,
                "PlayRumbleInternal calculates the pad at once: the graphs at time 0");
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 5, default);
            rig.CheckEqual(rumble.Active.Count(slot => slot.RumbleInfo != null), 1, "the same rumble at the same time is a duplicate");
            cg.time = 1000 + (int)(localInfo.Duration * 0.5f);
            rumble.Update();
            float midLow = Evaluate(localInfo.LowRumbleGraph!, (float)(cg.time - 1000) / localInfo.Duration);
            float midHigh = Evaluate(localInfo.HighRumbleGraph!, (float)(cg.time - 1000) / localInfo.Duration);
            rig.Check(rumble.LowRumble == midLow && rumble.HighRumble == midHigh,
                "CG_UpdateRumble evaluates both graphs at the elapsed fraction");
            ushort expectedLeft = (ushort)Math.Clamp(MathF.Round(Math.Clamp(midLow, 0f, 1f) * 65535f), 0f, 65535f);
            ushort expectedRight = (ushort)Math.Clamp(MathF.Round(Math.Clamp(midHigh, 0f, 1f) * 65535f), 0f, 65535f);
            rig.Check(device.LastLeft == expectedLeft && device.LastRight == expectedRight,
                "CG_UpdateRumble pushes motor speeds to the gamepad device");
            cg.time = 1000 + (int)localInfo.Duration + 1;
            rumble.Update();
            rig.Check(first.RumbleInfo == null && first.StartTime == -1 && rumble.LowRumble == 0 && rumble.HighRumble == 0 &&
                device.LastLeft == 0 && device.LastRight == 0,
                "a finished rumble is removed and an empty list zeroes the pad");

            // ---- a non-broadcast rumble on other entities ----
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 40, default);
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null), "a non-player entity cannot play a non-broadcast rumble on itself");
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 300, default);
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null), "an entity outside the snapshot plays nothing");
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 9, default);
            rig.Check(rumble.Active[0].RumbleInfo != null && rumble.LowRumble == 0 && rumble.HighRumble == 0,
                "another player's non-broadcast rumble is listed but does not reach the local pad");
            int zeroWritesBeforeStop = device.Writes;
            rumble.StopAllRumbles();
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null && slot.StartTime == -1) && device.Writes == zeroWritesBeforeStop + 1,
                "CG_StopAllRumbles clears every slot and writes the zeroed state to an enabled gamepad");
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourcePosition, 0, new Vector3(1, 2, 3));
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo == null), "a non-broadcast rumble cannot play on a position");

            // ---- broadcast: range and distance fade against the receiver (cg.refdef.vieworg) ----
            cg.refdefVieworg[0] = 0; cg.refdefVieworg[1] = 0; cg.refdefVieworg[2] = 0;
            float range = broadcastInfo.Range;
            cg.time = 5000;
            rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourcePosition, 0, new Vector3(range * 2, 0, 0));
            rig.Check(rumble.Active[0].RumbleInfo != null && rumble.LowRumble == 0 && rumble.HighRumble == 0, "a broadcast rumble out of range is silent");
            rumble.StopAllRumbles();
            rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourcePosition, 0, new Vector3(range * 0.25f, 0, 0));
            float scale = broadcastInfo.FadeWithDistance != 0 ? 1f - (range * 0.25f) / range : 1f;
            rig.Check(rumble.LowRumble == Evaluate(broadcastInfo.LowRumbleGraph!, 0f) * scale && rumble.HighRumble == Evaluate(broadcastInfo.HighRumbleGraph!, 0f) * scale,
                "a broadcast rumble in range is scaled by its distance fade");
            rumble.StopAllRumbles();
            rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourceEntity, 9, default);
            float distance = 100f, entityScale = broadcastInfo.FadeWithDistance != 0 ? 1f - distance / range : 1f;
            rig.Check(distance <= range && rumble.LowRumble == Evaluate(broadcastInfo.LowRumbleGraph!, 0f) * entityScale,
                "a broadcast rumble on an entity measures from the centity's pose origin");
            rumble.StopAllRumbles();

            // ---- looping rumbles: the centity's loop bit and eFlags 0x1000 ----
            world.SetRumbleLoopBit(9, true);
            rumble.PlayRumbleInternal(broadcastName, true, T6ClientRumble.SourceEntity, 9, default);
            cg.time += (int)broadcastInfo.Duration + 5;
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo != null && rumble.Active[0].StartTime == cg.time, "a looping rumble restarts at the end of its duration");
            world.SetRumbleLoopBit(9, false);
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo == null, "without the loop bit or eFlags 0x1000 the loop ends");
            Admit((5, 1, 0u, new Vector3(0, 0, 0)), (9, 1, 0x1000u, new Vector3(100, 0, 0)));
            rumble.PlayRumbleInternal(broadcastName, true, T6ClientRumble.SourceEntity, 9, default);
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo != null, "eFlags 0x1000 keeps an entity's loop alive");
            Admit((5, 1, 0u, new Vector3(0, 0, 0)));
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo == null, "a looping rumble ends when its entity leaves the snapshot");

            // ---- a broadcast rumble on an entity that is not in the snapshot ----
            cg.refdefVieworg[0] = range * 0.25f;
            rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourceEntity, 300, default);
            rig.Check(rumble.Active[0].RumbleInfo != null && rumble.LowRumble == Evaluate(broadcastInfo.LowRumbleGraph!, 0f) *
                (broadcastInfo.FadeWithDistance != 0 ? 0.75f : 1f), "a centity no snapshot ever filled sits at the zeroed origin");
            rumble.StopAllRumbles();
            cg.refdefVieworg[0] = 0;
            bool stale = false;
            try { rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourceEntity, 9, default); }
            catch (GscTrapException trap) { stale = trap.Address == 0x00471a30; }
            rig.Check(stale, "an entity that left the snapshot before the rumble saw its pose is a loud trap (retail reads the stale centity pose)");
            rumble.StopAllRumbles();
            Admit((5, 1, 0u, new Vector3(0, 0, 0)), (9, 1, 0u, new Vector3(100, 0, 0)));

            // ---- the slot policy: 32 slots, then the oldest non-looping rumble that is not on the local player ----
            for (int index = 0; index < T6ClientRumble.MaxActive; ++index)
            {
                cg.time = 9000 + index;
                rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourcePosition, 0, new Vector3(index, 0, 0));
            }
            rig.Check(rumble.Active.All(slot => slot.RumbleInfo != null), "32 distinct rumbles fill the list");
            cg.time = 9000 + T6ClientRumble.MaxActive;
            rumble.PlayRumbleInternal(broadcastName, false, T6ClientRumble.SourcePosition, 0, new Vector3(-1, 0, 0));
            rig.Check(rumble.Active[0].Position.X == -1 && rumble.Active[0].StartTime == cg.time, "a full list gives up the rumble furthest through its duration");
            rumble.StopAllRumbles();

            // ---- CG_UpdateRumble when the local client is not the snapshot's player ----
            rumble.PlayRumbleInternal(localName, false, T6ClientRumble.SourceEntity, 5, default);
            cg.nextSnap.ps.clientNum = 9;
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo == null && rumble.LowRumble == 0 && rumble.HighRumble == 0,
                "spectating another player drops the started rumbles and zeroes the pad");
            cg.nextSnap.ps.clientNum = 5;

            // ---- the builtins ----
            rig.CheckEqual(Int(Fn(0x007c1130, names[2])), 3, "precacherumble returns the configstring index");
            rig.CheckEqual(Int(Fn(0x007c1130, names[2].ToUpperInvariant())), 3, "precacherumble matches without case");
            rig.CheckEqual(Int(Fn(0x007c1130, "")), 0, "precacherumble of the empty name is index 0 (the empty configstring)");
            rig.CheckEqual(Error(() => Fn(0x007c1130, "no_such_rumble")),
                "Rumble no_such_rumble needs to be precached in server script, before it's refered to in client script.", "precacherumble of an unknown name");
            cg.time = 20000;
            Method(0x007c40b0, 5, 0, names[local - 1]);
            rig.Check(ReferenceEquals(rumble.Active[0].RumbleInfo, localInfo) && !rumble.Active[0].Loop && rumble.Active[0].EntityNum == 5,
                "playrumbleonentity(localClientNum, name) plays on the entity");
            rumble.StopAllRumbles();
            Method(0x007c40b0, 5, 0, local);
            rig.Check(ReferenceEquals(rumble.Active[0].RumbleInfo, localInfo), "playrumbleonentity takes the precache index as well");
            rig.CheckEqual(Error(() => Method(0x007c40b0, 5, 0, "no_such_rumble")), "unknown rumble name 'no_such_rumble'", "an unknown rumble name");
            rig.CheckEqual(Error(() => Method(0x007c40b0, 5, 0, 0)), "unknown rumble name ''", "rumble index 0");
            rig.CheckEqual(Error(() => Method(0x007c40b0, 5, 1, names[local - 1])),
                "Trying to get a local client index for a client '1' that is not a local client.", "a local client number other than 0");
            rig.CheckEqual(Error(() => MethodOf(0x007c40b0, new scr_entref_t(5, 1, 0), 0, names[local - 1])), "not an entity", "a non-entity reference");
            bool dropped = false;
            try { Method(0x007c40b0, 5, 0, names[local - 1].ToUpperInvariant()); }
            catch (GscComErrorException error) { dropped = error.Text.Contains("because it was not registered and loaded", StringComparison.Ordinal); }
            rig.Check(dropped, "the script's spelling plays the rumble: a name that only matches without case is the Com_Error of PlayRumbleInternal");
            Reset();
            rumble.StopAllRumbles();
            Method(0x007c40d0, 9, 0, names[broadcast - 1]);
            rig.Check(rumble.Active[0].Loop && rumble.Active[0].EntityNum == 9 && world.RumbleLoopBit(9), "playrumblelooponentity sets the centity's loop bit and loops");
            Method(0x007c40f0, 9, 0, names[broadcast - 1]);
            rig.Check(rumble.Active[0].RumbleInfo == null && !world.RumbleLoopBit(9), "stoprumble clears the loop bit and stops that rumble on that entity");
            Method(0x007c40d0, 5, 0, names[local - 1]);
            rig.Check(world.RumbleLoopBit(5) && rumble.Active[0].Loop, "a loop on the local player sets the predicted entity's bit");
            rumble.Update();
            rig.Check(rumble.Active[0].RumbleInfo == null, "RemoveInactiveRumbles reads cg_entities[clientNum], not the predicted entity: the local loop ends at the next update");
            world.SetRumbleLoopBit(5, false);
            Fn(0x007c1250, 0, names[broadcast - 1], new float[] { range * 0.25f, 0, 0 });
            rig.Check(ReferenceEquals(rumble.Active[0].RumbleInfo, broadcastInfo) && rumble.Active[0].SourceType == T6ClientRumble.SourcePosition &&
                rumble.Active[0].Position == new Vector3(range * 0.25f, 0, 0), "playrumbleonposition(localClientNum, name, position)");
            rig.CheckEqual(Error(() => Fn(0x007c1250, 0, "no_such_rumble", new float[] { 0, 0, 0 })), "unknown rumble name 'no_such_rumble'", "playrumbleonposition of an unknown name");
            rumble.StopAllRumbles();
        }
        finally
        {
            Reset();
            for (int index = 0; index < T6ClientRumble.MaxInfos; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index, saved[index]);
            engine.cgArray = oldCg;
            engine.clientUIActiveFlags = oldFlags;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        static float Evaluate(T6ClientRumble.Graph graph, float time)
        {
            for (int knot = 1; knot < graph.KnotCount; ++knot)
                if (time <= graph.Time[knot])
                    return (time - graph.Time[knot - 1]) / (graph.Time[knot] - graph.Time[knot - 1]) *
                        (graph.Value[knot] - graph.Value[knot - 1]) + graph.Value[knot - 1];
            return -1f;
        }

        void Admit(params (int Slot, int Type, uint Flags, Vector3 Origin)[] states)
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
                    writer.Write(state.Slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            var origins = states.ToDictionary(state => state.Slot, state => state.Origin);
            world.AdmitSnapshot(new() { PlayerState = new byte[GL.playerState_s.Size], MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } },
                slot => origins.TryGetValue(slot, out var origin) ? (origin, Vector3.Zero) : null);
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
    }

    sealed class RecordingDevice : IT6GamepadRumbleDevice
    {
        internal int Writes;
        internal ushort LastLeft, LastRight;
        public void SetState(int controllerIndex, ushort leftMotorSpeed, ushort rightMotorSpeed)
        {
            if (controllerIndex == 0)
            {
                LastLeft = leftMotorSpeed;
                LastRight = rightMotorSpeed;
                if (leftMotorSpeed == 0 && rightMotorSpeed == 0) ++Writes;
            }
        }
    }
}
