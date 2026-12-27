using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientRadarBuiltinTests
{
    [HudSuite("client-radar-builtins")]
    static void Radar(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        var oldCg = rig.ClientEngine.cgArray;
        var cg = new LuiCodCgame();
        rig.ClientEngine.cgArray = cg;
        int serverTop = rig.Inst.gScrVmPub.top;
        try
        {
            foreach (int value in new[] { 0, 1, -1, int.MinValue, int.MaxValue, 0 })
            {
                Call(0x007cc220, 0, () => GscVm.Scr_AddInt(instance, value));
                rig.CheckEqual(cg.hasLocalRadar, value == 0 ? 0 : 1,
                    "registered local radar writes the actual compass owner and normalizes nonzero integers");
            }
            foreach (float[] value in new[] { new[] { 3.25f, -4.5f, 900f },
                new[] { -0.0f, float.PositiveInfinity, float.NaN } })
            {
                // Push a preexisting script vector without Scr_AddVector's
                // separate native-output sanitizer. The radar wrapper itself
                // reads existing VM values and preserves their XY payloads.
                Call(0x007cc280, 0, () => GscVm.Scr_AddVectorInternal(instance, value));
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(cg.localRadarPos[0]), BitConverter.SingleToUInt32Bits(value[0]),
                    "local radar position preserves X payload");
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(cg.localRadarPos[1]), BitConverter.SingleToUInt32Bits(value[1]),
                    "local radar position preserves Y payload and discards Z");
            }
            Call(0x007cc280, 0, () => GscVm.Scr_AddVector(instance,
                new[] { float.PositiveInfinity, float.NaN, float.NegativeInfinity }));
            rig.CheckEqual(cg.localRadarPos[0], 0f, "native Scr_AddVector sanitizes nonfinite X before radar input");
            rig.CheckEqual(cg.localRadarPos[1], 0f, "native Scr_AddVector sanitizes nonfinite Y before radar input");
            foreach (uint address in new uint[] { 0x007cc220, 0x007cc280 })
            foreach (int invalid in new[] { -1, 1, int.MaxValue })
            {
                int enabled = cg.hasLocalRadar;
                float[] position = cg.localRadarPos.ToArray();
                // Deliberately supply the wrong second-argument type: local-client
                // validation must run first and preserve all radar state on error.
                Call(address, invalid, () => GscVm.Scr_AddInt(instance, 17), true);
                rig.CheckEqual(cg.hasLocalRadar, enabled, "invalid local client cannot mutate radar enabled state");
                rig.Check(position.SequenceEqual(cg.localRadarPos), "invalid local client cannot mutate radar position");
            }
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "client radar calls leave server VM untouched");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Call(uint address, int localClient, Action pushValue, bool expectError = false)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            instance.gScrVarPub.error_message = null;
            bool failed = false;
            try
            {
                pushValue(); GscVm.Scr_AddInt(instance, localClient);
                vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                try { GscNatives.Function(address)(instance); }
                catch (GscScriptErrorException) { failed = true; }
                rig.CheckEqual(failed, expectError, "radar local-client validation runs before value decoding");
                if (expectError)
                    rig.CheckEqual(instance.gScrVarPub.error_message,
                        $"Trying to get a local client index for a client '{localClient}' that is not a local client.",
                        "radar rejects unavailable local clients with paired client error");
                rig.CheckEqual(vm.inparamcount, 0u, "radar setters return no script value");
            }
            finally
            {
                GscVm.Scr_ClearOutParams(instance);
                rig.CheckEqual(vm.top, bottom, "radar arguments release client VM references");
                vm.inparamcount = 0;
                instance.gScrVarPub.error_message = null;
                instance.gScrVarPub.error_index = 0;
                vm.terminal_error = false;
            }
        }
    }
}
