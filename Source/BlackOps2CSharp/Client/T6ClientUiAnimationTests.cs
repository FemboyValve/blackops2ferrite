using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientUiAnimationTests
{
    [HudSuite("client-ui-animation")]
    static void UiAnimation(T6HudRig rig)
    {
        var instance = rig.Game.clientInst;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        try
        {
            // Both registered context lookups genuinely miss this identity.
            // The source returns without synthesizing a menu or LUI event.
            Invoke(0, "__absent_animation_fixture__", "*", "dtp_land", -1);
            Invoke(0, "__absent_animation_fixture__", "dirt", "dtp_land", 0);
            bool rejected = false;
            try { Invoke(1, "__absent_animation_fixture__", "dirt", "dtp_land", 100); }
            catch (T6.Content.Hks.HksTrapException) { rejected = true; }
            rig.Check(rejected, "animateui requires an admitted local UI context");
        }
        finally { GscVm.Scr_ShutdownSystem(instance, true); }

        void Invoke(int client, string menu, string item, string state, int duration)
        {
            object[] arguments = [client, menu, item, state, duration];
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            for (int n = arguments.Length - 1; n >= 0; --n)
                instance.vmValues[++vm.top] = arguments[n] is string text
                    ? new(VarType.VAR_STRING, instance.sl.SL_GetString(Encoding.Latin1.GetBytes(text + "\0"), 0, 6))
                    : new(VarType.VAR_INTEGER, unchecked((uint)(int)arguments[n]));
            vm.outparamcount = 5;
            vm.inparamcount = 0;
            try
            {
                GscNatives.Function(0x0050a0f0)(instance);
                rig.CheckEqual(vm.inparamcount, 0u, "animateui has no invented VM return value");
            }
            finally
            {
                GscVm.Scr_ClearOutParams(instance);
                rig.CheckEqual(vm.top, bottom, "animateui releases all five input values");
                vm.inparamcount = 0;
            }
        }
    }
}
