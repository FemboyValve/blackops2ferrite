using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The per-view sky / HDR code constants as the material parameter collection "T6View" (T6ExecutionPlan.md G-B2b,
// T6GraphicsPortPlan.md M2 / G1 / G10). R_SetupRenderScene (t6zm source_part106.cpp 1282-1290, t6mp 0072dbc0) sets
// them on the view's GfxCmdBufInput every rendered frame; every material that declares them as collection parameters
// (the sky, T6.Content.T6SkyShader.Parameters) reads the values the retail renderer would set for this frame.
// Parameter names are the retail shader constant names:
//   hdrControl0        consts 0x7b  R_SetHDRControlConstants t6zm 00890870 / t6mp 0072b8d0
//   colorMatrixR/G/B   consts 0x22..0x24  R_SetSkyColorMatrix t6zm 00890750 / t6mp 0072b7e0
//   skyColorMultiplier consts 0xca  R_SetSkyDynamicIntensity t6zm 00891e70 / t6mp 0072cd60 (SKY_COLOR_MULTIPLIER)
//   skyTransition      consts 0x3b  R_SetSkyConstants t6zm 008903d0 (inlined in t6mp at 0072e2a9) (SKY_TRANSITION)
//   heroLightingR/G/B  consts 0x97..0x99  R_SetHeroLighting t6zm 00890540 / t6mp 0072b5a0 (HERO_LIGHTING_R/G/B; the
//                      character cloth program, T6.Content.T6LprobeShader.ClothHlsl). Its consts 0x9a
//                      (charPrimaryLightScale: viewInfo diffuse / specular scale, 1, 1) is read by no program this port
//                      transcribes, so it is not a parameter.
//   inverseViewMatrixRow0..2  rows 0..2 (xyz) of consts 218 CONST_SRC_CODE_INVERSE_TRANSPOSE_VIEW_MATRIX (PerSceneConsts
//                      cb0[40..42], the block the shaders name inverseViewMatrix; the eye cornea's vertex program,
//                      T6.Content.T6LitModelShader.CorneaHlsl). R_GetCodeMatrix (t6zm 0076fdc0 / server 008e0a20) derives it as
//                      transpose(inverse(view matrix)); the view matrix is R_SetupViewMatrix (t6zm 0050ea60) of the view's
//                      origin and axis (R_SetupRenderSceneViewParms 0072e940 -> 0072db80: viewParms axis = the refdef axis,
//                      the same AnglesToAxis axis as forwardZ). For that rotation: row i = (-axis[3 + i], axis[6 + i], axis[i]).
// Retail values: Tests/LaneHOracle/view_collection_oracle.py runs the unchanged t6mp routines (unicorn); the
// client-view-collection HudSuite asserts their bits.
//
// world->skyDynIntensity (GfxWorld +0x164, GfxSkyDynamicIntensity {angle0, angle1, factor0, factor1}) is NOT an input:
// in both t6mp and t6zm the four r_sky_intensity_* dvar globals are referenced only by their registration
// (R_RegisterDvars, t6mp 0071c773..0071c85a) and by R_SetSkyDynamicIntensity, and their names only by the
// registration push, so nothing copies the world's values into them; the constant is the dvars' (defaults 90 / 90 /
// 1 / 1 -> 1).
// PORT-OMITTED: R_SetSkyDynamicIntensity's r_sky_intensity_showDebugDisplay text (t6mp 0072ce7d..0072d3af, three
// R_AddCmdDrawTextInternal lines in consoleFont): a developer overlay with no effect on the constant.
// ============================================================================

/// <summary>The T6View collection's parameter values for one rendered view (retail GfxCmdBufInput code constants).</summary>
internal readonly record struct T6ViewCodeConstants(Vector4 HdrControl0, Vector4 ColorMatrixR, Vector4 ColorMatrixG,
    Vector4 ColorMatrixB, Vector4 SkyColorMultiplier, Vector4 SkyTransition, Vector4 HeroLightingR, Vector4 HeroLightingG,
    Vector4 HeroLightingB)
{
    /// <summary>Rows 0..2 of the inverse transpose view matrix (<see cref="T6ViewParameters.InverseViewMatrixRows"/>); the
    /// defaults are the view at angles (0, 0, 0), as the cornea material's collection defaults.</summary>
    internal Vector4 InverseViewMatrixRow0 { get; init; } = new(0, 0, 1, 0);
    internal Vector4 InverseViewMatrixRow1 { get; init; } = new(-1, 0, 0, 0);
    internal Vector4 InverseViewMatrixRow2 { get; init; } = new(0, 1, 0, 0);
}

internal static class T6ViewParameters
{
    internal const string Collection = "T6View";

    internal static void Publish(in T6ViewCodeConstants constants, bool publishHdrControl = true)
    {
        var collection = Engine.MaterialParameterCollections.GetInstance(Collection);
        if (publishHdrControl) collection.SetVectorParameterValue("hdrControl0", constants.HdrControl0);
        collection.SetVectorParameterValue("colorMatrixR", constants.ColorMatrixR);
        collection.SetVectorParameterValue("colorMatrixG", constants.ColorMatrixG);
        collection.SetVectorParameterValue("colorMatrixB", constants.ColorMatrixB);
        collection.SetVectorParameterValue("skyColorMultiplier", constants.SkyColorMultiplier);
        collection.SetVectorParameterValue("skyTransition", constants.SkyTransition);
        collection.SetVectorParameterValue("heroLightingR", constants.HeroLightingR);
        collection.SetVectorParameterValue("heroLightingG", constants.HeroLightingG);
        collection.SetVectorParameterValue("heroLightingB", constants.HeroLightingB);
        collection.SetVectorParameterValue("inverseViewMatrixRow0", constants.InverseViewMatrixRow0);
        collection.SetVectorParameterValue("inverseViewMatrixRow1", constants.InverseViewMatrixRow1);
        collection.SetVectorParameterValue("inverseViewMatrixRow2", constants.InverseViewMatrixRow2);
    }

    // ===== t6zm 0076fdc0 R_GetCodeMatrix (index 218) of 0050ea60 R_SetupViewMatrix =====
    /// <summary>
    /// consts 218 (CONST_SRC_CODE_INVERSE_TRANSPOSE_VIEW_MATRIX) rows 0..2, the lanes the cornea's vertex program reads (xyz;
    /// dp3 with cb0[40..42]). R_SetupViewMatrix builds the (row-vector) view matrix from the view axis (forward, left, up =
    /// AnglesToAxis axis[0..2], [3..5], [6..8]): column 0 = -left, column 1 = up, column 2 = forward, last column
    /// (0, 0, 0, 1), translation in row 3. Its inverse's upper 3x3 is the transpose of the rotation (the axis is
    /// orthonormal), so the transpose of the inverse has the rotation itself as its upper 3x3: row i = (view[i][0],
    /// view[i][1], view[i][2]) = (-axis[3 + i], axis[6 + i], axis[i]). Lane w (the inverse's translation, never read by the
    /// program: only xyz are dotted) is not published (0). PORT-DIVERGENCE (bits): retail inverts the 4x4 with XMMatrixInverse
    /// (006fbef0), whose rounding differs from the exact transpose by a few ulps of the axis; the program normalizes the result.
    /// </summary>
    internal static (Vector4 Row0, Vector4 Row1, Vector4 Row2) InverseViewMatrixRows(ReadOnlySpan<float> axis) =>
        (new(-axis[3], axis[6], axis[0], 0), new(-axis[4], axis[7], axis[1], 0), new(-axis[5], axis[8], axis[2], 0));

    // ===== t6zm 00890870 / t6mp 0072b8d0: R_SetHDRControlConstants (the hdrControl0 half) =====
    /// <summary>consts 0x7b = (exposureRemap, 0, 1 / exposureRemap, 1 / exposureRemap): postFxInfo->exposureRemap as
    /// R_SetExposure left it (<see cref="T6FxViewExposure.Sample.ExposureRemap"/>), the reciprocal a float divss.</summary>
    internal static Vector4 HdrControl0(float exposureRemap)
    {
        float inverse = 1.0f / exposureRemap;
        return new(exposureRemap, 0, inverse, inverse);
    }

    // ===== t6zm 00891e70 / t6mp 0072cd60: R_SetSkyDynamicIntensity =====
    /// <summary>
    /// consts 0xca (all four lanes): the view's forward z (viewParms.axis[0].z) between the cosines of the elevations
    /// angle0 / angle1, squared and clamped, lerps factor0 -> factor1. A degenerate span (|cos1 - cos0| at most 1e-4)
    /// gives factor0. Cosines are the CRT's __libm_sse2_cosf (t6mp 00a74613, <see cref="SpawnLibm.cosf"/>).
    /// </summary>
    internal static float SkyDynamicIntensity(float forwardZ, float angle0, float angle1, float factor0, float factor1)
    {
        float cos0 = SpawnLibm.cosf((90.0f - angle0) * 0.0174532924f);                 // 0072cdbf..0072cdd8 (c210e0, c2a258)
        float cos1 = SpawnLibm.cosf((90.0f - angle1) * 0.0174532924f);                 // 0072cde3..0072cdf9
        float span = cos1 - cos0;
        float interp;
        if (!(MathF.Abs(span) > 9.99999975e-05f)) interp = 0.0f;                       // 0072ce13 andps, comiss c2a54c; jbe
        else
        {
            float t = (forwardZ - cos0) / span;
            if (0.0f > t) t = 0.0f;                                                    // 0072ce34 (NaN passes through)
            else if (t > 1.0f) t = 1.0f;                                               // 0072ce42
            interp = t * t;
        }
        return (1.0f - interp) * factor0 + interp * factor1;                           // 0072ce59..0072ce72
    }

    // ===== t6zm 008903d0: R_SetSkyConstants (t6mp inlined at 0072e2a9) =====
    /// <summary>consts 0x3b = (r_skyTransition, (float)r_shaderDebugA, (float)r_shaderDebugB, r_shaderDebugC).</summary>
    internal static Vector4 SkyConstants(float skyTransition, int shaderDebugA, int shaderDebugB, float shaderDebugC) =>
        new(skyTransition, shaderDebugA, shaderDebugB, shaderDebugC);

    // ===== t6zm 00890750 / t6mp 0072b7e0: R_SetSkyColorMatrix =====
    /// <summary>consts 0x22..0x24: rows 0..2 of MatrixTranspose44(colorTempMatrix(r_skyColorTemp)).</summary>
    internal static (Vector4 R, Vector4 G, Vector4 B) SkyColorMatrix(float colorTemp)
    {
        var m = ColorTempMatrix(colorTemp);
        return (new(m[0], m[4], m[8], m[12]), new(m[1], m[5], m[9], m[13]), new(m[2], m[6], m[10], m[14]));
    }

    // ===== t6zm 00890540 / t6mp 0072b5a0: R_SetHeroLighting (the 0x97..0x99 half) =====
    /// <summary>
    /// consts 0x97..0x99: the columns 0..2 of colorTempMatrix(r_heroLightColorTemp's constant 6500) * I * diag(scale),
    /// lane 3 zero, with <paramref name="scale"/> r_heroLightScale (t6mp reads it through Dvar_GetVec3 004c44a0, so a
    /// missing dvar is (0, 0, 0); t6zm tests the pointer, same result). The two products are MatrixMultiply44 with
    /// row 3 (0, 0, 0, 1) (t6mp 0072b649, 0072b712).
    /// </summary>
    internal static (Vector4 R, Vector4 G, Vector4 B) HeroLighting(Vector3 scale)
    {
        float[] identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
        float[] diagonal = [scale.X, 0, 0, 0, 0, scale.Y, 0, 0, 0, 0, scale.Z, 0, 0, 0, 0, 1];
        var m = MatrixMultiply44(MatrixMultiply44(ColorTempMatrix(ReferenceColorTemp), identity), diagonal);
        return (new(m[0], m[4], m[8], 0), new(m[1], m[5], m[9], 0), new(m[2], m[6], m[10], 0));
    }

    // t6mp 00d63240 bradfordMA, 00d63280 bradfordMI, 00d63200 sRGBtoXYZ, 00d632c0 XYZtosRGB (row-major 4x4).
    static readonly float[] BradfordMA = Floats(0x3f652546, 0xbf400d1b, 0x3d1f559b, 0, 0x3e886595, 0x3fdb53f8, 0xbd8c49ba, 0,
        0xbe25460b, 0x3d1652bd, 0x3f83c9ef, 0, 0, 0, 0, 0x3f800000);
    static readonly float[] BradfordMI = Floats(0x3f7cab93, 0x3edd5715, 0xbc0bbd38, 0, 0xbe169553, 0x3f04b33e, 0x3d240421, 0,
        0x3e23cd57, 0x3d49e55c, 0x3f77eec4, 0, 0, 0, 0, 0x3f800000);
    static readonly float[] SrgbToXyz = Floats(0x3ed32618, 0x3e59b3d0, 0x3c9e1b09, 0, 0x3eb71759, 0x3f371759, 0x3df41f21, 0,
        0x3e38d4fe, 0x3d93dd98, 0x3f7353f8, 0, 0, 0, 0, 0x3f800000);
    static readonly float[] XyzToSrgb = Floats(0x404f67cb, 0xbf78214b, 0x3d63e1bc, 0, 0xbfc4c4f0, 0x3ff02071, 0xbe50e454, 0,
        0xbeff44b3, 0x3d2a364f, 0x3f874e12, 0, 0, 0, 0, 0x3f800000);
    /// <summary>t6mp 00c34784: the reference colour temperature (r_heroLightColorTemp's constant), 6500.</summary>
    const float ReferenceColorTemp = 6500.0f;

    static float[] Floats(params uint[] bits) => Array.ConvertAll(bits, BitConverter.UInt32BitsToSingle);

    // ===== t6zm 006f8eb0 / t6mp 006b11a0: colorTempMatrix =====
    /// <summary>
    /// The Bradford chromatic adaptation from the reference white (6500 K) to <paramref name="colorTemp"/>, in sRGB:
    /// sRGBtoXYZ * (MA * D * MI) * XYZtosRGB with D the cone-response ratios, the 3x3 part rounded to 1/1024
    /// (floor((v + 2^-11) * 1024) / 1024, retail's inlined SSE floor). Row-major 4x4.
    /// </summary>
    internal static float[] ColorTempMatrix(float colorTemp)
    {
        Vector4 source = ColorTempToXyz(ReferenceColorTemp), target = ColorTempToXyz(colorTemp);
        Span<float> sourceCone = stackalloc float[4], targetCone = stackalloc float[4];
        for (int i = 0; i < 4; ++i)
        {
            // 006b11cc..006b121c: (y*MA1 + x*MA0) + (w*MA3 + z*MA2); 006b1229..006b1280: (w*MA3 + z*MA2) + (x*MA0 + y*MA1).
            sourceCone[i] = (source.Y * BradfordMA[4 + i] + source.X * BradfordMA[i]) +
                (source.W * BradfordMA[12 + i] + source.Z * BradfordMA[8 + i]);
            targetCone[i] = (target.W * BradfordMA[12 + i] + target.Z * BradfordMA[8 + i]) +
                (target.X * BradfordMA[i] + target.Y * BradfordMA[4 + i]);
        }
        var scale = new float[16];
        scale[0] = targetCone[0] / sourceCone[0];
        scale[5] = targetCone[1] / sourceCone[1];
        scale[10] = targetCone[2] / sourceCone[2];
        scale[15] = 1.0f;                                                              // row 00c82570 = (0,0,0,1)
        var m = MatrixMultiply44(SrgbToXyz, MatrixMultiply44(MatrixMultiply44(BradfordMA, scale), BradfordMI));
        m = MatrixMultiply44(m, XyzToSrgb);
        for (int row = 0; row < 3; ++row)
            for (int column = 0; column < 3; ++column)
                m[row * 4 + column] = MathF.Floor((m[row * 4 + column] + 0.00048828125f) * 1024.0f) * 0.0009765625f;
        return m;
    }

    // ===== t6zm 006f6b60 / t6mp 006b8250: MatrixMultiply44 =====
    /// <summary>left * right, row-major; each row (w*R3 + y*R1) + (z*R2 + x*R0), retail's SSE grouping.</summary>
    internal static float[] MatrixMultiply44(float[] left, float[] right)
    {
        var result = new float[16];
        for (int row = 0; row < 4; ++row)
        {
            float x = left[row * 4], y = left[row * 4 + 1], z = left[row * 4 + 2], w = left[row * 4 + 3];
            for (int i = 0; i < 4; ++i)
                result[row * 4 + i] = (w * right[12 + i] + y * right[4 + i]) + (z * right[8 + i] + x * right[i]);
        }
        return result;
    }

    // ===== t6zm 006f8d00 / t6mp 008c7120: colorTempToXYZ =====
    /// <summary>The CIE xy of the Planckian locus at <paramref name="colorTemp"/> (clamped to 1667..25000 K, cubic
    /// fits in double precision) as XYZ with Y = 1, w = 1.</summary>
    internal static Vector4 ColorTempToXyz(float colorTemp)
    {
        double t = colorTemp;
        if (1667.0 > t) t = 1667.0;                                                    // 008c7120 (bfcc88)
        else if (t > 25000.0) t = 25000.0;                                             // 008c713c (c15230)
        double t2 = t * t, t3 = t2 * t;
        double x = 4000.0 > t                                                          // 008c714e (c1dfd8)
            ? D(0x408b6d9096bb98c8) / t - (D(0x41afb974f8000001) / t3 + D(0x410c9bb000000000) / t2) + D(0x3fc7074a771c970f)
            : D(0x4140134ef3333333) / t2 - D(0x41e68b584e800000) / t3 + D(0x406bd44f765fd8ad) / t + D(0x3fcec5197a24894c);
        double x2 = x * x, x3 = x2 * x;
        double y;
        if (2222.0 > t)                                                                // 008c71da (bf7cf8)
            y = x * D(0x40017c06001f34a4) - (x3 * D(0x3ff1b3bcfb9e7170) + x2 * D(0x3ff591dc004676dd)) - D(0x3fc9e195f21a393c);
        else if (4000.0 > t)
            y = x * D(0x4000bb2045f0a519) - (x2 * D(0x3ff5fcaa62bf92d3) + x3 * D(0x3fee8eee44ec991b)) - D(0x3fc57044cc0cde60);
        else
            y = x * D(0x400e02506e01904e) + (x3 * D(0x4008a770bd017daf) - x2 * D(0x40177e5915450ba3)) - D(0x3fd7ae52ae78a3d6);
        double s = 1.0 / y;
        return new((float)(s * x), 1.0f, (float)((1.0 - x - y) * s), 1.0f);         // 008c7282..008c72c4 (cvtpd2ps)
    }

    static double D(ulong bits) => BitConverter.UInt64BitsToDouble(bits);
}

/// <summary>
/// The gameplay client's T6View publisher: one per allocated cgame world, run per rendered frame from the view owner's
/// CalcCamera after the exposure and fog owners (R_SetupRenderScene order: R_SetHDRControlConstants with this frame's
/// exposureRemap, R_SetHeroLighting, R_SetSkyColorMatrix, R_SetSkyDynamicIntensity, R_SetSkyConstants). Its inputs are the client dvars
/// and the frame's refdef view axis (AnglesToAxis of the camera's refdef view angles, as T6ClientFxViewInputs).
/// </summary>
internal sealed class T6ClientViewCollection
{
    readonly T6LiveSession session;
    readonly LuiCodCgame cg;
    readonly DvarInputs inputs = new();
    internal T6ViewCodeConstants Latest { get; private set; }
    /// <summary>Whether <see cref="Latest"/> is a rendered frame's constants.</summary>
    internal bool HasLatest { get; private set; }

    /// <summary>The dvars R_SetSkyColorMatrix / R_SetSkyDynamicIntensity / R_SetSkyConstants read (Dvar_GetFloat /
    /// Dvar_GetInt semantics: a missing dvar reads 0), and the colour matrix cached by r_skyColorTemp's bits
    /// (colorTempMatrix is a pure function of it).</summary>
    internal sealed class DvarInputs
    {
        readonly T6DvarHandle skyColorTemp = new("r_skyColorTemp"), skyTransition = new("r_skyTransition"),
            shaderDebugA = new("r_shaderDebugA"), shaderDebugB = new("r_shaderDebugB"), shaderDebugC = new("r_shaderDebugC"),
            angle0 = new("r_sky_intensity_angle0"), angle1 = new("r_sky_intensity_angle1"),
            factor0 = new("r_sky_intensity_factor0"), factor1 = new("r_sky_intensity_factor1"),
            heroLightScale = new("r_heroLightScale");
        uint matrixColorTempBits;
        (Vector4 R, Vector4 G, Vector4 B)? matrix;
        (uint X, uint Y, uint Z) heroScaleBits;
        (Vector4 R, Vector4 G, Vector4 B)? hero;

        /// <summary>The frame's constants for a view whose forward (viewParms.axis[0]) has z <paramref name="forwardZ"/>;
        /// hdrControl0 from <paramref name="exposureRemap"/>, or <paramref name="previousHdrControl0"/> without one.</summary>
        internal T6ViewCodeConstants Read(Dvars? dvars, float forwardZ, float? exposureRemap, Vector4 previousHdrControl0)
        {
            float colorTemp = skyColorTemp.GetFloat(dvars);
            uint bits = BitConverter.SingleToUInt32Bits(colorTemp);
            if (matrix is null || bits != matrixColorTempBits)
            {
                matrix = T6ViewParameters.SkyColorMatrix(colorTemp);
                matrixColorTempBits = bits;
            }
            float intensity = T6ViewParameters.SkyDynamicIntensity(forwardZ, angle0.GetFloat(dvars), angle1.GetFloat(dvars),
                factor0.GetFloat(dvars), factor1.GetFloat(dvars));
            var transition = T6ViewParameters.SkyConstants(skyTransition.GetFloat(dvars), shaderDebugA.GetInt(dvars),
                shaderDebugB.GetInt(dvars), shaderDebugC.GetFloat(dvars));
            var (scaleX, scaleY, scaleZ) = Dvars.Dvar_GetVec3(heroLightScale.Resolve(dvars));
            var scaleBits = (BitConverter.SingleToUInt32Bits(scaleX), BitConverter.SingleToUInt32Bits(scaleY),
                BitConverter.SingleToUInt32Bits(scaleZ));
            if (hero is null || scaleBits != heroScaleBits)
            {
                hero = T6ViewParameters.HeroLighting(new(scaleX, scaleY, scaleZ));
                heroScaleBits = scaleBits;
            }
            var (r, g, b) = matrix.Value;
            var (heroR, heroG, heroB) = hero.Value;
            var hdr = exposureRemap is { } remap ? T6ViewParameters.HdrControl0(remap) : previousHdrControl0;
            return new(hdr, r, g, b, new(intensity, intensity, intensity, intensity), transition, heroR, heroG, heroB);
        }
    }

    T6ClientViewCollection(T6LiveSession session, LuiCodCgame cg) { this.session = session; this.cg = cg; }

    internal static T6ClientViewCollection Capture(T6LiveSession session)
    {
        var cg = session.Client.ClientEngine.cgArray ?? throw new InvalidOperationException("View collection has no allocated cgame owner.");
        return new(session, cg);
    }

    /// <summary>viewParms.axis[0].z of a rendered view: AnglesToAxis of the refdef view angles the camera carries
    /// (T6CgViewDriver.FrameView; the FX camera's axis, T6ClientFxViewInputs).</summary>
    internal static float ForwardZ(in MinimalViewInfo camera)
    {
        Span<float> axis = stackalloc float[9];
        ViewAxis(camera, axis);
        return axis[2];
    }

    /// <summary>viewParms.axis of a rendered view (forward, left, up): AnglesToAxis of the camera's refdef view angles.</summary>
    internal static void ViewAxis(in MinimalViewInfo camera, Span<float> axis) =>
        GscBuiltinsCommon.AnglesToAxis([camera.Rotation.Pitch, camera.Rotation.Yaw, camera.Rotation.Roll], axis);

    /// <summary>One rendered frame: <paramref name="camera"/> is the final view, <paramref name="exposure"/> the
    /// frame's R_SetExposure sample (null before the exposure owner's first initialized frame: hdrControl0 then keeps
    /// the collection's value).</summary>
    internal void Frame(in MinimalViewInfo camera, T6FxViewExposure.Sample? exposure)
    {
        Span<float> axis = stackalloc float[9];
        ViewAxis(camera, axis);
        float forwardZ = axis[2];
        var rows = T6ViewParameters.InverseViewMatrixRows(axis);
        using (session.Client.Enter())
        {
            if (!ReferenceEquals(cg, session.Client.ClientEngine.cgArray))
                throw new InvalidOperationException("View collection cannot render a retired cgame world.");
            Latest = inputs.Read(session.Client.ClientDvars, forwardZ, exposure?.ExposureRemap, Latest.HdrControl0) with
            {
                InverseViewMatrixRow0 = rows.Row0, InverseViewMatrixRow1 = rows.Row1, InverseViewMatrixRow2 = rows.Row2,
            };
        }
        HasLatest = true;
        T6ViewParameters.Publish(Latest, publishHdrControl: exposure is not null);
    }
}
