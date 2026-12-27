using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// Actual t6mp R_CheckExposureVolumes00728bc0, R_UpdateExposure00728ca0,
// R_InitModifierVolumes00728f10 and R_SetExposure00728de0. One instance per
// client view; captured map inputs survive unloading the original zone.
internal sealed class T6FxViewExposure
{
    internal readonly record struct Volume(uint Control, float Exposure, float IncreaseScale,
        float DecreaseScale, float FeatherRange, float FeatherAdjust);
    internal readonly record struct Sample(float Exposure, float LinearExposure, float ExposureRemap);
    readonly float sunExposure;
    readonly Volume[] volumes;
    readonly Vector4[] planes;
    float exposure;
    bool initialized;

    internal T6FxViewExposure(float sunExposure, ReadOnlySpan<Volume> volumes, ReadOnlySpan<Vector4> planes)
    {
        if (!float.IsFinite(sunExposure) || volumes.Length > 65536 || planes.Length > 65536)
            throw new InvalidDataException("Invalid captured exposure volume budget.");
        this.sunExposure = sunExposure; this.volumes = volumes.ToArray(); this.planes = planes.ToArray();
        foreach (var v in this.volumes)
        {
            int first = (int)(v.Control >> 16), count = (int)(v.Control >> 8 & 255) + 1;
            if (first > planes.Length - count || !float.IsFinite(v.Exposure) || !float.IsFinite(v.IncreaseScale) ||
                !float.IsFinite(v.DecreaseScale) || !float.IsFinite(v.FeatherRange) || !float.IsFinite(v.FeatherAdjust))
                throw new InvalidDataException("Invalid captured exposure volume.");
        }
        foreach (var p in this.planes)
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) || !float.IsFinite(p.W))
                throw new InvalidDataException("Nonfinite exposure plane.");
    }

    /// <summary>The captured world inputs (initWorldSun[0].exposure, exposure volumes, planes): oracle dumps only.</summary>
    internal float SunExposure => sunExposure;
    internal ReadOnlySpan<Volume> Volumes => volumes;
    internal ReadOnlySpan<Vector4> Planes => planes;

    internal static T6FxViewExposure Capture(XMemory memory, uint world)
    {
        int count = memory.I32(world + L.GfxWorld.exposureVolumeCount);
        int planeCount = memory.I32(world + L.GfxWorld.exposureVolumePlaneCount);
        if (count < 0 || count > 65536 || planeCount < 0 || planeCount > 65536)
            throw new InvalidDataException("Exposure map capture exceeds bounded source indices.");
        uint vp = memory.U32(world + L.GfxWorld.exposureVolumes), pp = memory.U32(world + L.GfxWorld.exposureVolumePlanes);
        if ((count != 0 && vp == 0) || (planeCount != 0 && pp == 0))
            throw new InvalidDataException("Exposure map capture is missing its owned tables.");
        var volumes = new Volume[count]; var planes = new Vector4[planeCount];
        for (int i = 0; i < count; ++i)
        {
            uint p = checked(vp + (uint)i * L.GfxExposureVolume.Size);
            volumes[i] = new(memory.U32(p), memory.F32(p + 4), memory.F32(p + 8), memory.F32(p + 12), memory.F32(p + 16), memory.F32(p + 20));
        }
        for (int i = 0; i < planeCount; ++i)
        {
            uint p = checked(pp + (uint)i * 16);
            planes[i] = new(memory.F32(p), memory.F32(p + 4), memory.F32(p + 8), memory.F32(p + 12));
        }
        return new(memory.F32(world + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun + L.GfxWorldSun.exposure), volumes, planes);
    }

    internal (int Index, float Feather) Find(Vector3 position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            throw new InvalidDataException("Exposure requires the actual finite source view origin.");
        float feather = 50;
        for (int i = 0; i < volumes.Length; ++i)
        {
            uint control = volumes[i].Control;
            int first = (int)(control >> 16), count = (int)(control >> 8 & 255) + 1;
            bool inside = true;
            for (int j = 0; j < count; ++j)
            {
                var p = planes[first + j];
                float distance = ((position.Y * p.Y + position.X * p.X) + position.Z * p.Z) + p.W;
                if (distance > 0) { inside = false; break; }
                // Source keeps this minimum even when a later plane rejects the volume.
                if (distance < feather) feather = distance;
            }
            if (inside) return (i, feather);
        }
        return (-1, feather);
    }

    internal float Initialize(Vector3 position)
    {
        var found = Find(position);
        exposure = found.Index < 0 ? sunExposure : volumes[found.Index].Exposure;
        initialized = true;
        return exposure;
    }

    internal Sample Update(Vector3 position, bool teleported, bool tweakExposure, float exposureValue)
    {
        if (!initialized) throw new InvalidOperationException("Initialize exposure at the actual view lifecycle boundary first.");
        if (tweakExposure && !float.IsFinite(exposureValue))
            throw new InvalidDataException("Exposure override must come from a finite renderer dvar.");
        var found = Find(position);
        float target = sunExposure, increase = 15, decrease = 20;
        if (found.Index >= 0)
        {
            var v = volumes[found.Index];
            float feather = v.FeatherRange * found.Feather;
            if (feather > 1) feather = 1;
            target = v.FeatherAdjust * feather + v.Exposure;
            increase = v.IncreaseScale * 15;
            decrease = v.DecreaseScale * 20;
        }
        if (teleported) exposure = target;
        else
        {
            float rate = exposure <= target ? decrease : increase;
            if (rate < 1) rate = 1;
            exposure = ((rate - 1) * exposure + target) / rate;
        }
        float selected = tweakExposure ? exposureValue : exposure;
        return new(exposure, (float)Math.Pow(2.0, -exposure), Remap(selected));
    }

    internal static float Remap(float exposure) => 1f / (float)Math.Pow(2.0, exposure + 2f);
}
