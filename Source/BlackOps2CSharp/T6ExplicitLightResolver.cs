using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Resolves the light-grid cell's primary light index (<see cref="T6.Content.T6LightGrid.PrimaryLightIndex"/>) to the stable id of the
/// explicit world light an entity primitive names (G8 design 4.6; engine SetExplicitLights).
/// <para>
/// Retail lights an entity with the light grid's chosen primary light (R_GetLightingAtPoint's primaryLightIndex, scaled by the
/// grid visibility the lighting publication already carries). The exporter publishes every spot/omni primary light as an
/// explicit world light whose stable id is the primary light index (T6WorldLights.Read), and leaves out slot 0, the sun's
/// slot and the lights WJ01 cannot express. The lights the engine holds are therefore the single source of truth: an index
/// that names one of them is the entity's explicit light, any other index (0 = none, the sun slot, an omitted light, retail's
/// 0xff default) is "no explicit light" (0), i.e. the lightmap/grid lighting and the engine sun only. This mirrors
/// <c>T6PrimaryLightAssignment.Classify</c> of the exporter without duplicating its omission rules.
/// </para>
/// The set is read once the world record's lights exist (an empty list is not cached: the record may load later).
/// </summary>
internal sealed class T6ExplicitLightResolver
{
    readonly Func<IReadOnlyList<WorldLightDescription>> lights;
    HashSet<ulong>? explicitIds;

    internal T6ExplicitLightResolver(Func<IReadOnlyList<WorldLightDescription>> lights) =>
        this.lights = lights ?? throw new ArgumentNullException(nameof(lights));

    internal T6ExplicitLightResolver(World world) : this((world ?? throw new ArgumentNullException(nameof(world))).GetWorldLights) { }

    /// <summary>The stable id for a grid primary light index; 0 when the index names no explicit world light.</summary>
    internal ulong Resolve(uint gridPrimaryLightIndex)
    {
        if (gridPrimaryLightIndex == 0 || gridPrimaryLightIndex == 0xff) return 0;
        if (explicitIds is null)
        {
            var held = lights();
            if (held.Count == 0) return 0;
            var ids = new HashSet<ulong>();
            foreach (var light in held)
                if (light.Assignment == WorldLightAssignment.Explicit && light.StableId != 0) ids.Add(light.StableId);
            explicitIds = ids;
        }
        return explicitIds.Contains(gridPrimaryLightIndex) ? gridPrimaryLightIndex : 0;
    }
}
