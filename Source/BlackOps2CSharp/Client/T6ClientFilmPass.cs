using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The film pass of the client's view: the refdef's colour LUT volume state, the film values a view carries and the code
// constants the retail colour LUT program reads (Docs/T6ClientPostEffects.md). The screen consumer is
// T6ClientPostEffects; everything here is the state and the arithmetic, checked against the unchanged client routines
// (Tests/ViewOracle/client_film_pass_oracle.py).
internal sealed class T6ClientFilmPass
{
    // refdef_t (t6mp cg.refdef): lutBankMask +0x16e88, lutScriptIndex +0x16e8a, newLutVolumeId +0x16e8c,
    // oldLutVolumeId +0x16e8e, lutBlendWeights +0x16e94. Zero until R_InitModifierVolumes.
    internal ushort LutBankMask;
    internal short LutScriptIndex, NewLutVolumeId, OldLutVolumeId;
    internal readonly float[] LutBlendWeights = new float[32];
    /// <summary>R_InitModifierVolumes has run on this refdef.</summary>
    internal bool Initialized { get; private set; }

    // The view's GfxFilm tail (viewInfo.postFxInfo.film: lutA +0x108, lutB +0x10a, lutBlendWeights +0x110) and
    // viewInfo.lutScriptIndex (+0xc3e), as R_SetFilmInfo leaves them.
    internal ushort LutA, LutB;
    internal float LutBlendA, LutBlendB;
    internal short ViewLutScriptIndex;

    internal void Clear()
    {
        LutBankMask = 0; LutScriptIndex = NewLutVolumeId = OldLutVolumeId = 0;
        Array.Clear(LutBlendWeights);
        LutA = LutB = 0; LutBlendA = LutBlendB = 0f; ViewLutScriptIndex = 0;
        Initialized = false;
    }

    // ===== server 0088de70: R_InitModifierVolumes(refdef), the LUT half =====
    // lutBankMask 1, no script index, no volume, the whole weight on LUT 0. (Its exposure and world fog halves are
    // T6FxViewExposure.Initialize and unported.)
    internal void InitModifierVolumes()
    {
        LutBankMask = 1; LutScriptIndex = -1;
        NewLutVolumeId = OldLutVolumeId = -1;
        Array.Clear(LutBlendWeights);
        LutBlendWeights[0] = 1f;
        Initialized = true;
    }

    /// <summary>GfxLutVolume (0x24 bytes): control +0xc, lutTransitionTime +0x1c, lutIndex +0x20.</summary>
    internal readonly record struct LutVolume(uint Control, float TransitionTime, int LutIndex);

    /// <summary>The world's colour LUT volumes (GfxWorld.lutVolumes / lutVolumePlanes).</summary>
    internal sealed class LutVolumes(LutVolume[] volumes, Vector4[] planes)
    {
        internal static readonly LutVolumes None = new([], []);
        internal IReadOnlyList<LutVolume> Volumes => volumes;
        internal IReadOnlyList<Vector4> Planes => planes;

        internal static LutVolumes Capture(XMemory zone, uint world)
        {
            uint count = zone.U32(world + L.GfxWorld.lutVolumeCount), planeCount = zone.U32(world + L.GfxWorld.lutVolumePlaneCount);
            uint first = zone.U32(world + L.GfxWorld.lutVolumes), firstPlane = zone.U32(world + L.GfxWorld.lutVolumePlanes);
            var volumes = new LutVolume[count];
            for (uint index = 0; index < count; ++index)
            {
                uint at = first + index * 0x24;
                volumes[index] = new(zone.U32(at + 0xc), zone.F32(at + 0x1c), zone.I32(at + 0x20));
            }
            var planes = new Vector4[planeCount];
            for (uint index = 0; index < planeCount; ++index)
            {
                uint at = firstPlane + index * 16;
                planes[index] = new(zone.F32(at), zone.F32(at + 4), zone.F32(at + 8), zone.F32(at + 12));
            }
            return new(volumes, planes);
        }

        // ===== t6mp 0072aa30: R_TestLutVolumes(origin, lutBankMask) (server 0088f2b0) =====
        // The first volume of an active bank (control & mask) whose planes (((control >> 8) & 0xff) + 1 of them from
        // plane control >> 16) all have the origin on or behind them; -1 without one.
        internal short Test(Vector3 origin, ushort bankMask)
        {
            for (int index = 0; index < volumes.Length; ++index)
            {
                uint control = volumes[index].Control;
                if ((control & bankMask) == 0) continue;
                uint count = (control >> 8 & 0xff) + 1, plane = control >> 16;
                uint tested = 0;
                for (; tested < count; ++tested, ++plane)
                {
                    Vector4 p = planes[plane];
                    float dot = p.Y * origin.Y + p.X * origin.X;
                    dot += p.Z * origin.Z;
                    dot += p.W;
                    if (dot > 0f) break;
                }
                if (tested == count) return (short)index;
            }
            return -1;
        }

