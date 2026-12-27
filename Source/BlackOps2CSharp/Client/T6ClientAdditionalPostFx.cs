using System.Numerics;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// Retail RB_AdditionalPostFX (008d3a80) / RB_FindActivePostFX (008d2fb0) active-pass selection and per-pass shader
// constant computation for the Zombies fullscreen post-FX overlays:
//   * Flame / lava burn:   RB_FlameFX       (008d6ac0)
//   * Electrified:         RB_ElectrifiedFX (008d6de0)
//   * Transported:         RB_TransportedFX (008d7050)
//   * Poison:              R_SetPoisonFx    (0088f030) -> RB_PoisonFX (008d5fc0)
//   * Revive:              R_SetReviveFx    (0088ecd0) -> RB_ReviveFX (008d8200)
//
// Each pass's code constants match retail bit-for-bit so an after-tonemapping post-process blendable can bind them
// directly without re-deriving retail math.
[Flags]
internal enum AdditionalPostFxFlags : uint
{
    None = 0,
    Flame = 0x00000001u,
    Electrified = 0x00000002u,
    Transported = 0x00000004u,
    WaterSheeting = 0x00000008u,
    Poison = 0x00000010u,
    DepthOfField = 0x00000040u,
    Revive = 0x00000080u,
    Anaglyph = 0x00000100u,
    GenericFilter = 0x00000200u,
    Blur = 0x00080000u,
    SaveScreenBlendBlurred = 0x20000000u,
    SaveScreenBlendFlashed = 0x40000000u,
    SaveScreen = 0x80000000u,
}

internal static class T6ClientAdditionalPostFx
{
    /// <summary>Code constants for RB_FlameFX (008d6ac0), RB_ElectrifiedFX (008d6de0), and RB_TransportedFX (008d7050):
    /// const 0x50 = (cols, rows, rows * cols, frameRate), const 0x54 = (fade, 0, 0, 0),
    /// const 0x4e = (scaleX, scaleY, scaleY > 0 ? 1 / scaleY : 0, magnitude).</summary>
    internal readonly record struct CompositeFxConstants(Vector4 Atlas, Vector4 Fade, Vector4 Distortion);

    /// <summary>Code constants for RB_PoisonFX (008d5fc0) and blur radius from R_SetPoisonFx (0088f030):
    /// const 0x6b = warp, const 0x6c = double-vision offsets.</summary>
    internal readonly record struct PoisonFxConstants(Vector4 Warp, Vector4 DoubleVision, float BlurRadius);

    /// <summary>Code constants for RB_ReviveFX (008d8200):
    /// const 0x6b / 0x6c / 0x6d = color-temp + saturation + scale/contrast/offset rows,
    /// const 0x6e = (edgeMaskAdjust, edgeAmount, 0, 0).</summary>
    internal readonly record struct ReviveFxConstants(
        Vector4 ColorMatrixR,
        Vector4 ColorMatrixG,
        Vector4 ColorMatrixB,
        Vector4 EdgeParams);

    /// <summary>Resolved GfxReviveFx after R_SetReviveFx (0088ecd0) applies r_reviveFX_debug overrides.</summary>
    internal readonly record struct ReviveFxState(
        bool Enabled,
        float EdgeColorTemp,
        float EdgeSaturation,
        Vector3 EdgeScale,
        Vector3 EdgeContrast,
        Vector3 EdgeOffset,
        float EdgeMaskAdjust,
        float EdgeAmount);

    /// <summary>Code constants for killcam Depth of Field (refdef.dof):
    /// <c>Distances</c> = (nearStart, nearEnd, farStart, farEnd),
    /// <c>BlurAndClip</c> = (nearBlur, farBlur, nearClip, farClip).</summary>
    internal readonly record struct DepthOfFieldConstants(Vector4 Distances, Vector4 BlurAndClip);

    /// <summary>Complete per-frame evaluation of RB_FindActivePostFX and the active overlay's shader constants.</summary>
    internal readonly record struct FrameState(
        AdditionalPostFxFlags ActiveFlags,
        AdditionalPostFxFlags PrimaryOverlay,
        float ResolvedPoisonAmount,
        float ResolvedPoisonBlurRadius,
        ReviveFxState ResolvedRevive,
        CompositeFxConstants? Flame,
        CompositeFxConstants? Electrified,
        CompositeFxConstants? Transported,
        PoisonFxConstants? Poison,
        ReviveFxConstants? Revive,
        DepthOfFieldConstants? DepthOfField = null);

    // ===== 0088ecd0: R_SetReviveFx(viewInfo, sceneParms) =====
    // When r_reviveFX_debug is enabled, forces enabled = true and reads all revive edge parameters from the
    // r_reviveFX_* dvars; otherwise copies refdef.reviveFx (T6ClientVisionSets.RefdefVision).
    internal static ReviveFxState ResolveReviveFx(T6ClientVisionSets.RefdefVision vision, Dvars? dvars = null)
    {
        dvars ??= Dvars.Current;
        if (GetDvarBool(dvars, "r_reviveFX_debug"u8))
        {
            var scale = Dvars.Dvar_GetVec3(dvars.Dvar_FindVar("r_reviveFX_edgeScale"u8));
            var contrast = Dvars.Dvar_GetVec3(dvars.Dvar_FindVar("r_reviveFX_edgeContrast"u8));
            var offset = Dvars.Dvar_GetVec3(dvars.Dvar_FindVar("r_reviveFX_edgeOffset"u8));
            return new(
                Enabled: true,
                EdgeColorTemp: GetDvarFloat(dvars, "r_reviveFX_edgeColorTemp"u8),
                EdgeSaturation: GetDvarFloat(dvars, "r_reviveFX_edgeSaturation"u8),
                EdgeScale: new(scale.X, scale.Y, scale.Z),
                EdgeContrast: new(contrast.X, contrast.Y, contrast.Z),
                EdgeOffset: new(offset.X, offset.Y, offset.Z),
                EdgeMaskAdjust: GetDvarFloat(dvars, "r_reviveFX_edgeMaskAdjust"u8),
                EdgeAmount: GetDvarFloat(dvars, "r_reviveFX_edgeAmount"u8));
        }

        return new(
            Enabled: vision.ReviveEnabled,
            EdgeColorTemp: vision.ReviveEdgeColorTemp,
            EdgeSaturation: vision.ReviveEdgeSaturation,
            EdgeScale: new(vision.ReviveEdgeScale[0], vision.ReviveEdgeScale[1], vision.ReviveEdgeScale[2]),
            EdgeContrast: new(vision.ReviveEdgeContrast[0], vision.ReviveEdgeContrast[1], vision.ReviveEdgeContrast[2]),
            EdgeOffset: new(vision.ReviveEdgeOffset[0], vision.ReviveEdgeOffset[1], vision.ReviveEdgeOffset[2]),
            EdgeMaskAdjust: vision.ReviveEdgeMaskAdjust,
            EdgeAmount: vision.ReviveEdgeAmount);
    }

