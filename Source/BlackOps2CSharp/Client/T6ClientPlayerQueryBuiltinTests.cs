using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientPlayerQueryBuiltinTests
{
    [HudSuite("client-player-query-builtins")]
    static void Queries(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        int serverTop = rig.Inst.gScrVmPub.top;
        var cg = new LuiCodCgame { clientNum = 5, inKillCam = 17 };
        cg.predictedPlayerState.clientNum = 9;
        rig.ClientEngine.cgArray = cg;
        try
        {
            foreach (uint address in new uint[] { 0x00485090, 0x004c7ae0, 0x0066c470 })
            {
                rig.ClientEngine.clientUIActiveFlags = 0;
                Call(address, () => GscVm.Scr_AddInt(instance, 0), value =>
                    rig.CheckEqual(value.type, VarType.VAR_UNDEFINED, "inactive local-client query returns undefined"));
            }
            rig.ClientEngine.clientUIActiveFlags = 1;
            Call(0x00485090, () => GscVm.Scr_AddInt(instance, 0), value =>
            {
                rig.CheckEqual(value.type, VarType.VAR_POINTER, "active scalar local player does not require snapshot or prediction validity");
                rig.CheckEqual(instance.gScrVarGlob.objectVariableValue[value.u].u_f_next, (ushort)0,
                    "scalar local player reads zeroed predicted centity number, independently of clientNum and PS clientNum");
            });
            Call(0x004c7ae0, () => GscVm.Scr_AddInt(instance, 0), value =>
                rig.CheckEqual(value.type, VarType.VAR_UNDEFINED, "nonpredicted player requires an admitted packet centity"));
            foreach (int team in Enumerable.Range(0, 10))
            {
                cg.clientinfo[9].team = team;
                string expected = team switch { 0 => "free", 1 => "allies", 2 => "axis", 9 => "spectator", _ => $"team{team}" };
                Call(0x0066c470, () => GscVm.Scr_AddInt(instance, 0), value =>
                    rig.Check(Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(value.u)).TrimEnd('\0') == expected,
                        "local team reads predicted PS clientinfo independently of centity/clientNum"));
            }
            Call(0x007c0fb0, () => {}, value => rig.CheckEqual(value.u, 1u, "client ABI maximum capacity is one"));
            Call(0x007c2fe0, () => {}, value => rig.CheckEqual(value.u, 0u,
                "entitynumber resolves local reference through predicted centity"), new(5, 0, 0));
            Call(0x007cbc70, () => GscVm.Scr_AddInt(instance, 0), value => rig.CheckEqual(value.u, 17u,
                "getinkillcam preserves actual cgame integer state"), new(5, 0, 0));
            Call(0x007bdaa0, () =>
            {
                GscVm.Scr_AddVectorInternal(instance, new float[] { -2, 4, 1 });
                GscVm.Scr_AddVectorInternal(instance, new float[] { 3, 5, -7 });
            }, value => rig.CheckEqual(BitConverter.UInt32BitsToSingle(value.u), 7f,
                "distinct client vectordot wrapper executes on client stack"));
            Call(0x007bdb90, () => GscVm.Scr_AddVectorInternal(instance, new float[] { 0, 3, 4 }), value =>
            {
                rig.CheckEqual(value.type, VarType.VAR_VECTOR, "distinct client normalize returns owned client vector");
                rig.CheckEqual(GscVariable.VectorComponent(instance, value.u, 1), .6f, "normalize client vector Y");
                rig.CheckEqual(GscVariable.VectorComponent(instance, value.u, 2), .8f, "normalize client vector Z");
            });
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "client player queries leave server VM untouched");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Call(uint address, Action push, Action<VariableValue> inspect, scr_entref_t? reference = null)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            try
            {
                push(); vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                if (reference is { } entity) GscNatives.Method(address)(instance, entity);
                else GscNatives.Function(address)(instance);
                rig.CheckEqual(vm.inparamcount, 1u, "player query returns one owned VM value");
                inspect(instance.vmValues[vm.top]);
            }
            finally
            {
                if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
                while (vm.top > bottom)
                {
                    var retired = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, retired.type, retired.u);
                }
                vm.inparamcount = 0;
                rig.CheckEqual(vm.top, bottom, "client query releases result and input references");
            }
        }
    }
}
