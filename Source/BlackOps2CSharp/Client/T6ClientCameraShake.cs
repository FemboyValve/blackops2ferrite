using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientCameraShakeBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c3090 (body 00492d10): CScrCmd_Earthquake =====
        // (scale, seconds, source, radius): CG_StartShakeCamera(entref.client, scale, round(seconds * 1000 + 2^-30),
        // source, radius). The entity of the reference is not read.
        GscNatives.Register(0x007c3090, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c3090);
            float scale = (float)GscVm.Scr_GetFloat(instance, 0);
            float milliseconds = (float)((double)(float)GscVm.Scr_GetFloat(instance, 1) * 1000.0);
            int duration = unchecked((int)Math.Round((double)milliseconds + 9.313225746154785e-10, MidpointRounding.ToEven));
            Span<float> source = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 2, source);
            float radius = (float)GscVm.Scr_GetFloat(instance, 3);
            if (reference.client != 0) throw new GscTrapException(0x007c3090, "earthquake has no camera shake set for a second local client");
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007c3090, "earthquake has no cgame owner");
            world.CameraShake.StartShakeCamera(cg.time, new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]),
                scale, duration, new(source[0], source[1], source[2]), radius);
        }));
    }
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The camera shake set of local client 0. The view owner (T6CgViewDriver) holds it next to the respawn
    /// state that clears it; the client that owns both binds it here.</summary>
    internal Func<T6CameraShakeSet>? CameraShakeOwner { get; set; }
    internal T6CameraShakeSet CameraShake => CameraShakeOwner?.Invoke() ??
        throw new GscTrapException(0x0060dc60, "CG_StartShakeCamera: no view owner holds the camera shake set");
}
