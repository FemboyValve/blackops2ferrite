using Ferrite.Managed;

namespace T6.Game;

internal static class T6ExplicitLightResolverTests
{
    // G8 client half: the light-grid cell's primary light index becomes the entity's explicit light only when it names one of
    // the explicit world lights the engine holds (slot 0, the sun slot, omitted lights and retail's 0xff are "none").
    [HudSuite("client-explicit-lights")]
    static void Resolve(T6HudRig rig)
    {
        WorldLightDescription Light(ulong id, WorldLightAssignment assignment) => new()
        {
            Kind = WorldLightKind.Point, LinearColor = System.Numerics.Vector3.One, AttenuationRadius = 100, StableId = id, Assignment = assignment,
        };
        List<WorldLightDescription> held = [];
        int reads = 0;
        var resolver = new T6ExplicitLightResolver(() => { ++reads; return held; });

        rig.CheckEqual(resolver.Resolve(5), 0UL, "no world lights yet: none");
        held.Add(Light(5, WorldLightAssignment.Explicit));
        held.Add(Light(6, WorldLightAssignment.Grid));
        held.Add(Light(9, WorldLightAssignment.Explicit));
        rig.CheckEqual(resolver.Resolve(5), 5UL, "an explicit world light resolves to its own stable id (an empty list was not cached)");
        rig.CheckEqual(resolver.Resolve(9), 9UL, "a second explicit world light");
        rig.CheckEqual(resolver.Resolve(6), 0UL, "a Grid light is never an entity's explicit light");
        rig.CheckEqual(resolver.Resolve(7), 0UL, "an index the exporter omitted (or the sun slot) is none");
        rig.CheckEqual(resolver.Resolve(0), 0UL, "slot 0 is none");
        rig.CheckEqual(resolver.Resolve(0xff), 0UL, "retail's 0xff default is none");
        rig.CheckEqual(reads, 2, "the world lights are read once they exist, not per sample");
    }
}
