using System.Numerics;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

// One source refdef exposure owner per allocated cgame world. The renderer's
// frame callback, not simulation/FX event time, advances adaptation.
// Frame is R_RenderScene's exposure step for one rendered view: R_UpdateExposureValue
// (t6zm 0088db60 / t6mp 00728ca0) over R_CheckExposureVolumes (0088da80 / 00728bc0),
// then R_SetExposure (0088dca0 / 00728de0). The sample it returns is the one the
// view publishes: T6ViewPostProcess (the view's PostProcessSettings, G-B2a) and the
// FX view constants (T6ClientFxScene via LatestSample) read the same value.
internal sealed class T6ClientViewExposure : IDisposable
{
    internal readonly record struct Inputs(bool Tweak, float OverrideValue, bool HasValue, float CurrentRawValue);
    readonly T6FxViewExposure exposure;
    readonly Func<Inputs> readInputs;
    readonly Action<float> writeInternal;
    readonly Func<bool> playerTeleported;
    readonly IDisposable binding;
    T6FxViewExposure.Sample? sample;
    bool disposed;
    internal bool IsInitialized { get; private set; }
    internal long InitializationEpoch { get; private set; }
    internal long RenderInvocations { get; private set; }
    internal T6FxViewExposure.Sample LatestSample => sample ??
        throw new InvalidOperationException("Source exposure has not run for an authenticated render invocation.");

    internal T6ClientViewExposure(T6FxViewExposure exposure, LuiCodModifierVolumesLifecycle lifecycle,
        Func<Inputs> readInputs, Action<float> writeInternal, Func<bool> playerTeleported)
    {
        this.exposure = exposure; this.readInputs = readInputs;
        this.writeInternal = writeInternal; this.playerTeleported = playerTeleported;
        binding = lifecycle.Bind(boundary =>
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            exposure.Initialize(boundary.Origin);
            InitializationEpoch = boundary.Epoch; IsInitialized = true; sample = null;
        });
    }

    internal static T6ClientViewExposure Capture(T6LiveSession session)
    {
        var zone = session.Database.Zone(session.Map) ??
            throw new InvalidDataException($"Source exposure map zone is not retained: {session.Map}");
        var captured = T6FxViewExposure.Capture(session.Database.Memory, T6WorldSky.GfxWorldOf(zone));
        var cg = session.Client.ClientEngine.cgArray ?? throw new InvalidOperationException("Source exposure has no allocated cgame owner.");
        void CheckWorld()
        {
            if (!ReferenceEquals(cg, session.Client.ClientEngine.cgArray))
                throw new InvalidOperationException("Source exposure cannot render a retired cgame world.");
        }
        // Resolved once per registry (T6DvarHandle) rather than by name every frame.
        var exposureValue = new T6DvarHandle("r_exposureValue");
        var exposureTweak = new T6DvarHandle("r_exposureTweak");
        Inputs Read()
        {
            using var scope = session.Client.Enter(); CheckWorld();
            var dvars = session.Client.ClientDvars;
            var value = exposureValue.Resolve(dvars);
            return new(exposureTweak.GetBool(dvars),
                Dvars.Dvar_GetFloat(value), value is not null, value?.Current.Value ?? 0);
        }
        void Write(float value)
        {
            using var scope = session.Client.Enter(); CheckWorld();
            var dvars = session.Client.ClientDvars;
            dvars.Dvar_SetFloatFromSource(exposureValue.Resolve(dvars), value, DvarSetSource.Internal);
        }
        return new(captured, cg.ModifierVolumesLifecycle, Read, Write, () => { CheckWorld(); return cg.playerTeleported; });
    }

    internal T6FxViewExposure.Sample Frame(Vector3 actualFinalSourceOrigin)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var input = readInputs();
        var next = exposure.Update(actualFinalSourceOrigin, playerTeleported(), input.Tweak, input.OverrideValue);
        // Original R_SetExposure compares the dvar union's float directly and
        // calls the real Internal setter only on an untweaked changed value.
        if (!input.Tweak && input.HasValue && input.CurrentRawValue != next.Exposure)
            writeInternal(next.Exposure);
        sample = next; RenderInvocations = checked(RenderInvocations + 1);
        return next;
    }

    public void Dispose()
    {
        if (disposed) return;
        binding.Dispose(); // Keep ownership retryable if release fails.
        disposed = true; sample = null;
    }
}
