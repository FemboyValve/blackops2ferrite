using System.Numerics;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Actual t6 world fog of one client view: R_InitModifierVolumes 0x0088de70 (the fog part),
// R_UpdateWorldFrameFog 0x0088d410 with R_CheckWorldFogModifierVolumes 0x0088d360,
// and the world branch of R_UpdateFrameFog 0x0088b5d0; its client (script) fog branch and
// R_SetFrameFog 0x008db110 are T6ClientFog's. (Those are the recovered-source build's addresses; the shipped t6mp
// routines are R_InitModifierVolumes 00728f10, R_UpdateWorldFrameFog 00728570, R_CheckWorldFogModifierVolumes 007284c0,
// R_UpdateFrameFog 00726810 -- t6zm 00726b20 / 00726180 / 007260d0 / 00724420 -- bit-checked by
// Tests/LaneHOracle/world_fog_transition_oracle.py in the hud suite world-fog-server.) The refdef_t fog fields are this instance's state;
// captured map inputs survive unloading the original zone. Constants:
// DCONSTcg_hudSplitscreenCompassScale = 1, DCONSTcg_gun_fovcomp_x = -2,
// DCONSTsnd_playing_priority_boost = 3 (the transition smoothstep), 0x49800000 = 1048576 (a view
// that moved more than 1024 units snaps), 0x3c8efa35 = pi/180, 0x4b189680 = 1e7, 0x42c80000 = 100.
internal sealed class T6ViewWorldFog
{
    /// <summary>GfxWorldFog, the 16 floats the source copies with rep movsd.</summary>
    internal record struct Fog(float BaseDist, float HalfDist, float BaseHeight, float HalfHeight,
        float SunFogPitch, float SunFogYaw, float SunFogInner, float SunFogOuter, Vector3 FogColor, float FogOpacity,
        Vector3 SunFogColor, float SunFogOpacity);
    internal readonly record struct Volume(uint Control, float FogTransitionTime, Fog WorldFog);
    internal readonly record struct ModifierVolume(uint Control, float TransitionTime, float DepthScale, float HeightScale,
        Vector4 ColorAdjust);

    /// <summary>refdef.worldFogMode after R_InitModifierVolumes; a CSC setworldfogactivebank replaces it.</summary>
    internal const ushort DefaultBank = 1;
    const float One = 1f, SmoothA = -2f, SmoothB = 3f, SnapDistanceSquared = 1048576f;
    const float DegreesToRadians = 0.0174532924f;

    readonly Fog initWorldFog;
    readonly float initFogTransitionTime;
    readonly Volume[] volumes;
    readonly Vector4[] volumePlanes;
    readonly ModifierVolume[] modifiers;
    readonly Vector4[] modifierPlanes;

    // refdef_t world fog state.
    Vector3 lastViewOrg;
    short modifierVolumeId = -1;
    int modifierTimeStamp;
    float modifierTimeScale = One, modifierScaleD = One, modifierScaleH = One;
    Vector4 modifierColorA = Vector4.One;
    float nModifierScaleD = One, nModifierScaleH = One;
    Vector4 nModifierColor = Vector4.One;
    bool worldFogFlags;
    Vector3 entryPosition;
    int volumeTimeStamp;
    short oldVolumeId = -1, newVolumeId = -1;
    Fog worldFogNow, worldFogOld;
    bool snapTransition;

    internal T6ViewWorldFog(Fog initWorldFog, float initFogTransitionTime, ReadOnlySpan<Volume> volumes,
        ReadOnlySpan<Vector4> volumePlanes, ReadOnlySpan<ModifierVolume> modifiers, ReadOnlySpan<Vector4> modifierPlanes)
    {
        if (volumes.Length > short.MaxValue || modifiers.Length > short.MaxValue || !float.IsFinite(initFogTransitionTime))
            throw new InvalidDataException("Invalid captured world fog volume budget.");
        this.initWorldFog = initWorldFog; this.initFogTransitionTime = initFogTransitionTime;
        this.volumes = volumes.ToArray(); this.volumePlanes = volumePlanes.ToArray();
        this.modifiers = modifiers.ToArray(); this.modifierPlanes = modifierPlanes.ToArray();
        foreach (var v in this.volumes) CheckPlanes(v.Control, this.volumePlanes.Length);
        foreach (var m in this.modifiers) CheckPlanes(m.Control, this.modifierPlanes.Length);
    }

