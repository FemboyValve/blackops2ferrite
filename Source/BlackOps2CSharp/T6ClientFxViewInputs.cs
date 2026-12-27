using System.Numerics;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// The live supplier of <see cref="T6ClientFxScene.CaptureViewInputs"/>: the per-view inputs of the FX draw that the
/// source renderer takes from the rendered frame's refdef and view parms.
/// <list type="bullet">
/// <item>The FX camera (FX_SetupCamera 00562e40): refdef.vieworg, refdef.viewaxis (AnglesToAxis of the refdef view
/// angles the engine camera carries), its five frustum planes from tanHalfFovX / tanHalfFovY, and the sixth far plane
/// when the caller's zfar is positive: CG_DrawActiveFrame passes R_GetFarPlaneDist 0088a1c0 (r_zfar, or the cull
/// distance R_SetCullDist set from configstring 7 when r_zfar is 0), see <see cref="FarPlaneDistance"/>.</item>
/// <item>The frame code constants (R_SetCustomCodeConstants): the world fog owner's constants (R_SetFrameFog), the
/// view exposure's exposureRemap (R_SetHDRControlConstants) and ZNEAR (source_part106.cpp 1330: viewParms.zNear *
/// 0.984375, depthHackNearClip * 0.015625, 0, tan(fov_x * pi / 360)); the scene view's depthHackNearClip is its
/// projection's m[3][2], which R_SetViewParmsForScene (gfx_d3d_r_scene.cpp 2636) sets to the same zNear (refdef.zNear,
/// or R_GetDefaultNearClip when it is not positive, at least 1).</item>
/// <item>The scene depth profile: Ferrite's world pass renders forward depth (cleared to 1, LessEqual), so the
/// publisher mirrors the source's reversed-depth compares; <see cref="T6FxFloatZProducer"/> converts Ferrite's
/// <see cref="WorldViewTextureReference.SceneLinearDepth"/> into retail's FLOATZ encoding (<c>zNear.x / linearDepth</c>)
/// during <see cref="WorldViewPhase.AfterOpaque"/> so zfeather definitions are admitted on live views. The light-grid
/// colour of a lit element is not a view input: FX_SpawnEffect samples it once per effect at spawn
/// (T6FxRuntime.AverageLightingAtPoint).</item>
/// </list>
/// The source-to-render matrix is identity: FX positions, the camera and the lights cross into Ferrite in source units
/// and axes, as every other presentation of this client does.
/// Scene radiance contract (Docs/T6SceneRadianceContract.md, docs/scene_color_encoding.md): the view stores retail's
/// sqrt(radiance * exposureRemap) (T6ViewPostProcess: E1 pre-exposure = exposureRemap, Gamma2). The authored FX programs
/// already write that stored value (their vertex colours carry the exposure from FX_ApplyLightingFrac 00549260, their
/// vertex fog is sqrt(saturate(fogColor * hdrControl0.x))), and the engine does not convert indexed / external scene
/// programs, so they are encoded exactly once and blend on stored values with retail's blend state. The frame's
/// constants are rebuilt every rendered frame from that frame's two owners (<see cref="Build"/>): the world fog
/// owner's R_SetFrameFog constants (T6ClientViewWorldFog.Latest, published by WalkingCharacter.CalcCamera before the
/// FX frame) and the view's R_SetExposure sample (the one T6ViewPostProcess published); nothing is cached across
/// frames (T6FxSceneMaterials caches the pipeline only; the constant bytes are captured once per source pass per frame,
/// memoised on the frame's <see cref="T6FxViewConstants"/> instance, which dies with the frame).
/// </summary>
internal sealed class T6ClientFxViewInputs
{
    readonly T6CgView cg;
    readonly T6ClientViewWorldFog fog;
    readonly Dvars dvars;
    readonly LuiCodEngine engine;

    internal T6ClientFxViewInputs(T6CgView cg, T6ClientViewWorldFog fog, Dvars clientDvars, LuiCodEngine clientEngine)
    { this.cg = cg; this.fog = fog; dvars = clientDvars; engine = clientEngine; }

