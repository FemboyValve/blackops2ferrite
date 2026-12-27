using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSoundEmitterBuiltins
{
    internal static void Register()
    {
        Bind(0x007bf300, T6SndEmitterCommands.Kind.PlayLoop, false);
        Bind(0x007bf340, T6SndEmitterCommands.Kind.StopLoop, false);
        Bind(0x007bf380, T6SndEmitterCommands.Kind.PlayLine, true);
        Bind(0x007bf3d0, T6SndEmitterCommands.Kind.StopLine, true);
    }
    static void Bind(uint address, T6SndEmitterCommands.Kind kind, bool line)
    {
        GscNatives.Register(address, (GscBuiltinFunction)(instance =>
        {
            var runtime = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(address, "sound emitter has no cgame owner");
            runtime.World.RequireGameplayPhase();
            // Keep retail validation order even while sound is uninitialized.
            var first = Vector(instance, 1);
            var second = line ? Vector(instance, 2) : Vector3.Zero;
            uint text = GscVm.Scr_GetConstString(instance, 0);
            uint alias = T6SndEmitterCommands.HashName(text == 0 ? ReadOnlySpan<byte>.Empty : instance.sl.SL_ConvertToString(text));
            runtime.World.SoundEmitters?.Submit(new(kind, alias, first, second));
            // Original wrappers have no script return value.
        }));
    }
    static Vector3 Vector(GscInstance instance, uint index)
    {
        var values = new float[3];
        GscVm.Scr_GetVector(instance, index, values);
        return new(values[0], values[1], values[2]);
    }
}