    // ===== 0088f030: R_SetPoisonFx(viewInfo, sceneParms) =====
    // r_poisonFX_debug_enable overrides curAmount to 1.0f. While curAmount > 0, computes the oscillating blur radius
    // from r_poisonFX_pulse, r_poisonFX_blurMin, r_poisonFX_blurMax, and sceneDef.floatTime, scaled by curAmount.
    internal static float ResolvePoisonFx(float cgPoisonAmount, float floatTime, out float blurRadius, Dvars? dvars = null)
    {
        dvars ??= Dvars.Current;
        float curAmount = GetDvarBool(dvars, "r_poisonFX_debug_enable"u8) ? 1.0f : cgPoisonAmount;
        if (curAmount <= 0.0f)
        {
            blurRadius = 0.0f;
            return curAmount;
        }

        float pulse = MathF.Max(0.0f, GetDvarFloat(dvars, "r_poisonFX_pulse"u8) - 1.0f);
        float blend = (pulse * -2.0f + 3.0f) * pulse * pulse;
        float invBlend = 1.0f - blend;
        float blurMin = GetDvarFloat(dvars, "r_poisonFX_blurMin"u8);
        float blurMax = GetDvarFloat(dvars, "r_poisonFX_blurMax"u8);
        float blurRange = blurMax - blurMin;

        // Retail 0x88f1f6 / 0x88f244: ___real_3e2aaaab (1/6), __real_3eaaaaab (1/3), MYJAVELINOFFSET_RIGHT (2.5).
        float slowWave = (MathF.Sin(floatTime * BitConverter.Int32BitsToSingle(0x3e2aaaab) * MathF.PI * 2.5f) + 1.0f) * 0.5f;
        float fastWave = (MathF.Sin(floatTime * BitConverter.Int32BitsToSingle(0x3eaaaaab) * MathF.PI * 2.5f) + 1.0f) * 0.5f;
        blurRadius = ((slowWave * blurRange + blurMin) * invBlend + (fastWave * blurRange + blurMin) * blend) * curAmount;
        return curAmount;
    }

    // ===== 008d2fb0: RB_FindActivePostFX(viewInfo) =====
    // Exclusive priority chain:
    //   Anaglyph (0x100) > Flame (0x1) > Revive (0x80) > Electrified (0x2) > Transported (0x4)
    //   > WaterSheeting (0x8) > Poison (0x10) > DepthOfField (0x40).
    // Independently OR'd bits: GenericFilter (0x200), Blur (0x80000).
    internal static AdditionalPostFxFlags FindActivePostFx(
        LuiCodCgame cg,
        in ReviveFxState revive,
        float resolvedPoisonAmount,
        float waterSheetingBlurRadius = 0.0f,
        bool usingDepthOfField = false,
        bool usingGenericFilter = false,
        float blurRadius = 0.0f,
        Dvars? dvars = null)
    {
        dvars ??= Dvars.Current;
        AdditionalPostFxFlags flags = AdditionalPostFxFlags.None;

        bool flameAllowed = GetDvarBool(dvars, "r_flame_allowed"u8);
        if (GetDvarBool(dvars, "r_anaglyphFX_enable"u8))
        {
            flags = AdditionalPostFxFlags.Anaglyph;
        }
        else if (flameAllowed && cg.flameFxEnabled)
        {
            flags = AdditionalPostFxFlags.Flame;
        }
        else if ((revive.Enabled && revive.EdgeAmount > 0.0f) || GetDvarBool(dvars, "r_reviveFX_debug"u8))
        {
            // RB_UsingReviveFX (008d2ef0)
            flags = AdditionalPostFxFlags.Revive;
        }
        else if (flameAllowed && cg.electrifiedFxEnabled)
        {
            // RB_UsingElectrifiedFX (008d2d30)
            flags = AdditionalPostFxFlags.Electrified;
        }
        else if (flameAllowed && cg.transportedFxEnabled)
        {
            // RB_UsingTransportedFX (008d2d80)
            flags = AdditionalPostFxFlags.Transported;
        }
        else if (GetDvarBool(dvars, "r_waterSheetingFX_allowed"u8) &&
            (cg.waterSheetingFxEnabled || (GetDvarBool(dvars, "r_waterSheetingFX_enable"u8) && waterSheetingBlurRadius > 0.0f)))
        {
            // RB_UsingWaterSheetingFX (008d2dd0)
            flags = AdditionalPostFxFlags.WaterSheeting;
        }
        else if (resolvedPoisonAmount > 0.0f)
        {
            flags = AdditionalPostFxFlags.Poison;
        }
        else if (usingDepthOfField)
        {
            flags = AdditionalPostFxFlags.DepthOfField;
        }

        if (usingGenericFilter)
            flags |= AdditionalPostFxFlags.GenericFilter;
        if (blurRadius > 0.0f)
            flags |= AdditionalPostFxFlags.Blur;

        return flags;
    }

    // ===== 008d6ac0: RB_FlameFX(viewInfo) =====
    internal static CompositeFxConstants ComputeFlameConstants(
        LuiCodCgame cg, int atlasColumns = 1, int atlasRows = 1, Dvars? dvars = null)
    {
        dvars ??= Dvars.Current;
        float fade = ComputeCompositeFade(cg.flameFxDuration, cg.flameFxStartMSec, cg.flameFxCurrentTime);
        Dvar? scalerDvar = dvars.Dvar_FindVar("r_flameScaler"u8);
        if (scalerDvar is null)
        {
            fade = 1.0f;
        }
        else
        {
            float scaler = Dvars.Dvar_GetFloat(scalerDvar);
            if (scaler != 1.0f)
                fade = 1.0f - scaler;
        }
        return BuildCompositeConstants(atlasColumns, atlasRows, cg.flameFxFrameRate, fade,
            cg.flameFxDistortionScaleX, cg.flameFxDistortionScaleY, cg.flameFxDistortionMagnitude);
    }

    // ===== 008d6de0: RB_ElectrifiedFX(viewInfo) =====
    internal static CompositeFxConstants ComputeElectrifiedConstants(
        LuiCodCgame cg, int atlasColumns = 1, int atlasRows = 1)
    {
        float fade = ComputeCompositeFade(cg.electrifiedFxDuration, cg.electrifiedFxStartMSec, cg.electrifiedFxCurrentTime);
        return BuildCompositeConstants(atlasColumns, atlasRows, cg.electrifiedFxFrameRate, fade,
            cg.electrifiedFxDistortionScaleX, cg.electrifiedFxDistortionScaleY, cg.electrifiedFxDistortionMagnitude);
    }

    // ===== 008d7050: RB_TransportedFX(viewInfo) =====
    internal static CompositeFxConstants ComputeTransportedConstants(
        LuiCodCgame cg, int atlasColumns = 1, int atlasRows = 1)
    {
        float fade = ComputeCompositeFade(cg.transportedFxDuration, cg.transportedFxStartMSec, cg.transportedFxCurrentTime);
        return BuildCompositeConstants(atlasColumns, atlasRows, cg.transportedFxFrameRate, fade,
            cg.transportedFxDistortionScaleX, cg.transportedFxDistortionScaleY, cg.transportedFxDistortionMagnitude);
    }

