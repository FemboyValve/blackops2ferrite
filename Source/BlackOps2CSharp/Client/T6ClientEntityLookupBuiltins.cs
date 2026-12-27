using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientEntityLookupBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x006adde0, (GscBuiltinFunction)(instance =>
            World(instance, 0x006adde0).GetEntity(instance)));
        GscNatives.Register(0x006b8c50, (GscBuiltinFunction)(instance =>
            World(instance, 0x006b8c50).GetEntityByNumber(instance)));
    }

    static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "client entity lookup has no admitted cgame owner");
        world.RequireGameplayPhase();
        return world;
    }
}
