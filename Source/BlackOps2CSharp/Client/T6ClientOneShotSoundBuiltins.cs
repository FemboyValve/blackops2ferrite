using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientOneShotSoundBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007be400, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007be400);
            int local = GscVm.Scr_GetInt(instance, 0);
            if (local != 0)
            {
                GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{local}' that is not a local client.", false);
                return;
            }
            uint name = GscVm.Scr_GetConstString(instance, 1);
            uint count = GscVm.Scr_GetNumParam(instance);
            Vector3 origin = count >= 3 ? Vector(instance, 2) : world.AudioContext.SoundPose(1022);
            float volume = count >= 4 ? T6ClientAudioContext.SoundVolume((float)GscVm.Scr_GetFloat(instance, 3)) : 1;
            short fade = 0;
            if (count >= 5)
            {
                float seconds = (float)GscVm.Scr_GetFloat(instance, 4);
                if (seconds < 0 || seconds > 32)
                {
                    GscVm.Scr_ParamError(instance, 4, $"playsound: invalid fade value {seconds}. it must be between 0 and 32 seconds.");
                    return;
                }
                fade = T6ClientAudioContext.SoundFade(seconds);
            }
            uint alias = Hash(instance, name);
            GscVm.Scr_AddInt(instance, world.AudioContext.PlayOneShot(new(local, 1022, alias, origin, fade, volume)));
        }));
        GscNatives.Register(0x007be5a0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, 0x007be5a0);
            if (reference.classnum != 0 || reference.client != 0)
            { GscVm.Scr_Error(instance, "not an entity", false); return; }
            if (reference.entnum >= 1024)
                throw new GscTrapException(0x007be5a0, "source entity sound is outside its actual cgame centity allocation");
            uint name = GscVm.Scr_GetConstString(instance, 1);
            uint count = GscVm.Scr_GetNumParam(instance);
            // Exact3 uses argument2. Exact4 does NOT read that argument:
            // it consumes pose.origin and reads/clamps volume at argument3.
            Vector3 origin = count == 3 ? Vector(instance, 2) : world.AudioContext.SoundPose(reference.entnum);
            float volume = count == 4 ? T6ClientAudioContext.SoundVolume((float)GscVm.Scr_GetFloat(instance, 3)) : 1;
            GscVm.Scr_AddInt(instance, world.AudioContext.PlayOneShot(new(reference.client,
                reference.entnum, Hash(instance, name), origin, 0, volume)));
        }));
    }

    static uint Hash(GscInstance instance, uint name) => T6SndEmitterCommands.HashName(
        name == 0 ? ReadOnlySpan<byte>.Empty : instance.sl.SL_ConvertToString(name));
    static Vector3 Vector(GscInstance instance, uint parameter)
    {
        var values = new float[3]; GscVm.Scr_GetVector(instance, parameter, values);
        return new(values[0], values[1], values[2]);
    }
    static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "one-shot sound has no cgame owner");
        world.RequireGameplayPhase(); return world;
    }
}