    /// <summary>R_GetFarPlaneDist (0088a1c0): Dvar_GetFloat(r_zfar), or dpvsGlob.cullDist when that is 0. The cull
    /// distance is R_SetCullDist(atof(CG_ConfigString(7))) (CG_ParseServerInfo / CG_ConfigStringModified), which
    /// stores 0 for a non-positive value.</summary>
    internal float FarPlaneDistance()
    {
        float zfar = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("r_zfar"u8));
        if (zfar != 0.0f) return zfar;
        float cull = (float)T6.Content.LuiCod.CRuntime.Atof(engine.gameState.Get(7));
        return 0.0f >= cull ? 0.0f : cull;
    }

    internal T6ClientFxScene.ViewInputs Capture(MinimalViewInfo camera, T6FxViewExposure.Sample exposure)
    {
        if (!fog.HasLatest) throw new NotSupportedException("T6 FX requires the frame's world fog constants (R_SetFrameFog) before the first rendered scene.");
        return Build(camera, exposure, fog.Latest, cg.TanHalfFovX, cg.TanHalfFovY, cg.FovX,
            T6.Content.Lui.Lui.R_GetDefaultNearClip(dvars), FarPlaneDistance());
    }

    /// <summary>
    /// One rendered frame's FX view inputs from that frame's owners: <paramref name="fog"/> is R_SetFrameFog's
    /// constants (T6ClientViewWorldFog.Latest), <paramref name="exposure"/> R_SetExposure's sample (hdrControl0 from
    /// its exposureRemap, R_SetHDRControlConstants 00890870; FX_ApplyLightingFrac's refdef.linearExposure),
    /// <paramref name="defaultNearClip"/> R_GetDefaultNearClip and <paramref name="zfar"/> R_GetFarPlaneDist.
    /// </summary>
    internal static T6ClientFxScene.ViewInputs Build(MinimalViewInfo camera, T6FxViewExposure.Sample exposure,
        in T6ClientFog.Constants fog, float tanHalfFovX, float tanHalfFovY, float fovX, float defaultNearClip, float zfar,
        WorldViewTexture? floatZ = null, bool authenticatedSourceDepth = false)
    {
        // FX_SetupCamera: the refdef's origin and view axis. The engine camera's rotation is the refdef's view angles
        // (T6CgViewDriver.FrameView), and the FX camera axis is AnglesToAxis of them (CG_CalcViewValues' viewaxis).
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([camera.Rotation.Pitch, camera.Rotation.Yaw, camera.Rotation.Roll], axis);
        Vector3 forward = new(axis[0], axis[1], axis[2]), left = new(axis[3], axis[4], axis[5]), up = new(axis[6], axis[7], axis[8]);
        var fxCamera = new T6FxGeometry.Camera(camera.Location, forward, left, up);
        var planes = FrustumPlanes(camera.Location, forward, left, up, tanHalfFovX, tanHalfFovY, zfar);
        // R_SetViewParmsForScene's zNear: refdef.zNear when positive, else R_GetDefaultNearClip; never below 1.
        float zNear = defaultNearClip;
        if (!(1 - zNear <= 0)) zNear = 1;
        float tanHalfFov = MathF.Tan(fovX * 3.1415927f * 0.0027777778f);
        var constants = T6ClientFxScene.SourceConstants(Matrix4x4.Identity, fog, exposure.ExposureRemap,
            new Vector4(zNear * 0.984375f, zNear * 0.015625f, 0, tanHalfFov));
        return new(constants, fxCamera, planes, exposure.LinearExposure,
            AuthenticatedSourceDepth: authenticatedSourceDepth && floatZ is not null, FloatZ: floatZ)
        { DepthProfile = T6FxSceneMaterials.DepthProfile.Forward };
    }

    /// <summary>FX_SetupCamera's frustum (00562e40): the forward plane, the two side planes from tanHalfFovX, the two
    /// vertical planes from tanHalfFovY, each as (normal, normal . origin); with a positive zfar a sixth far plane
    /// (-forward, -(forward . origin) - zfar). The cull tests read "normal . p - d &lt;= -size" (T6FxLight.Culled,
    /// T6FxCloud.Culled).</summary>
    internal static Vector4[] FrustumPlanes(Vector3 origin, Vector3 forward, Vector3 left, Vector3 up,
        float tanHalfFovX, float tanHalfFovY, float zfar)
    {
        float fx = 1 / MathF.Sqrt(tanHalfFovX * tanHalfFovX + 1), sx = fx * tanHalfFovX;
        float fy = 1 / MathF.Sqrt(tanHalfFovY * tanHalfFovY + 1), sy = fy * tanHalfFovY;
        var normals = new Vector3[zfar > 0 ? 6 : 5];
        normals[0] = forward;
        normals[1] = forward * sx + left * fx;
        normals[2] = left * -fx + forward * sx;
        normals[3] = up * fy + forward * sy;
        normals[4] = up * -fy + forward * sy;
        var planes = new Vector4[normals.Length];
        for (int i = 0; i < 5; ++i)
            planes[i] = new(normals[i], normals[i].Y * origin.Y + normals[i].X * origin.X + origin.Z * normals[i].Z);
        if (zfar > 0) planes[5] = new(-forward, -planes[0].W - zfar);
        return planes;
    }
}