    static void CheckPlanes(uint control, int planeCount)
    {
        int first = (int)(control >> 16), count = (int)(control >> 8 & 255) + 1;
        if (first > planeCount - count) throw new InvalidDataException("World fog volume planes are out of range.");
    }

    internal int VolumeCount => volumes.Length;
    internal int ModifierVolumeCount => modifiers.Length;
    /// <summary>refdef.newWorldFogVolumeId: the fog volume the view is in (-1: initWorldFog).</summary>
    internal short CurrentVolume => newVolumeId;
    internal short CurrentModifierVolume => modifierVolumeId;
    /// <summary>refdef.worldFogNow: the blended world fog of the last update.</summary>
    internal Fog WorldFogNow => worldFogNow;
    internal Volume VolumeAt(int index) => volumes[index];
    /// <summary>The planes bounding a volume (normal xyz, offset w; inside where dot + w &lt;= 0), for diagnostics.</summary>
    internal ReadOnlySpan<Vector4> VolumePlanes(int index)
    {
        uint control = volumes[index].Control;
        return volumePlanes.AsSpan((int)(control >> 16), (int)(control >> 8 & 255) + 1);
    }

    internal static T6ViewWorldFog Capture(XMemory memory, uint world)
    {
        int count = memory.I32(world + L.GfxWorld.worldFogVolumeCount);
        int planeCount = memory.I32(world + L.GfxWorld.worldFogVolumePlaneCount);
        int modifierCount = memory.I32(world + L.GfxWorld.worldFogModifierVolumeCount);
        int modifierPlaneCount = memory.I32(world + L.GfxWorld.worldFogModifierVolumePlaneCount);
        if (count is < 0 or > short.MaxValue || planeCount is < 0 or > 1 << 20 ||
            modifierCount is < 0 or > short.MaxValue || modifierPlaneCount is < 0 or > 1 << 20)
            throw new InvalidDataException("World fog capture exceeds bounded source indices.");
        uint vp = memory.U32(world + L.GfxWorld.worldFogVolumes), pp = memory.U32(world + L.GfxWorld.worldFogVolumePlanes);
        uint mp = memory.U32(world + L.GfxWorld.worldFogModifierVolumes), mpp = memory.U32(world + L.GfxWorld.worldFogModifierVolumePlanes);
        if ((count != 0 && vp == 0) || (planeCount != 0 && pp == 0) || (modifierCount != 0 && mp == 0) ||
            (modifierPlaneCount != 0 && mpp == 0))
            throw new InvalidDataException("World fog capture is missing its owned tables.");
        var volumes = new Volume[count];
        for (int i = 0; i < count; ++i)
        {
            uint p = checked(vp + (uint)i * L.GfxWorldFogVolume.Size);
            volumes[i] = new(memory.U32(p + L.GfxWorldFogVolume.control), memory.F32(p + L.GfxWorldFogVolume.fogTransitionTime),
                ReadFog(memory, p + L.GfxWorldFogVolume.volumeWorldFog));
        }
        var modifiers = new ModifierVolume[modifierCount];
        for (int i = 0; i < modifierCount; ++i)
        {
            uint p = checked(mp + (uint)i * L.GfxWorldFogModifierVolume.Size);
            uint c = p + L.GfxWorldFogModifierVolume.colorAdjust;
            modifiers[i] = new(memory.U32(p + L.GfxWorldFogModifierVolume.control),
                memory.F32(p + L.GfxWorldFogModifierVolume.transitionTime), memory.F32(p + L.GfxWorldFogModifierVolume.depthScale),
                memory.F32(p + L.GfxWorldFogModifierVolume.heightScale),
                new(memory.F32(c), memory.F32(c + 4), memory.F32(c + 8), memory.F32(c + 12)));
        }
        static Vector4[] Planes(XMemory memory, uint table, int planes)
        {
            var result = new Vector4[planes];
            for (int i = 0; i < planes; ++i)
            {
                uint p = checked(table + (uint)i * 16);
                result[i] = new(memory.F32(p), memory.F32(p + 4), memory.F32(p + 8), memory.F32(p + 12));
            }
            return result;
        }
        uint sun = world + L.GfxWorld.sunParse;
        return new(ReadFog(memory, sun + L.SunLightParseParams.initWorldFog),
            memory.F32(sun + L.SunLightParseParams.fogTransitionTime), volumes, Planes(memory, pp, planeCount),
            modifiers, Planes(memory, mpp, modifierPlaneCount));
    }