    static float ComputeCompositeFade(int duration, int startMSec, int currentTime)
    {
        if (duration == 0)
            return 0.0f;
        float raw = 1.0f - (float)((startMSec - currentTime) + duration) / (float)duration;
        if (raw <= 0.0f)
            return 0.0f;
        return raw >= 1.0f ? 1.0f : raw;
    }

    static CompositeFxConstants BuildCompositeConstants(
        int atlasColumns, int atlasRows, float frameRate, float fade,
        float scaleX, float scaleY, float magnitude)
    {
        Vector4 atlas = new(atlasColumns, atlasRows, atlasRows * atlasColumns, frameRate);
        Vector4 fadeVec = new(fade, 0.0f, 0.0f, 0.0f);
        float invScaleY = scaleY <= 0.0f ? 0.0f : 1.0f / scaleY;
        Vector4 distortion = new(scaleX, scaleY, invScaleY, magnitude);
        return new(atlas, fadeVec, distortion);
    }

    // ===== 008d5fc0: RB_PoisonFX(viewInfo) =====
    // Code constant 0x6b: warp (warpX, warpY, 0.5 / (1 - warpX), 0.5 / (1 - warpY)).
    // Code constant 0x6c: double-vision UV offsets (0.5 + dvX, 0.5 + dvY, 0.5 - dvX, 0.5 - dvY).
    internal static PoisonFxConstants ComputePoisonConstants(
        float curAmount, float floatTime, float viewportWidth, float viewportHeight, float blurRadius, Dvars? dvars = null)
    {
        dvars ??= Dvars.Current;
        float pulse = MathF.Max(0.0f, GetDvarFloat(dvars, "r_poisonFX_pulse"u8) - 1.0f);
        float blend = (pulse * -2.0f + 3.0f) * pulse * pulse;
        float invBlend = 1.0f - blend;

        // Retail 0x8d60d5..0x8d619d: warpX = 0.2, warpY = -0.15, frequencies 0.2 / 0.1 / 0x3e725deb / 0x3df25deb,
        // phase offset pi/2 (0x3fc90fdb).
        const float WarpXScale = 0.2f;
        const float WarpYScale = -0.15f;
        float freqYFast = BitConverter.Int32BitsToSingle(0x3e725deb);
        float freqYSlow = BitConverter.Int32BitsToSingle(0x3df25deb);
        float halfPi = BitConverter.Int32BitsToSingle(0x3fc90fdb);

        float wxFast = MathF.Sin(floatTime * 0.2f * MathF.PI * 2.0f) * WarpXScale;
        float wxSlow = MathF.Sin(floatTime * 0.1f * MathF.PI * 2.0f) * WarpXScale;
        float warpX = (wxFast * blend + wxSlow * invBlend) * curAmount;

        float wyFast = MathF.Sin(floatTime * freqYFast * MathF.PI * 2.0f + halfPi) * WarpYScale;
        float wySlow = MathF.Sin(floatTime * freqYSlow * MathF.PI * 2.0f + halfPi) * WarpYScale;
        float warpY = (wyFast * blend + wySlow * invBlend) * curAmount;

        float scaleX = (1.0f / (1.0f - warpX)) * 0.5f;
        float scaleY = (1.0f / (1.0f - warpY)) * 0.5f;
        Vector4 warp = new(warpX, warpY, scaleX, scaleY);

        // Retail 0x8d626b..0x8d63e0: double-vision horizontal & vertical offsets.
        // cos(0.0) = 1.0f, sin(0.0) * 0.0 = 0.0f; oscillators 3.25 (0x40500000) and 3.75 (0x40700000) on even half-cycles,
        // plus cosf(t * (1/12) * 2pi) * 1.25.
        float dvisionX = GetDvarFloat(dvars, "r_poisonFX_dvisionX"u8);
        float oscSlow = (((int)(floatTime * 0.25f)) & 1) == 0
            ? MathF.Sin(floatTime * 0.25f * MathF.PI) * 3.25f
            : 0.0f;
        float oscFast = (((int)(floatTime * 0.5f)) & 1) == 0
            ? MathF.Sin(floatTime * 0.5f * MathF.PI) * 3.75f
            : 0.0f;
        float drift = MathF.Cos(floatTime * BitConverter.Int32BitsToSingle(0x3daaaaab) * MathF.PI * 2.0f) * 1.25f;

        float dvX = viewportWidth > 0.0f
            ? ((drift + invBlend * oscSlow + oscFast * blend + dvisionX) / viewportWidth) * curAmount
            : 0.0f;
        float dvY = 0.0f; // Retail computes ((sinf(0.0f) * 0.0f) / viewportHeight) * curAmount.
        Vector4 doubleVision = new(0.5f + dvX, 0.5f + dvY, 0.5f - dvX, 0.5f - dvY);

        return new(warp, doubleVision, blurRadius);
    }

    // ===== 008d8200: RB_ReviveFX(viewInfo) =====
    // Multiplies colorTempMatrix(edgeColorTemp) by the saturation matrix (0.25/0.5/0.25 luma weights), scales each
    // column by edgeScale * edgeContrast, and packs offset + (1 - contrast) * 0.5 into .w of consts 0x6b..0x6d.
    internal static ReviveFxConstants ComputeReviveConstants(in ReviveFxState revive)
    {
        Matrix4x4 tempMat = ColorTempMatrix(revive.EdgeColorTemp);
        float sat = revive.EdgeSaturation;
        float rw = (1.0f - sat) * 0.25f;
        float gw = (1.0f - sat) * 0.5f;
        Matrix4x4 satMat = new(
            rw + sat, rw, rw, 0.0f,
            gw, gw + sat, gw, 0.0f,
            rw, rw, rw + sat, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f);
        Matrix4x4 m = tempMat * satMat;

        float sR = revive.EdgeScale.X * revive.EdgeContrast.X;
        float sG = revive.EdgeScale.Y * revive.EdgeContrast.Y;
        float sB = revive.EdgeScale.Z * revive.EdgeContrast.Z;

        Vector4 c6b = new(sR * m.M11, sR * m.M21, sR * m.M31, (1.0f - revive.EdgeContrast.X) * 0.5f + revive.EdgeOffset.X);
        Vector4 c6c = new(sG * m.M12, sG * m.M22, sG * m.M32, (1.0f - revive.EdgeContrast.Y) * 0.5f + revive.EdgeOffset.Y);
        Vector4 c6d = new(sB * m.M13, sB * m.M23, sB * m.M33, (1.0f - revive.EdgeContrast.Z) * 0.5f + revive.EdgeOffset.Z);
        Vector4 c6e = new(revive.EdgeMaskAdjust, revive.EdgeAmount, 0.0f, 0.0f);
        return new(c6b, c6c, c6d, c6e);
    }