        internal int LutIndexOf(short volume) => volume == -1 ? 0 : (ushort)volumes[volume].LutIndex & 0x1f;
        internal float TransitionOf(short volume) => volumes[volume].TransitionTime;
    }

    // ===== t6mp 0072aaf0: R_SetFilmInfo(viewInfo, sceneParms, refdef), the LUT half (server 0088f370) =====
    // (Its film half copies the refdef's film to the view unless r_filmUseTweaks is on; the port's view reads
    // RefdefVision.Film directly.) The volume the view origin is in becomes the new one; each frame moves
    // frametime * transition of weight onto the new volume's LUT and off every other one (0.256 per millisecond
    // without a volume or a transition time), a teleport puts the whole weight on it. The view blends LUT A (the old
    // volume's) and LUT B (the new one's) by the smoothstep of A's share.
    internal void SetFilmInfo(LutVolumes volumes, Vector3 viewOrigin, int frametime, bool playerTeleported)
    {
        if (!Initialized) throw new InvalidOperationException("R_SetFilmInfo before R_InitModifierVolumes initialized the refdef.");
        short hit = volumes.Test(viewOrigin, LutBankMask);
        if (!playerTeleported)
        {
            if (NewLutVolumeId != hit) { OldLutVolumeId = NewLutVolumeId; NewLutVolumeId = hit; }
            int index = volumes.LutIndexOf(NewLutVolumeId);
            short timed = NewLutVolumeId;
            float rate;
            if ((timed == -1 && (timed = OldLutVolumeId) == -1) || (rate = volumes.TransitionOf(timed)) == 0f)
                rate = BitConverter.UInt32BitsToSingle(0x3e83126f);
            float step = frametime * rate;
            LutBlendWeights[index] = step * 2f + LutBlendWeights[index];
            for (int weight = 0; weight < LutBlendWeights.Length; ++weight)
            {
                float value = LutBlendWeights[weight] - step;
                if (0f > value) value = 0f;
                else if (value > 1f) value = 1f;
                LutBlendWeights[weight] = value;
            }
        }
        else
        {
            OldLutVolumeId = NewLutVolumeId = hit;
            Array.Clear(LutBlendWeights);
            LutBlendWeights[volumes.LutIndexOf(hit)] = 1f;
        }
        int a = volumes.LutIndexOf(OldLutVolumeId), b = volumes.LutIndexOf(NewLutVolumeId);
        float share = LutBlendWeights[a];
        float sum = LutBlendWeights[b] + share;
        if (sum > 0f)
        {
            share /= sum;
            float curve = 3f - share * 2f;
            share = share * share * curve;
        }
        LutA = (ushort)a; LutB = (ushort)b;
        LutBlendA = share; LutBlendB = 1f - share;
        ViewLutScriptIndex = LutScriptIndex;
    }

    /// <summary>The 14 code constants 0x6b .. 0x78 (postFxControl0 .. postFxControlD), four floats each.</summary>
    internal const int ColorCorrectionFloats = 14 * 4;