    static Fog ReadFog(XMemory m, uint f) => new(
        m.F32(f + L.GfxWorldFog.baseDist), m.F32(f + L.GfxWorldFog.halfDist),
        m.F32(f + L.GfxWorldFog.baseHeight), m.F32(f + L.GfxWorldFog.halfHeight),
        m.F32(f + L.GfxWorldFog.sunFogPitch), m.F32(f + L.GfxWorldFog.sunFogYaw),
        m.F32(f + L.GfxWorldFog.sunFogInner), m.F32(f + L.GfxWorldFog.sunFogOuter),
        new(m.F32(f + L.GfxWorldFog.fogColor), m.F32(f + L.GfxWorldFog.fogColor + 4), m.F32(f + L.GfxWorldFog.fogColor + 8)),
        m.F32(f + L.GfxWorldFog.fogOpacity),
        new(m.F32(f + L.GfxWorldFog.sunFogColor), m.F32(f + L.GfxWorldFog.sunFogColor + 4), m.F32(f + L.GfxWorldFog.sunFogColor + 8)),
        m.F32(f + L.GfxWorldFog.sunFogOpacity));

    /// <summary>R_InitModifierVolumes' world fog half (map load, map restart): worldFogNow/Old are left as they were.</summary>
    internal void Initialize(Vector3 viewOrigin)
    {
        volumeTimeStamp = 0; modifierTimeStamp = 0;
        modifierTimeScale = One; modifierScaleD = One; modifierScaleH = One; modifierColorA = new(One);
        oldVolumeId = -1; newVolumeId = -1; modifierVolumeId = -1;
        lastViewOrg = viewOrigin;
    }

    /// <summary>
    /// refdef.worldFogSnapTransition: the next update snaps the volume and modifier blends (R_UpdateWorldFrameFog reads it,
    /// R_UpdateFrameFog consumes it). In the shipped images only demo playback raises it (Z-15 census of every store to
    /// cg +0x6464c: t6mp 0092bd40 Demo_SwitchCameraMode (two stores), 00405e50 the demo player switch, 0056f0c0
    /// Demo_SetWorldFogUseSystemTime, 004e67d0 a setter nothing references; t6zm 00928e50, 00577890, 005c1210, 005151b0).
    /// The gameplay client has no demo player, so nothing calls this live; the suites drive it against the retail oracle.
    /// PORT-OMITTED: refdef.worldFogUseSystemTime (t6mp 00726833 / 00728603: timeGetTime replaces refdef.time and a
    /// teleport no longer snaps), demo free camera only.
    /// </summary>
    internal void SnapTransition() => snapTransition = true;

    /// <summary>
    /// One rendered view: R_UpdateWorldFrameFog, R_UpdateFrameFog and R_SetFrameFog's constants. <paramref name="time"/> is
    /// refdef.time (ms), <paramref name="bank"/> refdef.worldFogMode, <paramref name="playerTeleported"/> refdef.playerTeleported.
    /// A world without fog volumes takes R_UpdateFrameFog's client branch: <paramref name="clientFog"/> (the cgame's
    /// rg.clientFogs owner, scene time <paramref name="time"/>), or no fog when the view has no cgame.
    /// </summary>
    internal T6ClientFog.Constants Update(Vector3 viewOrigin, int time, ushort bank, bool playerTeleported, T6ClientFog? clientFog = null) =>
        T6ClientFog.BuildFrameConstants(UpdateSettings(viewOrigin, time, bank, playerTeleported, clientFog), viewOrigin);

