using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientStartupBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007ce390, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x007ce390, "setmaplatlong has no cgame script owner");
            owner.World.SetMapLatLong(instance);
        }));
        // Paired client00493160: Scr_GetInt(1,0), local-client range0..0,
        // then an integer boolean for the admitted cgame next snapshot.
        GscNatives.Register(0x00493160, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x00493160, "clienthassnapshot has no cgame script owner");
            owner.World.RequireGameplayPhase();
            int localClient = GscVm.Scr_GetInt(instance, 0);
            if (localClient != 0)
            {
                GscVm.Scr_Error(instance,
                    $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
                return;
            }
            GscVm.Scr_AddInt(instance, owner.World.HasSnapshot ? 1 : 0);
        }));
        GscNatives.Register(0x005f5500, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x005f5500, "getlocalplayers has no cgame script owner");
            owner.World.GetLocalPlayers(instance);
        }));
        // Paired005edb70 delegates to demo.state == DEMO_STATE_PLAYING.
        GscNatives.Register(0x005edb70, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x005edb70, "isdemoplaying has no cgame script owner");
            owner.World.RequireGameplayPhase();
            GscVm.Scr_AddInt(instance, owner.World.DemoPlaying ? 1 : 0);
        }));
        // Actual paired client0066bc20: validates the local client, then returns
        // cg.time minus nextSnap.ps.deltaTime (zero delta before nextSnap).
        GscNatives.Register(0x0066bc20, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x0066bc20, "getservertime has no cgame script owner");
            owner.World.RequireGameplayPhase();
            int localClient = GscVm.Scr_GetInt(instance, 0);
            if (localClient != 0)
            {
                GscVm.Scr_Error(instance,
                    $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
                return;
            }
            GscVm.Scr_AddInt(instance, owner.World.ServerTime);
        }));
    }
}
