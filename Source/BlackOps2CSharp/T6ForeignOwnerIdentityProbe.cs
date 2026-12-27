using System.Numerics;
using System.Reflection;
using Ferrite.Managed;

namespace T6.Game;

// Reflected, explicitly constructed acceptance script; never selected by gameplay.
// The actual Application client must already be bound. This fixture never calls Engine.Bind.
[FeClass(SchematicType = true, Schematicable = true)]
public sealed class T6ForeignOwnerIdentityProbe : GameObject
{
    static ulong firstToken;
    static int starts;
    static bool firstAlive;
    SkeletalMesh? mesh;
    CSkeletalMeshComponent? body;
    int ordinal;

    static int RawStatus(CSkeletalMeshComponent local, ulong token, out uint count)
    {
        object host = typeof(CSkeletalMeshComponent).GetField("host", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(local) ?? throw new InvalidOperationException("Actual component has no host.");
        MethodInfo method = host.GetType().GetMethod("DiagnosticSectionCountStatus", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException("Pinned native-status ingress is missing.");
        object?[] args = [token, 0, (uint)0];
        int status = (int)(method.Invoke(host, args) ?? throw new InvalidOperationException("No native status returned."));
        count = (uint)args[2]!;
        return status;
    }
    void CheckStatus(string name, ulong token, int required)
    {
        int actual = RawStatus(body!, token, out uint count);
        if (actual != required || (required == 0 && count == 0))
            throw new InvalidOperationException($"{name} returned native status {actual}, sections {count}.");
        Log($"foreign-owner-control schema=1 ordinal={ordinal} case={name} token={token} localToken={body!.ComponentId} returnedNativeStatus={actual} sectionCount={count} engineAvailable={Engine.IsAvailable} firstAlive={firstAlive}");
    }
    protected override void OnStart()
    {
        if (Environment.GetEnvironmentVariable("T6_FOREIGN_OWNER_IDENTITY_ACCEPTANCE") != "1" ||
            Environment.GetEnvironmentVariable("T6_RENDERED_IDENTITY_ACCEPTANCE") != "1" || !Engine.IsAvailable)
            throw new InvalidOperationException("Actual Engine client or acceptance admission is absent.");
        string model = Environment.GetEnvironmentVariable("T6_FOREIGN_OWNER_MODEL")
            ?? throw new InvalidOperationException("An actual project skeletal asset is required.");
        ordinal = checked(++starts);
        if (ordinal > 3) throw new InvalidOperationException("Use a fresh native/CLR process for this bounded control.");
        mesh = World.LoadSkeletalMesh(model);
        body = World.AddSkeletalMeshComponent(mesh, Vector3.Zero);
        if (body.ComponentId == 0) throw new InvalidOperationException("Production did not issue a component token.");
        if (ordinal == 1) { firstToken = body.ComponentId; firstAlive = true; }
        bool clientQueryRejected = false;
        try { _ = Engine.WorldGeneration; }
        catch (InvalidOperationException) { clientQueryRejected = true; }
        if (!clientQueryRejected)
            throw new InvalidOperationException("Independent Actor unexpectedly acquired client query scope.");
        if (ordinal == 2)
        {
            if (!firstAlive || firstToken == 0 || firstToken == body.ComponentId)
                throw new InvalidOperationException("First genuine owner must remain alive and have a distinct token.");
        }
        if (ordinal == 3)
        {
            if (firstAlive || firstToken == 0 || firstToken == body.ComponentId)
                throw new InvalidOperationException("Previous owner must be retired and its issued token nonreused.");
        }
    }
    static SkeletalComponentDiagnosticIdentity RawCapability(CSkeletalMeshComponent component, ulong token, int expected)
    {
        object host = typeof(CSkeletalMeshComponent).GetField("host", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component)!;
        var method = host.GetType().GetMethod("DiagnosticComponentIdentityStatus", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException("Actual native capability ingress unavailable.");
        object?[] args = [token, default(SkeletalComponentDiagnosticIdentity)];
        int status = (int)method.Invoke(host, args)!;
        var actual = (SkeletalComponentDiagnosticIdentity)args[1]!;
        if (expected == 1 && token == 0 && status == 1 && actual == default) return actual;
        if (status != expected || !actual.NativeOwnerContextAuthenticated || actual.IssuedComponentToken != token ||
            actual.WorldGeneration == 0 || actual.OwnerGameObject == 0 ||
            (expected == 4 && (actual.ComponentIdentity != 0 || actual.EntityId != 0 || actual.LodInstanceGeneration != 0)))
            throw new InvalidOperationException("Actual native owner capability returned incomplete or wrong status.");
        return actual;
    }
    static bool foreignCapabilityObserved, firstCapabilityReady;
    bool nativeCapabilityObserved, firstCapabilityRechecked;
    protected override void OnUpdate(double seconds)
    {
        if (!nativeCapabilityObserved && (ordinal != 2 || firstCapabilityReady) && body!.TryGetDiagnosticIdentity(out var actual))
        {
            if (!actual.NativeOwnerContextAuthenticated || actual.IssuedComponentToken != body.ComponentId ||
                actual.WorldGeneration == 0 || actual.EntityId == 0 || actual.LodInstanceGeneration == 0)
                throw new InvalidOperationException("Actual component-scoped native capability is incomplete.");
            nativeCapabilityObserved = true;
            if (ordinal == 1) firstCapabilityReady = true;
            // Assets may be loading in OnStart. These actual native positives are admitted only
            // in a genuine simulation callback once the real registry/entity is materialized.
            CheckStatus("local_positive", body.ComponentId, 0);
            bool queryRejected = false;
            try { _ = Engine.WorldGeneration; } catch (InvalidOperationException) { queryRejected = true; }
            if (!queryRejected) throw new InvalidOperationException("Actor acquired unrelated client query permission.");
            CheckStatus("after_unsupported_client_query", body.ComponentId, 0);
            Log($"foreign-owner-capability schema=1 ordinal={ordinal} token={actual.IssuedComponentToken} engineSession={actual.EngineSession} worldGeneration={actual.WorldGeneration} componentIdentity={actual.ComponentIdentity} entity={actual.EntityId} lodIncarnation={actual.LodInstanceGeneration} geometryRevision={actual.GeometryRevision} ownerActor={actual.OwnerGameObject} engineTick={actual.EngineTickIndex} worldTick={actual.WorldTickIndex} result=pass runtimeQualification=external");
            _ = RawCapability(body, 0, 1);
            Log($"foreign-owner-capability schema=1 ordinal={ordinal} case=zero_token token=0 returnedNativeStatus=1 ownerContextAvailable=false result=pass runtimeQualification=external");
            if (ordinal is 2 or 3)
            {
                if ((ordinal == 2 && !firstAlive) || (ordinal == 3 && firstAlive))
                    throw new InvalidOperationException("Actual first-owner liveness is wrong for the native control.");
                CheckStatus(ordinal == 2 ? "foreign_live" : "previous_world", firstToken, 4);
                var rejected = RawCapability(body, firstToken, 4);
                var liveAgain = RawCapability(body, body.ComponentId, 0);
                if (rejected.WorldGeneration != actual.WorldGeneration || rejected.OwnerGameObject != actual.OwnerGameObject ||
                    rejected.EngineTickIndex != actual.EngineTickIndex || liveAgain != actual)
                    throw new InvalidOperationException("Native negative did not preserve the authentic current live owner context.");
                Log($"foreign-owner-capability schema=1 ordinal={ordinal} case={(ordinal == 2 ? "foreign_live" : "previous_world")} token={firstToken} localToken={body.ComponentId} engineSession={rejected.EngineSession} worldGeneration={rejected.WorldGeneration} ownerActor={rejected.OwnerGameObject} engineTick={rejected.EngineTickIndex} returnedNativeStatus=4 localRecheckNativeStatus=0 result=pass runtimeQualification=external");
                if (ordinal == 2) foreignCapabilityObserved = true;
            }
        }
        if (ordinal == 1 && foreignCapabilityObserved && !firstCapabilityRechecked)
        {
            var rechecked = RawCapability(body!, firstToken, 0);
            firstCapabilityRechecked = true;
            Log($"foreign-owner-capability schema=1 ordinal=1 case=first_live_after_foreign token={rechecked.IssuedComponentToken} engineSession={rechecked.EngineSession} worldGeneration={rechecked.WorldGeneration} componentIdentity={rechecked.ComponentIdentity} entity={rechecked.EntityId} lodIncarnation={rechecked.LodInstanceGeneration} geometryRevision={rechecked.GeometryRevision} ownerActor={rechecked.OwnerGameObject} engineTick={rechecked.EngineTickIndex} returnedNativeStatus=0 result=pass runtimeQualification=external");
        }

        if (ordinal == 1 && starts == 2 && nativeCapabilityObserved)
            CheckStatus("first_still_live_after_foreign", firstToken, 0);
    }
    protected override void OnStop()
    {
        try
        {
            if (body is not null)
            {
                ulong actualToken = body.ComponentId;
                body.Dispose();
                CheckStatus("disposed_actual_native", actualToken, 4);
            }
        }
        finally { try { mesh?.Dispose(); } finally { if (ordinal == 1) firstAlive = false; } }
    }
}
