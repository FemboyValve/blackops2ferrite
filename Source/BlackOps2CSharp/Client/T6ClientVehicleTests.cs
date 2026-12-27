using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientVehicleTests
{
    [HudSuite("client-vehicle-builtins")]
    static void Builtins(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => { },
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;

        var oldCg = rig.ClientEngine.cgArray;
        var cg = new LuiCodCgame { clientNum = 0, time = 100 };
        rig.ClientEngine.cgArray = cg;

        // Ensure at least one VehicleDef is registered in the table.
        int defIndex = 0;
        uint defAddr = 0;
        if (rig.Game.VehicleDefs.Count == 0)
        {
            foreach (var asset in rig.Game.Database.AssetsOfType(XAssetType.VehicleDef))
            {
                defIndex = rig.Game.VehicleDefs.VEH_GetDefFromName(asset.Name);
                if (defIndex >= 0)
                {
                    defAddr = rig.Game.VehicleDefs.Def(defIndex);
                    break;
                }
            }
        }
        else
        {
            defAddr = rig.Game.VehicleDefs.Def(0);
        }
        rig.Check(defAddr != 0, "at least one VehicleDef asset is registered for client vehicle tests");

        const int VehEnt = 40;
        const int HeliEnt = 41;
        const int PropEnt = 42;

        byte[] vehImage = MakeEntityImage(VehEnt, T6ClientVehicle.EntityTypeVehicle, defIndex, new(10, 20, 30));
        BinaryPrimitives.WriteInt16LittleEndian(
            vehImage.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + GL.LerpEntityStateVehicle.field3_0x18),
            16384);
        BinaryPrimitives.WriteInt32LittleEndian(vehImage.AsSpan(GL.entityState_s.un3), 1);

        byte[] heliImage = MakeEntityImage(HeliEnt, T6ClientVehicle.EntityTypeHelicopter, defIndex, new(100, 200, 300));
        heliImage[GL.entityState_s.un1] = 2;
        heliImage[GL.entityState_s.lerp + GL.LerpEntityState.u + GL.LerpEntityStateVehicle.targetRotorSpeed] = 255;

        byte[] propImage = MakeEntityImage(PropEnt, 6, 0, new(0, 0, 0));

        var snap = BuildSnapshot(100, (VehEnt, 1, vehImage), (HeliEnt, 1, heliImage), (PropEnt, 1, propImage));
        int serverTop = rig.Inst.gScrVmPub.top;

        try
        {
            world.ClientFields.FinalizeRegistration();
            world.AdmitSnapshot(snap, _ => null);
            world.UpdateClientVehicles(50);

            // 1. getwheelsurface (0x0068f830)
            rig.CheckEqual(CallString(T6ClientVehicleBuiltins.AddrGetWheelSurface, VehEnt, () => PushString("front_left")),
                "none", "getwheelsurface returns none when wheelSurfType is 0");
            var vehState = world.Vehicles.GetOrCreate(VehEnt);
            vehState.WheelSurfType[0] = 5;  // concrete
            vehState.WheelSurfType[2] = 6;  // dirt
            vehState.WheelSurfType[5] = 40; // out of 1..31 -> default
            rig.CheckEqual(CallString(T6ClientVehicleBuiltins.AddrGetWheelSurface, VehEnt, () => PushString("front_left")),
                "concrete", "getwheelsurface maps surface index 5 to concrete");
            rig.CheckEqual(CallString(T6ClientVehicleBuiltins.AddrGetWheelSurface, VehEnt, () => PushString("back_left")),
                "dirt", "getwheelsurface maps surface index 6 to dirt");
            rig.CheckEqual(CallString(T6ClientVehicleBuiltins.AddrGetWheelSurface, VehEnt, () => PushString("middle_right")),
                "default", "getwheelsurface maps out-of-range nonzero surface index to default");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetWheelSurface, VehEnt, () => PushString("invalid_wheel"),
                "getwheelsurface rejects invalid wheel name");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetWheelSurface, PropEnt, () => PushString("front_left"),
                "getwheelsurface rejects non-vehicle entity");

            // 2. iswheelsliding (0x00556c80)
            vehState.HasNitrous = false;
            vehState.WheelSliding[1] = true;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsWheelSliding, VehEnt, () => PushString("front_right")),
                0, "iswheelsliding returns 0 without Nitrous state");
            vehState.HasNitrous = true;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsWheelSliding, VehEnt, () => PushString("front_right")),
                1, "iswheelsliding returns 1 when wheel is skidding");
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsWheelSliding, VehEnt, () => PushString("front_left")),
                0, "iswheelsliding returns 0 when wheel is not skidding");
            CallExpectError(T6ClientVehicleBuiltins.AddrIsWheelSliding, HeliEnt, () => PushString("front_left"),
                "iswheelsliding rejects helicopter (non-wheeled)");

            // 3. gethelidamagestate (0x007cbbb0)
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrGetHeliDamageState, HeliEnt, null),
                2, "gethelidamagestate reads nextState.un1 byte");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetHeliDamageState, VehEnt, null,
                "gethelidamagestate rejects ground vehicle");

            // 4. iswheelcolliding (0x0043f470)
            vehState.WheelColliding[3] = true;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsWheelColliding, VehEnt, () => PushString("back_right")),
                1, "iswheelcolliding returns 1 when wheel flag bit 0 is set");
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsWheelColliding, VehEnt, () => PushString("back_left")),
                0, "iswheelcolliding returns 0 when wheel flag bit 0 is clear");
            CallExpectError(T6ClientVehicleBuiltins.AddrIsWheelColliding, HeliEnt, () => PushString("back_right"),
                "iswheelcolliding rejects helicopter (non-wheeled)");

            // 5. ispeelingout (0x004258f0)
            float peelMax = T6ClientVehicle.ReadPeelOutMaxSpeed(new T6ListenClientGame(rig.Game), defAddr);
            vehState.HasNitrous = true;
            vehState.Throttle = 0.95f;
            vehState.ForwardVelocity = peelMax - 1.0f;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsPeelingOut, VehEnt, null),
                1, "ispeelingout returns 1 when throttle > 0.9 and forwardVel < peel_out_max_speed");
            vehState.Throttle = 0.9f;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsPeelingOut, VehEnt, null),
                0, "ispeelingout requires strict throttle > 0.9");
            vehState.Throttle = 1.0f;
            vehState.ForwardVelocity = peelMax;
            rig.CheckEqual(CallInt(T6ClientVehicleBuiltins.AddrIsPeelingOut, VehEnt, null),
                0, "ispeelingout requires strict forwardVel < peel_out_max_speed");
            CallExpectError(T6ClientVehicleBuiltins.AddrIsPeelingOut, HeliEnt, null,
                "ispeelingout rejects helicopter (non-wheeled)");

            // 6. getmaxreversespeed (0x007c0cb0) & 7. getmaxspeed (0x007c0af0)
            float expectedMax = T6ClientVehicle.ReadMaxSpeed(new T6ListenClientGame(rig.Game), defAddr);
            float expectedMaxRev = T6ClientVehicle.ReadMaxReverseSpeed(new T6ListenClientGame(rig.Game), defAddr);
            rig.CheckEqual(CallFloat(T6ClientVehicleBuiltins.AddrGetMaxSpeed, VehEnt, null),
                expectedMax, "getmaxspeed returns VehicleDef.maxSpeed");
            rig.CheckEqual(CallFloat(T6ClientVehicleBuiltins.AddrGetMaxReverseSpeed, VehEnt, null),
                expectedMaxRev, "getmaxreversespeed returns m_reverse_scale * maxSpeed");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetMaxSpeed, PropEnt, null,
                "getmaxspeed rejects non-vehicle");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetMaxReverseSpeed, PropEnt, null,
                "getmaxreversespeed rejects non-vehicle");

            // 8. setstunned (0x006c6860)
            vehState.HasNitrous = true;
            vehState.NitrousFlags = 0;
            CallVoid(T6ClientVehicleBuiltins.AddrSetStunned, VehEnt, () => GscVm.Scr_AddInt(instance, 1));
            rig.Check(vehState.Stunned && (vehState.NitrousFlags & T6ClientVehicle.NitrousFlagStunned) != 0,
                "setstunned(1) sets NitrousVehicle m_flags bit 0x1000");
            CallVoid(T6ClientVehicleBuiltins.AddrSetStunned, VehEnt, () => GscVm.Scr_AddInt(instance, 0));
            rig.Check(!vehState.Stunned && (vehState.NitrousFlags & T6ClientVehicle.NitrousFlagStunned) == 0,
                "setstunned(0) clears NitrousVehicle m_flags bit 0x1000");
            CallExpectError(T6ClientVehicleBuiltins.AddrSetStunned, PropEnt, () => GscVm.Scr_AddInt(instance, 1),
                "setstunned rejects non-vehicle");

            // 9. getthrottle (0x007c08f0)
            vehState.HasNitrous = true;
            vehState.Throttle = 0.725f;
            rig.CheckEqual(CallFloat(T6ClientVehicleBuiltins.AddrGetThrottle, VehEnt, null),
                0.725f, "getthrottle returns NitrousVehicle.m_throttle when Nitrous is active");
            vehState.HasNitrous = false;
            float unpackedExpected = 16384 * T6ClientVehicle.ThrottleUnpackScale;
            rig.CheckEqual(CallFloat(T6ClientVehicleBuiltins.AddrGetThrottle, VehEnt, null),
                unpackedExpected, "getthrottle unpacks lerp.u.vehicle throttle short when non-Nitrous");
            CallExpectError(T6ClientVehicleBuiltins.AddrGetThrottle, PropEnt, null,
                "getthrottle rejects non-vehicle");

            // 10. isinsideheightlock (0x007c9ac0)
            int insideResult = CallInt(T6ClientVehicleBuiltins.AddrIsInsideHeightLock, HeliEnt, null);
            rig.Check(insideResult is 0 or 1, "isinsideheightlock returns boolean int (0 or 1)");
            if (rig.Game.HeliHeightPatchCount > 0)
            {
                // Verify direct containment query agrees with the builtin for the entity's pose origin.
                bool expectedInside = T6ClientVehicle.IsInsideHeightLock(new T6ListenClientGame(rig.Game), world.CentPose(HeliEnt).Origin);
                rig.CheckEqual(insideResult, expectedInside ? 1 : 0,
                    "isinsideheightlock matches T6ClientVehicle.IsInsideHeightLock");
            }
            else
            {
                rig.CheckEqual(insideResult, 0, "isinsideheightlock returns 0 when no height-lock patches exist");
            }

            // Verify CG_Vehicle state update for helicopter rotor & damage state.
            var heliState = world.Vehicles.Find(HeliEnt);
            rig.Check(heliState != null, "UpdateClientVehicles allocates cgVehicle_t state for helicopter");
            rig.CheckEqual(heliState!.HeliDamageState, 2, "UpdateClientVehicles tracks heliDamageState");
            rig.Check(heliState.TargetRotorSpeed > 0.99f && heliState.RotorSpeed > 0.0f,
                "UpdateClientVehicles updates rotor speed toward targetRotorSpeed");

            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop,
                "client vehicle builtin dispatch does not mutate server VM stack");

            // 11. Batched cosmetic wheel ground probe helper (zero-allocation)
            Span<Vector3> wheelOrigins = stackalloc Vector3[4]
            {
                new(10, 5, 20), new(10, -5, 20), new(-10, 5, 20), new(-10, -5, 20)
            };
            Span<T6ClientVehicle.WheelGroundProbe> probes = stackalloc T6ClientVehicle.WheelGroundProbe[T6ClientVehicleState.WheelCount];
            int probeCount = T6ClientVehicle.BuildWheelGroundProbes(wheelOrigins, -Vector3.UnitZ, 32f, probes);
            rig.CheckEqual(probeCount, 4, "BuildWheelGroundProbes builds one ray per wheel");
            rig.CheckEqual(probes[0].End, new Vector3(10, 5, -12), "BuildWheelGroundProbes projects along down axis");
            rig.CheckEqual(T6ClientVehicle.ProbeWheelGroundBatch(null, vehState, probes[..probeCount]), 0,
                "ProbeWheelGroundBatch safely no-ops without a live world");

            Span<TraceResult> batchResults = stackalloc TraceResult[4]
            {
                new(TraceStatus.Ok, 1),
                new(TraceStatus.Ok, 1),
                new(TraceStatus.Ok, 0),
                new(TraceStatus.Failed, 0),
            };
            Span<HitResultCore> batchHits = stackalloc HitResultCore[4]
            {
                new(true, false, 0.5f, 16f, new(10, 5, 4), new(10, 5, 4), Vector3.UnitZ, probes[0].Start, probes[0].End) { SurfaceType = 5 },
                new(true, false, 0.5f, 16f, new(10, -5, 4), new(10, -5, 4), Vector3.UnitZ, probes[1].Start, probes[1].End) { SurfaceFlags = 6u << 20 },
                default,
                default,
            };
            Span<HitResultCore> capturedHits = stackalloc HitResultCore[4];
            long allocBefore = System.GC.GetAllocatedBytesForCurrentThread();
            int colliding = T6ClientVehicle.ApplyWheelGroundBatchResults(vehState, batchResults, batchHits, capturedHits);
            long allocDelta = System.GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            rig.CheckEqual(allocDelta, 0L, "ApplyWheelGroundBatchResults allocates zero bytes");
            rig.CheckEqual(colliding, 2, "ApplyWheelGroundBatchResults counts blocking wheel hits");
            rig.Check(vehState.WheelColliding[0] && vehState.WheelSurfType[0] == 5,
                "wheel 0 records blocking hit and SurfaceType");
            rig.Check(vehState.WheelColliding[1] && vehState.WheelSurfType[1] == 6,
                "wheel 1 falls back to SurfaceFlags bits 20..25 when SurfaceType is 0");
            rig.Check(!vehState.WheelColliding[2] && vehState.WheelSurfType[2] == 0,
                "wheel 2 clears colliding and surface type on miss");
            rig.Check(!vehState.WheelColliding[3] && vehState.WheelSurfType[3] == 0,
                "wheel 3 clears colliding and surface type on failed trace");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            world.ClearVehicles();
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void PushString(string text) => GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0"));

        int CallInt(uint address, int entNum, Action? push)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            try
            {
                push?.Invoke();
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                GscNatives.Method(address)(instance, new((ushort)entNum, 0, 0));
                rig.CheckEqual(vm.inparamcount, 1u, $"0x{address:x8} pushes 1 int result");
                rig.CheckEqual(instance.vmValues[vm.top].type, VarType.VAR_INTEGER, $"0x{address:x8} returns VAR_INTEGER");
                return unchecked((int)instance.vmValues[vm.top].u);
            }
            finally { CleanupStack(vm, bottom); }
        }

        float CallFloat(uint address, int entNum, Action? push)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            try
            {
                push?.Invoke();
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                GscNatives.Method(address)(instance, new((ushort)entNum, 0, 0));
                rig.CheckEqual(vm.inparamcount, 1u, $"0x{address:x8} pushes 1 float result");
                rig.CheckEqual(instance.vmValues[vm.top].type, VarType.VAR_FLOAT, $"0x{address:x8} returns VAR_FLOAT");
                return BitConverter.UInt32BitsToSingle(instance.vmValues[vm.top].u);
            }
            finally { CleanupStack(vm, bottom); }
        }

        string CallString(uint address, int entNum, Action? push)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            try
            {
                push?.Invoke();
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                GscNatives.Method(address)(instance, new((ushort)entNum, 0, 0));
                rig.CheckEqual(vm.inparamcount, 1u, $"0x{address:x8} pushes 1 string result");
                rig.CheckEqual(instance.vmValues[vm.top].type, VarType.VAR_STRING, $"0x{address:x8} returns VAR_STRING");
                return Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(instance.vmValues[vm.top].u));
            }
            finally { CleanupStack(vm, bottom); }
        }

        void CallVoid(uint address, int entNum, Action? push)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            try
            {
                push?.Invoke();
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                GscNatives.Method(address)(instance, new((ushort)entNum, 0, 0));
                rig.CheckEqual(vm.inparamcount, 0u, $"0x{address:x8} pushes no return value");
            }
            finally { CleanupStack(vm, bottom); }
        }

        void CallExpectError(uint address, int entNum, Action? push, string label)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            bool errored = false;
            try
            {
                push?.Invoke();
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                try { GscNatives.Method(address)(instance, new((ushort)entNum, 0, 0)); }
                catch (GscScriptErrorException) { errored = true; }
                rig.Check(errored, label);
            }
            finally { CleanupStack(vm, bottom); }
        }

        void CleanupStack(scrVmPub_t vm, int bottom)
        {
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (vm.top > bottom)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0;
            vm.terminal_error = false;
            instance.gScrVarPub.error_message = null;
            instance.gScrVarPub.error_index = 0;
        }
    }

    static byte[] MakeEntityImage(int entNum, int eType, int vehicleDefIndex, Vector3 origin)
    {
        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), entNum);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)eType);
        image[GL.entityState_s.un2 + 2] = (byte)vehicleDefIndex;
        int posBase = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(posBase), origin.X);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(posBase + 4), origin.Y);
        BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(posBase + 8), origin.Z);
        return image;
    }

    static ServerSnapshot BuildSnapshot(int serverTime, params (int Slot, int Generation, byte[] Image)[] entities)
    {
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write(1);
            writer.Write(entities.Length);
            foreach (var (slot, generation, image) in entities)
            {
                writer.Write(slot);
                writer.Write(generation);
                writer.Write(image.Length);
                writer.Write(image);
            }
        }
        return new()
        {
            ServerTime = serverTime,
            PlayerState = new byte[GL.playerState_s.Size],
            MatchState = new byte[GL.MatchState.Size],
            ClientStates = [],
            Extensions = new Dictionary<string, byte[]>
            {
                [T6ServerGame.MovementEntityStateExtension] = data.ToArray()
            }
        };
    }
}
