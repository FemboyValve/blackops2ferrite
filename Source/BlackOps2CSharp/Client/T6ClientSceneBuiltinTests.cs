using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientSceneBuiltinTests
{
    [HudSuite("client-scene-builtins")]
    static void Scene(T6HudRig rig)
    {
        var state = new LuiCodGameState();
        state.Modified(0x637, "weapon/test"u8);
        state.Modified(0x6f9, "weapon/last"u8);
        state.Modified(0x6fa, "weapon/outside"u8);
        rig.CheckEqual(T6ClientScriptWorld.FindReceivedEffectIndex(state, "weapon/test"u8), 1, "received effect index starts at one");
        rig.CheckEqual(T6ClientScriptWorld.FindReceivedEffectIndex(state, "weapon/last"u8), 195, "last received effect index is195");
        rig.CheckEqual(T6ClientScriptWorld.FindReceivedEffectIndex(state, "weapon/outside"u8), 0, "outside effect range is excluded");
        rig.CheckEqual(T6ClientScriptWorld.FindReceivedEffectIndex(state, "Weapon/test"u8), 0, "effect lookup preserves retail case");
        rig.CheckEqual(T6ClientScriptWorld.FindReceivedEffectIndex(state, "missing"u8), 0, "missing effect is not allocated");

        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        var oldCg = rig.ClientEngine.cgArray;
        rig.ClientEngine.cgArray = new LuiCodCgame { time = 1234 };
        byte[] old = rig.ClientEngine.gameState.Get(0x637).ToArray();
        rig.ClientEngine.gameState.Modified(0x637, "fixture/received"u8);
        try
        {
            SetLatLong(34.25f, -118.5f, 0.03125f, -0.0625f);
            rig.CheckEqual(world.MapLatLongOrigin, new System.Numerics.Vector2(34.25f, -118.5f),
                "client geographic origin preserves argument zero and one");
            rig.CheckEqual(world.MapLatLong, new System.Numerics.Vector2(0.03125f, -0.0625f),
                "client geographic scale preserves argument two and three");
            SetLatLong(-0.0f, float.PositiveInfinity, float.NaN, float.NegativeInfinity);
            rig.Check(BitConverter.SingleToUInt32Bits(world.MapLatLongOrigin.X) == 0x80000000 &&
                float.IsPositiveInfinity(world.MapLatLongOrigin.Y) && float.IsNaN(world.MapLatLong.X) &&
                float.IsNegativeInfinity(world.MapLatLong.Y),
                "setmaplatlong preserves retail float payloads without invented clamps");
            world.ClearLevel();
            rig.CheckEqual(world.MapLatLongOrigin, System.Numerics.Vector2.Zero,
                "geographic origin is retired with its cgame level owner");
            rig.CheckEqual(world.MapLatLong, System.Numerics.Vector2.Zero,
                "geographic scale is retired with its cgame level owner");
            // Client00493190..0049319a tests cg->nextSnap directly. A
            // gamestate, an old current snapshot or server entities do not
            // make waitforclient eligible to continue during CSC startup.
            Invoke(0x00493160, 0, value =>
                rig.Check(value.type == VarType.VAR_INTEGER && value.u == 0,
                    "clienthassnapshot is false before an admitted next snapshot"));
            rig.ClientEngine.cgArray.snap = new LuiCodSnapshot();
            Invoke(0x00493160, 0, value =>
                rig.Check(value.type == VarType.VAR_INTEGER && value.u == 0,
                    "clienthassnapshot ignores a current snapshot without nextSnap"));
            rig.ClientEngine.cgArray.nextSnap = new LuiCodSnapshot();
            Invoke(0x00493160, 0, value =>
                rig.Check(value.type == VarType.VAR_INTEGER && value.u == 1,
                    "clienthassnapshot becomes true on actual nextSnap admission"));
            rig.ClientEngine.cgArray.nextSnap = null;
            Invoke(0x00493160, 0, value =>
                rig.Check(value.type == VarType.VAR_INTEGER && value.u == 0,
                    "clienthassnapshot becomes false when nextSnap is retired"));
            Invoke(0x0066bc20, 0, value =>
                rig.Check(value.type == VarType.VAR_INTEGER && unchecked((int)value.u) == world.ServerTime,
                    "registered client server time reads cgame clock and snapshot offset"));
            Invoke(0x007bdf80, "fixture/received", value =>
                rig.Check(value.type == VarType.VAR_INTEGER && value.u == 1, "registered client loadfx pushes received ordinal"));
            Invoke(0x004995e0, 0, value =>
                rig.Check(value.type == VarType.VAR_POINTER && instance.gScrVarGlob.objectVariableChildren[value.u].firstChild == 0,
                    "registered getentarray exposes empty pre-snapshot cgame without server entities"));
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.gameState.Modified(0x637, old);
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void SetLatLong(params float[] arguments)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                instance.vmValues[++vm.top] = new VariableValue(VarType.VAR_FLOAT,
                    BitConverter.SingleToUInt32Bits(arguments[index]));
            vm.outparamcount = (uint)arguments.Length; vm.inparamcount = 0;
            try
            {
                GscNatives.Function(0x007ce390)(instance);
                rig.CheckEqual(vm.inparamcount, 0u, "setmaplatlong returns no VM value");
            }
            finally
            {
                GscVm.Scr_ClearOutParams(instance);
                rig.CheckEqual(vm.top, bottom, "setmaplatlong releases its four input values");
                vm.inparamcount = 0;
            }
        }

        void Invoke(uint address, object argument, Action<VariableValue> inspect)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            VariableValue input = argument is string text
                ? new(VarType.VAR_STRING, instance.sl.SL_GetString(Encoding.Latin1.GetBytes(text + "\0"), 0, 6))
                : new(VarType.VAR_INTEGER, (uint)(int)argument);
            instance.vmValues[++vm.top] = input;
            vm.outparamcount = 1; vm.inparamcount = 0;
            try
            {
                GscNatives.Function(address)(instance);
                rig.CheckEqual(vm.inparamcount, 1u, "client builtin returns one owned VM value");
                inspect(instance.vmValues[vm.top]);
            }
            finally
            {
                if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
                while (vm.top > bottom)
                {
                    var value = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, value.type, value.u);
                }
                vm.inparamcount = 0;
            }
        }
    }
}
