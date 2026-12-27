using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientAmbientStartupTests
{
    [HudSuite("client-ambient-startup")]
    static void Dispatch(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        int slot = world.FakeEntities.Allocate();
        var entity = world.FakeEntities.FindEntity(slot + 1024)!;
        int serverTop = rig.Inst.gScrVmPub.top;
        try
        {
            foreach (float? fade in new float?[] { null, 0, .00125f, 1.25f, 32, float.NaN })
            {
                Call(0x007be720, () => PushPlay(fade), -1);
                rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundId)),
                    T6SndEmitterCommands.HashName("Raid_Wind"u8), "loop alias mutates actual cgame state while audio is uninitialized");
                short expected = fade is { } seconds && float.IsFinite(seconds) ? (short)(seconds * 1000f) : (short)0;
                rig.CheckEqual(BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade)),
                    expected, "loop fade narrows source milliseconds into low16");
                Call(0x007be850, () => PushStop(fade), null);
                rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundId)),
                    0u, "stop loop clears actual cgame alias");
                rig.CheckEqual(BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade)),
                    (short)0, "stop loop clears actual cgame fade");
            }
            foreach (float invalid in new[] { -1f, 33f, float.PositiveInfinity })
            {
                Call(0x007be720, () => PushPlay(invalid), null, 4);
                rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundId)),
                    T6SndEmitterCommands.HashName("Raid_Wind"u8), "play alias is written before fade error");
                BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade), 123);
                Call(0x007be850, () => PushStop(invalid), null, 1);
                rig.CheckEqual(BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.loopSoundFade)),
                    (short)123, "stop fade error precedes state clearing");
            }
            foreach (uint address in new uint[] { 0x007bf7c0, 0x007bf760, 0x007bf7a0 })
            {
                Call(address, () => GscVm.Scr_AddString(instance, "missing_source_patch\0"u8), null);
                // Type validation still executes before the authentic init gate.
                Call(address, () => GscVm.Scr_AddUndefined(instance), null, 1);
            }
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "ambient client dispatch does not mutate the server VM");
        }
        finally { world.ClearLevel(); GscVm.Scr_ShutdownSystem(instance, true); }

        void PushPlay(float? fade)
        {
            if (fade is { } seconds) GscVm.Scr_AddFloat(instance, seconds);
            GscVm.Scr_AddString(instance, "Raid_Wind\0"u8);
            GscVm.Scr_AddInt(instance, slot); GscVm.Scr_AddInt(instance, 0);
        }
        void PushStop(float? fade)
        {
            if (fade is { } seconds) GscVm.Scr_AddFloat(instance, seconds);
            GscVm.Scr_AddInt(instance, slot); GscVm.Scr_AddInt(instance, 0);
        }
        void Call(uint address, Action push, int? result, int? errorIndex = null)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            instance.gScrVarPub.error_message = null; instance.gScrVarPub.error_index = 0;
            bool error = false;
            try
            {
                push(); vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                try { GscNatives.Function(address)(instance); }
                catch (GscScriptErrorException) { error = true; }
                rig.CheckEqual(error, errorIndex != null, "ambient dispatch preserves source parameter errors");
                if (errorIndex is { } expectedIndex)
                    rig.CheckEqual(instance.gScrVarPub.error_index, expectedIndex, "ambient source parameter error index");
                else
                {
                    rig.CheckEqual(vm.inparamcount, result == null ? 0u : 1u, "ambient return arity matches source");
                    if (result is { } expectedResult)
                        rig.CheckEqual(unchecked((int)instance.vmValues[vm.top].u), expectedResult,
                            "uninitialized source loop playback returns -1 without invented handles");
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
                vm.inparamcount = 0; vm.terminal_error = false;
                instance.gScrVarPub.error_message = null; instance.gScrVarPub.error_index = 0;
                rig.CheckEqual(vm.top, bottom, "ambient dispatch releases owned inputs and results");
            }
        }
    }
}
