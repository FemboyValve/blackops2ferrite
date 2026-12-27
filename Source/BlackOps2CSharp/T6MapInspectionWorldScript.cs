using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

/// <summary>
/// Lightweight non-gameplay <see cref="WorldScript"/> for <c>BlackOps2Inspection</c> that owns a
/// <see cref="World"/> purely to publish <see cref="T6WorldOriginalProgramsHost"/> and
/// <see cref="T6ViewPostProcess"/> when <see cref="T6WorldProgramsConfig.IsOriginal"/> is active.
/// Keeps <c>gameplayStarted = false</c> with zero T6 server, GSC, CSC, or character spawns.
/// </summary>
[FeClass(SchematicType = true, Schematicable = true, Category = "BlackOps2")]
public class T6MapInspectionWorldScript : WorldScript
{
    InspectionWorldProgramsOwner? owner_;
    double elapsedSeconds_;

    protected override void OnStart()
    {
        elapsedSeconds_ = 0.0;
        if (!T6WorldProgramsConfig.IsOriginal)
            return;
        owner_ = InspectionWorldProgramsOwner.TryMount(World, Log);
    }

    protected override void OnFrameUpdate(double deltaSeconds)
    {
        if (owner_ is null)
            return;
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0.0)
            elapsedSeconds_ += deltaSeconds;
        owner_.UpdateFrame((float)elapsedSeconds_);
    }

    protected override void OnStop()
    {
        owner_?.Dispose();
        owner_ = null;
    }
}

/// <summary>
/// Lightweight non-gameplay <see cref="GameMode"/> for <c>BlackOps2Inspection.femproj</c> when launched
/// in standalone client mode (without <c>--editor</c>) so the inspection session has a <see cref="World"/>
/// owner for <see cref="T6WorldOriginalProgramsHost"/> and <see cref="T6ViewPostProcess"/> while keeping
/// <c>gameplayStarted = false</c> (zero T6 server, GSC, CSC, or character spawns).
/// </summary>
[FeClass(SchematicType = true, Schematicable = true, Category = "BlackOps2")]
public class T6MapInspectionGameMode : GameMode
{
    InspectionWorldProgramsOwner? owner_;
    double elapsedSeconds_;

    protected override void OnStart()
    {
        elapsedSeconds_ = 0.0;
        if (!T6WorldProgramsConfig.IsOriginal)
            return;
        owner_ = InspectionWorldProgramsOwner.TryMount(World, Log);
    }

    protected override void OnFrameUpdate(double deltaSeconds)
    {
        if (owner_ is null)
            return;
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0.0)
            elapsedSeconds_ += deltaSeconds;
        owner_.UpdateFrame((float)elapsedSeconds_);
    }

    protected override void OnStop()
    {
        owner_?.Dispose();
        owner_ = null;
    }
}

internal sealed class InspectionWorldProgramsOwner : IDisposable
{
    static readonly List<InspectionWorldProgramsOwner> activeOwners_ = [];
    static (T6ClientFog.Settings Settings, T6ClientFog.Constants Constants)? pendingFog_;

    readonly T6WorldOriginalProgramsHost host_;
    readonly T6ViewPostProcess postProcess_;
    bool disposed_;

    InspectionWorldProgramsOwner(T6WorldOriginalProgramsHost host, T6ViewPostProcess postProcess)
    {
        host_ = host;
        postProcess_ = postProcess;
        activeOwners_.Add(this);
        if (pendingFog_ is { } pending)
            UpdateFog(pending.Settings, pending.Constants);
    }

    internal static void PublishCurrentFog(in T6ClientFog.Settings settings, in T6ClientFog.Constants constants)
    {
        pendingFog_ = (settings, constants);
        for (int i = 0; i < activeOwners_.Count; ++i)
            activeOwners_[i].UpdateFog(settings, constants);
    }

    internal static void ClearPendingFog() => pendingFog_ = null;

    internal static InspectionWorldProgramsOwner? TryMount(World world, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(log);

        return T6ContentPlugin.ReadStaticInspectionDatabase((database, gfxWorld, imageSource) =>
        {
            T6ViewPostProcess? postProcess = null;
            T6WorldOriginalProgramsHost? host = null;
            try
            {
                postProcess = new T6ViewPostProcess(world);
                float sunExposure = ReadSunExposure(database.Memory, gfxWorld);
                float linearExposure = MathF.Pow(2f, sunExposure);
                float exposureRemap = MathF.Pow(2f, -(sunExposure + 2f));
                if (!float.IsFinite(exposureRemap) || exposureRemap <= 0f)
                {
                    sunExposure = 0f;
                    linearExposure = 1f;
                    exposureRemap = 0.25f;
                }
                postProcess.Publish(new T6FxViewExposure.Sample(sunExposure, linearExposure, exposureRemap));

                host = T6WorldOriginalProgramsHost.Publish(world, database, gfxWorld, imageSource, log);
                log($"T6 static inspection original world programs mounted (gameplayStarted=false): " +
                    $"bspDraws={host.BspDrawCount}, staticModelDraws={host.StaticModelDrawCount}, uniquePsos={host.UniquePsoCount}.");
                return new InspectionWorldProgramsOwner(host, postProcess);
            }
            catch
            {
                try { host?.Dispose(); }
                finally { postProcess?.Dispose(); }
                throw;
            }
        });
    }

    internal void UpdateFrame(float gameTimeSeconds)
    {
        if (disposed_)
            return;
        host_.UpdateFrame(gameTimeSeconds);
    }

    internal void UpdateFog(in T6ClientFog.Settings settings, in T6ClientFog.Constants constants)
    {
        if (disposed_)
            return;
        host_.UpdateSceneConstants(constants);
        postProcess_.PublishFog(settings);
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;
        activeOwners_.Remove(this);
        try { host_.Dispose(); }
        finally { postProcess_.Dispose(); }
    }

    static float ReadSunExposure(XMemory mem, uint gfxWorld)
    {
        uint sun = gfxWorld + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun;
        float exposure = mem.F32(sun + L.GfxWorldSun.exposure);
        return float.IsFinite(exposure) ? exposure : 0f;
    }
}