    // Evaluates RB_FindActivePostFX and computes shader constants for the active Zombies overlay(s).
    internal static FrameState Evaluate(
        LuiCodCgame cg,
        T6ClientVisionSets.RefdefVision vision,
        float floatTime,
        float viewportWidth,
        float viewportHeight,
        int flameAtlasColumns = 1,
        int flameAtlasRows = 1,
        int electrifiedAtlasColumns = 1,
        int electrifiedAtlasRows = 1,
        int transportedAtlasColumns = 1,
        int transportedAtlasRows = 1,
        float waterSheetingBlurRadius = 0.0f,
        bool usingDepthOfField = false,
        bool usingGenericFilter = false,
        Dvars? dvars = null,
        T6DepthOfField? depthOfField = null,
        float nearClip = 4.0f,
        float farClip = 10000.0f)
    {
        dvars ??= Dvars.Current;
        ReviveFxState revive = ResolveReviveFx(vision, dvars);
        float poisonAmount = ResolvePoisonFx(cg.poisonFxAmount, floatTime, out float poisonBlur, dvars);
        float effectiveBlur = poisonAmount > 0.0f ? poisonBlur : cg.refdefBlurRadius;
        bool dofActive = usingDepthOfField || (depthOfField is { IsActive: true });

        AdditionalPostFxFlags flags = FindActivePostFx(
            cg, revive, poisonAmount, waterSheetingBlurRadius, dofActive, usingGenericFilter, effectiveBlur, dvars);
        AdditionalPostFxFlags primary = flags & (
            AdditionalPostFxFlags.Anaglyph | AdditionalPostFxFlags.Flame | AdditionalPostFxFlags.Revive |
            AdditionalPostFxFlags.Electrified | AdditionalPostFxFlags.Transported | AdditionalPostFxFlags.WaterSheeting |
            AdditionalPostFxFlags.Poison | AdditionalPostFxFlags.DepthOfField);

        CompositeFxConstants? flame = (flags & AdditionalPostFxFlags.Flame) != 0
            ? ComputeFlameConstants(cg, flameAtlasColumns, flameAtlasRows, dvars) : null;
        CompositeFxConstants? electrified = (flags & AdditionalPostFxFlags.Electrified) != 0
            ? ComputeElectrifiedConstants(cg, electrifiedAtlasColumns, electrifiedAtlasRows) : null;
        CompositeFxConstants? transported = (flags & AdditionalPostFxFlags.Transported) != 0
            ? ComputeTransportedConstants(cg, transportedAtlasColumns, transportedAtlasRows) : null;
        PoisonFxConstants? poison = (flags & AdditionalPostFxFlags.Poison) != 0
            ? ComputePoisonConstants(poisonAmount, floatTime, viewportWidth, viewportHeight, poisonBlur, dvars) : null;
        ReviveFxConstants? reviveConstants = (flags & AdditionalPostFxFlags.Revive) != 0
            ? ComputeReviveConstants(revive) : null;
        DepthOfFieldConstants? dofConstants = (flags & AdditionalPostFxFlags.DepthOfField) != 0 && depthOfField is { } dof
            ? new DepthOfFieldConstants(
                new(dof.NearStart, dof.NearEnd, dof.FarStart, dof.FarEnd),
                new(dof.NearBlur, dof.FarBlur, MathF.Max(0.1f, nearClip), MathF.Max(nearClip + 1.0f, farClip)))
            : null;

        return new(flags, primary, poisonAmount, poisonBlur, revive, flame, electrified, transported, poison, reviveConstants, dofConstants);
    }

    // ===== 006f8d00: colorTempToXYZ(colorTemp, XYZ) =====
    // Kang et al. (2002) Planckian locus approximation clamped to [1667K, 25000K], returning (x/y, 1, (1-x-y)/y, 1).
    internal static Vector4 ColorTempToXyz(float colorTemp)
    {
        double t = colorTemp;
        if (t < 1667.0) t = 1667.0;
        else if (t > 25000.0) t = 25000.0;

        double t2 = t * t;
        double t3 = t2 * t;
        double x = t >= 4000.0
            ? (BitConverter.Int64BitsToDouble(0x4140134ef3333333L) / t2 -
               BitConverter.Int64BitsToDouble(0x41e68b584e800000L) / t3) +
              BitConverter.Int64BitsToDouble(0x406bd44f765fd8adL) / t +
              BitConverter.Int64BitsToDouble(0x3fcec5197a24894cL)
            : (BitConverter.Int64BitsToDouble(0x408b6d9096bb98c8L) / t -
               (BitConverter.Int64BitsToDouble(0x41afb974f8000001L) / t3 +
                BitConverter.Int64BitsToDouble(0x410c9bb000000000L) / t2)) +
              BitConverter.Int64BitsToDouble(0x3fc7074a771c970fL);

        double x2 = x * x;
        double x3 = x2 * x;
        double y;
        if (t >= 2222.0)
        {
            if (t >= 4000.0)
                y = (x * BitConverter.Int64BitsToDouble(0x400e02506e01904eL) +
                     (x3 * BitConverter.Int64BitsToDouble(0x4008a770bd017dafL) -
                      x2 * BitConverter.Int64BitsToDouble(0x40177e5915450ba3L))) -
                    BitConverter.Int64BitsToDouble(0x3fd7ae52ae78a3d6L);
            else
                y = (x * BitConverter.Int64BitsToDouble(0x4000bb2045f0a519L) -
                     (x2 * BitConverter.Int64BitsToDouble(0x3ff5fcaa62bf92d3L) +
                      x3 * BitConverter.Int64BitsToDouble(0x3fee8eee44ec991bL))) -
                    BitConverter.Int64BitsToDouble(0x3fc57044cc0cde60L);
        }
        else
        {
            y = (x * BitConverter.Int64BitsToDouble(0x40017c06001f34a4L) -
                 (x3 * BitConverter.Int64BitsToDouble(0x3ff1b3bcfb9e7170L) +
                  x2 * BitConverter.Int64BitsToDouble(0x3ff591dc004676ddL))) -
                BitConverter.Int64BitsToDouble(0x3fc9e195f21a393cL);
        }

        double invY = 1.0 / y;
        return new((float)(invY * x), 1.0f, (float)((1.0 - x - y) * invY), 1.0f);
    }

