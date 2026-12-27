using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSoundRandomBuiltins
{
    internal static void Register() => GscNatives.Register(0x007bf200, (GscBuiltinFunction)(instance =>
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(0x007bf200, "sound random has no cgame owner");
        world.RequireGameplayPhase();
        var position = new float[3];
        GscVm.Scr_GetVector(instance, 0, position);
        uint name = GscVm.Scr_GetConstString(instance, 1);
        uint alias = T6SndEmitterCommands.HashName(name == 0 ? ReadOnlySpan<byte>.Empty : instance.sl.SL_ConvertToString(name));
        float min = (float)GscVm.Scr_GetFloat(instance, 2);
        float max = (float)GscVm.Scr_GetFloat(instance, 3);
        world.AudioContext.CreateRandom(new Vector3(position[0], position[1], position[2]), alias, min, max, world.ClientTime);
        // The actual wrapper has no Scr_Add* return transaction.
    }));
}
