using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientRadarBuiltins
{
    internal static void Register()
    {
        // Paired t6mp007cc220: validate arg0 before reading arg1; normalize
        // any nonzero integer to1 at cg.hasLocalRadar, without resetting progress.
        GscNatives.Register(0x007cc220, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007cc220);
            if (!LocalClient(instance)) return;
            world.SetLocalRadarEnabled(GscVm.Scr_GetInt(instance, 1) != 0);
        }));
        // Paired t6mp007cc280..007cc2f2 writes only cg.localRadarPos XY;
        // the script vector's Z and float payloads receive no extra clamping.
        GscNatives.Register(0x007cc280, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007cc280);
            if (!LocalClient(instance)) return;
            float[] position = new float[3];
            GscVm.Scr_GetVector(instance, 1, position);
            world.SetLocalRadarPosition(new Vector2(position[0], position[1]));
        }));
    }

    static IT6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World ??
            throw new GscTrapException(address, "local radar builtin has no cgame script owner");
        world.RequireGameplayPhase();
        return world;
    }

    static bool LocalClient(GscInstance instance)
    {
        int localClient = GscVm.Scr_GetInt(instance, 0);
        if (localClient == 0) return true;
        GscVm.Scr_Error(instance,
            $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
        return false;
    }
}
