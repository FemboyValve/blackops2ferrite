using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientUiAnimationBuiltins
{
    internal static void Register() => GscNatives.Register(0x0050a0f0,
        (GscBuiltinFunction)(instance =>
        {
            // Actual t6mp0050a0f0 reads all five arguments in this order.
            // It calls UI_AnimateItem00433390 on frontend and cgame contexts,
            // rather than dispatching a LUI animation or a script notification.
            int localClient = GscVm.Scr_GetInt(instance, 0);
            string menu = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
            string item = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 2));
            string state = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 3));
            int milliseconds = GscVm.Scr_GetInt(instance, 4);
            var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
                throw new GscTrapException(0x0050a0f0, "animateui has no cgame UI context owner");
            world.RequireGameplayPhase();
            world.AnimateUi(localClient, menu, item, state, milliseconds);
        }));
}

internal sealed partial class T6ClientScriptWorld
{
    internal void AnimateUi(int localClient, string menu, string item, string state, int milliseconds) =>
        engine.AnimateLegacyUi(localClient, menu, item, state, milliseconds);
}