    /// <summary>
    /// R_UpdateWorldFrameFog (t6mp 00728570) then R_UpdateFrameFog (t6mp 00726810): the GfxFog the frame hands the
    /// backend (frontEndDataOut + 0x4741b4), which R_SetFrameFog turns into the shader constants.
    /// </summary>
    internal T6ClientFog.Settings UpdateSettings(Vector3 viewOrigin, int time, ushort bank, bool playerTeleported, T6ClientFog? clientFog = null)
    {
        UpdateWorldFrameFog(viewOrigin, time, bank, playerTeleported);
        bool snap = playerTeleported || snapTransition;
        snapTransition = false;
        return worldFogFlags ? UpdateWorldFog(time, snap) : clientFog?.Update(time) ?? default;
    }

    void UpdateWorldFrameFog(Vector3 view, int time, ushort bank, bool playerTeleported)
    {
        worldFogFlags = false;
        if (volumes.Length == 0) return;
        Vector3 moved = view - lastViewOrg;
        lastViewOrg = view;
        bool snap = playerTeleported || SnapDistanceSquared < moved.X * moved.X + moved.Y * moved.Y + moved.Z * moved.Z ||
            snapTransition;
        short modifier = CheckModifierVolumes(view, (uint)(bank & 0xf));
        float scaleD, scaleH;
        Vector4 color;
        if (snap)
        {
            modifierVolumeId = modifier; modifierTimeStamp = time;
            if (modifier == -1)
            {
                modifierTimeScale = One;
                modifierScaleD = modifierScaleH = One; modifierColorA = new(One);
            }
            else
            {
                var m = modifiers[modifier];
                modifierTimeScale = m.TransitionTime;
                modifierScaleD = m.DepthScale; modifierScaleH = m.HeightScale; modifierColorA = m.ColorAdjust;
            }
            scaleD = modifierScaleD; scaleH = modifierScaleH; color = modifierColorA;
        }
        else
        {
            float t = (time - modifierTimeStamp) * modifierTimeScale;
            if (One < t) t = One;
            t = (t * SmoothA + SmoothB) * t * t;
            float rest = One - t;
            if (modifierVolumeId == -1)
            {
                scaleD = modifierScaleD * rest + t; scaleH = modifierScaleH * rest + t;
                color = new(modifierColorA.X * rest + t, rest * modifierColorA.Y + t, modifierColorA.Z * rest + t,
                    modifierColorA.W * rest + t);
            }
            else
            {
                var m = modifiers[modifierVolumeId];
                scaleD = m.DepthScale * t + modifierScaleD * rest; scaleH = m.HeightScale * t + modifierScaleH * rest;
                color = new(m.ColorAdjust.X * t + modifierColorA.X * rest, m.ColorAdjust.Y * t + rest * modifierColorA.Y,
                    m.ColorAdjust.Z * t + modifierColorA.Z * rest, m.ColorAdjust.W * t + modifierColorA.W * rest);
            }
            if (modifier != modifierVolumeId)
            {
                // Entering another modifier volume restarts the blend from the value reached now.
                modifierTimeStamp = time; modifierVolumeId = modifier;
                if (modifier != -1) modifierTimeScale = modifiers[modifier].TransitionTime;
                modifierScaleD = scaleD; modifierScaleH = scaleH; modifierColorA = color;
            }
        }
        nModifierScaleD = scaleD; nModifierScaleH = scaleH; nModifierColor = color;
        worldFogFlags = true;

        short found = -1;
        for (short i = 0; i < volumes.Length; ++i)
            if ((volumes[i].Control & bank) != 0 && Inside(volumePlanes, volumes[i].Control, view, modifierOrder: false))
            {
                found = i;
                break;
            }
        if (snap)
        {
            entryPosition = view; volumeTimeStamp = time; oldVolumeId = found;
            worldFogNow = found >= 0 ? volumes[found].WorldFog : initWorldFog;
            worldFogOld = worldFogNow;
        }
        else if (newVolumeId != found)
        {
            entryPosition = view; volumeTimeStamp = time; oldVolumeId = newVolumeId;
            worldFogOld = worldFogNow;
        }
        newVolumeId = found;
    }