    // Exact retail matrices from CoDMPServer_s_PC.exe (0x00bc7630..0x00bc772f).
    static readonly Matrix4x4 SrgbToXyz = new(
        0.4124f, 0.2126f, 0.0193f, 0.0f,
        0.3576f, 0.7152f, 0.1192f, 0.0f,
        0.1805f, 0.0722f, 0.9505f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    static readonly Matrix4x4 XyzToSrgb = new(
        3.24071f, -0.969258f, 0.0556352f, 0.0f,
        -1.53726f, 1.87599f, -0.203996f, 0.0f,
        -0.498571f, 0.0415557f, 1.05707f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    static readonly Matrix4x4 BradfordMA = new(
        0.8951f, -0.7502f, 0.0389f, 0.0f,
        0.2664f, 1.7135f, -0.0685f, 0.0f,
        -0.1614f, 0.0367f, 1.0296f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    static readonly Matrix4x4 BradfordMI = new(
        0.986993f, 0.432305f, -0.008529f, 0.0f,
        -0.147054f, 0.51836f, 0.040043f, 0.0f,
        0.159963f, 0.049291f, 0.968487f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    // ===== 006f8eb0: colorTempMatrix(finalMatrix, colorTemp) =====
    // Bradford chromatic adaptation from D65 (6500K) to colorTemp, with 3x3 quantized to nearest 1/1024.
    internal static Matrix4x4 ColorTempMatrix(float colorTemp)
    {
        Vector4 srcXyz = ColorTempToXyz(6500.0f);
        Vector4 dstXyz = ColorTempToXyz(colorTemp);
        Vector4 srcCone = Vector4.Transform(srcXyz, BradfordMA);
        Vector4 dstCone = Vector4.Transform(dstXyz, BradfordMA);

        Matrix4x4 scale = new(
            dstCone.X / srcCone.X, 0.0f, 0.0f, 0.0f,
            0.0f, dstCone.Y / srcCone.Y, 0.0f, 0.0f,
            0.0f, 0.0f, dstCone.Z / srcCone.Z, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f);

        Matrix4x4 adapt = SrgbToXyz * (BradfordMA * scale * BradfordMI) * XyzToSrgb;
        static float Quantize(float v) => MathF.Floor((v + 0.00048828125f) * 1024.0f) * 0.0009765625f;
        adapt.M11 = Quantize(adapt.M11); adapt.M12 = Quantize(adapt.M12); adapt.M13 = Quantize(adapt.M13);
        adapt.M21 = Quantize(adapt.M21); adapt.M22 = Quantize(adapt.M22); adapt.M23 = Quantize(adapt.M23);
        adapt.M31 = Quantize(adapt.M31); adapt.M32 = Quantize(adapt.M32); adapt.M33 = Quantize(adapt.M33);
        return adapt;
    }

    static bool GetDvarBool(Dvars dvars, ReadOnlySpan<byte> name) =>
        dvars.Dvar_FindVar(name) is { } dvar && Dvars.Dvar_GetBool(dvar);

    static float GetDvarFloat(Dvars dvars, ReadOnlySpan<byte> name) =>
        dvars.Dvar_FindVar(name) is { } dvar ? Dvars.Dvar_GetFloat(dvar) : 0.0f;
}

/// <summary>
/// Material parameter collection <see cref="Collection"/> (<c>"T6PostFx"</c>) carrying the active
/// <see cref="T6ClientAdditionalPostFx"/> pass constants for the after-tonemapping post-process blendable
/// (retail <c>RB_AdditionalPostFX</c> 008d3a80 / <c>RB_FindActivePostFX</c> 008d2fb0).
/// </summary>
internal static class T6PostFxParameters
{
    internal const string Collection = "T6PostFx";

    internal const float EffectNone = 0.0f;
    internal const float EffectFlame = 1.0f;
    internal const float EffectElectrified = 2.0f;
    internal const float EffectTransported = 3.0f;
    internal const float EffectPoison = 4.0f;
    internal const float EffectRevive = 5.0f;
    internal const float EffectDepthOfField = 6.0f;

    static readonly Vector4 IdentityR = new(1.0f, 0.0f, 0.0f, 0.0f);
    static readonly Vector4 IdentityG = new(0.0f, 1.0f, 0.0f, 0.0f);
    static readonly Vector4 IdentityB = new(0.0f, 0.0f, 1.0f, 0.0f);
    static readonly Vector4 DefaultAtlas = new(1.0f, 1.0f, 0.0f, 0.0f);

    /// <summary>
    /// GPU-ready constants packed for <see cref="Collection"/>:
    /// <list type="bullet">
    ///   <item><see cref="FilterTap0"/>..<see cref="FilterTap3"/>: retail code constants 0x6b..0x6e (Poison / Revive) or 0x50 / 0x54 / 0x4e / time-alpha (Flame / Electrified / Transported).</item>
    ///   <item><see cref="ColorTempMatrixR"/>..<see cref="ColorTempMatrixB"/>: Revive Bradford color-temp + saturation + scale/contrast/offset rows (identity otherwise).</item>
    ///   <item><see cref="Fade"/>: <c>(fade, alpha, floatTime, 0)</c> where <c>fade</c> is retail 0x54.x (0 = full, 1 = faded out) and <c>alpha = 1 - fade</c>.</item>
    ///   <item><see cref="Distortion"/>: retail 0x4e <c>(scaleX, scaleY, invScaleY, magnitude)</c> for composite passes or Poison warp/blur.</item>
    ///   <item><see cref="Atlas"/>: <c>(uvScaleX, uvScaleY, uvOffsetX, uvOffsetY)</c> for the current sprite-sheet frame.</item>
    /// </list>
    /// </summary>
    internal readonly record struct PublishedConstants(
        AdditionalPostFxFlags ActiveEffect,
        float EffectId,
        Vector4 FilterTap0,
        Vector4 FilterTap1,
        Vector4 FilterTap2,
        Vector4 FilterTap3,
        Vector4 ColorTempMatrixR,
        Vector4 ColorTempMatrixG,
        Vector4 ColorTempMatrixB,
        Vector4 Fade,
        Vector4 Distortion,
        Vector4 Atlas)
    {
        internal static PublishedConstants Empty => new(
            AdditionalPostFxFlags.None, EffectNone,
            Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero,
            IdentityR, IdentityG, IdentityB,
            Vector4.Zero, Vector4.Zero, DefaultAtlas);
    }

    /// <summary>Computes sprite-sheet UV <c>(scaleX, scaleY, offsetX, offsetY)</c> from retail const 0x50
    /// <c>(cols, rows, cols * rows, frameRate)</c> and <paramref name="floatTime"/>.</summary>
    internal static Vector4 ComputeAtlasUv(Vector4 atlasConst, float floatTime)
    {
        int cols = Math.Max(1, (int)MathF.Round(atlasConst.X));
        int rows = Math.Max(1, (int)MathF.Round(atlasConst.Y));
        int total = cols * rows;
        float uvScaleX = 1.0f / cols;
        float uvScaleY = 1.0f / rows;
        if (total <= 1 || atlasConst.W <= 0.0f)
            return new(uvScaleX, uvScaleY, 0.0f, 0.0f);
        int rawFrame = (int)MathF.Floor(floatTime * atlasConst.W);
        int frame = ((rawFrame % total) + total) % total;
        int col = frame % cols;
        int row = frame / cols;
        return new(uvScaleX, uvScaleY, col * uvScaleX, row * uvScaleY);
    }

    /// <summary>Builds the <c>T6PostFx</c> parameter block from a <see cref="T6ClientAdditionalPostFx.FrameState"/>.</summary>
    internal static PublishedConstants Build(in T6ClientAdditionalPostFx.FrameState state, float floatTime)
    {
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.Flame) != 0 && state.Flame is { } flame)
            return BuildComposite(AdditionalPostFxFlags.Flame, EffectFlame, flame, floatTime);
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.Electrified) != 0 && state.Electrified is { } electrified)
            return BuildComposite(AdditionalPostFxFlags.Electrified, EffectElectrified, electrified, floatTime);
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.Transported) != 0 && state.Transported is { } transported)
            return BuildComposite(AdditionalPostFxFlags.Transported, EffectTransported, transported, floatTime);
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.Poison) != 0 && state.Poison is { } poison)
        {
            float alpha = Math.Clamp(state.ResolvedPoisonAmount, 0.0f, 1.0f);
            float fade = 1.0f - alpha;
            return new(
                AdditionalPostFxFlags.Poison, EffectPoison,
                poison.Warp,
                poison.DoubleVision,
                new(poison.BlurRadius, alpha, floatTime, 0.0f),
                Vector4.Zero,
                IdentityR, IdentityG, IdentityB,
                new(fade, alpha, floatTime, 0.0f),
                new(poison.Warp.X, poison.Warp.Y, poison.BlurRadius, alpha),
                DefaultAtlas);
        }
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.Revive) != 0 && state.Revive is { } revive)
        {
            float alpha = Math.Clamp(revive.EdgeParams.Y, 0.0f, 1.0f);
            float fade = 1.0f - alpha;
            return new(
                AdditionalPostFxFlags.Revive, EffectRevive,
                revive.ColorMatrixR,
                revive.ColorMatrixG,
                revive.ColorMatrixB,
                revive.EdgeParams,
                revive.ColorMatrixR,
                revive.ColorMatrixG,
                revive.ColorMatrixB,
                new(fade, alpha, floatTime, 0.0f),
                Vector4.Zero,
                DefaultAtlas);
        }
        if ((state.PrimaryOverlay & AdditionalPostFxFlags.DepthOfField) != 0 && state.DepthOfField is { } dof)
        {
            return new(
                AdditionalPostFxFlags.DepthOfField, EffectDepthOfField,
                dof.Distances,
                dof.BlurAndClip,
                Vector4.Zero,
                Vector4.Zero,
                IdentityR, IdentityG, IdentityB,
                new(0.0f, 1.0f, floatTime, 0.0f),
                Vector4.Zero,
                DefaultAtlas);
        }
        return PublishedConstants.Empty;
    }

    static PublishedConstants BuildComposite(
        AdditionalPostFxFlags effect, float effectId, in T6ClientAdditionalPostFx.CompositeFxConstants c, float floatTime)
    {
        float fade = Math.Clamp(c.Fade.X, 0.0f, 1.0f);
        float alpha = 1.0f - fade;
        return new(
            effect, effectId,
            c.Atlas,
            c.Fade,
            c.Distortion,
            new(floatTime, alpha, 0.0f, 0.0f),
            IdentityR, IdentityG, IdentityB,
            new(fade, alpha, floatTime, 0.0f),
            c.Distortion,
            ComputeAtlasUv(c.Atlas, floatTime));
    }

    internal static void Publish(in PublishedConstants constants)
    {
        var collection = Engine.MaterialParameterCollections.GetInstance(Collection);
        collection.SetScalarParameterValue("activeEffect", constants.EffectId);
        collection.SetVectorParameterValue("filterTap0", constants.FilterTap0);
        collection.SetVectorParameterValue("filterTap1", constants.FilterTap1);
        collection.SetVectorParameterValue("filterTap2", constants.FilterTap2);
        collection.SetVectorParameterValue("filterTap3", constants.FilterTap3);
        collection.SetVectorParameterValue("colorTempMatrixR", constants.ColorTempMatrixR);
        collection.SetVectorParameterValue("colorTempMatrixG", constants.ColorTempMatrixG);
        collection.SetVectorParameterValue("colorTempMatrixB", constants.ColorTempMatrixB);
        collection.SetVectorParameterValue("fade", constants.Fade);
        collection.SetVectorParameterValue("distortion", constants.Distortion);
        collection.SetVectorParameterValue("atlas", constants.Atlas);
    }

    internal static void Clear() => Engine.MaterialParameterCollections.GetInstance(Collection).ClearParameterValues();
}

