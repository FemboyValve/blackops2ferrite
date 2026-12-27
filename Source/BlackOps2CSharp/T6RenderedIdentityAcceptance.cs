using Ferrite.Managed;
using System.Reflection;
using System.Security.Cryptography;

namespace T6.Game;

// Opt-in real production callback controls. No fabricated Engine binding or world.
internal static class T6RenderedIdentityAcceptance
{
    static readonly bool enabled = Environment.GetEnvironmentVariable("T6_RENDERED_IDENTITY_ACCEPTANCE") == "1";
    static readonly string captureSession = Environment.GetEnvironmentVariable("FERRITE_SHUTDOWN_SESSION_ID") ?? "unavailable";
    internal readonly record struct Before(ulong Token, ulong World, long Session, bool NativePositive);
    static void Emit(Action<string> log, string text)
    { try { log(text); } catch { /* Diagnostic output failure cannot change retirement. */ } }
    static int NativeStatus(CSkeletalMeshComponent component, ulong token, out SkeletalComponentDiagnosticIdentity identity)
    {
        object host = typeof(CSkeletalMeshComponent).GetField("host", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(component)!;
        MethodInfo method = host.GetType().GetMethod("DiagnosticComponentIdentityStatus", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMethodException("Authentic native status ingress not installed.");
        object?[] arguments = [token, default(SkeletalComponentDiagnosticIdentity)];
        // Only a returned raw native status qualifies. Reflection/SDK/thread/world
        // exceptions are diagnostic failures, never substituted for native rejection.
        int status = (int)method.Invoke(host, arguments)!;
        identity = (SkeletalComponentDiagnosticIdentity)arguments[1]!;
        return status;
    }
    internal static Before BeforeRelease(CSkeletalMeshComponent component, string lifecycle, Action<string> log)
    {
        if (!enabled) return default;
        try
        {
            if (!component.TryGetDiagnosticIdentity(out var identity) || !identity.NativeOwnerContextAuthenticated ||
                identity.IssuedComponentToken == 0 || identity.WorldGeneration == 0)
                throw new InvalidOperationException("Actual client/component positive unavailable.");
            int status = NativeStatus(component, identity.IssuedComponentToken, out var actual);
            if (status != 0 || actual != identity) throw new InvalidOperationException("Actual native positive returned " + status);
            Emit(log, FormattableString.Invariant($"bot-identity-control schema=1 captureSession={captureSession} lifecycle={lifecycle} case=live_before_native returnedNativeStatus={status} issuedComponentToken={identity.IssuedComponentToken} worldGeneration={identity.WorldGeneration} engineSession={identity.EngineSession} result=pass runtimeQualification=external"));
            return new(identity.IssuedComponentToken, identity.WorldGeneration, identity.EngineSession, true);
        }
        catch (Exception error) { try { Emit(log, $"bot-identity-control schema=1 captureSession={captureSession} lifecycle={lifecycle} case=live_before_native result=unqualified error={error.GetType().Name}"); } catch { } return default; }
    }
    internal static void AfterRelease(CSkeletalMeshComponent component, Before before, string lifecycle, Action<string> log)
    {
        if (!enabled || !before.NativePositive) return;
        try
        {
            bool sdkRejected = !component.TryGetDiagnosticIdentity(out _);
            // Uses the original issued token after the real production Dispose.
            // No mutation of Handle or forged component/owner is involved.
            int status = NativeStatus(component, before.Token, out var actual);
            bool passed = sdkRejected && status == 4 && actual.NativeOwnerContextAuthenticated && actual.WorldGeneration == before.World && actual.EngineSession == before.Session; // managed_runtime_abi.h INVALID_HANDLE
            Emit(log, FormattableString.Invariant($"bot-identity-control schema=1 captureSession={captureSession} lifecycle={lifecycle} case=released_native issuedComponentToken={before.Token} worldGeneration={before.World} engineSession={before.Session} returnedNativeStatus={status} sdkRejected={sdkRejected} result={(passed ? "pass" : "unqualified")} runtimeQualification=external"));
        }
        catch (Exception error) { try { Emit(log, $"bot-identity-control schema=1 captureSession={captureSession} lifecycle={lifecycle} case=released_native result=unqualified error={error.GetType().Name}"); } catch { } }
    }
}

internal sealed class T6RenderedIdentityPacketArchive
{
    readonly bool enabled = Environment.GetEnvironmentVariable("T6_RENDERED_IDENTITY_ACCEPTANCE") == "1";
    readonly string? directory = Environment.GetEnvironmentVariable("T6_RENDERED_IDENTITY_PACKET_ARCHIVE");
    static readonly object archiveGate = new();
    static int files;
    static long bytes;
    static bool failed;
    public void Archive(byte[] data, string expectedHash, string captureSession, int ordinal,
        int recipient, int sequence, int serverTime, Action<string> log)
    {
        if (!enabled) return;
        try { lock (archiveGate) ArchiveLocked(data, expectedHash, captureSession, ordinal, recipient, sequence, serverTime, log); }
        catch (Exception error)
        {
            // Admission/output faults never change the already returned transport.
            try { log($"bot-packet-archive schema=1 captureSession={captureSession} archive=unqualified error={error.GetType().Name}"); } catch { }
        }
    }
    void ArchiveLocked(byte[] data, string expectedHash, string captureSession, int ordinal,
        int recipient, int sequence, int serverTime, Action<string> log)
    {
        if (failed) return;
        try
        {
            if (files == 32 || data.Length > 1048576 || bytes + data.Length > 33554432)
                throw new InvalidOperationException("Explicit archive quota exhausted.");
            if (!Guid.TryParseExact(captureSession, "N", out var session) && !Guid.TryParseExact(captureSession, "D", out session))
                throw new InvalidOperationException("Authentic canonical capture session missing.");
            if (directory is null || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
                throw new InvalidOperationException("Precreated absolute archive directory required.");
            string filename = FormattableString.Invariant($"{session:N}-{ordinal}-{recipient}-{sequence}-{serverTime}.packet");
            string path = Path.Combine(directory, filename);
            // This very array was passed to the existing completed void SendSnapshot.
            // Never write into it, reconstruct it, replace it or retry its transport.
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough)) { file.Write(data); file.Flush(flushToDisk: true); }
            byte[] archived = File.ReadAllBytes(path);
            string actualHash = Convert.ToHexString(SHA256.HashData(archived)).ToLowerInvariant();
            string afterHash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (archived.Length != data.Length || actualHash != expectedHash || afterHash != expectedHash)
                throw new InvalidDataException("Archive/payload changed during observation.");
            ++files; bytes += data.Length;
            log(FormattableString.Invariant($"bot-packet-archive schema=1 captureSession={captureSession} ordinal={ordinal} recipient={recipient} snapshotSequence={sequence} snapshotServerTime={serverTime} file={filename} payloadSha256={actualHash} payloadBytes={data.Length} outcome=send_snapshot_returned archive=verified networkDelivery=unproven"));
        }
        catch (Exception error)
        {
            failed = true;
            try { log($"bot-packet-archive schema=1 captureSession={captureSession} archive=unqualified error={error.GetType().Name}"); } catch { }
        }
    }
}
