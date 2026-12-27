using System.Numerics;
using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>Exact-bit equality for values a presentation publishes to the engine (a -0 or a NaN is a different value).</summary>
internal static class T6Bits
{
    internal static bool Equal(in Matrix4x4 a, in Matrix4x4 b) =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in a, 1)).SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in b, 1)));
    internal static bool Equal(in Vector3 a, in Vector3 b) =>
        BitConverter.SingleToUInt32Bits(a.X) == BitConverter.SingleToUInt32Bits(b.X) &&
        BitConverter.SingleToUInt32Bits(a.Y) == BitConverter.SingleToUInt32Bits(b.Y) &&
        BitConverter.SingleToUInt32Bits(a.Z) == BitConverter.SingleToUInt32Bits(b.Z);
    internal static bool Equal(float a, float b) => BitConverter.SingleToUInt32Bits(a) == BitConverter.SingleToUInt32Bits(b);
    internal static bool Equal(ReadOnlySpan<Vector4> a, ReadOnlySpan<Vector4> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));
    internal static bool Equal(ReadOnlySpan<T6BoneSample> a, ReadOnlySpan<T6BoneSample> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));
}

/// <summary>
/// A dvar resolved once. A <see cref="Dvars"/> registry only ever appends dvar objects (a registered dvar lives as long as
/// its registry, Dvar_ResetDvars changes values and keeps the object), so a resolved handle stays valid until the
/// registry itself is replaced by a new session; the handle then resolves again. A name nobody has registered yet is
/// looked up again on the next read, because it may register later.
/// </summary>
internal sealed class T6DvarHandle(string name)
{
    readonly byte[] bytes = System.Text.Encoding.Latin1.GetBytes(name);
    Dvars? registry;
    Dvar? dvar;
    internal Dvar? Resolve(Dvars? dvars)
    {
        if (dvars is null) return null;
        if (!ReferenceEquals(registry, dvars)) { registry = dvars; dvar = null; }
        return dvar ??= dvars.Dvar_FindVar(bytes);
    }
    internal bool GetBool(Dvars? dvars) => Dvars.Dvar_GetBool(Resolve(dvars));
    internal float GetFloat(Dvars? dvars) => Dvars.Dvar_GetFloat(Resolve(dvars));
    internal int GetInt(Dvars? dvars) => Dvars.Dvar_GetInt(Resolve(dvars));
}

/// <summary>The light-grid dvars every model presentation reads for each sample.</summary>
internal sealed class T6LightGridDvars
{
    readonly T6DvarHandle hero = new("r_heroLighting"), tweaks = new("r_lightGridEnableTweaks"),
        intensity = new("r_lightGridIntensity"), missing = new("r_showMissingLightGrid"), contrast = new("r_lightGridContrast");
    internal bool HeroLighting(Dvars? dvars) => hero.GetBool(dvars);
    /// <summary>The sample inputs the dvars currently give (what changes when a console command changes one).</summary>
    internal T6ClientModelScene.LightingKey Key(Dvars? dvars) => new(tweaks.GetBool(dvars),
        BitConverter.SingleToUInt32Bits(intensity.GetFloat(dvars)), missing.GetBool(dvars), BitConverter.SingleToUInt32Bits(contrast.GetFloat(dvars)));
    /// <summary>T6LightGrid.Sample with the dvars' current values.</summary>
    internal void Sample(T6LightGrid grid, Dvars? dvars, Vector3 position, bool heroLighting) =>
        grid.Sample(position, heroLighting, tweaks.GetBool(dvars), intensity.GetFloat(dvars), missing.GetBool(dvars), contrast.GetFloat(dvars));
}

/// <summary>Caches the identity string of the last name asked for, so an unchanged reflection cube costs no string building.</summary>
internal sealed class T6TextureIdentityCache
{
    string? name, identity;
    internal string? Get(string? imageName)
    {
        if (imageName is null) return null;
        if (!string.Equals(imageName, name, StringComparison.Ordinal)) { identity = T6ContentPlugin.TextureIdentity(imageName); name = imageName; }
        return identity;
    }
}

/// <summary>
/// The directional lighting last published to one component. A sample identical to it (bit for bit) is not published
/// again: the engine already holds exactly that lighting.
/// </summary>
internal sealed class T6LightingPublication
{
    readonly uint[] texels = new uint[64];
    Vector4[] harmonics = [];
    float visibility;
    string? cube;
    Vector3 sunDirection, sunRadiance;
    bool published;
    ulong explicitLight;
    internal int Publications { get; private set; }
    /// <summary>Explicit light lists sent to the engine (changes of the grid cell's primary light only).</summary>
    internal int ExplicitLightPublications { get; private set; }

    /// <summary>The component's explicit light (G8): the grid cell's primary light as a world light stable id, 0 for none (the
    /// lightmap/grid lighting and the engine sun only). Sent only when it changes; a component starts with the engine's empty
    /// list, so a first 0 sends nothing.</summary>
    void PublishExplicitLight(CSkeletalMeshComponent component, ulong light)
    {
        if (light == explicitLight) return;
        if (light == 0) component.SetExplicitLights([]);
        else component.SetExplicitLights([light]);
        explicitLight = light;
        ++ExplicitLightPublications;
    }

    internal void Publish(CSkeletalMeshComponent component, ReadOnlySpan<uint> lightTexels, float primaryVisibility, string? reflectionCube,
        ReadOnlySpan<Vector4> lightHarmonics, Vector3 direction, Vector3 radiance, ulong primaryExplicitLight = 0)
    {
        PublishExplicitLight(component, primaryExplicitLight);
        if (published && lightTexels.Length == texels.Length && T6Bits.Equal(primaryVisibility, visibility) &&
            string.Equals(reflectionCube, cube, StringComparison.Ordinal) && T6Bits.Equal(direction, sunDirection) &&
            T6Bits.Equal(radiance, sunRadiance) && lightTexels.SequenceEqual(texels) && T6Bits.Equal(lightHarmonics, harmonics))
            return;
        component.SetDirectionalLighting(lightTexels, primaryVisibility, reflectionCube, lightHarmonics, direction, radiance);
        // The engine accepted it; remember exactly what it holds.
        lightTexels.CopyTo(texels);
        if (harmonics.Length != lightHarmonics.Length) harmonics = new Vector4[lightHarmonics.Length];
        lightHarmonics.CopyTo(harmonics);
        visibility = primaryVisibility; cube = reflectionCube; sunDirection = direction; sunRadiance = radiance;
        published = true;
        ++Publications;
    }

    internal void Publish(CSkeletalMeshComponent component, T6LightGrid lighting, T6TextureIdentityCache identities,
        T6ExplicitLightResolver explicitLights) =>
        Publish(component, lighting.Texels, lighting.PrimaryLightVisibility, identities.Get(lighting.ReflectionCubeIdentity),
            lighting.SphericalHarmonics, lighting.SunDirection, lighting.SunRadiance, explicitLights.Resolve(lighting.PrimaryLightIndex));
}