    short CheckModifierVolumes(Vector3 view, uint bank)
    {
        for (short i = 0; i < modifiers.Length; ++i)
            if ((bank & modifiers[i].Control) != 0 && Inside(modifierPlanes, modifiers[i].Control, view, modifierOrder: true))
                return i;
        return -1;
    }

    // The view is inside unless some plane has a positive side. R_CheckWorldFogModifierVolumes sums
    // y*b + x*a + z*c + d, R_UpdateWorldFrameFog x*a + y*b + z*c + d (float addition order matters).
    static bool Inside(Vector4[] planes, uint control, Vector3 v, bool modifierOrder)
    {
        int first = (int)(control >> 16), count = (int)(control >> 8 & 255) + 1;
        for (int i = 0; i < count; ++i)
        {
            var p = planes[first + i];
            float side = modifierOrder ? p.Y * v.Y + p.X * v.X + p.Z * v.Z + p.W : p.X * v.X + p.Y * v.Y + p.Z * v.Z + p.W;
            if (0f < side) return false;
        }
        return true;
    }

    // R_UpdateFrameFog's world branch: worldFogNow blended toward the current volume, then clientFogs settings[5].
    T6ClientFog.Settings UpdateWorldFog(int time, bool snap)
    {
        Fog target;
        float transition;
        if (newVolumeId < 0) { target = initWorldFog; transition = initFogTransitionTime; }
        else { target = volumes[newVolumeId].WorldFog; transition = volumes[newVolumeId].FogTransitionTime; }
        if (snap)
        {
            worldFogNow = target; worldFogOld = target;
        }
        else
        {
            float t = (time - volumeTimeStamp) * transition;
            if (One < t) t = One;
            t = (t * SmoothA + SmoothB) * t * t;
            var o = worldFogOld;
            static float Lerp(float to, float from, float t) => (to - from) * t + from;
            worldFogNow = new(Lerp(target.BaseDist, o.BaseDist, t), Lerp(target.HalfDist, o.HalfDist, t),
                Lerp(target.BaseHeight, o.BaseHeight, t), Lerp(target.HalfHeight, o.HalfHeight, t),
                Lerp(target.SunFogPitch, o.SunFogPitch, t), Lerp(target.SunFogYaw, o.SunFogYaw, t),
                Lerp(target.SunFogInner, o.SunFogInner, t), Lerp(target.SunFogOuter, o.SunFogOuter, t),
                new(Lerp(target.FogColor.X, o.FogColor.X, t), Lerp(target.FogColor.Y, o.FogColor.Y, t),
                    Lerp(target.FogColor.Z, o.FogColor.Z, t)), Lerp(target.FogOpacity, o.FogOpacity, t),
                new(Lerp(target.SunFogColor.X, o.SunFogColor.X, t), Lerp(target.SunFogColor.Y, o.SunFogColor.Y, t),
                    Lerp(target.SunFogColor.Z, o.SunFogColor.Z, t)), Lerp(target.SunFogOpacity, o.SunFogOpacity, t));
        }
        var now = worldFogNow;
        float halfD = nModifierScaleD * now.HalfDist;
        float density = One <= halfD ? One / halfD : One;
        float heightDensity = One <= now.HalfHeight ? One / now.HalfHeight : One;
        var c = nModifierColor;
        float pitch = now.SunFogPitch * DegreesToRadians, yaw = now.SunFogYaw * DegreesToRadians;
        // fsin/fcos at extended precision, each product rounded to float.
        float cp = (float)Math.Cos(pitch), sp = (float)Math.Sin(pitch), cy = (float)Math.Cos(yaw), sy = (float)Math.Sin(yaw);
        return new(0, 0, new(now.FogColor.X * c.X, now.FogColor.Y * c.Y, now.FogColor.Z * c.Z, now.FogOpacity * c.W),
            now.BaseDist, density, heightDensity, now.BaseHeight,
            new(now.SunFogColor.X * c.X, now.SunFogColor.Y * c.Y, now.SunFogColor.Z * c.Z, now.SunFogOpacity * c.W),
            new(cy * cp, sy * cp, -sp), now.SunFogInner, now.SunFogOuter, One);
    }
}