    // ===== t6mp 00766cf0: RB_SetVisionSetColorCorrection(viewInfo) (server 008d3100) =====
    // `film` is GfxFilm from visColorRangeS (RefdefVision.Film: range S, range E, shadow R / G / B, midtone R / G / B,
    // hilight R / G / B, final gamma, final saturation, final blend). A range whose end does not lie after its start
    // is opened by 2^-12 so that no reciprocal is infinite:
    //   0x6b = 1 / (S0 - E0, E1 - S1, E2 - S2, S3 - E3), 0x6c = -(0x6b * (E0, S1, S2, E3)),
    //   0x6d .. 0x75 = the shadow, midtone and hilight rows grouped by output channel (R rows, G rows, B rows),
    //   0x76 = final gamma, 0x77 = final saturation with xyz normalized to sum 1, 0x78 = final blend.
    // The colour matrix (0x22 .. 0x24) is the identity while refdef.useColorControl is off (cg_useColorControl, a
    // cheat dvar that defaults to off; its colour temperature / hue matrices are not ported).
    internal static void ColorCorrectionConstants(ReadOnlySpan<float> film, Span<float> constants)
    {
        const float Epsilon = 0.000244140625f;   // 0x39800000
        float s0 = film[0], s1 = film[1], s2 = film[2], s3 = film[3];
        float e0 = film[4], e1 = film[5], e2 = film[6], e3 = film[7];
        if (s0 >= e0) e0 = s0 + Epsilon;
        if (s1 >= e1) s1 = e1 - Epsilon;
        if (s2 >= e2) s2 = e2 - Epsilon;
        if (e2 >= s3) s3 = e2 + Epsilon;
        if (s3 >= e3) e3 = s3 + Epsilon;
        constants[0] = 1f / (s0 - e0);
        constants[1] = 1f / (e1 - s1);
        constants[2] = 1f / (e2 - s2);
        constants[3] = 1f / (s3 - e3);
        constants[4] = -(constants[0] * e0);
        constants[5] = -(constants[1] * s1);
        constants[6] = -(constants[2] * s2);
        constants[7] = -(constants[3] * e3);
        // 0x6d shadow R, 0x6e midtone R, 0x6f hilight R, 0x70 shadow G, .. 0x75 hilight B.
        ReadOnlySpan<int> rows = [8, 20, 32, 12, 24, 36, 16, 28, 40];
        for (int row = 0; row < rows.Length; ++row) film.Slice(rows[row], 4).CopyTo(constants[(8 + row * 4)..]);
        film.Slice(44, 4).CopyTo(constants[44..]);
        float x = film[48], y = film[49], z = film[50];
        float scale = 1f / (x + y + z);
        constants[48] = x * scale; constants[49] = y * scale; constants[50] = z * scale; constants[51] = film[51];
        film.Slice(52, 4).CopyTo(constants[52..]);
    }

    /// <summary>What RB_CreateVisionLut adds for one view: constants 0x79 (the two LUT weights) and 0x7a (1 / count,
    /// LUT A / count, LUT B / count, 0), and whether vc_LUT replaced the final blend (0x78) by (0, 0, 0, 1).</summary>
    internal readonly record struct LutConstants(Vector4 BlendWeights, Vector4 Coordinates, bool FinalBlendOverride, int LutA, int LutB);

    // ===== server 008d3730: RB_CreateVisionLut(viewInfo), the constants =====
    // `lutCount` is the LUT image's height >> 5 (32 rows per LUT). `vcLut` is the vc_LUT dvar (0 when it is not
    // registered): non-zero selects LUT |vc_LUT| - 1 for both, and a negative one forces the final blend to
    // (0, 0, 0, 1); `clampVcLut` is its Dvar_SetIntFromSource(count) when |vc_LUT| is above the count (the selection of
    // that frame still uses the unclamped value, then the index clamp below). A script index (setlutscriptindex)
    // selects that LUT for both. The indices are clamped to the last LUT.
    internal LutConstants VisionLutConstants(int lutCount, int vcLut = 0, Action<int>? clampVcLut = null)
    {
        uint a, b;
        bool finalBlend = false;
        if (vcLut == 0)
        {
            a = LutA; b = LutB;
            if (ViewLutScriptIndex >= 0) a = b = (ushort)ViewLutScriptIndex;
        }
        else
        {
            finalBlend = vcLut < 0;
            int magnitude = (vcLut ^ vcLut >> 31) - (vcLut >> 31);
            if (lutCount < magnitude) clampVcLut?.Invoke(lutCount);
            a = b = (uint)(magnitude - 1) & 0xffff;
        }
        uint last = (uint)(lutCount - 1);
        if ((int)a > (int)last) a = last & 0xffff;
        if ((int)b > (int)last) b = last & 0xffff;
        float inverse = 1f / lutCount;
        return new(new(LutBlendA, LutBlendB, 0f, 0f), new(inverse, a * inverse, b * inverse, 0f), finalBlend, (int)a, (int)b);
    }
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The LUT state of cg.refdef the film pass reads (setlutscriptindex, setlutvolumeactivebank).</summary>
    internal T6ClientFilmPass FilmPass { get; } = new();
}

internal static class T6ClientFilmBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007cdb90 (server body 004911a0): CScr_SetLutScriptIndex =====
        // setlutscriptindex(localClientNum, index): refdef.lutScriptIndex = (short)index - 1 (0 turns the override off).
        GscNatives.Register(0x007cdb90, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cdb90);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            world.FilmPass.LutScriptIndex = unchecked((short)((short)GscVm.Scr_GetInt(instance, 1) - 1));
        }));
        // ===== t6mp 007cdb40 (server body 00491170): CScr_SetLutVolumeActiveBank =====
        // setlutvolumeactivebank(localClientNum, mask): refdef.lutBankMask = mask & 7.
        GscNatives.Register(0x007cdb40, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cdb40);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            world.FilmPass.LutBankMask = (ushort)(GscVm.Scr_GetInt(instance, 1) & 7);
        }));
    }
}