/// <summary>
/// Live after-tonemapping post-process blendable pass for the 5 Zombies additional post-FX overlays
/// (<c>RB_FlameFX</c> 008d6ac0, <c>RB_ElectrifiedFX</c> 008d6de0, <c>RB_TransportedFX</c> 008d7050,
/// <c>RB_PoisonFX</c> 008d5fc0, <c>RB_ReviveFX</c> 008d8200). Mounts a single unbound
/// <see cref="PostProcessVolume"/> carrying a <see cref="BlendableLocation.SceneColorAfterTonemapping"/> material
/// backed by the <c>T6PostFx</c> material parameter collection; the volume is enabled ONLY when
/// <see cref="T6ClientAdditionalPostFx.FindActivePostFx"/> selects an active overlay and disabled when <c>None</c>.
/// </summary>
internal sealed class T6AdditionalPostFxPass : IDisposable
{
    /// <summary>Chained after-tonemapping priority (runs after the replacing tonemapper / display transform).</summary>
    internal const int BlendablePriority = 100;

    readonly WorldMaterial material;
    readonly PostProcessVolume volume;
    readonly Action<string>? log;
    bool publishedAny;
    bool disposed;

    /// <summary>The active overlay selected by <c>RB_FindActivePostFX</c> (008d2fb0) on the latest frame.</summary>
    internal AdditionalPostFxFlags ActiveEffect { get; private set; }
    /// <summary>Whether the unbound after-tonemapping <see cref="PostProcessVolume"/> is currently enabled.</summary>
    internal bool BlendableEnabled { get; private set; }
    /// <summary>Latest published fade scalar (<c>consts[0x54].x</c> for Flame/Electrified/Transported,
    /// <c>1 - curAmount</c> for Poison, <c>1 - edgeAmount</c> for Revive, <c>0</c> when inactive).</summary>
    internal float LastPublishedFade { get; private set; }
    /// <summary>Full retail evaluation from the latest frame.</summary>
    internal T6ClientAdditionalPostFx.FrameState LatestState { get; private set; }
    /// <summary>Latest constants packed for the <c>T6PostFx</c> parameter collection.</summary>
    internal T6PostFxParameters.PublishedConstants LatestPublished { get; private set; } = T6PostFxParameters.PublishedConstants.Empty;
    /// <summary>Total frames evaluated.</summary>
    internal long Frames { get; private set; }
    /// <summary>Frames on which an additional post-FX pass was active and enabled.</summary>
    internal long ActiveFrames { get; private set; }

