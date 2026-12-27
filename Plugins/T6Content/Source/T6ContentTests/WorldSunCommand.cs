using System.Globalization;
using T6.Content;
using T6.Content.Loader;

// world-sun <install> <map> [--mode=zombies --inspection] [--group=<group>] (G-B14a): the GfxWorld lighting inputs the
// Town look oracles need, printed from the loaded zone with no client and no launch:
//   * the world sun record GfxWorld.sunParse.initWorldSun (GfxWorldSun: angles, ambientColor, sunCd, sunCs, skyColor,
//     exposure) and the light R_InterpretSunLightParseParamsIntoLights derives from it (gfx_d3d_r_bsp_load_obj.cpp:285-301:
//     dir = (cos p cos y, cos p sin y, -sin p), radiance = sunCd.rgb * sunCd.w, the formula of T6LightGrid.ReadSunlight),
//     and GfxWorld.sunLight when the zone already carries the derived GfxLight;
//   * the exposure volumes R_CheckExposureVolumes (0088da80) walks: count, packed control (first plane, plane count), the
//     bounds the axis-aligned planes give, exposure, luminance scales, feather;
//   * the world fog volumes' first entry and the zone's initial world fog (GfxWorldFog).
// Every value must be finite, else the exit code is 1. Same mode flags as material-shaders.
internal static class WorldSunCommand
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    static string F(float v) => v.ToString("R", Invariant);
    static string V(XMemory m, uint at, int n) => "(" + string.Join(", ", Enumerable.Range(0, n).Select(i => F(m.F32(at + (uint)i * 4)))) + ")";

    public static int Run(string[] args)
    {
        bool zombies = args.Contains("--mode=zombies");
        bool inspection = args.Contains("--inspection");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        args = args.Where(a => a != "--mode=zombies" && a != "--inspection" &&
            !a.StartsWith("--group=", StringComparison.Ordinal)).ToArray();
        if (args.Length != 2 || args.Any(a => a.StartsWith("--", StringComparison.Ordinal)) ||
            (zombies && !inspection) || (!zombies && group is not null) ||
            args[1].StartsWith("zm_", StringComparison.Ordinal) != zombies)
        {
            Console.Error.WriteLine("usage: T6ContentTests world-sun <install> <map> [--mode=zombies --inspection] [--group=<group>]");
            return 2;
        }
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(args[0], profile, out _) ?? "english";
        using var database = new XAssetDatabase(args[0], language, profile);
        if (inspection) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        var zone = zombies ? database.LoadZombiesInspectionLevel(args[1], group) : database.LoadMpLevel(args[1]);
        uint world = T6WorldSky.GfxWorldOf(zone);
        var m = database.Memory;
        bool finite = true;
        void Need(string what, params float[] values)
        {
            if (values.All(float.IsFinite)) return;
            finite = false;
            Console.WriteLine($"FAIL {what} is not finite");
        }

        // ---- the world sun ----
        uint sun = world + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun;
        float[] angles = [m.F32(sun + L.GfxWorldSun.angles), m.F32(sun + L.GfxWorldSun.angles + 4), m.F32(sun + L.GfxWorldSun.angles + 8)];
        float[] cd = [m.F32(sun + L.GfxWorldSun.sunCd), m.F32(sun + L.GfxWorldSun.sunCd + 4), m.F32(sun + L.GfxWorldSun.sunCd + 8), m.F32(sun + L.GfxWorldSun.sunCd + 12)];
        float exposure = m.F32(sun + L.GfxWorldSun.exposure);
        Need("sun angles", angles); Need("sunCd", cd); Need("sun exposure", exposure);
        Console.WriteLine($"world {args[1]} ({(zombies ? "zombies" : "multiplayer")}) sun record: control 0x{m.U32(sun + L.GfxWorldSun.control):x8}");
        Console.WriteLine($"  angles (pitch yaw roll)  {V(m, sun + L.GfxWorldSun.angles, 3)}");
        Console.WriteLine($"  ambientColor             {V(m, sun + L.GfxWorldSun.ambientColor, 4)}");
        Console.WriteLine($"  sunCd (rgb, intensity)   {V(m, sun + L.GfxWorldSun.sunCd, 4)}");
        Console.WriteLine($"  sunCs                    {V(m, sun + L.GfxWorldSun.sunCs, 4)}");
        Console.WriteLine($"  skyColor                 {V(m, sun + L.GfxWorldSun.skyColor, 4)}");
        Console.WriteLine($"  exposure                 {F(exposure)}");
        // The one formula of the published WJ01 v22 directionalLight and of T6LightGrid.ReadSunlight (G-B14e).
        var (sunDirection, sunRadiance) = T6WorldSky.InterpretSun(new(angles[0], angles[1], angles[2]), new(cd[0], cd[1], cd[2], cd[3]));
        var direction = new[] { sunDirection.X, sunDirection.Y, sunDirection.Z };
        var radiance = new[] { sunRadiance.X, sunRadiance.Y, sunRadiance.Z };
        var published = T6WorldSky.ReadSun(zone, world);
        Console.WriteLine(published.Unsupported is { } why
            ? $"  published directionalLight: none ({why})"
            : "  published directionalLight: the derived dir and radiance below, ambient 0, castShadows true, csm true (WJ01 v22)");
        Console.WriteLine($"  derived sun dir (toward the sun, as R_InterpretSunLightParseParamsIntoLights stores it) ({string.Join(", ", direction.Select(F))})");
        Console.WriteLine($"  derived radiance sunCd.rgb * sunCd.w ({string.Join(", ", radiance.Select(F))})");
        uint light = m.U32(world + L.GfxWorld.sunLight);
        Console.WriteLine(light == 0
            ? "  GfxWorld.sunLight: null in the zone (derived at load; the values above are the source)"
            : $"  GfxWorld.sunLight (fastfile bytes; R_LoadWorld rewrites them from the values above): type {m.U8(light + L.GfxLight.type)} dir {V(m, light + L.GfxLight.dir, 3)} diffuseColor {V(m, light + L.GfxLight.diffuseColor, 4)}");

        // ---- exposure volumes ----
        int count = m.I32(world + L.GfxWorld.exposureVolumeCount), planeCount = m.I32(world + L.GfxWorld.exposureVolumePlaneCount);
        uint volumes = m.U32(world + L.GfxWorld.exposureVolumes), planes = m.U32(world + L.GfxWorld.exposureVolumePlanes);
        Console.WriteLine($"exposure volumes: {count} ({planeCount} planes), outside every volume exposure {F(exposure)}");
        for (int i = 0; i < count && i < 4096; ++i)
        {
            uint v = volumes + (uint)i * L.GfxExposureVolume.Size;
            uint control = m.U32(v + L.GfxExposureVolume.control);
            int first = (int)(control >> 16), n = (int)(control >> 8 & 255) + 1;
            float[] min = [float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity];
            float[] max = [float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity];
            bool general = false;
            for (int j = 0; j < n && first + j < planeCount; ++j)
            {
                uint p = planes + (uint)(first + j) * 16;
                float[] normal = [m.F32(p), m.F32(p + 4), m.F32(p + 8)];
                float w = m.F32(p + 12);
                Need($"exposure volume {i} plane {j}", normal[0], normal[1], normal[2], w);
                // inside is n.p + w <= 0 (T6FxViewExposure.Find rejects distance > 0)
                int axis = Array.FindIndex(normal, c => MathF.Abs(MathF.Abs(c) - 1) < 1e-4f);
                if (axis < 0 || normal.Count(c => MathF.Abs(c) > 1e-4f) != 1) { general = true; continue; }
                if (normal[axis] > 0) max[axis] = MathF.Min(max[axis], -w); else min[axis] = MathF.Max(min[axis], w);
            }
            float[] values = [m.F32(v + L.GfxExposureVolume.exposure), m.F32(v + L.GfxExposureVolume.luminanceIncreaseScale),
                m.F32(v + L.GfxExposureVolume.luminanceDecreaseScale), m.F32(v + L.GfxExposureVolume.featherRange),
                m.F32(v + L.GfxExposureVolume.featherAdjust)];
            Need($"exposure volume {i}", values);
            Console.WriteLine($"  volume {i}: control 0x{control:x8} planes {first}..{first + n - 1}, " +
                $"bounds x[{F(min[0])}, {F(max[0])}] y[{F(min[1])}, {F(max[1])}] z[{F(min[2])}, {F(max[2])}]{(general ? " (+ non-axis planes)" : "")}, " +
                $"exposure {F(values[0])} increaseScale {F(values[1])} decreaseScale {F(values[2])} featherRange {F(values[3])} featherAdjust {F(values[4])}");
        }

        // ---- fog ----
        static string Fog(XMemory mem, uint f) =>
            $"baseDist {F(mem.F32(f + L.GfxWorldFog.baseDist))} halfDist {F(mem.F32(f + L.GfxWorldFog.halfDist))} " +
            $"baseHeight {F(mem.F32(f + L.GfxWorldFog.baseHeight))} halfHeight {F(mem.F32(f + L.GfxWorldFog.halfHeight))} " +
            $"color {V(mem, f + L.GfxWorldFog.fogColor, 3)} opacity {F(mem.F32(f + L.GfxWorldFog.fogOpacity))} " +
            $"sunFog pitch {F(mem.F32(f + L.GfxWorldFog.sunFogPitch))} yaw {F(mem.F32(f + L.GfxWorldFog.sunFogYaw))} " +
            $"inner {F(mem.F32(f + L.GfxWorldFog.sunFogInner))} outer {F(mem.F32(f + L.GfxWorldFog.sunFogOuter))} " +
            $"color {V(mem, f + L.GfxWorldFog.sunFogColor, 3)} opacity {F(mem.F32(f + L.GfxWorldFog.sunFogOpacity))}";
        uint initialFog = world + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldFog;
        Console.WriteLine($"initial world fog (fogTransitionTime {F(m.F32(world + L.GfxWorld.sunParse + L.SunLightParseParams.fogTransitionTime))}): {Fog(m, initialFog)}");
        int fogCount = m.I32(world + L.GfxWorld.worldFogVolumeCount);
        uint fogVolumes = m.U32(world + L.GfxWorld.worldFogVolumes);
        Console.WriteLine($"world fog volumes: {fogCount}");
        if (fogCount > 0 && fogVolumes != 0)
        {
            uint v = fogVolumes;
            Console.WriteLine($"  volume 0: control 0x{m.U32(v + L.GfxWorldFogVolume.control):x8} mins {V(m, v + L.GfxWorldFogVolume.mins, 3)} " +
                $"maxs {V(m, v + L.GfxWorldFogVolume.maxs, 3)} transitionTime {F(m.F32(v + L.GfxWorldFogVolume.fogTransitionTime))} " +
                $"{Fog(m, v + L.GfxWorldFogVolume.volumeWorldFog)}");
        }
        Console.WriteLine(finite ? "world-sun: all values finite" : "world-sun: NON-FINITE values found");
        return finite ? 0 : 1;
    }
}