    internal static WorldMaterialDescription MaterialDescription() => new()
    {
        Name = "t6/additional_post_fx",
        Domain = MaterialDomain.PostProcess,
        BlendableLocation = BlendableLocation.SceneColorAfterTonemapping,
        BlendablePriority = BlendablePriority,
        PixelEntry = "T6AdditionalPostFx",
        Hlsl = AdditionalPostFxHlsl,
        Parameters =
        [
            WorldMaterialParameter.CollectionScalar("activeEffect", T6PostFxParameters.Collection, T6PostFxParameters.EffectNone),
            WorldMaterialParameter.CollectionVector("filterTap0", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("filterTap1", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("filterTap2", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("filterTap3", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("colorTempMatrixR", T6PostFxParameters.Collection, new(1, 0, 0, 0)),
            WorldMaterialParameter.CollectionVector("colorTempMatrixG", T6PostFxParameters.Collection, new(0, 1, 0, 0)),
            WorldMaterialParameter.CollectionVector("colorTempMatrixB", T6PostFxParameters.Collection, new(0, 0, 1, 0)),
            WorldMaterialParameter.CollectionVector("fade", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("distortion", T6PostFxParameters.Collection),
            WorldMaterialParameter.CollectionVector("atlas", T6PostFxParameters.Collection, new(1, 1, 0, 0)),
        ],
    };

    internal static PostProcessVolumeDescription VolumeDescription(WorldMaterial material, bool enabled)
    {
        var settings = new PostProcessSettings();
        settings.Blendables.Add(new WeightedBlendable(material));
        return new PostProcessVolumeDescription
        {
            Settings = settings,
            Unbound = true,
            BlendWeight = 1.0f,
            Enabled = enabled,
        };
    }

    internal T6AdditionalPostFxPass(World world, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        this.log = log;
        material = world.CreateMaterial(MaterialDescription());
        try { volume = world.AddPostProcessVolume(VolumeDescription(material, enabled: false)); }
        catch { material.Dispose(); throw; }
    }

    /// <summary>
    /// Evaluates <see cref="T6ClientAdditionalPostFx.Evaluate"/>, updates the <c>T6PostFx</c> material parameter
    /// collection, and enables or disables the unbound after-tonemapping volume accordingly.
    /// </summary>
    internal T6ClientAdditionalPostFx.FrameState Frame(
        LuiCodCgame cg,
        T6ClientVisionSets.RefdefVision vision,
        float floatTime,
        float viewportWidth = 1280.0f,
        float viewportHeight = 720.0f,
        Dvars? dvars = null,
        int flameAtlasColumns = 1,
        int flameAtlasRows = 1,
        int electrifiedAtlasColumns = 1,
        int electrifiedAtlasRows = 1,
        int transportedAtlasColumns = 1,
        int transportedAtlasRows = 1,
        T6DepthOfField? depthOfField = null,
        float nearClip = 4.0f,
        float farClip = 10000.0f)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var state = T6ClientAdditionalPostFx.Evaluate(
            cg, vision, floatTime, viewportWidth, viewportHeight,
            flameAtlasColumns, flameAtlasRows,
            electrifiedAtlasColumns, electrifiedAtlasRows,
            transportedAtlasColumns, transportedAtlasRows,
            dvars: dvars,
            depthOfField: depthOfField,
            nearClip: nearClip,
            farClip: farClip);
        PublishState(state, floatTime);
        return state;
    }

    internal void PublishState(in T6ClientAdditionalPostFx.FrameState state, float floatTime)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var published = T6PostFxParameters.Build(state, floatTime);
        bool shouldEnable = published.ActiveEffect != AdditionalPostFxFlags.None;
        AdditionalPostFxFlags previousEffect = ActiveEffect;

        if (shouldEnable || publishedAny)
        {
            T6PostFxParameters.Publish(published);
            publishedAny = shouldEnable;
        }

        if (shouldEnable != BlendableEnabled)
        {
            volume.Update(VolumeDescription(material, shouldEnable));
            BlendableEnabled = shouldEnable;
        }

        LatestState = state;
        LatestPublished = published;
        ActiveEffect = published.ActiveEffect;
        LastPublishedFade = published.Fade.X;
        Frames++;
        if (shouldEnable) ActiveFrames++;

        if (log is not null && ActiveEffect != previousEffect)
            log($"T6 additional post-FX: {previousEffect} -> {ActiveEffect} (enabled={BlendableEnabled}, fade={LastPublishedFade:F3})");
    }

    public void Dispose()
    {
        if (disposed) return;
        volume.Dispose();
        material.Dispose();
        if (publishedAny)
        {
            T6PostFxParameters.Clear();
            publishedAny = false;
        }
        BlendableEnabled = false;
        ActiveEffect = AdditionalPostFxFlags.None;
        LastPublishedFade = 0.0f;
        disposed = true;
    }

    internal const string AdditionalPostFxHlsl = """
        void T6AdditionalPostFx(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            float2 uv = input.ScreenUV;
            float3 color = FerriteSceneColor(uv);
            int effect = (int)(activeEffect + 0.5f);

            if (effect == 1)
            {
                // RB_FlameFX (008d6ac0): heat-haze UV distortion + fire-edge scorch driven by consts 0x4e / 0x54.
                float alpha = saturate(fade.y);
                float t = fade.z;
                float2 centered = uv - 0.5f;
                float edge = saturate(length(centered * float2(1.45f, 1.35f)) - 0.18f);
                float waveA = sin(uv.y * (18.0f + distortion.y * 8.0f) - t * 9.0f + atlas.z * 6.2831853f);
                float waveB = cos(uv.x * (14.0f + distortion.x * 8.0f) - t * 6.5f + atlas.w * 6.2831853f);
                float mag = (distortion.w > 0.0f ? distortion.w : 0.015f) * alpha * (0.35f + 0.65f * edge);
                float2 warpedUv = saturate(uv + float2(waveA, waveB) * mag);
                float3 baseColor = FerriteSceneColor(warpedUv);
                float flicker = 0.85f + 0.15f * sin(t * 23.0f + uv.x * 11.0f);
                float3 flameTint = float3(1.0f, 0.32f, 0.04f) * flicker;
                color = lerp(baseColor, saturate(baseColor * float3(1.15f, 0.72f, 0.45f) + flameTint * (0.45f + 0.55f * edge)), alpha * (0.25f + 0.65f * edge));
            }
            else if (effect == 2)
            {
                // RB_ElectrifiedFX (008d6de0): high-frequency arc jitter + cyan-blue edge discharge.
                float alpha = saturate(fade.y);
                float t = fade.z;
                float2 centered = uv - 0.5f;
                float edge = saturate(length(centered * float2(1.4f, 1.35f)) - 0.2f);
                float arc = sin(uv.y * 55.0f + t * 47.0f + atlas.z * 12.5663706f) * cos(uv.x * 31.0f - t * 37.0f);
                float mag = (distortion.w > 0.0f ? distortion.w : 0.012f) * alpha;
                float2 warpedUv = saturate(uv + float2(arc, -arc * 0.5f) * mag);
                float3 baseColor = FerriteSceneColor(warpedUv);
                float spark = saturate(abs(arc) * 1.4f) * edge;
                float3 elecTint = float3(0.28f, 0.72f, 1.0f);
                color = lerp(baseColor, saturate(baseColor * float3(0.82f, 0.94f, 1.15f) + elecTint * (0.35f + 0.65f * spark)), alpha * (0.25f + 0.65f * edge));
            }
            else if (effect == 3)
            {
                // RB_TransportedFX (008d7050): radial warp ripple + teleport edge flash.
                float alpha = saturate(fade.y);
                float t = fade.z;
                float2 centered = uv - 0.5f;
                float dist = length(centered);
                float2 dir = dist > 1e-4f ? (centered / dist) : float2(0.0f, 0.0f);
                float mag = (distortion.w > 0.0f ? distortion.w : 0.025f) * alpha;
                float ripple = sin(dist * 24.0f - t * 14.0f + atlas.z * 6.2831853f);
                float2 warpedUv = saturate(uv + dir * (ripple * mag * (0.4f + dist)));
                float3 baseColor = FerriteSceneColor(warpedUv);
                float3 warpTint = float3(0.68f, 0.52f, 1.0f);
                color = lerp(baseColor, saturate(baseColor + warpTint * (0.3f + 0.7f * saturate(dist * 1.6f))), alpha * 0.6f);
            }
            else if (effect == 4)
            {
                // RB_PoisonFX (008d5fc0): const 0x6b warp + const 0x6c double-vision dual tap.
                float alpha = saturate(fade.y);
                float2 centered = uv - 0.5f;
                float2 warpScale = max(filterTap0.zw * 2.0f, float2(0.25f, 0.25f));
                float2 warpedUv = saturate(centered * warpScale + 0.5f + filterTap0.xy * (0.12f * (1.0f - dot(centered, centered))));
                float2 dvOffsetA = filterTap1.xy - 0.5f;
                float2 dvOffsetB = filterTap1.zw - 0.5f;
                float3 tapA = FerriteSceneColor(saturate(warpedUv + dvOffsetA));
                float3 tapB = FerriteSceneColor(saturate(warpedUv + dvOffsetB));
                float3 dvColor = 0.5f * (tapA + tapB);
                float edge = saturate(length(centered * 1.5f) - 0.15f);
                float3 poisonTint = float3(0.55f, 0.92f, 0.38f);
                color = lerp(dvColor, dvColor * poisonTint, alpha * (0.18f + 0.35f * edge));
            }
            else if (effect == 5)
            {
                // RB_ReviveFX (008d8200): edge mask (const 0x6e) blending into color-temp + saturation + scale/contrast/offset matrix (consts 0x6b..0x6d).
                float2 centered = uv - 0.5f;
                float edgeDist = length(centered * 2.0f);
                float edgeMask = saturate(edgeDist + filterTap3.x) * saturate(filterTap3.y);
                float4 c4 = float4(color, 1.0f);
                float3 graded = saturate(float3(
                    dot(c4, colorTempMatrixR),
                    dot(c4, colorTempMatrixG),
                    dot(c4, colorTempMatrixB)));
                color = lerp(color, graded, edgeMask);
            }
            else if (effect == 6)
            {
                // Killcam Depth of Field (refdef.dof): linearize FerriteSceneDepth and apply a CoC-weighted disc blur.
                if (FerriteHasSceneDepth())
                {
                    float rawDepth = FerriteSceneDepth(uv);
                    float zNear = max(filterTap1.z, 0.1f);
                    float zFar = max(filterTap1.w, zNear + 1.0f);
                    float linearDepth = (zNear * zFar) / max(zFar - rawDepth * (zFar - zNear), 1e-4f);

                    float nearStart = filterTap0.x;
                    float nearEnd = filterTap0.y;
                    float farStart = filterTap0.z;
                    float farEnd = filterTap0.w;
                    float nearBlur = filterTap1.x;
                    float farBlur = filterTap1.y;

                    float nearCoc = (nearBlur > 0.0f && nearEnd > nearStart)
                        ? saturate((nearEnd - linearDepth) / max(nearEnd - nearStart, 1e-3f)) * nearBlur
                        : 0.0f;
                    float farCoc = (farBlur > 0.0f && farEnd > farStart)
                        ? saturate((linearDepth - farStart) / max(farEnd - farStart, 1e-3f)) * farBlur
                        : 0.0f;
                    float blurPixels = max(nearCoc, farCoc);

                    if (blurPixels > 0.05f)
                    {
                        float2 stepUv = float2(blurPixels / 640.0f, blurPixels / 480.0f);
                        float2 diagUv = stepUv * 0.70710678f;
                        float3 accum = color;
                        accum += FerriteSceneColor(saturate(uv + float2( stepUv.x,  0.0f)));
                        accum += FerriteSceneColor(saturate(uv + float2(-stepUv.x,  0.0f)));
                        accum += FerriteSceneColor(saturate(uv + float2( 0.0f,  stepUv.y)));
                        accum += FerriteSceneColor(saturate(uv + float2( 0.0f, -stepUv.y)));
                        accum += FerriteSceneColor(saturate(uv + float2( diagUv.x,  diagUv.y)));
                        accum += FerriteSceneColor(saturate(uv + float2(-diagUv.x,  diagUv.y)));
                        accum += FerriteSceneColor(saturate(uv + float2( diagUv.x, -diagUv.y)));
                        accum += FerriteSceneColor(saturate(uv + float2(-diagUv.x, -diagUv.y)));
                        color = accum * (1.0f / 9.0f);
                    }
                }
            }

            output.EmissiveColor = color;
            output.Opacity = 1.0f;
        }
        """;
}

// Client-script builtins for Zombies fullscreen post-FX overlays that live alongside T6ClientZombiesBuiltins.
internal static class T6ClientAdditionalPostFxBuiltins
{
    internal static void Register()
    {
        // ===== reference 00491f00 (canonical 007ce510, client table {2, 2}): setelectrified(localClientNum, seconds) =====
        // CScr_GetLocalClientNum, then seconds = Scr_GetFloat(1, 1); below 0 is Scr_ParamError(1, 1, "Time must be positive");
        // then CG_SetElectrified(lcn, cvttss2si(seconds * 1000.0f)).
        GscNatives.Register(0x007ce510, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x00491f00);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            float seconds = (float)GscVm.Scr_GetFloat(instance, 1);
            if (0.0f > seconds)
                GscVm.Scr_ParamError(instance, 1, "Time must be positive");
            (world.Engine.cgArray ?? throw new GscTrapException(0x00491f00, "setelectrified has no cgame owner."))
                .CG_SetElectrified(0, T6PmoveMath.Cvttss2si(seconds * 1000.0f));
        }));

        // ===== reference 00485ec0 (canonical 007c4d50): <entity> startpoisoning() =====
        GscNatives.Register(0x007c4d50, (GscBuiltinMethod)((instance, _) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x00485ec0);
            (world.Engine.cgArray ?? throw new GscTrapException(0x00485ec0, "startpoisoning has no cgame owner.")).poisoned = 1;
        }));

        // ===== reference 00485ed0 (canonical 007c4d60): <entity> stoppoisoning() =====
        GscNatives.Register(0x007c4d60, (GscBuiltinMethod)((instance, _) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x00485ed0);
            (world.Engine.cgArray ?? throw new GscTrapException(0x00485ed0, "stoppoisoning has no cgame owner.")).poisoned = 0;
        }));

        // ===== reference 00485ee0 (canonical 007c4d70): <entity> ispoisoned() =====
        GscNatives.Register(0x007c4d70, (GscBuiltinMethod)((instance, _) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x00485ee0);
            int value = (world.Engine.cgArray ?? throw new GscTrapException(0x00485ee0, "ispoisoned has no cgame owner.")).poisoned;
            GscVm.Scr_AddInt(instance, value);
        }));
    }
}
